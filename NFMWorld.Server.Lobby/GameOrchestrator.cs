using System.Collections.Concurrent;
using System.Threading.Channels;
using NFMWorldLibrary.Content;
using NFMWorldLibrary.Gamemodes;
using NFMWorldLibrary.Multiplayer.Archive;
using NFMWorldLibrary.Plugins;
using NFMWorldLibrary.Radpack;
using NFMWorldLibrary.Multiplayer.HttpMessages;
using NFMWorldLibrary.Multiplayer.Packets.C2S;
using NFMWorldLibrary.Multiplayer.Packets.S2C;

namespace NFMWorldLibrary.Multiplayer;

/// <summary>
/// Lobby orchestrator — pure matchmaking, chat, and session management.
/// In-game relay has been moved to the Game Master.
/// </summary>
public class GameOrchestrator
{
    private readonly IMultiplayerServerTransport _transport;
    private readonly PlayerRegistry _players;
    private readonly SessionManager _sessions;
    private readonly ChatManager _chat;
    private readonly DiscordChatBridge? _discordBridge;
    private readonly LobbyStateBroadcaster _broadcaster;
    private readonly GameMasterRegistry _gmRegistry;
    private readonly GameMasterHttpClient _gmClient;
    private readonly ArchiveClient? _archive;
    private readonly Lock _authenticationLock = new();

    private const int EntitlementsCacheMs = 10_000;

    /// <summary>Key ids of the game masters whose races may drop items.</summary>
    internal HashSet<string> DropKeyIds { get; init; } = ResolveDropKeyIds(
        Environment.GetEnvironmentVariable("LOBBY_DROP_KEY_IDS"),
        Environment.GetEnvironmentVariable("GM_HMAC_KEYS")
    );

