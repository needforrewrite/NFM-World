using System.Collections.Concurrent;
using System.Diagnostics.CodeAnalysis;
using TightPack;
using NFMWorld.Gameplay;
using NFMWorldLibrary.Anticheat;
using NFMWorldLibrary.Backend;
using NFMWorldLibrary.Content;
using NFMWorldLibrary.Radpack;
using NFMWorld.Server.SharedMemory;
using NFMWorldLibrary.Gamemodes;
using NFMWorldLibrary.Multiplayer.HttpMessages;
using NFMWorldLibrary.Multiplayer.Packets.C2S;
using NFMWorldLibrary.Multiplayer.Packets.S2C;

namespace NFMWorldLibrary.Multiplayer;

/// <summary>
/// Game Master. Validates join tokens, relays PlayerState between clients and runs each race's
/// server gamemode in its own resource-limited worker process (<see cref="RaceWorkerHost"/>),
/// so a misbehaving gamemode ends its own race and nothing else.
/// </summary>
public class RaceOrchestrator : IDisposable
{
    private readonly ConcurrentDictionary<uint, ClientInfo> _clients = new();
    private readonly IMultiplayerServerTransport _transport;

    /// <summary>Reuse the connection pool for live standings and chat relays.</summary>
    private static readonly HttpClient LobbyHttp = new() { Timeout = TimeSpan.FromSeconds(5) };

    // join token → (session, player index, player id, whether this token only watches)
    private readonly ConcurrentDictionary<Guid, (RaceSession Session, byte PlayerIndex, Guid ClientId, bool Spectator)>
        _joinTokens = new();

    private readonly ConcurrentDictionary<uint, RaceSession> _sessions = new();
    private readonly CancellationTokenSource _shutdown = new();

    // Server gamemode tick loop
    private CancellationTokenSource? _tickCts;
    private Thread? _tickThread;

    // A stalled tick freezes every race on this game master without disconnecting anyone, and
    // the only other trace is each worker exiting for lack of commands.
    private const long TickStallReportMs = 5000;
    private Timer? _tickWatchdog;
    private long _lastTickAt;
    private bool _tickStallReported;

    // Public archive downloads for race content. Created on first preparation and kept, so the
    // connection pool survives between races.
    private ArchiveContentClient? _contentClient;
    private readonly Lock _contentClientLock = new();

    private ArchiveContentClient ContentClient
    {
        get
        {
            lock (_contentClientLock)
            {
                return _contentClient ??= new ArchiveContentClient(
                    Environment.GetEnvironmentVariable("ARCHIVE_URL") ?? ArchiveEndpoint.Url
                );
            }
        }
    }

    private readonly IWorkerSandbox _workerSandbox;
    private readonly WorkerLaunch _launch;

    public RaceOrchestrator(IMultiplayerServerTransport transport)
    {
        // Throws when workers cannot be limited, so a game master that cannot isolate a gamemode does not start.
        _workerSandbox = WorkerSandbox.FromEnvironment();
        _launch = WorkerLaunch.ForCurrentProcess();

        _transport = transport;
        transport.PacketReceived += TransportOnPacketReceived;
        transport.ClientConnected += TransportOnClientConnected;
        transport.ClientDisconnected += TransportOnClientDisconnected;
        transport.ClientConnecting += TransportOnClientConnecting;
    }

    public void Start()
    {
        _transport.Start();
        StartServerTick();
    }

    public void Stop()
    {
        StopServerTick();
        _transport.Stop();
    }

    // ── Server gamemode tick loop (20 TPS) ────────────────────────────

    private void StartServerTick()
    {
        _tickCts = new CancellationTokenSource();
        _tickThread = new Thread(() =>
            {
                while (!_tickCts.Token.IsCancellationRequested)
                {
                    try
                    {
                        TickServerGamemodes();
                        Volatile.Write(ref _lastTickAt, Environment.TickCount64);
                        Thread.Sleep(50); // 20 TPS
                    }
                    catch (Exception ex)
                    {
                        Logging.Error($"[GM] Server tick error: {ex}");
                    }
                }
            }
        )
        {
            IsBackground = true,
            Name = "GMServerTick"
        };
        Volatile.Write(ref _lastTickAt, Environment.TickCount64);
        _tickThread.Start();
        _tickWatchdog = new Timer(_ => CheckTickStall(), null, 1000, 1000);
    }

    private void CheckTickStall()
    {
        var stalledMs = Environment.TickCount64 - Volatile.Read(ref _lastTickAt);

        if (stalledMs >= TickStallReportMs)
        {
            if (_tickStallReported)
                return;
            _tickStallReported = true;
            Logging.Error(
                $"[GM] Server tick has not completed for {stalledMs / 1000} s; every race on this game master is frozen "
                + $"({_sessions.Count} session(s)). Capture a dump of pid {Environment.ProcessId} to find the blocked thread."
            );
        }
        else if (_tickStallReported)
        {
            _tickStallReported = false;
            Logging.Warning("[GM] Server tick recovered");
        }
    }

    private void StopServerTick()
    {
        _tickWatchdog?.Dispose();
        _tickWatchdog = null;
        _tickCts?.Cancel();
        _tickThread?.Join(TimeSpan.FromSeconds(1));
        _tickCts?.Dispose();
        _tickCts = null;
        _tickThread = null;
    }

    private void TickServerGamemodes()
    {
        foreach (var (_, session) in _sessions)
        {
            if (session.Collisions is { } collisions && session.RaceStarted && !session.ResultsBroadcasted)
            {
                List<S2C_CollisionResolution>? expired;
                lock (session.ChatLock)
                    expired = collisions.PendingCount == 0 ? null : collisions.Expire(MonotonicClock.NowMilliseconds());
                if (expired is not null)
                    SendCollisionResolutions(session, expired);
            }

            if (session.Worker is not { } worker)
            {
                while (session.PendingImpacts.TryDequeue(out _))
                {
                }

                while (session.PendingAttach.TryDequeue(out var finishedClient))
                    SendAttach(session, null, finishedClient);

                RetireSessionIfEmpty(session);

                continue;
            }

            // The tick thread never waits on a worker: it polls health, drains what the worker
            // already sent and flushes one batch of commands.
            if (worker.CheckHealth() is { } failure)
            {
                FailSession(session, failure);

                continue;
            }

            while (session.Worker is not null && worker.TryDequeueEvents(out var batch))
            {
                foreach (var item in batch.Items ?? [])
                {
                    ApplyWorkerEvent(session, item);

                    if (session.Worker is null)
                        break;
                }
            }

            if (session.Worker is null)
                continue;

            // Queued ahead of the start, and the worker applies attaches first, so a baseline goes
            // out ahead of the first delta and the start notice.
            while (session.PendingAttach.TryDequeue(out var clientIndex))
            {
                worker.QueueAttach(clientIndex);
                session.AttachesInFlight.Add(clientIndex);
            }

            ProcessStageImpacts(session);

            // The last racer to load starts the race from here, after every baseline has come back.
            if (!session.RaceStarted
                && !session.ResultsBroadcasted
                && session.LoadedCount >= session.PlayerCount
                && session.AttachesInFlight.Count == 0
                && session.PendingAttach.IsEmpty)
            {
                session.RaceStarted = true;
                worker.QueueStartRace();
            }

            worker.Flush();
            ReportLiveStateIfDue(session);

            // Players never arrived. Without this the race waits on them for the life of the
            // process, and every one of them sits on "waiting for other players to load".
            //
            // Only before the race starts: a racer leaving mid-race lowers LoadedCount below
            // PlayerCount for good, and without RaceStarted here the abandoned race fired at the
            // deadline and told everyone still driving that the Game Master had gone.
            if (!session.RaceStarted
                && !session.ResultsBroadcasted
                && session.LoadedCount < session.PlayerCount
                && DateTimeOffset.UtcNow >= session.LoadDeadline)
            {
                AbandonSession(session);
            }
        }
    }