    /// <summary>The listed ids, or every game master key id when none are listed.</summary>
    internal static HashSet<string> ResolveDropKeyIds(string? listed, string? hmacKeys)
    {
        var ids = (listed ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

        return new HashSet<string>(
            ids.Length > 0 ? ids : HmacAuth.ParseKnownKeys(hmacKeys ?? "").Keys,
            StringComparer.Ordinal
        );
    }

    private int _moderationPollRunning;
    private readonly Channel<bool> _archiveRefreshes = Channel.CreateBounded<bool>(1);
    private readonly CancellationTokenSource _archiveWatch = new();

    /// <summary>Matches handed to a game master and not yet reported back, keyed by match key.</summary>
    private readonly ConcurrentDictionary<Guid, PendingMatch> _pendingMatches = new();
    private readonly ConcurrentDictionary<Guid, Lazy<Task<bool>>> _matchReports = new();

    /// <summary>Which match a session's race is, while it runs. An onlooker starts from the session.</summary>
    private readonly ConcurrentDictionary<uint, Guid> _sessionMatches = new();

    /// <summary>Starts waiting on participants and the game master for canonical content.</summary>
    private static readonly TimeSpan PreparationTimeout = TimeSpan.FromMinutes(2);

    /// <summary>Content preparation in flight, keyed by session. Only one race per session.</summary>
    private readonly ConcurrentDictionary<uint, PendingPreparation> _preparations = new();

    /// Largest SDP (UTF-8 bytes) the lobby relays either way; the lobby socket carries at most 64 KiB per message.
    internal const int MaxWebRtcSdpBytes = 48 * 1024;

    /// Simultaneous relayed offers one lobby connection may have in flight.
    internal const int MaxWebRtcRequestsPerConnection = 4;

    /// Join tokens this lobby issued, keyed by token. An offer is only relayed when the
    /// authenticated sender's account, the session and this token all agree.
    private readonly ConcurrentDictionary<Guid, WebRtcJoinGrant> _webRtcGrants = new();

    /// Offers forwarded to a game master and still awaiting its answer, keyed by connection and correlation id.
    private readonly ConcurrentDictionary<(uint ClientIndex, Guid RequestId), WebRtcRelayRequest> _webRtcRequests = new();
    private readonly Lock _webRtcRequestLock = new();

    private sealed class PendingPreparation
    {
        public required uint SessionId { get; init; }

        /// <summary>Quoted by acknowledgements; a reply to an older request is ignored.</summary>
        public required Guid PreparationId { get; init; }

        public required Guid MatchKey { get; init; }
        public required MatchGameplayInfo Match { get; init; }
        public required PreparedContent[] Content { get; init; }

        /// <summary>The gamemode compares car stats, so the game master needs the cars too.</summary>
        public required bool HandsOutCars { get; init; }
        public required ResolvedGameMaster GameMaster { get; init; }

        /// <summary>The roster the requests were built from; the race is sent to exactly these.</summary>
        public required (byte Index, uint ClientIndex)[] Participants { get; init; }

        /// <summary>Connection indices still owing an acknowledgement.</summary>
        public ConcurrentDictionary<uint, byte> Waiting { get; } = new();

        public TaskCompletionSource ClientsDone { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        public volatile string? InvalidatedReason;
    }

    private sealed record PendingMatch(
        MatchGameplayInfo Info,
        uint SessionId,
        IpAndPort GameAddress,
        Guid SpectatorToken,
        ResolvedGameMaster GameMaster,
        bool RetainsArchiveContent
    );

    /// One join token this lobby handed out, and the account it was handed to. The owner is
    /// rebound when that account reconnects on a new lobby connection; a still-connected
    /// owner on another connection is never displaced by an offer from a different one.
    private sealed class WebRtcJoinGrant
    {
        public required uint SessionId { get; init; }
        public required Guid MatchKey { get; init; }
        public required ResolvedGameMaster GameMaster { get; init; }
        public required int AccountId { get; init; }
        public required bool Spectator { get; init; }
        public required PlayerRegistry.ClientInfo Owner { get; set; }
    }

    /// One offer in flight to a game master. Cancellation is the disconnect/replacement path:
    /// a cancelled request's answer is never delivered to the connection that asked for it.
    private sealed class WebRtcRelayRequest
    {
        public required PlayerRegistry.ClientInfo Owner { get; init; }
        public required uint ClientIndex { get; init; }
        public required Guid RequestId { get; init; }
        public required Guid MatchKey { get; init; }
        public required CancellationTokenSource Cancellation { get; init; }
    }

    private Thread? _lobbyThread;
    private bool _lobbyIsRunning = true;

    /// <summary>
    /// Forwards race stats to the people who can view the running match in the lobby.
    /// </summary>
    public void ReportLiveState(RaceServer2Lobby_LiveState live)
    {
        if (!Guid.TryParse(live.MatchKey, out var matchKey)
            || !_pendingMatches.TryGetValue(matchKey, out var pending))
            return;

        _transport.SendPacketToClients(
            _players.All
                .Where(entry => entry.Value.IsAuthenticated
                                && entry.Value.AccountId > 0
                                && !entry.Value.IsInGame
                )
                .Select(entry => entry.Key)
                .ToArray(),
            new S2C_SessionLiveState
            {
                SessionId = pending.SessionId,
                Standings = live.State.Standings
            }
        );
    }

    /// <summary>
    /// A game master's in-game chat line, relayed to everyone who can view the match lobby.
    /// </summary>
    public void ReportRaceChat(RaceServer2Lobby_Chat chat)
    {
        if (!Guid.TryParse(chat.MatchKey, out var matchKey)
            || !_pendingMatches.TryGetValue(matchKey, out var pending))
            return;

        _chat.SendToSession(
            pending.SessionId,
            new S2C_LobbyChatMessage
            {
                SenderId = chat.SenderId,
                Sender = chat.Sender,
                Message = chat.Message,
                Color = chat.Color
            },
            openToLobby: true
        );
    }

    /// <summary>
    /// Turns a game master's result report into an archive report and sends it. Called from the
    /// /race-ended HTTP handler, which is the only place a trusted server proves itself.
    /// </summary>
    public Task<bool> ReportMatchResultsAsync(
        Guid matchKey,
        RaceResults results,
        RaceLiveState? finalState,
        string? gameMasterKeyId,
        CancellationToken ct
    )
    {
        if (!_pendingMatches.ContainsKey(matchKey))
        {
            Logging.Warning($"[Lobby] Result for an unknown or already-reported match {matchKey}");

            return Task.FromResult(true);
        }

        var lazy = _matchReports.GetOrAdd(
            matchKey,
            _ => new Lazy<Task<bool>>(
                () => ProcessMatchResultsAsync(matchKey, results, finalState, gameMasterKeyId, ct)
            )
        );

        return AwaitReportAsync(matchKey, lazy);
    }

    private async Task<bool> AwaitReportAsync(Guid matchKey, Lazy<Task<bool>> lazy)
    {
        try
        {
            return await lazy.Value;
        }
        finally
        {
            _matchReports.TryRemove(KeyValuePair.Create(matchKey, lazy));
        }
    }

    private async Task<bool> ProcessMatchResultsAsync(
        Guid matchKey,
        RaceResults results,
        RaceLiveState? finalState,
        string? gameMasterKeyId,
        CancellationToken ct
    )
    {
        if (!_pendingMatches.TryGetValue(matchKey, out var pending))
            return true;

        bool FinishPending()
        {
            _pendingMatches.TryRemove(KeyValuePair.Create(matchKey, pending));

            return true;
        }

        // The race is over, so its players are back in the lobby and free to start another.
        // IsInGame is set when a race starts and was only ever cleared on timeout or failure.
        // The race is over, so nobody can be sent to watch it any more.
        _sessionMatches.TryRemove(pending.SessionId, out _);
        EndWebRtcGrantsForMatch(matchKey);
        if (pending.RetainsArchiveContent && _archive is { } archive)
            _ = archive.UpdateRaceAssetLeaseAsync(matchKey, release: true);

        var session = _sessions.Get(pending.SessionId);

        if (session is not null)
        {
            var finalReadings = finalState?.Standings ?? [];
            session.FinalStandings =
            [
                .. results.Standings
                .Join(
                    pending.Info.Players,
                    standing => standing.PlayerId,
                    slot => slot.Value.Id,
                    (standing, slot) => (Standing: standing, Slot: slot)
                )
                .OrderBy(entry => entry.Standing.FinishPosition)
                .Select(entry =>
                    {
                        var (standing, slot) = entry;
                        var info = slot.Value;
                        var reading = Array.Find(finalReadings, row => row.PlayerId == standing.PlayerId);

                        return new SessionStanding
                        {
                            PlayerId = standing.PlayerId,
                            PlayerName = info.PlayerName ?? "Player",
                            CarName = info.CarName ?? "",
                            Color = info.Color,
                            IsBot = info.IsBot,
                            Position = standing.FinishPosition,
                            Dnf = standing.FinishTime is null,
                            Slot = slot.Key,
                            CarColors = info.CarColors,
                            Lap = reading.Lap,
                            TotalLaps = reading.TotalLaps,
                            Wasted = reading.Wasted,
                            PowerPercent = reading.PowerPercent,
                            DamagePercent = reading.DamagePercent
                        };
                    }
                )
            ];
            session.ClosesAtUnixMs = DateTimeOffset.UtcNow
                .AddSeconds(SessionManager.FinishedLingerSeconds)
                .ToUnixTimeMilliseconds();
            session.State = SessionState.Finished;

            foreach (var (_, id) in session.Players)
            {
                var participant = _players.Get(id);
                if (participant is not null)
                    participant.IsInGame = false;
            }

            // The periodic loop no longer broadcasts unchanged state, so publish the finish now.
            _broadcaster.BroadcastToAll();
        }

        QueueArchiveRefresh();

        if (_archive is not { CanReportResults: true })
            return FinishPending();

        // An abandoned race (nobody loaded) reports an empty standing order. There is nothing
        // to rate, and posting it would record a played match that was never played.

        if (results.Standings.Length == 0)
            return FinishPending();

        // A community gamemode decides its own result, so it must not earn ratings, items or achievements.
        if (MultiplayerContentPolicy.IsCanonicalArchiveId(pending.Info.Gamemode))
            return FinishPending();

        var players = new List<ResultPlayer>();
        var accounts = new HashSet<int>();

        foreach (var standing in results.Standings.OrderBy(s => s.FinishPosition))
        {
            if (standing.PlayerId == Guid.Empty)
                continue;

            // Match the standing's player id back to the slot it was issued for. An id the
            // match does not know is dropped rather than attributed to slot 0.
            var slot = pending.Info.Players.FirstOrDefault(p => p.Value.Id == standing.PlayerId);

            if (slot.Value.Id != standing.PlayerId || slot.Value.Id == Guid.Empty)
                continue;

            var accountId = slot.Value.AccountId;

            // One account counts once, however many slots name it.
            if (accountId > 0 && !accounts.Add(accountId))
                continue;

            var killed = standing.Killed ?
                .Select(id => pending.Info.Players.Values.FirstOrDefault(p => p.Id == id).AccountId)
                .Where(victim => victim > 0 && victim != accountId)
                .ToArray();

            string[] CarsOf(Guid[]? ids) =>
            [
                .. (ids ?? []).Select(id => pending.Info.Players.Values.FirstOrDefault(p => p.Id == id).CarName)
                .OfType<string>()
            ];

            players.Add(
                new ResultPlayer(
                    accountId > 0 ? accountId : null,
                    standing.FinishPosition,
                    standing.FinishTime?.Ticks,
                    IsBot: slot.Value.IsBot,
                    CarName: slot.Value.CarName,
                    Kills: standing.Kills,
                    Deaths: standing.Deaths,
                    Checkpoints: standing.Checkpoints,
                    Killed: killed,
                    KilledCars: CarsOf(standing.Killed),
                    HitByCars: CarsOf(standing.HitBy),
                    Feats: standing.Feats?.ToDictionary(feat => feat.Feat.ToString(), feat => feat.Count)
                )
            );
        }

        var reported = await _archive.ReportMatchAsync(
            new MatchReport(
                matchKey.ToString("N"),
                pending.Info.Gamemode,
                pending.Info.StageName,
                StageHash: null,
                results.RaceDuration.Ticks,
                players,
                DropEligible: gameMasterKeyId is not null
                && DropKeyIds.Contains(gameMasterKeyId)
                && results.RaceDuration > TimeSpan.Zero,
                Constraint: pending.Info.Parameters.GetValueOrDefault("constraint"),
                StockLaps: pending.Info.Parameters.GetValueOrDefault("laps") is null or "stage"
            ),
            ct
        );

        if (!reported)
            return false;

        FinishPending();

        // The race may have granted something.
        foreach (var slot in pending.Info.Players.Values)
        {
            if (slot.IsBot || _players.Get(slot.Id) is not { } participant)
                continue;

            lock (participant.EntitlementsLock)
            {
                participant.EntitlementsFetch = null;
                participant.EntitlementsExpireAt = 0;
            }

            _ = RefreshEntitlementsAsync(participant);
        }

        return true;
    }

    /// <summary>Re-reads a player's items unless the cached ones are recent, and re-restricts their car.</summary>
    private Task RefreshEntitlementsAsync(PlayerRegistry.ClientInfo client)
    {
        lock (client.EntitlementsLock)
        {
            if (client.EntitlementsFetch is { IsCompleted: false } running)
                return running;

            return Environment.TickCount64 < client.EntitlementsExpireAt
                ? Task.CompletedTask
                : client.EntitlementsFetch = FetchEntitlementsAsync(client);
        }
    }

    private async Task FetchEntitlementsAsync(PlayerRegistry.ClientInfo client)
    {
        // An unreachable archive leaves the player with only the free cosmetics.
        var items = _archive is { } archive
            ? await archive.GetEntitlementsAsync(client.AccountId, CancellationToken.None) ?? []
            : [];

        client.EntitlementsExpireAt = Environment.TickCount64 + EntitlementsCacheMs;
        var changed = client.Entitlements.Length > 0 || items.Length > 0;
        _sessions.ApplyEntitlements(client, items);

        if (changed)
            _broadcaster.BroadcastToAll();
    }

    /// <summary>Notes for staff what a player's guard reported. It never removes anyone.</summary>
    public void LogGuardReport(uint clientIndex, NFMWorldLibrary.Anticheat.GuardFlags flags)
    {
        var name = _players.Get(clientIndex)?.Name;
        Logging.Warning($"[Lobby] Anti-cheat note for {(string.IsNullOrEmpty(name) ? $"client {clientIndex}" : name)}: {flags}");
    }

    public GameOrchestrator(IMultiplayerServerTransport transport)
        : this(transport, CreateArchiveClient())
    {
    }

    public GameOrchestrator(IMultiplayerServerTransport transport, ArchiveClient? archive)
        : this(
            transport,
            archive,
            GameMasterRegistry.FromEnvironment(),
            new GameMasterHttpClient(
                Environment.GetEnvironmentVariable("HMAC_KEY_ID") ?? "primary",
                Environment.GetEnvironmentVariable("HMAC_SECRET_KEY") ?? ""
            )
        )
    {
    }

    internal GameOrchestrator(
        IMultiplayerServerTransport transport,
        ArchiveClient? archive,
        GameMasterRegistry gmRegistry,
        GameMasterHttpClient gmClient
    )
    {
        _transport = transport;
        _players = new PlayerRegistry();
        _sessions = new SessionManager(transport, _players);
        _chat = new ChatManager(transport, _players);
        _discordBridge = DiscordChatBridge.FromEnvironment(_chat);
        _chat.DiscordBridge = _discordBridge;
        _broadcaster = new LobbyStateBroadcaster(transport, _players, _sessions);
        _gmRegistry = gmRegistry;
        _gmClient = gmClient;
        _archive = archive;

        transport.PacketReceived += TransportOnPacketReceived;
        transport.ClientConnected += TransportOnClientConnected;
        transport.ClientDisconnected += TransportOnClientDisconnected;
        transport.ClientConnecting += TransportOnClientConnecting;
    }

    private static ArchiveClient? CreateArchiveClient() =>
        Environment.GetEnvironmentVariable("ARCHIVE_URL") is { Length: > 0 } archiveUrl
            ? new ArchiveClient(
                archiveUrl,
                Environment.GetEnvironmentVariable("HMAC_KEY_ID"),
                Environment.GetEnvironmentVariable("ARCHIVE_SECRET_KEY")
            )
            : null;

    public void Start()
    {
        _transport.Start();
        _discordBridge?.Start();

        if (_archive is { CanReportResults: true } archive)
        {
            _ = WatchArchiveChangesAsync(archive, _archiveWatch.Token);
            _ = ReadArchiveRefreshesAsync(archive, _archiveWatch.Token);
        }

        _lobbyThread = new Thread(LobbyExec) { IsBackground = true };
        _lobbyThread.Start();
    }

    public void Stop()
    {
        _lobbyIsRunning = false;
        _archiveWatch.Cancel();
        _transport.Stop();
        _discordBridge?.Dispose();
        _gmRegistry.Dispose();
    }

    // ── Lobby tick loop ──────────────────────────────────────────────

    private void LobbyExec()
    {
        while (_lobbyIsRunning)
        {
            // Other paths broadcast when they change something. This loop only has to cover
            // the time-driven changes, or every client rebuilds the lobby every second.
            var pruned = _sessions.PruneFinished();
            PollModeration();

            var timedOut = _sessions.CheckTimeouts();

            if (timedOut.Count > 0)
            {
                foreach (var session in timedOut)
                {
                    _transport.SendPacketToClients(
                        session.Players
                            .Select(kv => _players.Get(kv.Value)?.ClientIndex ?? null)
                            .Where(ci => ci.HasValue)
                            .Select(ci => ci!.Value)
                            .ToArray(),
                        new S2C_RaceFailedToStart(),
                        false
                    );
                }
            }

            if (pruned || timedOut.Count > 0)
            {
                _broadcaster.BroadcastToAll();
                QueueArchiveRefresh();
            }

            Thread.Sleep(1000);
        }
    }

    private void QueueArchiveRefresh()
    {
        if (_archive is { CanReportResults: true })
            _archiveRefreshes.Writer.TryWrite(true);
    }

    private async Task WatchArchiveChangesAsync(ArchiveClient archive, CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try
            {
                await archive.WatchAssetChangesAsync(QueueArchiveRefresh, ct);
            }
            catch (Exception ex) when (ex is HttpRequestException or IOException or OperationCanceledException)
            {
                if (!ct.IsCancellationRequested)
                    Logging.Debug($"[Lobby] Archive update connection closed: {ex.Message}");
            }

            try
            {
                await Task.Delay(TimeSpan.FromSeconds(5), ct);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                return;
            }
        }
    }

    private async Task ReadArchiveRefreshesAsync(ArchiveClient archive, CancellationToken ct)
    {
        try
        {
            await foreach (var _ in _archiveRefreshes.Reader.ReadAllAsync(ct))
            {
                if (await RefreshArchiveSelectionsAsync(archive, ct))
                    continue;

                await Task.Delay(TimeSpan.FromSeconds(5), ct);
                QueueArchiveRefresh();
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
        }
    }

    private async Task<bool> RefreshArchiveSelectionsAsync(ArchiveClient archive, CancellationToken ct)
    {
        try
        {
            var selections = _sessions.ArchiveSelections();
            var replacements = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

            foreach (var batch in selections.Chunk(128))
            {
                var hashes = batch.Select(identity => identity[RadpackReader.ArchivePrefix.Length..]).ToArray();

                foreach (var (previous, latest) in await archive.FindAssetReplacementsAsync(hashes, ct))
                {
                    var oldIdentity = RadpackReader.ArchivePrefix + previous;
                    var newIdentity = RadpackReader.ArchivePrefix + latest;
                    if (batch.Contains(oldIdentity, StringComparer.OrdinalIgnoreCase)
                        && RadpackReader.IsArchiveId(newIdentity)
                        && !string.Equals(oldIdentity, newIdentity, StringComparison.OrdinalIgnoreCase))
                        replacements[oldIdentity] = newIdentity;
                }
            }

            if (ct.IsCancellationRequested || replacements.Count == 0)
                return true;

            if (MultiplayerCarLists.All.Count > 0)
            {
                try
                {
                    using var content = new ArchiveContentClient(archive.BaseUrl);
                    await MultiplayerCarLists.RefreshAsync(content, ct, force: true);
                }
                catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or System.Text.Json.JsonException)
                {
                    Logging.Debug($"[Lobby] Could not refresh Archive car lists: {ex.Message}");
                }
            }

            ct.ThrowIfCancellationRequested();
            var applied = _sessions.ApplyArchiveReplacements(replacements);
            if (applied.Count > 0)
                _broadcaster.BroadcastToAll(applied);

            return true;
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or System.Text.Json.JsonException)
        {
            Logging.Debug($"[Lobby] Could not check Archive replacements: {ex.Message}");

            return false;
        }
    }

    /// <summary>
    /// Re-reads moderation state for a bounded batch of due players once per tick, so a web-UI
    /// ban lands on a live connection within a few seconds without a lobby restart.
    /// </summary>
    private void PollModeration()
    {
        if (_archive is not { CanModerate: true })
            return;

        var now = DateTimeOffset.UtcNow;
        var due = _players.All
            .Select(p => p.Value)
            .Where(p => p.IsAuthenticated && p.AccountId > 0 && now - p.LastModerationPoll > TimeSpan.FromSeconds(5))
            .OrderBy(p => p.LastModerationPoll)
            .Take(8)
            .ToArray();

        if (due.Length == 0)
            return;

        if (Interlocked.CompareExchange(ref _moderationPollRunning, 1, 0) != 0)
            return;

        _ = Task.Run(async () =>
            {
                try
                {
                    foreach (var player in due)
                    {
                        player.LastModerationPoll = DateTimeOffset.UtcNow;
                        var account = await _archive.RevalidateAsync(player.AccountId, CancellationToken.None);

                        if (account is null)
                            continue;

                        var changed = account.ModerationRevision != player.ModerationRevision;
                        player.ModerationRevision = account.ModerationRevision;
                        player.KickedUntil = account.KickedUntil;
                        var wasMuted = player.Muted;
                        player.Muted = account.Muted;
                        player.MutedUntil = account.MutedUntil;
                        player.Banned = account.Banned;
                        player.BannedUntil = account.BannedUntil;
                        player.BanReason = account.BanReason;
                        player.MuteReason = account.MuteReason;

                        if (wasMuted != player.Muted)
                            PushVoiceMuteToRace(player);

                        if (!changed)
                            continue;

                        if (account.Banned)
                        {
                            _chat.SendNotice(player.Id, "You are banned.", fatal: true);
                            _transport.DisconnectClient(player.ClientIndex);
                        }
                        else if (account.KickedUntil is { } kicked && kicked > DateTimeOffset.UtcNow)
                        {
                            _chat.SendNotice(player.Id, "You were kicked.", fatal: true);
                            _transport.DisconnectClient(player.ClientIndex);
                        }
                        else if (account.Muted)
                        {
                            _chat.SendNotice(player.Id, "You are muted.", fatal: false);
                        }
                    }
                }
                catch (Exception ex)
                {
                    Logging.Warning($"[Lobby] Moderation poll failed: {ex.Message}");
                }
                finally
                {
                    Interlocked.Exchange(ref _moderationPollRunning, 0);
                }
            }
        );
    }

    // ── Transport events ─────────────────────────────────────────────

    /// <summary>
    /// Upper bound on simultaneous lobby connections. A public WebSocket endpoint with no
    /// limit lets one client exhaust memory and bandwidth cheaply.
    /// </summary>
    private const int MaxConnections = 512;

    private void TransportOnClientConnecting(object? sender, uint clientIndex)
    {
        if (_players.Count >= MaxConnections)
        {
            Logging.Warning($"[Lobby] Connection limit reached ({MaxConnections}); dropping client {clientIndex}");

            return;
        }

        _players.GetOrAdd(clientIndex);
        _broadcaster.BroadcastToAll();
    }

    private void TransportOnClientConnected(object? sender, uint clientIndex)
    {
        var client = _players.Get(clientIndex);
        client?.State = ClientState.Connected;

        _broadcaster.BroadcastToAll();
    }

    private void TransportOnClientDisconnected(object? sender, uint clientIndex)
    {
        if (_players.TryRemove(clientIndex, out var client) && client is not null)
        {
            // A departed connection must never receive an answer that lands after it left,
            // and its forwarded offers free their game-master calls at once. The join grant
            // itself survives: the same account may reconnect and offer again.
            CancelWebRtcRequests(request => ReferenceEquals(request.Owner, client));
            // Leaving a race and returning to the lobby reuses this same connection, so the
            // disconnect only arrives when the client goes for good. Clearing the flag here is
            // what lets a player who quit a race start another one.
            client.IsInGame = false;

            if (client.InSession is { } inSession)
            {
                InvalidatePreparation(inSession.SessionIndex, "A player disconnected while the race was preparing.");

                // Removes the player and leaves the session startable: an empty one ends, and one
                // that lost its creator hands it to whoever is left.
                _sessions.RemovePlayer(client);
            }

            if (client.IsAuthenticated)
                _chat.BroadcastSystem($"{client.Name} has left...");
            _broadcaster.BroadcastToAll();
        }
    }

    // ── Packet dispatch ──────────────────────────────────────────────

    private void TransportOnPacketReceived(
        object? sender,
        (uint ClientIndex, IPacketClientToServer Packet) e
    )
    {
        var authenticated = _players.Get(e.ClientIndex) is { IsAuthenticated: true, AccountId: > 0 };

        if (e.Packet is not C2S_Authenticate && !authenticated)
        {
            // An offer is a question with a correlation id; dropping it silently leaves the
            // browser waiting on an answer that will never come.
            if (e.Packet is C2S_WebRtcOffer offer)
                SendWebRtcError(e.ClientIndex, offer.RequestId, "Sign in before joining a race.");

            return;
        }

        switch (e.Packet)
        {
            case C2S_Authenticate authenticate:
                _ = HandleAuthenticateAsync(e.ClientIndex, authenticate);

                break;

            case C2S_PlayerIdentity identity:
                HandlePlayerIdentity(e.ClientIndex, identity);

                break;

            case C2S_CreateSession create:
                _ = HandleCreateSessionAsync(e.ClientIndex, create);

                break;

            case C2S_JoinSession join:
                HandleJoinSession(e.ClientIndex, join);

                break;

            case C2S_KickGamePlayer kick:
                HandleKickGamePlayer(e.ClientIndex, kick);

                break;

            case C2S_InviteGamePlayer invite:
                HandleInviteGamePlayer(e.ClientIndex, invite);

                break;

            case C2S_SpectateSession spectate:
                _ = HandleSpectateSessionAsync(e.ClientIndex, spectate);

                break;

            case C2S_WebRtcOffer offer:
                HandleWebRtcOffer(e.ClientIndex, offer);

                break;

            case C2S_LeaveSession leave:
                HandleLeaveSession(e.ClientIndex, leave);

                break;

            case C2S_LobbyChatMessage chat:
                HandleChatMessage(e.ClientIndex, chat);

                break;

            case C2S_LobbyPlayerReadyState ready:
                HandlePlayerReady(e.ClientIndex, ready);

                break;

            case C2S_LobbyStartRace startRace:
                _ = HandleStartRaceAsync(e.ClientIndex, startRace);

                break;

            case C2S_SetGameRule rule:

                if (_sessions.SetGameRule(e.ClientIndex, rule.SessionId, rule.Name, rule.Value))
                {
                    _broadcaster.BroadcastToAll();
                    if (rule.Name == MultiplayerCarRestriction.RuleName)
                        QueueArchiveRefresh();
                    _chat.SendSystemToSession(rule.SessionId, "The host changed the game rules. Please ready up again.");
                }

                break;

            case C2S_SetTeam setTeam:

                if (_sessions.SetTeam(e.ClientIndex, setTeam.SessionId, setTeam.PlayerId, setTeam.Team))
                    _broadcaster.BroadcastToAll();

                break;

            case C2S_SetBotCar botCar:

                if (_sessions.SetBotCar(e.ClientIndex, botCar.SessionId, botCar.BotId, botCar.CarName))
                {
                    _broadcaster.BroadcastToAll();
                    if (RadpackReader.IsArchiveId(botCar.CarName))
                        QueueArchiveRefresh();
                }

                break;

            case C2S_ContentReady contentReady:
                HandleContentReady(e.ClientIndex, contentReady);

                break;

            default:

                throw new ArgumentOutOfRangeException(
                    nameof(e.Packet),
                    $"Unexpected packet type: {e.Packet.GetType().Name}"
                );
        }
    }

    // ── Packet handlers ──────────────────────────────────────────────

    /// <summary>
    /// Verifies a client's account token. Every request has to be answered: the call is
    /// fire-and-forget and the client has one handshake, so returning (or throwing) without a
    /// reply leaves it on "Verifying account..." for good.
    /// </summary>
    private async Task HandleAuthenticateAsync(uint clientIndex, C2S_Authenticate authenticate)
    {
        try
        {
            await VerifyAndAnswerAsync(clientIndex, authenticate);
        }
        catch (Exception ex)
        {
            // Unobserved before: the client waited on a reply that would never come.
            Logging.Error($"[Lobby] Account verification for client {clientIndex} failed", exception: ex);
            lock (_authenticationLock)
                RefuseAuthentication(clientIndex, "Could not verify your account. Try again later.");
        }
    }

    private async Task VerifyAndAnswerAsync(uint clientIndex, C2S_Authenticate authenticate)
    {
        PlayerRegistry.ClientInfo client;

        lock (_authenticationLock)
        {
            var connected = _players.Get(clientIndex);

            if (connected is null)
            {
                // Over the connection limit the registry never got an entry, so nothing else
                // here would ever answer this client.
                RefuseAuthentication(clientIndex, "The lobby is full. Try again later.");

                return;
            }

            client = connected;

            if (string.IsNullOrWhiteSpace(authenticate.Token))
            {
                RefuseAuthentication(clientIndex, "Sign in to an account before joining the lobby.");

                return;
            }

            if (client.PresentedToken == authenticate.Token)
            {
                // Verification is already in flight, or it finished and the client never saw the
                // answer. Repeating the accepted decision is what recovers the second case.
                if (client.IsAuthenticated)
                    SendAuthenticated(clientIndex, true, client.Name, null, client.AccountId);

                return;
            }

            if (client.PresentedToken is not null)
            {
                RefuseAuthentication(clientIndex, "Reconnect to the lobby to change accounts.");

                return;
            }

            client.PresentedToken = authenticate.Token;

            if (_archive is null)
            {
                RefuseAuthentication(clientIndex, "The account server is not configured. Try again later.");

                return;
            }
        }

        var (status, account) = await _archive.ValidateTokenAsync(authenticate.Token, CancellationToken.None);

        lock (_authenticationLock)
        {
            // Verification may finish after disconnect, including after the index was reused.

            if (!ReferenceEquals(_players.Get(clientIndex), client))
                return;

            switch (status)
            {
                case TokenVerification.Valid:

                    // One account, one seat: the newest connection takes the account over and the
                    // older one is dropped. Refusing the newcomer instead locked a player out for
                    // good as soon as the old connection lingered - a socket that died without a
                    // close stays in the registry until its receive loop ends, which it may never
                    // do, so the player's own reconnect was refused and every retry after it too.

                    if (account!.AccountId > 0)
                    {
                        foreach (var (otherIndex, other) in _players.All)
                        {
                            if (otherIndex == clientIndex
                                || !other.IsAuthenticated
                                || other.AccountId != account.AccountId)
                                continue;

                            Logging.Info(
                                $"[Lobby] Account {account.AccountId} moved to connection {clientIndex}; dropping {otherIndex}"
                            );
                            RefuseAuthentication(otherIndex, "Your account signed in on another connection.");
                        }
                    }

                    client.AccountId = account!.AccountId;
                    client.Name = account.Username;
                    client.Role = account.Role;
                    client.ModerationRevision = account.ModerationRevision;
                    client.KickedUntil = account.KickedUntil;
                    client.Muted = account.Muted;
                    client.MutedUntil = account.MutedUntil;
                    client.Banned = account.Banned;
                    client.BannedUntil = account.BannedUntil;
                    client.BanReason = account.BanReason;
                    client.MuteReason = account.MuteReason;
                    client.LastModerationPoll = DateTimeOffset.UtcNow;

                    if (account.Banned)
                    {
                        var until = account.BannedUntil == DateTimeOffset.MaxValue
                            ? ""
                            : $" until {account.BannedUntil:yyyy-MM-dd}";
                        RefuseAuthentication(clientIndex, "You are banned: " + account.BanReason + until);

                        return;
                    }

                    if (account.KickedUntil is { } kicked && kicked > DateTimeOffset.UtcNow)
                    {
                        RefuseAuthentication(clientIndex, $"You were kicked; try again after {kicked:yyyy-MM-dd}.");

                        return;
                    }

                    client.IsAuthenticated = true;
                    SendAuthenticated(clientIndex, true, account.Username, null, account.AccountId);
                    _broadcaster.BroadcastToAll();

                    break;

                case TokenVerification.Rejected:
                    RefuseAuthentication(clientIndex, "Your session has expired. Sign in again.", sessionRejected: true);

                    break;

                default:
                    RefuseAuthentication(clientIndex, "Could not reach the account server. Try again later.");

                    break;
            }
        }
    }

    private void RefuseAuthentication(uint clientIndex, string error, bool sessionRejected = false)
    {
        SendAuthenticated(clientIndex, false, "", error, accountId: 0, sessionRejected: sessionRejected);
        TransportOnClientDisconnected(this, clientIndex);
        _transport.DisconnectClient(clientIndex);
    }

    private void SendAuthenticated(
        uint clientIndex,
        bool accepted,
        string username,
        string? error,
        int? accountId = null,
        bool sessionRejected = false
    )
    {
        var client = _players.Get(clientIndex);
        _transport.SendPacketToClient(
            clientIndex,
            new S2C_Authenticated
            {
                Accepted = accepted,
                AccountId = accountId ?? client?.AccountId ?? 0,
                Username = username,
                Error = error,
                SessionRejected = sessionRejected
            }
        );
    }

    private void HandlePlayerIdentity(uint clientId, C2S_PlayerIdentity identity)
    {
        var client = _players.Get(clientId);

        if (client is null)
            return;

        // A client's chosen car is a claim. Only shipped ids and canonical archive hashes are
        // allowed; anything else (a local path, a URL, a malformed hash) falls back to a stock car.
        _sessions.UpdatePlayerCar(client, identity);
        _ = RefreshEntitlementsAsync(client);

        // A selection that changes mid-preparation leaves the frozen roster stale, so the start
        // is called off rather than racing a car nobody downloaded.
        if (client.InSession is { } session)
            InvalidatePreparation(session.SessionIndex, "A player changed their selection while the race was preparing.");

        // The periodic loop no longer pushes unchanged state; a car/color change is a change.
        _broadcaster.BroadcastToAll();
        if (!client.IsInGame && RadpackReader.IsArchiveId(client.Vehicle))
            QueueArchiveRefresh();
    }

    /// <summary>An archive gamemode's attributes, read without running it. Null means it was refused.</summary>
    private async Task<GamemodeInfo?> ReadArchiveGamemodeAsync(uint clientId, string gamemode)
    {
        if (_archive is null)
        {
            SendGameLobbyNotice(clientId, "This server cannot use Archive gamemodes.");

            return null;
        }

        try
        {
            using var content = new ArchiveContentClient(_archive.BaseUrl);

            return await GamemodeCatalog.DownloadInfoAsync(content, gamemode, CancellationToken.None);
        }
        catch (InvalidDataException ex)
        {
            SendGameLobbyNotice(clientId, ex.Message);
        }
        catch (Exception ex)
        {
            Logging.Warning($"[Lobby] Could not read gamemode {gamemode}: {ex.Message}");
            SendGameLobbyNotice(clientId, "The gamemode could not be downloaded from the Archive.");
        }

        return null;
    }

    private async Task HandleCreateSessionAsync(uint clientId, C2S_CreateSession create)
    {
        var player = _players.Get(clientId);

        if (player is null || player.Banned)
            return;

        if (!MultiplayerContentPolicy.IsAcceptedStage(create.StageName))
        {
            _chat.BroadcastSystem($"{player.Name} chose a stage that is not available online.");

            return;
        }

        GamemodeInfo? gamemode = null;

        if (MultiplayerContentPolicy.IsCanonicalArchiveId(create.GameMode))
        {
            gamemode = await ReadArchiveGamemodeAsync(clientId, create.GameMode);

            // The connection may have gone, or started something else, during the download.
            if (gamemode is null
                || !ReferenceEquals(_players.Get(clientId), player)
                || player.Banned
                || player.IsInGame)
                return;
        }

        var session = _sessions.CreateSession(
            clientId,
            create.StageName,
            (byte)Math.Clamp(create.MaxPlayers, 2, MatchGameplayInfo.MaxPlayers),
            create.GameMode,
            create.GameModeParameters,
            Math.Clamp(create.Bots, 0, MatchGameplayInfo.MaxPlayers - 1),
            gamemode
        );

        if (session is null)
            return;

        _chat.BroadcastSystem(
            $"{session.CreatorName} has started a session for {session.StageName}!"
        );
        _broadcaster.BroadcastToAll();
        QueueArchiveRefresh();
    }

    private void HandleJoinSession(uint clientId, C2S_JoinSession join)
    {
        var player = _players.Get(clientId);

        if (player is null || player.Banned)
            return;

        if (player.InSession?.SessionIndex == join.SessionId)
            return;

        var (joined, left) = _sessions.JoinSession(clientId, join.SessionId, join.InviteId);

        if (joined is null)
        {
            SendGameLobbyNotice(clientId, join.InviteId != Guid.Empty
                ? "That invite is no longer available."
                : "You can’t join this game. It may be full, started, or require an invite.");

            return;
        }

        if (left is not null)
            _chat.BroadcastSystem($"{player.Name} has left {left.CreatorName}'s session!");

        _chat.BroadcastSystem($"{player.Name} has joined {joined.CreatorName}'s session!");
        _chat.SendSystemToSession(joined.Id, $"{player.Name} joined the game.");

        if (left is not null)
            _chat.SendSystemToSession(left.Id, $"{player.Name} left the game.");

        _broadcaster.BroadcastToAll();
    }

    private void HandleKickGamePlayer(uint clientId, C2S_KickGamePlayer kick)
    {
        if (!_sessions.KickGamePlayer(clientId, kick.SessionId, kick.PlayerId))
        {
            SendGameLobbyNotice(clientId, "That slot can no longer be removed.");

            return;
        }

        if (_players.Get(kick.PlayerId) is { } removed)
        {
            SendGameLobbyNotice(removed.ClientIndex, "The host removed you from the game. You need a new invite to rejoin.");
            _chat.SendSystemToSession(kick.SessionId, $"{removed.Name} was removed by the host.");
        }

        _broadcaster.BroadcastToAll();
    }

    private void HandleInviteGamePlayer(uint clientId, C2S_InviteGamePlayer request)
    {
        if (_players.Get(request.PlayerId) is not { } target
            || _sessions.InviteGamePlayer(clientId, request.SessionId, request.PlayerId) is not { } invite)
        {
            SendGameLobbyNotice(
                clientId,
                "Could not send the invite. Check that the game has an open slot and the player is still online."
            );

            return;
        }

        _transport.SendPacketToClient(target.ClientIndex, new S2C_GameInvite
        {
            SessionId = request.SessionId,
            InviteId = invite.Id,
            CreatorName = invite.CreatorName,
            ExpiresAtUnixMs = invite.ExpiresAtUnixMs
        });
        _chat.SendSystemToSession(request.SessionId, $"{invite.CreatorName} invited {target.Name} to the game.");
    }

    private void SendGameLobbyNotice(uint clientId, string message)
        => _transport.SendPacketToClient(clientId, new S2C_GameLobbyNotice { Message = message });

    /// <summary>
    /// Sends a client to watch a race that is already running. The client is not put in the
    /// session's player slots - the race is already under way and its roster is fixed - so this
    /// only hands over the game master's address and the spectator token.
    /// </summary>
    private async Task HandleSpectateSessionAsync(uint clientId, C2S_SpectateSession spectate)
    {
        var player = _players.Get(clientId);

        if (player is null || player.IsInGame || player.Banned)
            return;

        if (!_sessionMatches.TryGetValue(spectate.SessionId, out var matchKey)
            || !_pendingMatches.TryGetValue(matchKey, out var pending))
        {
            // The race is not running (or is already over), so there is nothing to watch.
            return;
        }

        Guid joinToken;

        try
        {
            joinToken = await _gmClient.RegisterSpectatorAsync(pending.GameMaster, new Lobby2RaceServer_RegisterSpectator
            {
                SessionToken = pending.SpectatorToken, PlayerId = player.Id, Name = player.Name, Color = player.Color,
                Muted = player.Muted
            });
        }
        catch (Exception ex)
        {
            Logging.Error($"[Lobby] Spectator registration for client {clientId} failed", exception: ex);

            return;
        }

        if (!ReferenceEquals(_players.Get(clientId), player)
            || player.IsInGame
            || !_pendingMatches.ContainsKey(matchKey))
            return;

        // The token is only ever relayed for this account and this session; the browser
        // offers with nothing but the Sdp, the ids and the token it was handed here.
        _webRtcGrants[joinToken] = new WebRtcJoinGrant
        {
            SessionId = spectate.SessionId, MatchKey = matchKey, GameMaster = pending.GameMaster,
            AccountId = player.AccountId, Spectator = true, Owner = player
        };

        _transport.SendPacketToClient(
            player.ClientIndex,
            new S2C_RaceStarted
            {
                MatchGameplayInfo = pending.Info,
                State = SessionState.Started,
                Spectator = true,
                SessionId = spectate.SessionId,
                JoinInfo = new S2C_RaceStarted.GameJoinInfo
                {
                    RaceServerIpAddress = pending.GameAddress,
                    JoinToken = joinToken
                }
            }
        );
    }

    /// Relays one browser WebRTC offer to the game master that owns the sender's race.
    /// Every rejection still answers, correlated by RequestId, so the browser never waits.
    private void HandleWebRtcOffer(uint clientIndex, C2S_WebRtcOffer offer)
    {
        var sender = _players.Get(clientIndex);

        if (sender is null || !sender.IsAuthenticated || sender.AccountId <= 0 || sender.Banned)
        {
            SendWebRtcError(clientIndex, offer.RequestId, "This session is no longer available.");

            return;
        }

        if (offer.Sdp is { Length: > 0 } && System.Text.Encoding.UTF8.GetByteCount(offer.Sdp) > MaxWebRtcSdpBytes)
        {
            SendWebRtcError(clientIndex, offer.RequestId, "The WebRTC offer is too large.");

            return;
        }

        if (offer.RequestId == Guid.Empty
            || offer.JoinToken == Guid.Empty
            || offer.SessionId == 0
            || !IsValidOfferSdp(offer.Sdp))
        {
            SendWebRtcError(clientIndex, offer.RequestId, "The WebRTC offer is invalid.");

            return;
        }

        // One generic refusal for every mismatch: the answer must not become an oracle for
        // which session, token or account a guess got right.
        if (!_webRtcGrants.TryGetValue(offer.JoinToken, out var grant)
            || grant.SessionId != offer.SessionId
            || grant.AccountId != sender.AccountId
            || !_sessionMatches.TryGetValue(grant.SessionId, out var currentMatch)
            || currentMatch != grant.MatchKey
            || !_pendingMatches.ContainsKey(grant.MatchKey))
        {
            SendWebRtcError(clientIndex, offer.RequestId, "This session is no longer available.");

            return;
        }

        if (!ReferenceEquals(grant.Owner, sender))
        {
            // Reconnect: the same account on a new connection. A grant whose owner is still
            // connected elsewhere is not displaced by a second connection.
            if (ReferenceEquals(_players.Get(grant.Owner.ClientIndex), grant.Owner))
            {
                SendWebRtcError(clientIndex, offer.RequestId, "This session is no longer available.");

                return;
            }

            grant.Owner = sender;
        }

        var request = new WebRtcRelayRequest
        {
            Owner = sender, ClientIndex = clientIndex, RequestId = offer.RequestId,
            MatchKey = grant.MatchKey, Cancellation = new CancellationTokenSource()
        };

        bool rejected;

        lock (_webRtcRequestLock)
        {
            var inFlight = _webRtcRequests.Values.Count(active => ReferenceEquals(active.Owner, sender));
            rejected = inFlight >= MaxWebRtcRequestsPerConnection
                       || !_webRtcRequests.TryAdd((clientIndex, offer.RequestId), request);
        }

        if (rejected)
        {
            request.Cancellation.Dispose();
            SendWebRtcError(clientIndex, offer.RequestId, "Too many WebRTC requests in progress.");

            return;
        }

        _ = ForwardWebRtcOfferAsync(request, grant, offer);
    }

    private async Task ForwardWebRtcOfferAsync(
        WebRtcRelayRequest request,
        WebRtcJoinGrant grant,
        C2S_WebRtcOffer offer
    )
    {
        S2C_WebRtcAnswer answer;

        try
        {
            var gmAnswer = await _gmClient.SendWebRtcOfferAsync(grant.GameMaster, offer, request.Cancellation.Token);
            answer = SanitizeWebRtcAnswer(request.RequestId, gmAnswer);
        }
        catch (OperationCanceledException) when (request.Cancellation.IsCancellationRequested)
        {
            // Disconnected, replaced or race ended while the game master was answering.
            CompleteWebRtcRequest(request);

            return;
        }
        catch (Exception ex)
        {
            Logging.Error($"[Lobby] WebRTC offer for client {request.ClientIndex} failed", exception: ex);
            answer = new S2C_WebRtcAnswer { RequestId = request.RequestId, Error = "The signaling request failed." };
        }

        try
        {
            // Only the exact connection that asked, while it is still the registered owner
            // of its index, may receive the answer. A reused index belongs to someone else.
            if (ReferenceEquals(_players.Get(request.ClientIndex), request.Owner)
                && _webRtcRequests.TryGetValue((request.ClientIndex, request.RequestId), out var current)
                && ReferenceEquals(current, request))
                _transport.SendPacketToClient(request.ClientIndex, answer);
        }
        catch (Exception ex)
        {
            Logging.Warning($"[Lobby] WebRTC answer for client {request.ClientIndex} could not be sent: {ex.Message}");
        }
        finally
        {
            CompleteWebRtcRequest(request);
        }
    }

    /// The game master's answer reaches the browser only when it is correlated to the offer
    /// that asked for it and its SDP fits the same bound the offer was held to.
    private static S2C_WebRtcAnswer SanitizeWebRtcAnswer(Guid requestId, S2C_WebRtcAnswer gmAnswer)
    {
        if (gmAnswer.RequestId != Guid.Empty && gmAnswer.RequestId != requestId)
            return new S2C_WebRtcAnswer { RequestId = requestId, Error = "The signaling request failed." };

        if (!string.IsNullOrEmpty(gmAnswer.Error))
        {
            return System.Text.Encoding.UTF8.GetByteCount(gmAnswer.Error) <= 4096
                ? new S2C_WebRtcAnswer { RequestId = requestId, Error = gmAnswer.Error }
                : new S2C_WebRtcAnswer { RequestId = requestId, Error = "The signaling request failed." };
        }

        if (IsBoundedSdp(gmAnswer.Sdp))
            return new S2C_WebRtcAnswer { RequestId = requestId, Sdp = gmAnswer.Sdp };

        return new S2C_WebRtcAnswer { RequestId = requestId, Error = "The signaling request failed." };
    }

    private void SendWebRtcError(uint clientIndex, Guid requestId, string error)
        => _transport.SendPacketToClient(
            clientIndex,
            new S2C_WebRtcAnswer { RequestId = requestId, Error = error }
        );

    private static bool IsValidOfferSdp(string? sdp) => IsBoundedSdp(sdp) && !string.IsNullOrWhiteSpace(sdp);

    private static bool IsBoundedSdp(string? sdp)
        => !string.IsNullOrEmpty(sdp) && System.Text.Encoding.UTF8.GetByteCount(sdp) <= MaxWebRtcSdpBytes;

    private void CancelWebRtcRequests(Func<WebRtcRelayRequest, bool> matches)
    {
        foreach (var (key, request) in _webRtcRequests.ToArray())
        {
            if (!matches(request))
                continue;
            if (_webRtcRequests.TryRemove(key, out var removed) && ReferenceEquals(removed, request))
                request.Cancellation.Cancel();
        }
    }

    private void CompleteWebRtcRequest(WebRtcRelayRequest request)
    {
        lock (_webRtcRequestLock)
        {
            var key = (request.ClientIndex, request.RequestId);
            if (_webRtcRequests.TryGetValue(key, out var current) && ReferenceEquals(current, request))
                _webRtcRequests.TryRemove(key, out _);
        }

        request.Cancellation.Dispose();
    }

    private void EndWebRtcGrantsForMatch(Guid matchKey)
    {
        foreach (var (token, grant) in _webRtcGrants.ToArray())
        {
            if (grant.MatchKey == matchKey)
                _webRtcGrants.TryRemove(KeyValuePair.Create(token, grant));
        }

        CancelWebRtcRequests(request => request.MatchKey == matchKey);
    }

    private void HandleLeaveSession(uint clientId, C2S_LeaveSession leave)
    {
        var player = _players.Get(clientId);

        if (player is null)
            return;

        // Captured before the leave: losing the creator hands the session to someone else, and
        // the note is about the session being left, not about who runs it afterwards.
        var host = player.InSession is { } current ? _sessions.Get(current.SessionIndex)?.CreatorName : null;

        var session = _sessions.LeaveSession(clientId, leave.SessionId);

        if (session is not null)
        {
            InvalidatePreparation(session.Id, "A player left while the race was preparing.");
            foreach (var (token, grant) in _webRtcGrants)
                if (grant.SessionId == session.Id && grant.AccountId == player.AccountId)
                    _webRtcGrants.TryRemove(KeyValuePair.Create(token, grant));
            if (_sessionMatches.TryGetValue(session.Id, out var matchKey))
                CancelWebRtcRequests(request => ReferenceEquals(request.Owner, player) && request.MatchKey == matchKey);

            // The client sends this on returning from a race, and it is already back in the
            // lobby: keeping IsInGame would leave it unable to start or watch anything again.
            player.IsInGame = false;

            _chat.BroadcastSystem(
                $"{player.Name} has left {(host ?? session.CreatorName)}'s session!"
            );
            _chat.SendSystemToSession(session.Id, $"{player.Name} left the game.");
            _broadcaster.BroadcastToAll();
            QueueArchiveRefresh();
        }
    }

    private void HandleChatMessage(uint clientId, C2S_LobbyChatMessage chat)
    {
        var player = _players.Get(clientId);

        if (player is null || player.IsInGame || player.Banned)
            return;

        if (chat.Message.StartsWith('/'))
        {
            HandleModerationCommand(clientId, chat.Message);

            return;
        }

        if (player.Muted)
        {
            _chat.SendNotice(player.Id, "You are muted.", fatal: false);

            return;
        }

        var sessionId = chat.SessionId;
        var session = sessionId == 0 ? null : _sessions.Get(sessionId);

        if (sessionId != 0 && session is null)
            return;

        var message = sessionId == 0 ? chat.Message : RaceChat.Normalize(chat.Message);

        if (message.Length == 0)
            return;

        var line = _chat.SendChatMessage(player.Id, message, sessionId);
        if (line is { } posted
            && session is { State: SessionState.WaitingToLoad or SessionState.Started }
            && _sessionMatches.TryGetValue(sessionId, out var matchKey)
            && _pendingMatches.TryGetValue(matchKey, out var runningMatch))
            ForwardChatToRace(runningMatch, matchKey, posted);
    }

    /// <summary>
    private void PushVoiceMuteToRace(PlayerRegistry.ClientInfo player)
    {
        Guid? matchKey = null;
        PendingMatch? pending = null;

        if (player.InSession is { } inSession
            && _sessionMatches.TryGetValue(inSession.SessionIndex, out var key)
            && _pendingMatches.TryGetValue(key, out var found))
        {
            matchKey = key;
            pending = found;
        }
        else
        {
            foreach (var entry in _pendingMatches)
            {
                if (entry.Value.Info.Players.Values.Any(p => p.Id == player.Id))
                {
                    matchKey = entry.Key;
                    pending = entry.Value;

                    break;
                }
            }
        }

        if (matchKey is not { } mk || pending is null)
            return;
        var muted = player.Muted;
        var playerId = player.Id;
        var master = pending.GameMaster;
        _ = Task.Run(async () =>
            {
                try
                {
                    await _gmClient.PostVoiceMuteAsync(
                        master,
                        new Lobby2RaceServer_VoiceMute
                        {
                            MatchKey = mk, PlayerId = playerId, Muted = muted
                        }
                    );
                }
                catch (Exception ex)
                {
                    Logging.Warning($"[Lobby] Could not push voice mute to the race: {ex.Message}");
                }
            }
        );
    }

    /// Sends a match-lobby line into the running race, so racers see it. Only a game whose race
    /// is live has a pending match; before that the line already lives in the lobby transcript.
    /// </summary>
    private void ForwardChatToRace(PendingMatch pending, Guid matchKey, S2C_LobbyChatMessage line)
    {
        _ = Task.Run(
            async () =>
            {
                try
                {
                    await _gmClient.SendChatAsync(
                        pending.GameMaster,
                        new Lobby2RaceServer_Chat
                        {
                            MatchKey = matchKey,
                            SenderId = line.SenderId,
                            Sender = line.Sender,
                            Message = line.Message,
                            Color = line.Color
                        }
                    );
                }
                catch (Exception ex)
                {
                    Logging.Warning($"[Lobby] Could not relay chat to the race: {ex.Message}");
                }
            }
        );
    }

    /// <summary>
    /// Applies a chat command, fire-and-forget like authentication because the archive call is
    /// asynchronous and the transport dispatch is synchronous.
    /// </summary>
    private void HandleModerationCommand(uint clientIndex, string text)
        => _ = HandleModerationCommandAsync(clientIndex, text);

    private async Task HandleModerationCommandAsync(uint clientIndex, string text)
    {
        var player = _players.Get(clientIndex);

        if (player is null)
            return;

        try
        {
            if (player.Role < UserRole.Moderator)
            {
                _chat.SendNotice(player.Id, "Unknown command.");

                return;
            }

            if (!ModerationCommand.TryParse(text, out var request))
            {
                _chat.SendNotice(player.Id, "Unknown command.");

                return;
            }

            if (_archive is not { CanModerate: true })
            {
                _chat.SendResult(player.Id, false, "Moderation is unavailable on this lobby.");

                return;
            }

            var target = _players.All
                .Select(p => p.Value)
                .FirstOrDefault(p => p.IsAuthenticated
                                     && string.Equals(p.Name, request.Target, StringComparison.OrdinalIgnoreCase)
                );

            if (target is null)
            {
                _chat.SendResult(player.Id, false, "No such player is connected.");

                return;
            }

            var (ok, error) = await _archive.ModerateAsync(
                new ModerationEvent(
                    player.AccountId,
                    request.Action,
                    target.AccountId,
                    target.Name,
                    request.Reason,
                    request.Duration is { } d ? (long)d.TotalSeconds : null,
                    request.Argument
                ),
                CancellationToken.None
            );

            if (!ok)
            {
                _chat.SendResult(player.Id, false, error ?? "The archive refused the action.");

                return;
            }

            ApplyLocalModeration(target, request.Action);
            _chat.SendResult(player.Id, true, $"Applied {request.Action} to {target.Name}.");
            _chat.BroadcastToStaff($"{player.Name} {request.Action.ToString().ToLowerInvariant()}ed {target.Name}");
        }
        catch (Exception ex)
        {
            Logging.Error($"[Lobby] Moderation command for client {clientIndex} failed", exception: ex);
            _chat.SendResult(player.Id, false, "The moderation command failed.");
        }
    }

    /// <summary>Immediate local effects after the archive accepted an action.</summary>
    private void ApplyLocalModeration(PlayerRegistry.ClientInfo target, ModerationActionKind action)
    {
        switch (action)
        {
            case ModerationActionKind.Kick:
            case ModerationActionKind.TempKick:
            case ModerationActionKind.Ban:
            case ModerationActionKind.TempBan:
                _chat.SendNotice(target.Id, "You were kicked by a moderator.", fatal: true);
                _chat.PurgeLines(target.Id);
                _transport.DisconnectClient(target.ClientIndex);

                break;

            case ModerationActionKind.Mute:
            case ModerationActionKind.TempMute:
                target.Muted = true;
                PushVoiceMuteToRace(target);
                _chat.PurgeLines(target.Id);

                break;

            case ModerationActionKind.Unmute:
                target.Muted = false;
                PushVoiceMuteToRace(target);

                break;

            default:
                _chat.PurgeLines(target.Id);

                break;
        }
    }

    private void HandlePlayerReady(uint clientId, C2S_LobbyPlayerReadyState ready)
    {
        if (_sessions.SetPlayerReady(clientId, ready.SessionId, ready.IsReady, ready.ReadyRevision))
            _broadcaster.BroadcastToAll();
    }

    private async Task HandleStartRaceAsync(uint clientId, C2S_LobbyStartRace startRace)
    {
        var sessionId = startRace.SessionId;

        if (!_sessions.StartRace(clientId, sessionId))
            return;

        var session = _sessions.Get(sessionId);

        if (session is null)
            return;

        var members = session.Players.ToArray();
        await Task.WhenAll(
            members.Select(member => _players.Get(member.Value))
                .OfType<PlayerRegistry.ClientInfo>()
                .Select(RefreshEntitlementsAsync)
        );

        if (!members.SequenceEqual(session.Players))
        {
            FailRaceStart(sessionId, "A player left while the race was preparing.");

            return;
        }

        var playerInfos = new Dictionary<byte, ServerSidePlayerInfo>();

        foreach (var (index, pid) in session.Players)
        {
            var p = _players.Get(pid);

            if (p is null)
                return;
            playerInfos[index] = SessionManager.RosterEntry(session, index, p);
        }

        // Bots occupy real slots in the match, so they are in the roster the clients build -
        // but they have no connection, so they get no join token and are sent nothing.
        foreach (var (index, bot) in session.Bots)
            playerInfos[index] = bot with { Team = session.SlotTeams.GetValueOrDefault(index) };

        var matchInfo = new MatchGameplayInfo
        {
            StageName = session.StageName,
            Gamemode = session.Gamemode,
            Parameters = new(session.GamemodeParameters),
            Players = playerInfos
        };

        if (session.GamemodeInfo.HandsOutCars)
            CarPoolRule.Draw(matchInfo);

        // A ban that lands mid-preparation must not hand out a join token to a banned slot.

        if (playerInfos.Values.Any(p => p.Banned))
        {
            _chat.BroadcastSystem("A player in this session is banned.");
            FailRaceStart(session.Id, "A player in this session is banned.");

            return;
        }

        // The last word before a race is created: every slot's car and the stage are checked
        // again, because player identities and bots are assembled from what clients sent.

        if (MultiplayerContentPolicy.ValidateMatch(matchInfo) is { } refusal)
        {
            FailRaceStart(session.Id, refusal);
            SendGameLobbyNotice(clientId, refusal);

            return;
        }

        // Canonical archive content is not on anyone's disk yet. Prepare it on every participant
        // and on the game master first, then create the race; creating it first would make the
        // load window cover downloads.
        var required = MultiplayerContentPolicy.RequiredArchiveContent(matchInfo);

        if (required.Length == 0)
        {
            await CreateRaceAsync(session, matchInfo);

            return;
        }

        ResolvedGameMaster gm;

        try
        {
            gm = _gmRegistry.SelectGameMaster();
        }
        catch (Exception ex)
        {
            FailRaceStart(session.Id, $"No game master is available: {ex.Message}");

            return;
        }

        var participants = new List<(byte Index, uint ClientIndex)>();

        foreach (var (index, pid) in session.Players)
        {
            var member = _players.Get(pid);
            if (member is not null)
                participants.Add((index, member.ClientIndex));
        }

        var preparation = new PendingPreparation
        {
            SessionId = session.Id,
            PreparationId = Guid.NewGuid(),
            MatchKey = Guid.NewGuid(),
            Match = matchInfo,
            Content = required,
            HandsOutCars = session.GamemodeInfo.HandsOutCars,
            GameMaster = gm,
            Participants = [.. participants]
        };

        foreach (var participant in preparation.Participants)
            preparation.Waiting[participant.ClientIndex] = 0;

        if (preparation.Waiting.IsEmpty || !_preparations.TryAdd(session.Id, preparation))
        {
            FailRaceStart(session.Id, "The race could not be prepared.");

            return;
        }

        _chat.BroadcastSystem($"{session.CreatorName}'s race is preparing content...");
        _broadcaster.BroadcastToAll();
        _ = RunPreparationAsync(preparation);
    }

    /// <summary>
    /// Waits for the participants' acknowledgements and the game master's download, then creates
    /// the race. The stored roster is the one the packets were built from, so a race can never
    /// start against a selection that changed while it was preparing.
    /// </summary>
    private async Task RunPreparationAsync(PendingPreparation preparation)
    {
        var archive = _archive is { CanReportResults: true } ? _archive : null;
        var started = false;

        try
        {
            if (archive is not null)
            {
                var hashes = preparation.Content.Select(item => item.Id[RadpackReader.ArchivePrefix.Length..]).ToArray();

                if (!await archive.UpdateRaceAssetLeaseAsync(preparation.MatchKey, hashes))
                {
                    _preparations.TryRemove(KeyValuePair.Create(preparation.SessionId, preparation));
                    var reason = preparation.ClientsDone.Task.Exception?.GetBaseException().Message;
                    FailRaceStart(preparation.SessionId, reason ?? "The Archive could not reserve the selected race content.");

                    return;
                }
            }

            started = await PrepareRaceAsync(preparation, archive is not null);
        }
        finally
        {
            if (archive is not null && !started)
                await archive.UpdateRaceAssetLeaseAsync(preparation.MatchKey, release: true);
        }

        if (started && archive is not null)
            _ = MaintainRaceAssetLeaseAsync(archive, preparation.MatchKey, preparation.SessionId);
    }

    private async Task MaintainRaceAssetLeaseAsync(ArchiveClient archive, Guid matchKey, uint sessionId)
    {
        while (_lobbyIsRunning && _pendingMatches.ContainsKey(matchKey))
        {
            await Task.Delay(TimeSpan.FromMinutes(1));

            if (!_lobbyIsRunning || !_pendingMatches.ContainsKey(matchKey))
                return;

            if (_sessions.Get(sessionId) is not { State: not SessionState.Finished })
            {
                await archive.UpdateRaceAssetLeaseAsync(matchKey, release: true);

                return;
            }

            await archive.UpdateRaceAssetLeaseAsync(matchKey);
        }
    }

    private async Task<bool> PrepareRaceAsync(PendingPreparation preparation, bool retainsArchiveContent)
    {
        if (preparation.InvalidatedReason is { } reason)
        {
            _ = preparation.ClientsDone.Task.Exception;
            FailRaceStart(preparation.SessionId, reason);

            return false;
        }

        if (preparation.ClientsDone.Task.Exception is { } invalidated)
        {
            FailRaceStart(preparation.SessionId, invalidated.GetBaseException().Message);

            return false;
        }

        foreach (var participant in preparation.Participants)
        {
            _transport.SendPacketToClient(participant.ClientIndex, new S2C_PrepareContent
            {
                SessionId = preparation.SessionId,
                PreparationId = preparation.PreparationId,
                Content = preparation.Content
            });
        }

        // The game master builds no cars; it only reads their stats for a gamemode that hands them out.
        var gmTask = _gmClient.PrepareContentAsync(
            preparation.GameMaster,
            new Lobby2RaceServer_PrepareContent
            {
                MatchKey = preparation.MatchKey,
                Content = [.. preparation.Content
                    .Where(item => preparation.HandsOutCars || item.Kind is not (byte)AssetKind.Car)]
            }
        );

        try
        {
            await Task.WhenAll(gmTask, preparation.ClientsDone.Task).WaitAsync(PreparationTimeout);
        }
        catch (Exception ex)
        {
            _preparations.TryRemove(preparation.SessionId, out _);

            // Only an unreachable or failing game master counts against it; a client that cannot
            // download a car says nothing about the server.
            if (gmTask.IsFaulted)
                _gmRegistry.MarkFailure(preparation.GameMaster);

            FailRaceStart(
                preparation.SessionId,
                ex is TimeoutException
                    ? "The race could not be prepared in time."
                    : $"The race could not be prepared: {ex.Message}"
            );

            return false;
        }

        if (preparation.InvalidatedReason is { } invalidatedDuringWait)
        {
            FailRaceStart(preparation.SessionId, invalidatedDuringWait);

            return false;
        }

        if (!PreparationParticipantsPresent(preparation))
        {
            _preparations.TryRemove(KeyValuePair.Create(preparation.SessionId, preparation));
            FailRaceStart(preparation.SessionId, "A player left while the race was preparing.");

            return false;
        }

        _preparations.TryRemove(preparation.SessionId, out _);

        var session = _sessions.Get(preparation.SessionId);

        if (session is null)
        {
            FailRaceStart(preparation.SessionId, "The race could not be started.");

            return false;
        }

        _gmRegistry.MarkSuccess(preparation.GameMaster);

        return await CreateRaceAsync(
            session,
            preparation.Match,
            preparation.GameMaster,
            preparation.Participants,
            preparation.MatchKey,
            retainsArchiveContent
        );
    }

    /// <summary>Hands the frozen roster to a game master and tells every slot where to connect.</summary>
    private async Task<bool> CreateRaceAsync(
        SessionManager.GameSession session,
        MatchGameplayInfo matchInfo,
        ResolvedGameMaster? gm = null,
        (byte Index, uint ClientIndex)[]? participants = null,
        Guid? matchKey = null,
        bool retainsArchiveContent = false
    )
    {
        try
        {
            gm ??= _gmRegistry.SelectGameMaster();
            var createRequest = new Lobby2RaceServer_CreateRace
            {
                MatchKey = matchKey ?? Guid.NewGuid(),
                MatchGameplayInfo = matchInfo
            };

            var createResponse = await _gmClient.CreateRaceAsync(gm, createRequest);
            _gmRegistry.MarkSuccess(gm);

            // Use the GM's SRV-resolved game address (Lobby already knows it)
            var gameAddress = gm.GameAddress;

            // Kept until the game master reports the race over. This is what lets the lobby turn
            // the GM's player slots into accounts when the result comes back - and what lets a
            // spectator be handed a way into the race while it is still running.
            _pendingMatches[createRequest.MatchKey] = new PendingMatch(
                matchInfo,
                session.Id,
                gameAddress,
                createResponse.SpectatorToken,
                gm,
                retainsArchiveContent
            );
            _sessionMatches[session.Id] = createRequest.MatchKey;

            var stageName = createResponse.StageDisplayName;
            if (string.IsNullOrWhiteSpace(stageName) || stageName == "hogan rewish")
                stageName = session.StageName[(session.StageName.LastIndexOf('/') + 1)..];

            _chat.BroadcastSystem(
                $"{session.CreatorName} has started the race on {stageName}!"
            );
            _chat.SendSystemToSession(session.Id, "The race is starting. Good luck!");

            // The frozen roster when there was one: a member who joined after the snapshot has
            // no seat in the race that is being created.
            var seats = participants
                        ?? session.Players
                .Select(entry => (entry.Key, _players.Get(entry.Value)))
                .Where(entry => entry.Item2 is not null)
                .Select(entry => (entry.Key, entry.Item2!.ClientIndex))
                .ToArray();

            foreach (var (index, clientIndex) in seats)
            {
                if (createResponse.PlayerSecretIds.TryGetValue(index, out var token))
                {
                    if (_players.Get(clientIndex) is { AccountId: > 0 } owner)
                    {
                        _webRtcGrants[token] = new WebRtcJoinGrant
                        {
                            SessionId = session.Id, MatchKey = createRequest.MatchKey, GameMaster = gm,
                            AccountId = owner.AccountId, Spectator = false, Owner = owner
                        };
                    }

                    _transport.SendPacketToClient(
                        clientIndex,
                        new S2C_RaceStarted
                            {
                                MatchGameplayInfo = matchInfo,
                                State = session.State,
                                SessionId = session.Id,
                                JoinInfo = new S2C_RaceStarted.GameJoinInfo
                                {
                                    RaceServerIpAddress = gameAddress,
                                    JoinToken = token
                                }
                            }
                    );
                }
            }

            _broadcaster.BroadcastToAll();

            return true;
        }
        catch (Exception ex)
        {
            // One dead GM must not keep being selected: enough failures take it out of
            // rotation until a refresh and a successful race bring it back. A content refusal
            // says nothing about the GM's health.
            if (gm is not null && ex is not RaceRequestRefusedException)
                _gmRegistry.MarkFailure(gm);

            _chat.BroadcastSystem(
                $"Failed to start race on {session.StageName}: {ex.Message}\n{ex.StackTrace}"
            );

            FailRaceStart(session.Id, $"The race on {session.StageName} could not start.");

            return false;
        }
    }

    /// <summary>
    /// Puts a session back to a usable pre-race state and tells its members the start failed.
    /// <see cref="SessionManager.StartRace"/> already marked them in-game, so this undoes that.
    /// </summary>
    private void FailRaceStart(uint sessionId, string reason)
    {
        _chat.BroadcastSystem(reason);

        var clients = _sessions.ReopenAfterFailedStart(sessionId);
        if (clients.Length > 0)
            _transport.SendPacketToClients(clients, new S2C_RaceFailedToStart(), false);

        _broadcaster.BroadcastToAll();
        QueueArchiveRefresh();
    }

    private void HandleContentReady(uint clientIndex, C2S_ContentReady ready)
    {
        if (!_preparations.TryGetValue(ready.SessionId, out var preparation))
            return;

        // A reply to an earlier request describes content nobody is waiting on any more.

        if (preparation.PreparationId != ready.PreparationId)
            return;

        // A duplicate acknowledgement must not count twice, and a connection that is not part
        // of this preparation cannot finish it.

        if (!preparation.Waiting.TryRemove(clientIndex, out _))
            return;

        if (!ready.Ready)
        {
            InvalidatePreparation(
                ready.SessionId,
                ready.Reason is { Length: > 0 }
                    ? $"The race could not be prepared: {ready.Reason}"
                    : "A player could not prepare the race content."
            );

            return;
        }

        if (preparation.Waiting.IsEmpty)
            preparation.ClientsDone.TrySetResult();
    }

    /// <summary>
    /// Abandons a preparation in flight. The awaiting task reports the failure, so this only has
    /// to fault the wait; a session with no preparation is left alone.
    /// </summary>
    private void InvalidatePreparation(uint sessionId, string reason)
    {
        if (!_preparations.TryGetValue(sessionId, out var preparation))
            return;

        preparation.InvalidatedReason = reason;
        preparation.ClientsDone.TrySetException(new InvalidOperationException(reason));
        _preparations.TryRemove(KeyValuePair.Create(sessionId, preparation));
    }

    private bool PreparationParticipantsPresent(PendingPreparation preparation)
    {
        if (_sessions.Get(preparation.SessionId) is not { } session)
            return false;

        foreach (var (index, clientIndex) in preparation.Participants)
        {
            if (!session.Players.TryGetValue(index, out var playerId))
                return false;
            if (_players.Get(clientIndex) is not { } client || client.Id != playerId)
                return false;
        }

        return true;
    }
}