    private void ApplyWorkerEvent(RaceSession session, WorkerEvent item)
    {
        switch (item.Kind)
        {
            case WorkerEventKind.Broadcast:
                _transport.SendPacketToClients(
                    session.Clients.Keys.ToArray(),
                    new S2C_ServerEvent { Payload = item.Payload ?? [] },
                    reliable: true
                );

                break;

            case WorkerEventKind.AttachState:
                session.AttachesInFlight.Remove(item.ClientIndex);
                SendAttach(session, item.Payload, item.ClientIndex);

                break;

            case WorkerEventKind.RaceStarted:
                session.RaceStartConfirmed = true;
                _transport.SendPacketToClients(
                    session.Clients.Keys.ToArray(),
                    new S2C_RaceCanStart(),
                    reliable: true
                );
                Logging.Info($"[GM] Race starting: {session.PlayerCount} players");

                break;

            case WorkerEventKind.Standings:
                session.WorkerStandings = item.Standings;

                break;

            case WorkerEventKind.PlayerCar when item.Car is { } car
                                                && session.PlayerInfos.Values.Any(info => info.Id == car.PlayerId):

                lock (session.ChatLock)
                {
                    if (!session.CarStats.TryGetValue(car.CarName, out var stats))
                        session.CarStats[car.CarName] = stats = ReadCollisionStats(car.CarName);
                    session.SetMaxDamage(
                        car.PlayerId,
                        (int)Math.Min(stats.MaxDamage * (double)car.Modifiers.Health, int.MaxValue)
                    );
                    session.Collisions?.SetMoment(car.PlayerId, stats.Moment * car.Modifiers.Strength);
                }

                break;

            case WorkerEventKind.Finished:

                if (session.ResultsBroadcasted || item.Results is not { } results)
                    break;

                lock (session.ChatLock)
                    results = session.Stats.Apply(results);

                // To this race's clients only: the GM runs many sessions, and a broadcast
                // would end every other race on the host with these standings.
                session.ResultsBroadcasted = true;
                session.LastResults = results;
                _transport.SendPacketToClients(
                    session.Clients.Keys.ToArray(),
                    new S2C_GameFinished { Results = results },
                    reliable: true
                );

                ReportToLobby(session, results, CaptureLiveState(session, item.Standings), retryUntilDelivered: true);

                // The race is over, so the worker is done. Keep the session while clients are
                // still attached, then release it once the last one leaves.
                session.Worker?.Terminate();
                session.Worker = null;

                // Their attach will never be answered; they only need the results.
                var waiting = session.AttachesInFlight.ToArray();
                session.AttachesInFlight.Clear();
                foreach (var clientIndex in waiting)
                    SendAttach(session, null, clientIndex);

                RetireSessionIfEmpty(session);

                break;
        }
    }

    /// <summary>
    /// Hands a newly attached connection the game's current state, then its start notice. Both
    /// go out here rather than at attach time so the baseline is ordered ahead of the first
    /// delta the client would otherwise apply on top of nothing.
    /// </summary>
    private void SendAttach(RaceSession session, ReadOnlyMemory<byte>? state, uint clientIndex)
    {
        if (session.Stage is { } stage)
            foreach (var piece in stage.CaptureDestruction())
                _transport.SendPacketToClient(
                    clientIndex,
                    new S2C_StagePieceState { State = piece, Snapshot = true },
                    reliable: true
                );

        if (session.ResultsBroadcasted)
        {
            _transport.SendPacketToClient(
                clientIndex,
                new S2C_GameFinished { Results = session.LastResults },
                reliable: true
            );

            return;
        }

        if (state is { Length: > 0 } payload)
            _transport.SendPacketToClient(
                clientIndex,
                new S2C_ServerState { Payload = payload },
                reliable: true
            );

        if (session.RaceStartConfirmed)
            _transport.SendPacketToClient(clientIndex, new S2C_RaceCanStart(), reliable: true);
    }

    /// <summary>
    /// Ends a race nobody loaded into. Told about it explicitly so a waiting client leaves the
    /// screen, and reported to the lobby so the match stops being listed and its players are
    /// released - an abandoned race is not rated.
    /// </summary>
    private void AbandonSession(RaceSession session, string? notice = null)
    {
        session.ResultsBroadcasted = true;
        session.LoadDeadline = DateTimeOffset.MaxValue;

        if (notice is not null)
            SendSystemChat(session, notice);

        _transport.SendPacketToClients(
            session.Clients.Keys.ToArray(),
            new S2C_RaceFailedToStart(),
            reliable: true
        );

        if (notice is null)
        {
            Logging.Warning(
                $"[GM] Race {session.MatchKey} abandoned: {session.LoadedCount}/{session.PlayerCount} loaded before the deadline"
            );
        }

        // An empty standing order: the race produced no result, but the lobby has to learn that
        // it is over or the session stays listed and its players stay flagged in a race.
        ReportToLobby(
            session,
            new RaceResults
            {
                Standings = [],
                RaceDuration = TimeSpan.Zero,
                GamemodeId = session.Gamemode
            },
            retryUntilDelivered: true
        );

        session.Worker?.Terminate();
        session.Worker = null;
        session.AttachesInFlight.Clear();
        RetireSessionIfEmpty(session);
    }

    /// <summary>
    /// Ends a race whose worker died, stalled or broke the protocol. The race is not rated.
    /// </summary>
    private void FailSession(RaceSession session, string reason)
    {
        if (session.ResultsBroadcasted)
            return;

        Logging.Error($"[GM] Race {session.MatchKey} ended: {reason}");
        AbandonSession(session, "The game server stopped responding; this race was ended and will not be rated.");
    }

    /// <summary>
    /// How long a created race waits for its players to reach this server before it is
    /// abandoned. Matches the lobby's own load deadline, which no longer covers this phase.
    /// </summary>
    private const int LoadTimeoutSeconds = 20;

    /// <summary>
    /// Tells the lobby this race is over. The lobby is the only party that knows which account
    /// each player slot belongs to, so it composes the report to the archive; the game master
    /// deliberately has no archive key of its own.
    /// </summary>
    private void ReportToLobby(
        RaceSession session,
        RaceResults results,
        RaceLiveState? finalState = null,
        bool retryUntilDelivered = false
    )
    {
        if (string.IsNullOrEmpty(Environment.GetEnvironmentVariable("LOBBY_RESULTS_URL")))
        {
            Logging.Info("[GM] No LOBBY_RESULTS_URL configured; the lobby is not told this race ended.");

            return;
        }

        PostToLobby(
            "/race-ended",
            "LOBBY_RESULTS_URL",
            TightPackSerializer.Serialize(
                new RaceServer2Lobby_RaceResults
                {
                    MatchKey = session.MatchKey.ToString(),
                    Results = results,
                    FinalState = finalState
                }
            ),
            retryUntilDelivered
        );
    }

    // ── Transport events ─────────────────────────────────────────────

    /// <summary>Notes for staff what a player's guard reported. It never removes anyone.</summary>
    public void LogGuardReport(uint clientIndex, GuardFlags flags)
    {
        var player = TryFindSession(clientIndex, out var session, out var clientId)
            ? session.PlayerInfos.Values.Where(p => p.Id == clientId).Select(p => p.PlayerName).FirstOrDefault() : null;
        Logging.Warning($"[GM] Anti-cheat note for {player ?? $"client {clientIndex}"}: {flags}");
    }

    private void TransportOnClientConnecting(object? sender, uint clientIndex)
        => _clients.TryAdd(clientIndex, new ClientInfo { State = ClientState.Connecting });

    private void TransportOnClientConnected(object? sender, uint clientIndex)
    {
        if (_clients.TryGetValue(clientIndex, out var c))
            c.State = ClientState.Connected;
    }

    private void TransportOnClientDisconnected(object? sender, uint clientIndex)
    {
        _clients.TryRemove(clientIndex, out _);

        // A connection leaving is the only notice this server gets that a racer walked out:
        // the client drops the transport on quit instead of sending a forfeit. The gamemode
        // must hear it, or the race keeps ticking for a player who is not there.

        foreach (var (_, session) in _sessions)
        {
            if (!session.Clients.TryRemove(clientIndex, out var clientId))
                continue;
            session.LastChat.TryRemove(clientId, out _);

            // Only a racer was counted as loaded. A spectator was given a throwaway id and
            // never incremented the count, so decrementing for one would undercount the race.
            var isRacer = session.PlayerInfos.Values.Any(p => p.Id == clientId);

            if (isRacer)
            {
                lock (session.ChatLock)
                {
                    if (session.Departures.ContainsKey(clientId))
                        return;
                    var reason = _transport.GetDisconnectReason(clientIndex);

                    foreach (var info in session.PlayerInfos.Values.Where(
                        p => p.Id == clientId || (p.IsBot && p.OwnerId == clientId)
                    ))
                    {
                        session.Collisions?.MarkDeparted(info.Id);
                        var departure =
                            new S2C_PlayerLeft { PlayerId = info.Id, Reason = reason, Announce = info.Id == clientId };

                        if (!session.Departures.TryAdd(info.Id, departure))
                            continue;
                        session.PlayerWasted[info.Id] = true;
                        session.Worker?.SetPlayerFrame(info.Id, session.PlayerPositions.GetValueOrDefault(info.Id), true);
                        _transport.SendPacketToClients(session.Clients.Keys.ToArray(), departure, reliable: true);
                        if (departure.Announce)
                            SendSystemChat(session, PlayerDeparture.Message(info.PlayerName, reason));
                    }

                    session.LoadedCount = Math.Max(0, session.LoadedCount - 1);
                    session.Worker?.QueueDisconnect(clientId);
                }
            }

            Logging.Info($"[GM] {(isRacer ? "Client" : "Spectator")} {clientId} left the race");
            RetireSessionIfEmpty(session);

            return;
        }
    }

    // ── Packet dispatch ──────────────────────────────────────────────

    private void TransportOnPacketReceived(
        object? sender,
        (uint ClientIndex, IPacketClientToServer Packet) e
    )
    {
        switch (e.Packet)
        {
            case C2S_StageImpact impact:
                if (TryFindSession(e.ClientIndex, out var hitSession, out var hitClient)
                    && hitSession.PendingImpacts.Count < 256)
                    hitSession.PendingImpacts.Enqueue((hitClient, impact));

                break;
            case C2S_RaceLoaded raceLoaded:
                HandleRaceLoaded(e.ClientIndex, raceLoaded);

                break;
            case C2S_PlayerState playerState:
                HandlePlayerState(e.ClientIndex, playerState);

                break;
            case C2S_CollisionReport collisionReport:
                HandleCollisionReport(e.ClientIndex, collisionReport);

                break;
            case C2S_ClientEvent clientEvent:
                HandleClientEvent(e.ClientIndex, clientEvent);

                break;
            case C2S_RaceChat chat:
                HandleRaceChat(e.ClientIndex, chat);

                break;
            case C2S_VoiceFrame voiceFrame:
                HandleVoiceFrame(e.ClientIndex, voiceFrame);

                break;
            case C2S_ClockSyncRequest clockSync:
                HandleClockSyncRequest(e.ClientIndex, clockSync);

                break;
        }
    }

    // ── Packet handlers ──────────────────────────────────────────────

    private void ProcessStageImpacts(RaceSession session)
    {
        while (session.PendingImpacts.TryDequeue(out var entry))
        {
            if (!session.RaceStarted || session.ResultsBroadcasted || session.Stage is not { } stage)
                continue;
            var packet = entry.Packet;
            var playerId = packet.PlayerId == Guid.Empty ? entry.Sender : packet.PlayerId;

            if (!session.PlayerInfos.Values.Any(p => p.Id == playerId
                                                     && (p.Id == entry.Sender || p.IsBot && p.OwnerId == entry.Sender)
            ))
                continue;
            if (session.Departures.ContainsKey(playerId)
                || !session.PlayerPositions.TryGetValue(playerId, out var position))
                continue;
            if (stage.GetDestructible(packet.Impact.PieceId) is not { IsDestroyed: false } obj)
                continue;
            var velocity = packet.Impact.Velocity;
            var impulse = packet.Impact.Impulse;
            static bool Bounded(f64Vector3 v) => Math.Abs((double)v.X) <= 10_000
                                                 && Math.Abs((double)v.Y) <= 10_000
                                                 && Math.Abs((double)v.Z) <= 10_000;

            if (!Bounded(velocity) || !Bounded(impulse))
                continue;
            if ((position - obj.Position).LengthNoOverflow() > obj.MaxRadius + 1500)
                continue;
            if (impulse.LengthNoOverflow() > velocity.LengthNoOverflow() * 2 + 20)
                continue;
            var key = (playerId, packet.Impact.PieceId);
            var now = Environment.TickCount64;

            if (session.LastImpacts.TryGetValue(key, out var last) && now - last < 150)
                continue;
            session.LastImpacts[key] = now;
            if (stage.DamageObject(packet.Impact) is { } state)
                _transport.SendPacketToClients(
                    session.Clients.Keys.ToArray(),
                    new S2C_StagePieceState { State = state },
                    reliable: true
                );
        }
    }

    private void HandleRaceChat(uint clientIndex, C2S_RaceChat chat)
    {
        if (!TryFindSession(clientIndex, out var session, out var clientId))
            return;
        var message = RaceChat.Normalize(chat.Message);

        if (message.Length == 0)
            return;

        lock (session.ChatLock)
        {
            var player = session.PlayerInfos.Values.FirstOrDefault(p => p.Id == clientId);
            var spectator = session.Spectators.TryGetValue(clientId, out var identity);

            if (spectator ? identity.Muted : player.Id != clientId || player.Banned || player.Muted)
                return;

            var senderId = spectator ? identity.PlayerId : clientId;
            var now = Environment.TickCount64;

            if (session.LastChat.TryGetValue(senderId, out var last) && now - last < 500)
                return;
            session.LastChat[senderId] = now;
            var watching = spectator || session.PlayerWasted.TryGetValue(clientId, out var wasted) && wasted;
            var name = spectator ? identity.Name : player.PlayerName;
            var packet = new S2C_RaceChat
            {
                SenderId = senderId,
                Sender = watching ? $"(SPEC) {name}" : name,
                Color = spectator ? identity.Color : player.Color,
                Message = message,
                MessageId = ++session.NextChatId
            };
            session.ChatHistory.Enqueue(packet);
            while (session.ChatHistory.Count > RaceChat.HistoryLimit)
                session.ChatHistory.Dequeue();
            _transport.SendPacketToClients(session.Clients.Keys.ToArray(), packet, reliable: true);
            ReportChatToLobby(session, packet);
        }
    }


    private const double VoiceMaximumDistanceSquared = 18000.0 * 18000.0;

    private void HandleVoiceFrame(uint clientIndex, C2S_VoiceFrame frame)
    {
        if (frame.Opus.Length == 0 || frame.Opus.Length > 512)
            return;
        if (!TryFindSession(clientIndex, out var session, out var clientId))
            return;
        if (session.Departures.ContainsKey(clientId))
            return;
        var senderId = clientId;
        uint[] recipients;

        lock (session.ChatLock)
        {
            var spectator = session.Spectators.TryGetValue(clientId, out var identity);
            ServerSidePlayerInfo player = default;
            var foundPlayer = false;

            foreach (var info in session.PlayerInfos.Values)
            {
                if (info.Id == clientId)
                {
                    player = info;
                    foundPlayer = true;

                    break;
                }
            }

            if (spectator)
            {
                if (identity.Muted)
                    return;
                senderId = identity.PlayerId;
            }
            else if (!foundPlayer || player.Banned || player.Muted)
                return;

            var now = Environment.TickCount64;

            if (!session.VoiceState.TryGetValue(senderId, out var state))
            {
                state = new VoiceSenderState();
                session.VoiceState[senderId] = state;
            }

            if (state.HasSequence && Math.Sign((short)(frame.Sequence - state.Sequence)) != 1)
                return;

            if (now - state.WindowStartMs >= 1000)
            {
                state.WindowStartMs = now;
                state.WindowCount = 0;
            }

            if (++state.WindowCount > 100)
                return;
            state.Sequence = frame.Sequence;
            state.HasSequence = true;
            var hasSpeakerPos = session.PlayerPositions.TryGetValue(senderId, out var speakerPos);
            var list = new System.Collections.ArrayList();

            foreach (var entry in session.Clients)
            {
                if (entry.Key == clientIndex)
                    continue;

                if (hasSpeakerPos
                    && session.PlayerPositions.TryGetValue(entry.Value, out var recipientPos))
                {
                    var dx = (double)(speakerPos.X - recipientPos.X);
                    var dy = (double)(speakerPos.Y - recipientPos.Y);
                    var dz = (double)(speakerPos.Z - recipientPos.Z);

                    if (dx * dx + dy * dy + dz * dz > VoiceMaximumDistanceSquared)
                        continue;
                }

                list.Add(entry.Key);
            }

            recipients = (uint[])list.ToArray(typeof(uint));
        }

        if (recipients.Length > 0)
            _transport.SendPacketToClients(
                recipients,
                new S2C_VoiceFrame
                {
                    SpeakerId = senderId, Sequence = frame.Sequence, Opus = frame.Opus
                },
                reliable: false
            );
    }

    public void HandleVoiceMuteChange(Guid matchKey, Guid playerId, bool muted)
    {
        var session = _sessions.Values.FirstOrDefault(s => s.MatchKey == matchKey);

        if (session is null)
            return;
        string? name = null;
        uint[] recipients;

        lock (session.ChatLock)
        {
            var found = false;

            foreach (var (slot, info) in session.PlayerInfos)
            {
                if (info.Id != playerId)
                    continue;
                var copy = info;
                copy.Muted = muted;
                session.PlayerInfos[slot] = copy;
                name = info.PlayerName;
                found = true;

                break;
            }

            if (!found)
            {
                foreach (var entry in session.Spectators)
                {
                    if (entry.Value.PlayerId != playerId)
                        continue;
                    var identity = entry.Value;
                    identity.Muted = muted;
                    session.Spectators[entry.Key] = identity;
                    name = identity.Name;
                    found = true;

                    break;
                }
            }

            if (!found)
                return;
            var list = new System.Collections.ArrayList();

            foreach (var (index, id) in session.Clients)
            {
                var isTarget = id == playerId
                               || session.Spectators.TryGetValue(id, out var identity) && identity.PlayerId == playerId;
                if (isTarget)
                    list.Add(index);
            }

            recipients = (uint[])list.ToArray(typeof(uint));
        }

        if (recipients.Length > 0)
            _transport.SendPacketToClients(recipients, new S2C_VoiceServerMute { Muted = muted }, reliable: true);
        lock (session.ChatLock)
            SendSystemChat(session, muted ? $"{name}'s voice is muted." : $"{name}'s voice is unmuted.");
    }

    /// One match-lobby line arrives from the lobby. Racers see it, and it joins the race's
    /// history, but it is not reported back - the lobby already typed it.
    /// </summary>
    public void HandleLobbyChat(Lobby2RaceServer_Chat chat)
    {
        var session = _sessions.Values.FirstOrDefault(s => s.MatchKey == chat.MatchKey);

        if (session is null)
            return;

        var packet = new S2C_RaceChat
        {
            SenderId = chat.SenderId,
            Sender = chat.Sender,
            Message = RaceChat.Normalize(chat.Message),
            Color = chat.Color
        };

        if (packet.Message.Length == 0)
            return;

        lock (session.ChatLock)
        {
            packet.MessageId = ++session.NextChatId;
            session.ChatHistory.Enqueue(packet);
            while (session.ChatHistory.Count > RaceChat.HistoryLimit)
                session.ChatHistory.Dequeue();
            _transport.SendPacketToClients(session.Clients.Keys.ToArray(), packet, reliable: true);
        }
    }

    /// <summary>How often a running race's order is pushed to the match lobby.</summary>
    private const long LiveReportIntervalMs = 5000;

    /// <summary>
    /// Pushes the latest race stats to the match lobby every five seconds.
    /// </summary>
    private void ReportLiveStateIfDue(RaceSession session)
    {
        if (!session.RaceStarted || session.ResultsBroadcasted)
            return;

        var now = Environment.TickCount64;

        if (now - session.LastLiveReport < LiveReportIntervalMs)
            return;

        session.LastLiveReport = now;
        PostToLobby(
            "/race-live",
            "LOBBY_LIVE_URL",
            TightPackSerializer.Serialize(
                new RaceServer2Lobby_LiveState
                {
                    MatchKey = session.MatchKey.ToString(),
                    State = CaptureLiveState(session, session.WorkerStandings)
                }
            )
        );
    }

    private static RaceLiveState CaptureLiveState(RaceSession session, RaceLiveStanding[]? gamemodeStandings)
    {
        var standings = gamemodeStandings;

        lock (session.ChatLock)
        {
            standings ??= StandingsFromFrames(session);

            return new RaceLiveState
            {
                Standings = [.. standings.Select(standing =>
                    {
                        var hasFrame = session.CarReadings.TryGetValue(standing.PlayerId, out var reading);
                        var maxDamage = session.CarStats.GetValueOrDefault(standing.CarName).MaxDamage;

                        return standing with
                    {
                        TotalLaps = session.Stage?.Nlaps ?? 0,
                        Wasted = hasFrame ? session.PlayerWasted.GetValueOrDefault(standing.PlayerId)
                            : standing.Wasted && !standing.Forfeited,
                        PowerPercent = hasFrame ? reading.Power : null,
                        DamagePercent = hasFrame && maxDamage > 0
                            ? (byte)Math.Round(Math.Clamp(reading.Damage * 100d / maxDamage, 0, 100))
                            : null
                    };
                    }
                )]
            };
        }
    }

    private static RaceLiveStanding[] StandingsFromFrames(RaceSession session)
        => [.. session.PlayerInfos.OrderBy(slot => slot.Key).Select(slot =>
            {
                var player = slot.Value;
                session.CarReadings.TryGetValue(player.Id, out var reading);

                return new RaceLiveStanding
            {
                PlayerId = player.Id,
                PlayerName = player.PlayerName,
                CarName = player.CarName,
                Color = player.Color,
                IsBot = player.IsBot,
                Position = 0,
                Lap = reading.Lap,
                Checkpoint = reading.Checkpoint,
                Wasted = session.PlayerWasted.GetValueOrDefault(player.Id),
                Forfeited = session.Departures.ContainsKey(player.Id)
            };
            }
        )
            .OrderBy(standing => standing.Wasted || standing.Forfeited)
            .ThenByDescending(standing => standing.Lap)
            .ThenByDescending(standing => standing.Checkpoint)
            .ThenBy(standing => DistanceToCheckpoint(session, standing))
            .Select((standing, index) => standing with { Position = index })];

    private static double DistanceToCheckpoint(RaceSession session, RaceLiveStanding standing)
    {
        if (session.Stage is not { } stage
            || standing.Checkpoint >= stage.Checkpoints.Count
            || !session.PlayerPositions.TryGetValue(standing.PlayerId, out var position))
            return double.PositiveInfinity;

        var target = stage.Checkpoints[standing.Checkpoint].Position;
        var dx = (double)position.X - (double)target.X;
        var dz = (double)position.Z - (double)target.Z;

        return dx * dx + dz * dz;
    }

    /// <summary>Relays a race chat line to the lobby's game transcript.</summary>
    private void ReportChatToLobby(RaceSession session, S2C_RaceChat chat)
        => PostToLobby(
            "/race-chat",
            "LOBBY_CHAT_URL",
            TightPackSerializer.Serialize(
                new RaceServer2Lobby_Chat
                {
                    MatchKey = session.MatchKey.ToString(),
                    SenderId = chat.SenderId,
                    Sender = chat.Sender,
                    Message = chat.Message,
                    Color = chat.Color
                }
            )
        );

    /// <summary>
    /// Posts one signed, versioned body to the lobby. The endpoint comes from the matching
    /// override variable, or the results URL's origin plus <paramref name="path"/>.
    /// </summary>
    private void PostToLobby(
        string path,
        string overrideVariable,
        byte[] body,
        bool retryUntilDelivered = false
    )
    {
        var endpoint = Environment.GetEnvironmentVariable(overrideVariable);

        if (string.IsNullOrEmpty(endpoint))
        {
            var results = Environment.GetEnvironmentVariable("LOBBY_RESULTS_URL");

            if (string.IsNullOrEmpty(results) || !Uri.TryCreate(results, UriKind.Absolute, out var resultsUri))
                return;
            endpoint = new Uri(resultsUri.GetLeftPart(UriPartial.Authority) + path).ToString();
        }

        var keyId = Environment.GetEnvironmentVariable("HMAC_KEY_ID") ?? "primary";
        var secretText = Environment.GetEnvironmentVariable("HMAC_SECRET_KEY");

        if (string.IsNullOrEmpty(secretText))
        {
            Logging.Warning("[GM] HMAC_SECRET_KEY is not configured; the lobby relay is off.");

            return;
        }

        byte[] secret;

        try
        {
            secret = Convert.FromBase64String(secretText);
        }
        catch (FormatException)
        {
            Logging.Warning("[GM] HMAC_SECRET_KEY is not valid base64; the lobby relay is off.");

            return;
        }

        _ = Task.Run(
            async () =>
            {
                var delay = TimeSpan.FromSeconds(1);

                while (!_shutdown.IsCancellationRequested)
                {
                    try
                    {
                        var bodyNonce = SecureHttpBody.NewNonce();
                        var sealedBody = SecureHttpBody.SealRequest(secret, path, bodyNonce, body);
                        var auth = HmacAuth.SignWithNonce(
                            "POST",
                            path,
                            sealedBody,
                            keyId,
                            secret,
                            Guid.NewGuid().ToString("N")
                        );

                        using var request = new HttpRequestMessage(HttpMethod.Post, endpoint);
                        request.Content = new ByteArrayContent(sealedBody);
                        request.Headers.Authorization = System.Net.Http.Headers.AuthenticationHeaderValue.Parse(auth);
                        request.Headers.Add(Protocol.HeaderName, Protocol.Version.ToString());
                        request.Headers.Add(SecureHttpBody.NonceHeader, Convert.ToBase64String(bodyNonce));

                        using var response = await LobbyHttp.SendAsync(request, _shutdown.Token);

                        if (response.IsSuccessStatusCode)
                            return;

                        Logging.Warning($"[GM] Lobby rejected {path}: {(int)response.StatusCode}");
                    }
                    catch (OperationCanceledException) when (_shutdown.IsCancellationRequested)
                    {
                        return;
                    }
                    catch (Exception ex)
                    {
                        Logging.Warning($"[GM] Could not post {path} to the lobby: {ex.Message}");
                    }

                    if (!retryUntilDelivered)
                        return;

                    try
                    {
                        await Task.Delay(delay, _shutdown.Token);
                    }
                    catch (OperationCanceledException)
                    {
                        return;
                    }

                    delay = TimeSpan.FromSeconds(Math.Min(delay.TotalSeconds * 2, 30));
                }
            }
        );
    }

    private void HandleClientEvent(uint clientIndex, C2S_ClientEvent clientEvent)
    {
        try
        {
            if (!TryFindSession(clientIndex, out var session, out var clientId))
                return;
            if (session.Departures.ContainsKey(clientId))
                return;
            session.Worker?.QueueClientEvent(clientId, clientEvent.Payload.ToArray());
        }
        finally
        {
            clientEvent.Dispose();
        }
    }

    private void HandleRaceLoaded(uint clientIndex, C2S_RaceLoaded raceLoaded)
    {
        // A token belongs to one player for the life of the session. It stays reclaimable so a
        // client whose connection dropped can attach again, but the *same* player may not use it
        // to occupy a second slot.

        if (!_joinTokens.TryGetValue(raceLoaded.JoinToken, out var entry))
        {
            Logging.Warning($"[GM] Invalid join token from client {clientIndex}");

            return;
        }

        var session = entry.Session;

        if (entry.ClientId == Guid.Empty)
            return;

        lock (session.ChatLock)
        {
            if (session.Retired)
                return;

            foreach (var message in session.ChatHistory)
                _transport.SendPacketToClient(clientIndex, message, reliable: true);

            foreach (var departure in session.Departures.Values)
            {
                var history = departure;
                history.Announce = false;
                _transport.SendPacketToClient(clientIndex, history, reliable: true);
            }

            var attachMuted = entry.Spectator
                ? session.Spectators.TryGetValue(entry.ClientId, out var sp) && sp.Muted
                : session.PlayerInfos.Values.Any(p => p.Id == entry.ClientId && p.Muted);
            if (attachMuted)
                _transport.SendPacketToClient(clientIndex, new S2C_VoiceServerMute { Muted = true }, reliable: true);

            AttachLoadedClient(session, clientIndex, entry.ClientId, entry.Spectator);
        }
    }

    private static void AttachLoadedClient(RaceSession session, uint clientIndex, Guid clientId, bool spectator)
    {
        // Already attached under another connection index: this is a reconnect. Move the
        // mapping rather than counting the player as loaded twice. A loop, not FirstOrDefault:
        // the struct default is 0, which is a real slot, so every second player looked
        // attached and was never counted as loaded.
        uint? existingIndex = null;

        foreach (var (index, id) in session.Clients)
        {
            if (id == clientId)
            {
                existingIndex = index;

                break;
            }
        }

        if (existingIndex is { } attached)
        {
            if (attached != clientIndex)
                session.Clients.TryRemove(attached, out _);
            session.Clients[clientIndex] = clientId;

            Logging.Info($"[GM] Client {clientId} re-attached");
            // Reconnected mid-race, so it is as behind as a fresh attach and needs the same thing.
            session.PendingAttach.Enqueue(clientIndex);

            return;
        }

        session.Clients[clientIndex] = clientId;
        if (!spectator && !session.Departures.ContainsKey(clientId))
            session.LoadedCount++;

        Logging.Info(
            $"[GM] Client {clientId} loaded ({session.LoadedCount}/{session.PlayerCount})"
        );

        // The tick starts the race once LoadedCount is complete, after catching this connection up.
        session.PendingAttach.Enqueue(clientIndex);
    }

    private void HandlePlayerState(uint clientIndex, C2S_PlayerState playerState)
    {
        if (!TryFindSession(clientIndex, out var session, out var clientId))
            return;
        var gmReceiveMs = MonotonicClock.NowMilliseconds();
        var senderCaptureServerMs = playerState.SenderCaptureServerTimeMs;
        if (senderCaptureServerMs != 0
            && (Math.Sign(senderCaptureServerMs - gmReceiveMs - 1000) == 1
                || Math.Sign(gmReceiveMs - senderCaptureServerMs - 120000) == 1))
            senderCaptureServerMs = 0;
        var senderCaptureMs = MonotonicBounds.Clamp(playerState.SenderCaptureMonotonicMs);

        // A peer's state is relayed verbatim to the other clients and fed to the physics
        // angle-normalisation loops, so an absurd angle (or speed) from one client would
        // freeze every client in the race. Drop the packet rather than pass it on.

        if (!IsSanePlayerState(playerState.State))
            return;

        // An empty id means the sender's own car. Anything else names a player, and a client
        // may only speak for the bots it owns - otherwise it could drive another human's car.
        var reportedId = clientId;

        if (playerState.PlayerId != Guid.Empty)
        {
            var owned = false;

            foreach (var info in session.PlayerInfos.Values)
            {
                if (info.Id == playerState.PlayerId && info.IsBot && info.OwnerId == clientId)
                {
                    owned = true;

                    break;
                }
            }

            if (!owned)
                return;

            reportedId = playerState.PlayerId;
        }

        // Store the latest state for server gamemode queries. Wasted comes out of the same
        // frame: the gamemode decides who died when, but only the car's owner knows it died.
        var frame = playerState.State.CarFrame;
        var pos = frame.CarPosition;

        if (session.PlayerInfos.Values.All(p => p.Id != reportedId))
            return;

        ulong streamGeneration;

        lock (session.ChatLock)
        {
            if (session.Departures.ContainsKey(reportedId))
                return;

            if (!session.PlayerStreams.TryGetValue(reportedId, out var stream)
                || stream.ClientIndex != clientIndex
                || stream.SenderGeneration != playerState.SenderStreamGeneration)
            {
                var generation = ++session.NextPlayerStreamGeneration;
                if (generation == 0)
                    generation = ++session.NextPlayerStreamGeneration;
                stream = new PlayerStreamState
                {
                    ClientIndex = clientIndex, SenderGeneration = playerState.SenderStreamGeneration, StreamGeneration = generation
                };
                session.PlayerStreams[reportedId] = stream;
            }

            streamGeneration = stream!.StreamGeneration;

            if (senderCaptureServerMs >= gmReceiveMs - CollisionLedger.MaxAgeMs
                && senderCaptureServerMs <= gmReceiveMs + CollisionLedger.ToleranceMs)
                session.Collisions?.RecordState(
                    reportedId,
                    playerState.State.Ticks,
                    senderCaptureServerMs,
                    playerState.SenderStreamGeneration,
                    playerState.SenderResetSequence,
                    frame
                );

            if (!session.WastedTracker.TryUpdate(
                reportedId,
                playerState.State.Ticks,
                frame.TheBitFlags.Wasted,
                streamGeneration,
                out var newlyWasted
            ))
                return;

            if (session.RaceStarted && !session.ResultsBroadcasted)
            {
                session.Stats.Progress(reportedId, frame.RacePosition.Lap, frame.RacePosition.CheckpointInlap);
                // A new stream generation reports an already wasted car as newly wasted.
                if (newlyWasted && !session.PlayerWasted.GetValueOrDefault(reportedId))
                    session.Stats.Wasted(session.PlayerInfos, reportedId, playerState.State.DamageSource);
                session.Stats.Observe(
                    session.PlayerInfos,
                    reportedId,
                    playerState.State,
                    session.MaxDamageOf(reportedId),
                    session.IsOutside(pos.X, pos.Z)
                );
            }

            session.PlayerPositions[reportedId] = new f64Vector3(pos.X, pos.Y, pos.Z);
            session.PlayerWasted[reportedId] = frame.TheBitFlags.Wasted;
            session.Worker?.SetPlayerFrame(reportedId, new f64Vector3(pos.X, pos.Y, pos.Z), frame.TheBitFlags.Wasted);
            session.CarReadings[reportedId] = (frame.RacePosition.Lap, frame.RacePosition.CheckpointInlap,
                (byte)Math.Round(Math.Clamp((float)frame.Power, 0, 100)), frame.Damage);
            if (newlyWasted
                && RaceWastedTracker.Message(
                    session.PlayerInfos,
                    reportedId,
                    playerState.State
                        .DamageSource
                ) is { } message)
                SendSystemChat(session, message);
        }

        var others = session.Clients.Keys.Where(idx => idx != clientIndex).ToArray();

        if (others.Length > 0)
        {
            _transport.SendPacketToClients(
                others,
                new S2C_PlayerState
                {
                    PlayerId = reportedId,
                    State = playerState.State,
                    CurrentServerTime = DateTimeOffset.UtcNow,
                    SenderCaptureMonotonicMs = senderCaptureMs,
                    SenderCaptureServerTimeMs = senderCaptureServerMs,
                    SenderStreamGeneration = playerState.SenderStreamGeneration,
                    StreamGeneration = streamGeneration,
                    ServerRelayMonotonicMs = gmReceiveMs,
                    SenderResetSequence = playerState.SenderResetSequence
                },
                false
            );
        }
    }

    private void HandleClockSyncRequest(uint clientIndex, C2S_ClockSyncRequest request)
    {
        var receiveMs = MonotonicClock.NowMilliseconds();
        _transport.SendPacketToClient(
            clientIndex,
            new S2C_ClockSyncResponse
            {
                Sequence = request.Sequence,
                ClientMonotonicMs = request.ClientMonotonicMs,
                ServerReceiveMonotonicMs = receiveMs,
                ServerSendMonotonicMs = MonotonicClock.NowMilliseconds()
            },
            false
        );
    }

    private void HandleCollisionReport(uint clientIndex, C2S_CollisionReport report)
    {
        if (!TryFindSession(clientIndex, out var session, out var clientId))
            return;
        if (session.Collisions is not { } collisions || !session.RaceStarted || session.ResultsBroadcasted)
            return;

        List<S2C_CollisionResolution> resolutions;

        lock (session.ChatLock)
            resolutions = collisions.Submit(report, clientId, MonotonicClock.NowMilliseconds());
        SendCollisionResolutions(session, resolutions);
    }

    /// <summary>
    /// Routes each resolution to the connection that owns its target car: the racer itself, or
    /// the client simulating its bot. Unroutable targets (departed, reconnecting) are dropped.
    /// </summary>
    private void SendCollisionResolutions(RaceSession session, List<S2C_CollisionResolution> resolutions)
    {
        foreach (var resolution in resolutions)
        {
            var info = session.PlayerInfos.Values.FirstOrDefault(p => p.Id == resolution.PlayerId);

            if (info.Id != resolution.PlayerId)
                continue;
            var ownerId = info.IsBot ? info.OwnerId : info.Id;
            uint? targetIndex = null;

            foreach (var (index, id) in session.Clients)
            {
                if (id == ownerId)
                {
                    targetIndex = index;

                    break;
                }
            }

            if (targetIndex is { } clientIndex)
                _transport.SendPacketToClient(clientIndex, resolution, reliable: true);
        }
    }

    private void SendSystemChat(RaceSession session, string message)
    {
        var announcement = new S2C_RaceChat
        {
            SenderId = Guid.Empty, Sender = "GAME", Message = message,
            Color = new Color3(255, 230, 80), MessageId = ++session.NextChatId
        };
        session.ChatHistory.Enqueue(announcement);
        while (session.ChatHistory.Count > RaceChat.HistoryLimit)
            session.ChatHistory.Dequeue();
        _transport.SendPacketToClients(session.Clients.Keys.ToArray(), announcement, reliable: true);
        ReportChatToLobby(session, announcement);
    }

    /// <summary>Rejects state that could freeze a receiving client's physics loops.</summary>
    private static bool IsSanePlayerState(PlayerState state)
    {
        const double maxAngle = 1_000_000;
        const double maxSpeed = 10_000;

        var rotation = state.CarFrame.CarRotation;
        var speed = (double)state.CarFrame.Speed;
        var stunt = state.CompletedStunt;

        return double.IsFinite((double)rotation.Xz)
               && Math.Abs((double)stunt.TotalStuntXz) <= maxAngle
               && Math.Abs((double)stunt.TotalStuntXy) <= maxAngle
               && Math.Abs((double)stunt.TotalStuntZy) <= maxAngle
               && stunt.Powerup >= 0
               && (double)stunt.Powerup <= maxAngle
               && state.DamageSource >= 0
               && state.DamageSource <= MatchGameplayInfo.MaxPlayers
               && Math.Abs((double)rotation.Xz) <= maxAngle
               && double.IsFinite((double)rotation.Pzy)
               && Math.Abs((double)rotation.Pzy) <= maxAngle
               && double.IsFinite((double)rotation.Pxy)
               && Math.Abs((double)rotation.Pxy) <= maxAngle
               && double.IsFinite(speed)
               && Math.Abs(speed) <= maxSpeed;
    }

    // ── HTTP handler ─────────────────────────────────────────────────

    /// <summary>
    /// Downloads the race's canonical content onto this server, ahead of
    /// <see cref="CreateRace"/>. Every asset must verify against its hash and kind; a failure
    /// fails the request so the lobby can call the race off.
    /// </summary>
    public async Task PrepareContentAsync(Lobby2RaceServer_PrepareContent request, CancellationToken ct = default)
    {
        ContentCache.Mount();

        foreach (var item in request.Content)
        {
            var result = await ContentCache.PrepareAsync(
                ContentClient,
                item.Id,
                (AssetKind)item.Kind,
                ct
            );

            if (!result.Ok)
                throw new InvalidOperationException($"Could not prepare '{item.Id}': {result.Error}");
        }

        Logging.Info($"[GM] Prepared {request.Content.Length} asset(s) for {request.MatchKey}");
    }

    // Non-consuming join-token check for WebRTC signaling (POST /webrtc/offer): the token
    // stays registered so the race handshake that follows over the data channel
    // (C2S_RaceLoaded) validates it again through the existing path. Mirrors the token
    // lookup in HandleRaceLoaded, plus the session still being tracked. The placeholder
    // spectator token (empty client id, from CreateRace) is valid here too: a browser
    // spectator signals with the personal token RegisterSpectator issued for it.
    public bool IsJoinTokenValid(Guid token)
    {
        if (token == Guid.Empty)
            return false;
        if (!_joinTokens.TryGetValue(token, out var entry))
            return false;

        return _sessions.ContainsKey(entry.Session.Id);
    }

    /// <summary>The live join token with this id. Scanned: it runs once per connection, after the build was verified.</summary>
    public Guid? FindJoinToken(byte[] tokenId)
    {
        foreach (var (token, entry) in _joinTokens)
            if (_sessions.ContainsKey(entry.Session.Id) && SecureChannel.TokenId(token).AsSpan().SequenceEqual(tokenId))
                return token;

        return null;
    }

    public Guid RegisterSpectator(Lobby2RaceServer_RegisterSpectator request)
    {
        if (!_joinTokens.TryGetValue(request.SessionToken, out var entry)
            || !entry.Spectator
            || entry.ClientId != Guid.Empty
            || entry.Session.ResultsBroadcasted
            || request.PlayerId == Guid.Empty
            || string.IsNullOrWhiteSpace(request.Name))
            throw new InvalidOperationException("The race is no longer available to watch.");
        var session = entry.Session;

        lock (session.ChatLock)
        {
            if (session.Retired)
                throw new InvalidOperationException("The race is no longer available to watch.");

            var identity = (request.PlayerId, request.Name, request.Color, request.Muted);

            if (session.SpectatorTokens.TryGetValue(request.PlayerId, out var existing)
                && _joinTokens.TryGetValue(existing, out var registered))
            {
                session.Spectators[registered.ClientId] = identity;

                return existing;
            }

            var token = Guid.NewGuid();
            var spectatorId = Guid.NewGuid();
            session.SpectatorTokens[request.PlayerId] = token;
            session.Spectators.Add(spectatorId, identity);
            _joinTokens.TryAdd(token, (session, 0, spectatorId, true));

            return token;
        }
    }

    private static (int MaxDamage, double Moment) ReadCollisionStats(string carName)
    {
        try
        {
            var model = BackendGameSparker.FindLoadedCar(carName)
                        ?? RadpackReader.TryReadModel(carName, RadpackType.Car, out _);

            return model is null ? default : (model.Stats.Maxmag, (double)model.Stats.Moment);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or FormatException)
        {
            return default;
        }
    }

    public Lobby2RaceServer_CreateRaceResponse CreateRace(Lobby2RaceServer_CreateRace raceParams)
    {
        // The lobby is trusted infrastructure, but its roster is still assembled from client
        // claims. Reject before any stage object is constructed, so nothing can be loaded from a
        // path a player chose.

        if (MultiplayerContentPolicy.ValidateMatch(raceParams.MatchGameplayInfo) is { } refusal)
            throw new RaceRequestRefusedException(refusal);

        EnsureContentPrepared(raceParams.MatchGameplayInfo);

        var stats = raceParams.MatchGameplayInfo.Players.Values.Select(player => player.CarName)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToDictionary(name => name, ReadCollisionStats, StringComparer.OrdinalIgnoreCase);

        var sessionId = Interlocked.Increment(ref _sessionIdCounter);
        var joinTokens = new Dictionary<byte, Guid>();

        var session = new RaceSession
        {
            Id = sessionId,
            MatchKey = raceParams.MatchKey,
            // Only a player with a connection loads. A bot never sends C2S_RaceLoaded, so
            // counting it here would leave the race waiting for a player that cannot arrive.
            PlayerCount = raceParams.MatchGameplayInfo.Players.Values.Count(p => !p.IsBot && !p.Banned),
            Collisions = LagPredictionRule.IsEnabled(raceParams.MatchGameplayInfo.Parameters) ? new() : null,
            Clients = [],
            PlayerInfos = raceParams.MatchGameplayInfo.Players,
            CarStats = stats,
            Gamemode = raceParams.MatchGameplayInfo.Gamemode,
            // From creation, not from the first load: a race whose players never reach this
            // server at all would otherwise wait on them forever.
            LoadDeadline = DateTimeOffset.UtcNow.AddSeconds(LoadTimeoutSeconds)
        };

        foreach (var (playerIndex, playerInfo) in raceParams.MatchGameplayInfo.Players)
        {
            // A bot has no client to hand a token to; its state arrives from the client that
            // simulates it, under the bot's own player id.

            if (playerInfo.IsBot || playerInfo.Banned)
                continue;

            var token = Guid.NewGuid();
            joinTokens[playerIndex] = token;
            _joinTokens.TryAdd(token, (session, playerIndex, playerInfo.Id, false));
        }

        if (session.Collisions is { } collisions)
            foreach (var info in session.PlayerInfos.Values)
                collisions.RegisterPlayer(info.Id, info.IsBot ? info.OwnerId : info.Id, stats[info.CarName].Moment);

        session.Stage = new BackendStage(raceParams.MatchGameplayInfo.StageName);

        try
        {
            // Blocks until the worker has built the gamemode; this is an HTTP request thread.
            session.Worker = RaceWorkerHost.Start(
                _launch,
                _workerSandbox,
                new WorkerInit
                {
                    GamemodeId = raceParams.MatchGameplayInfo.Gamemode,
                    Parameters = raceParams.MatchGameplayInfo.Parameters,
                    StageName = raceParams.MatchGameplayInfo.StageName,
                    Players = raceParams.MatchGameplayInfo.InSlotOrder(),
                    SessionId = sessionId
                }
            );
        }
        catch
        {
            foreach (var token in joinTokens.Values)
                _joinTokens.TryRemove(token, out _);

            throw;
        }

        _sessions.TryAdd(sessionId, session);

        Logging.Info(
            $"[GM] Race created: {raceParams.MatchKey}, {joinTokens.Count} players"
        );

        // The lobby exchanges this registration token for an individual spectator's join token.
        var spectatorToken = Guid.NewGuid();
        _joinTokens.TryAdd(spectatorToken, (session, 0, Guid.Empty, true));

        return new Lobby2RaceServer_CreateRaceResponse
        {
            PlayerSecretIds = joinTokens,
            SpectatorToken = spectatorToken,
            StageDisplayName = session.Stage.Name
        };
    }

    /// <summary>
    /// The stage this race will read must already be in the prepared cache or be genuine shipped
    /// content: constructing a <see cref="BackendStage"/> from an unprepared archive id would do
    /// synchronous HTTP on the server's request thread. Players' cars are not checked: the game master
    /// relays car state and never constructs one. The cars a gamemode may hand out are.
    /// </summary>
    private static void EnsureContentPrepared(MatchGameplayInfo info)
    {
        if (RadpackReader.IsArchiveId(info.StageName) && !ContentCache.IsPrepared(info.StageName))
            throw new RaceRequestRefusedException($"Stage '{info.StageName}' has not been prepared.");

        if (RadpackReader.IsArchiveId(info.Gamemode) && !ContentCache.IsPrepared(info.Gamemode))
            throw new RaceRequestRefusedException($"Gamemode '{info.Gamemode}' has not been prepared.");

        if (CarPoolRule.Read(info.Parameters).Any(car => RadpackReader.IsArchiveId(car) && !ContentCache.IsPrepared(car)))
            throw new RaceRequestRefusedException("The game's car list has not been prepared.");

        if (!RadpackReader.IsArchiveId(info.StageName)
            && !VFS.FileExists($"data/stages/{info.StageName}.txt")
            && !VFS.FileExists($"data/stages/{info.StageName}.radpack"))
            throw new RaceRequestRefusedException($"Stage '{info.StageName}' is not installed on this server.");
    }

    // ── Helpers ──────────────────────────────────────────────────────

    /// <summary>
    /// Drops a finished or abandoned race once every client has left. The session holds the whole
    /// stage and collision world, so keeping it for the process lifetime leaks per race.
    /// </summary>
    private void RetireSessionIfEmpty(RaceSession session)
    {
        if (!session.ResultsBroadcasted || !session.Clients.IsEmpty)
            return;

        lock (session.ChatLock)
        {
            if (session.Retired || !session.ResultsBroadcasted || !session.Clients.IsEmpty)
                return;

            session.Retired = true;
            _sessions.TryRemove(session.Id, out _);

            foreach (var token in _joinTokens)
            {
                if (ReferenceEquals(token.Value.Session, session))
                    _joinTokens.TryRemove(token.Key, out _);
            }
        }

        Logging.Info($"[GM] Race {session.MatchKey} released");
    }

    private bool TryFindSession(uint clientIndex, [NotNullWhen(true)] out RaceSession? session, out Guid clientId)
    {
        foreach (var (_, s) in _sessions)
        {
            if (s.Clients.TryGetValue(clientIndex, out var id))
            {
                session = s;
                clientId = id;

                return true;
            }
        }

        session = null;
        clientId = Guid.Empty;

        return false;
    }

    public void Dispose()
    {
        _shutdown.Cancel();
        StopServerTick();

        // Stop every worker before waiting on any of them, so shutdown takes one grace period.
        foreach (var (_, session) in _sessions)
            session.Worker?.Terminate();

        foreach (var (_, session) in _sessions)
            session.Worker?.Dispose();

        _transport.PacketReceived -= TransportOnPacketReceived;
        _transport.ClientConnected -= TransportOnClientConnected;
        _transport.ClientDisconnected -= TransportOnClientDisconnected;
        _transport.ClientConnecting -= TransportOnClientConnecting;
        _contentClient?.Dispose();
        _contentClient = null;
    }

    private class ClientInfo
    {
        public ClientState State { get; set; }
    }

    private sealed class PlayerStreamState
    {
        public uint ClientIndex { get; set; }
        public ulong SenderGeneration { get; set; }
        public ulong StreamGeneration { get; set; }
    }

    private sealed class VoiceSenderState
    {
        public ushort Sequence;
        public bool HasSequence;
        public long WindowStartMs;
        public int WindowCount;
    }

    private class RaceSession
    {
        public BackendStage? Stage { get; set; }
        public ConcurrentQueue<(Guid Sender, C2S_StageImpact Packet)> PendingImpacts { get; } = new();
        public Dictionary<(Guid Player, int Piece), long> LastImpacts { get; } = [];

        public uint Id { get; set; }

        /// <summary>The lobby's key for this match; the report back to the lobby is identified by it.</summary>
        public Guid MatchKey { get; set; }

        public string Gamemode { get; set; } = DefaultGamemodes.PvP;

        /// <summary>
        /// When a race still waiting for players to load is abandoned. Nothing else ends a race
        /// whose clients never arrive: the lobby's own load deadline applies to a different phase
        /// and is cleared before this one starts.
        /// </summary>
        public DateTimeOffset LoadDeadline { get; set; }

        public int PlayerCount { get; set; }
        public int LoadedCount { get; set; }
        public ConcurrentDictionary<uint, Guid> Clients { get; set; } = [];
        public ConcurrentDictionary<Guid, long> LastChat { get; } = [];
        public ConcurrentDictionary<Guid, VoiceSenderState> VoiceState { get; } = [];
        public Lock ChatLock { get; } = new();
        public Queue<S2C_RaceChat> ChatHistory { get; } = new();
        public RaceWastedTracker WastedTracker { get; } = new();

        /// <summary>Guarded by <see cref="ChatLock"/>.</summary>
        public RaceStatsTracker Stats { get; } = new();
        public Dictionary<Guid, PlayerStreamState> PlayerStreams { get; } = [];
        public CollisionReconciler? Collisions { get; init; }
        public ulong NextPlayerStreamGeneration;
        public ConcurrentDictionary<Guid, S2C_PlayerLeft> Departures { get; } = new();
        public long NextChatId;
        public Dictionary<Guid, (Guid PlayerId, string Name, Color3 Color, bool Muted)> Spectators { get; } = [];
        public Dictionary<Guid, Guid> SpectatorTokens { get; } = [];

        /// <summary>
        /// Connections that have loaded but not yet been handed the gamemode's state. Handled on
        /// the tick thread: the attach arrives on the transport thread, and both reading the
        /// gamemode and sending before its first delta have to happen where the tick runs.
        /// </summary>
        public ConcurrentQueue<uint> PendingAttach { get; } = new();

        /// <summary>The worker process running this race's gamemode; null once the race is over or ended.</summary>
        public RaceWorkerHost? Worker { get; set; }

        /// <summary>The gamemode's last published live order.</summary>
        public RaceLiveStanding[]? WorkerStandings { get; set; }

        /// <summary>Connections handed to the worker whose state has not come back yet. Tick thread only.</summary>
        public List<uint> AttachesInFlight { get; } = [];

        /// <summary>Set when the worker reports that the gamemode actually started.</summary>
        public bool RaceStartConfirmed { get; set; }

        public ConcurrentDictionary<Guid, f64Vector3> PlayerPositions { get; set; } = [];

        /// <summary>Last relayed wasted flag per player; absent until their first state.</summary>
        public ConcurrentDictionary<Guid, bool> PlayerWasted { get; set; } = [];

        public IDictionary<byte, ServerSidePlayerInfo> PlayerInfos { get; set; } = new Dictionary<byte, ServerSidePlayerInfo>();
        public required Dictionary<string, (int MaxDamage, double Moment)> CarStats { get; init; }
        public Dictionary<Guid, (byte Lap, ushort Checkpoint, byte Power, int Damage)> CarReadings { get; } = [];

        private readonly Dictionary<Guid, int> _maxDamage = [];

        public void SetMaxDamage(Guid player, int damage) => _maxDamage[player] = damage;

        public int MaxDamageOf(Guid player)
        {
            if (!_maxDamage.TryGetValue(player, out var max))
            {
                var car = PlayerInfos.Values.FirstOrDefault(info => info.Id == player).CarName;
                _maxDamage[player] = max = car is null ? 0 : CarStats.GetValueOrDefault(car).MaxDamage;
            }

            return max;
        }

        /// <summary>Well past the boundary walls; false on a stage without them.</summary>
        public bool IsOutside(fix64 x, fix64 z)
        {
            const int margin = 1000;

            return Stage is { StageLoader.walls.Count: > 0 } stage
                   && (x < stage.Sx - margin
                       || x > stage.Sx + stage.Ncx + margin
                       || z < stage.Sz - margin
                       || z > stage.Sz + stage.Ncz + margin);
        }

        /// <summary>Set once every player has loaded and the gamemode has been started.</summary>
        public bool RaceStarted { get; set; }

        /// <summary>Tick timestamp of the last live order pushed to the lobby.</summary>
        public long LastLiveReport { get; set; }

        public bool ResultsBroadcasted { get; set; }

        /// <summary>Set once the finished session has been removed from the live tables.</summary>
        public bool Retired { get; set; }

        /// <summary>Kept so a client that reconnects after the finish still gets the results.</summary>
        public RaceResults LastResults { get; set; } = default!;
    }


    private static uint _sessionIdCounter;
}
