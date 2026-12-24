using NFMWorldLibrary;
using NFMWorldLibrary.Gamemodes;
using NFMWorldLibrary.Gamemodes.RaceHost;
using NFMWorldLibrary.Multiplayer;
using NFMWorldLibrary.Multiplayer.Packets.C2S;
using NFMWorldLibrary.Multiplayer.Packets.S2C;
using S2C_PlayerState = NFMWorldLibrary.Multiplayer.Packets.S2C.S2C_PlayerState;

namespace NFMWorld.Gameplay.RaceHost;

/// <summary>
/// Bridges the race phase to the remote Game Master over an
/// <see cref="IMultiplayerClientTransport"/>. Translates C2S/S2C packets
/// into <see cref="IRaceHost"/> events.
/// </summary>
public sealed class NetworkRaceHost : IRaceHost
{
    private readonly IMultiplayerClientTransport _transport;
    private readonly Guid _joinToken;
    private readonly Dictionary<Guid, int> _playerIndexById = [];
    private bool _sentRaceLoaded;
    private bool _reportedVersionRefusal;
    private readonly ClockOffsetEstimator _clockEstimator = new();
    private readonly SnapshotReceiveMetadata[] _lastSnapshot;
    private readonly bool[] _hasSnapshot;
    private ulong _senderStreamGeneration;
    private readonly Dictionary<Guid, ulong> _senderResetSequences = [];
    private uint _syncSequence;
    private uint _pendingSyncSequence;
    private long _pendingSyncClientMs;
    private long _lastSyncRequestMs;
    private const long ClockSyncIntervalMs = 1000;

    public NetworkRaceHost(IMultiplayerClientTransport transport, MatchGameplayInfo session, Guid joinToken)
    {
        _transport = transport;
        _joinToken = joinToken;

        LagPredictionEnabled = LagPredictionRule.IsEnabled(session.Parameters);

        // The roster is fixed for the race, so resolve it once. Relay carries the player's id,
        // but the gamemode addresses players by array position - and that array is the roster
        // in slot order, so the two have to agree.
        var index = 0;
        foreach (var info in session.InSlotOrder())
            _playerIndexById[info.Id] = index++;
        _lastSnapshot = new SnapshotReceiveMetadata[index];
        _hasSnapshot = new bool[index];
        _senderStreamGeneration = BitConverter.ToUInt64(Guid.NewGuid().ToByteArray(), 0);
        if (_senderStreamGeneration == 0)
            _senderStreamGeneration = 1;

        // The Game Master dropped our connection index when the link went away, so it has to be
        // told which player this is again before it can relay anything. Clearing the flag lets
        // Update re-send it on the next tick, by which point the transport really is connected.
        transport.Reconnected += OnReconnected;
    }

    private void OnReconnected()
    {
        _sentRaceLoaded = false;
        _reportedVersionRefusal = false;

        unchecked
        {
            _senderStreamGeneration++;
        }

        if (_senderStreamGeneration == 0)
            _senderStreamGeneration = 1;
        _clockEstimator.Reset();
        _pendingSyncSequence = 0;
        _lastSyncRequestMs = 0;
        for (var i = 0; i != _hasSnapshot.Length; i++)
            _hasSnapshot[i] = false;
    }

    public bool LagPredictionEnabled { get; }

    public bool IsConnected => _transport.State == ClientState.Connected;

    /// <summary>True once the race connection dropped and reconnection gave up.</summary>
    public bool ReconnectFailed => _transport.ReconnectFailed;

    /// <summary>Why the Game Master refused this build, when it did.</summary>
    public string? VersionError => _transport.HandshakeError;

    /// <summary>Set once the connection was stopped for good; the race has to be left.</summary>
    public string? FatalError => _transport.FatalError;

    public event Action? RaceCanStart;
    public event Action? RaceFailedToStart;
    public event Action<int, PlayerState>? PlayerStateReceived;
    public event PredictionStateReceivedHandler? PredictionStateReceived;
    public bool HasClockEstimate => _clockEstimator.HasEstimate;
    internal ulong SenderGeneration => _senderStreamGeneration;
    internal long ServerNowMs => HasClockEstimate ? MonotonicClock.NowMilliseconds() + _clockEstimator.OffsetMilliseconds : 0;
    internal ulong ResetSequence(Guid id) => _senderResetSequences.GetValueOrDefault(id);
    internal event Action<int, int, S2C_CollisionResolution>? CollisionResolved;

    public bool TryGetLastSnapshotMetadata(int index, out SnapshotReceiveMetadata metadata)
    {
        metadata = default;

        if ((uint)index >= (uint)_lastSnapshot.Length)
            return false;
        metadata = _lastSnapshot[index];

        return _hasSnapshot[index];
    }

    public event Action<ReadOnlyMemory<byte>>? ServerEventReceived;
    public event Action<ReadOnlyMemory<byte>>? ServerStateReceived;
    public event Action<RaceResults>? GameFinished;
    public event Action<S2C_RaceChat>? ChatReceived;
    public event Action<S2C_PlayerLeft>? PlayerLeft;
    public event Action<StagePieceState, bool>? StagePieceStateReceived;
    public event Action<S2C_VoiceFrame>? VoiceReceived;
    public event Action<bool>? VoiceServerMuteReceived;

    public void Update()
    {
        // The join token is not presented until the Game Master has confirmed the packet layout:
        // an older one would read the token's bytes as something else entirely.

        if (!_sentRaceLoaded && IsConnected && _transport.HandshakeAccepted)
        {
            _sentRaceLoaded = true;
            _transport.SendPacketToServer(new C2S_RaceLoaded { JoinToken = _joinToken });
        }

        if (!_reportedVersionRefusal && _transport.HandshakeError is { Length: > 0 } versionError)
        {
            _reportedVersionRefusal = true;
            Logging.Warning($"The Game Master refused this build: {versionError}");
            RaceFailedToStart?.Invoke();
        }

        if (LagPredictionEnabled && IsConnected && _transport.HandshakeAccepted)
        {
            var nowMs = MonotonicClock.NowMilliseconds();

            if (Math.Sign(nowMs - _lastSyncRequestMs - ClockSyncIntervalMs) != -1)
            {
                _lastSyncRequestMs = nowMs;
                _pendingSyncSequence = ++_syncSequence;
                _pendingSyncClientMs = nowMs;
                _transport.SendPacketToServer(
                    new C2S_ClockSyncRequest
                    {
                        ClientMonotonicMs = nowMs, Sequence = _pendingSyncSequence
                    },
                    false
                );
            }
        }

        foreach (var packet in _transport.GetNewPackets())
        {
            switch (packet)
            {
                case S2C_StagePieceState piece:
                    StagePieceStateReceived?.Invoke(piece.State, !piece.Snapshot);

                    break;
                case S2C_PlayerLeft departure:
                    PlayerLeft?.Invoke(departure);

                    break;
                case S2C_RaceChat chat:
                    ChatReceived?.Invoke(chat);

                    break;
                case S2C_VoiceFrame voiceFrame:
                    VoiceReceived?.Invoke(voiceFrame);

                    break;
                case S2C_VoiceServerMute voiceMute:
                    VoiceServerMuteReceived?.Invoke(voiceMute.Muted);

                    break;
                case S2C_RaceCanStart:
                    RaceCanStart?.Invoke();

                    break;
                case S2C_RaceFailedToStart:
                    RaceFailedToStart?.Invoke();

                    break;
                case S2C_PlayerState playerState:

                    // An id not in this match (version skew, a late join, a replayed or
                    // malicious packet) must not throw in the game loop.
                    if (_playerIndexById.TryGetValue(playerState.PlayerId, out var carIndex))
                    {
                        TimeSpan? age = null;
                        if (playerState.SenderCaptureServerTimeMs != 0
                            && _clockEstimator.TryEstimateAgeMilliseconds(
                                MonotonicClock.NowMilliseconds(),
                                playerState.SenderCaptureServerTimeMs,
                                out var ageMs
                            ))
                            age = TimeSpan.FromMilliseconds(ageMs);
                        var metadata = new SnapshotReceiveMetadata(
                            playerState.SenderCaptureMonotonicMs,
                            age,
                            playerState.StreamGeneration,
                            playerState.SenderStreamGeneration,
                            playerState.State.Ticks,
                            playerState.ServerRelayMonotonicMs,
                            playerState.SenderResetSequence
                        );
                        _lastSnapshot[carIndex] = metadata;
                        _hasSnapshot[carIndex] = true;
                        PredictionStateReceived?.Invoke(carIndex, playerState.State, metadata);
                        PlayerStateReceived?.Invoke(carIndex, playerState.State);
                    }

                    break;
                case S2C_CollisionResolution resolution when LagPredictionEnabled:
                    if (resolution.Generation == _senderStreamGeneration
                        && _playerIndexById.TryGetValue(resolution.PlayerId, out var local)
                        && _playerIndexById.TryGetValue(resolution.OtherId, out var remote))
                        CollisionResolved?.Invoke(local, remote, resolution);

                    break;
                case S2C_ClockSyncResponse clockSync:
                    if (clockSync.Sequence == _pendingSyncSequence && clockSync.ClientMonotonicMs == _pendingSyncClientMs)
                        _clockEstimator.AddSample(
                            clockSync.ClientMonotonicMs,
                            clockSync.ServerReceiveMonotonicMs,
                            clockSync.ServerSendMonotonicMs,
                            MonotonicClock.NowMilliseconds()
                        );

                    break;
                case S2C_ServerEvent serverEvent:

                    try
                    {
                        ServerEventReceived?.Invoke(serverEvent.Payload);
                    }
                    finally
                    {
                        serverEvent.Dispose();
                    }

                    break;
                case S2C_ServerState serverState:

                    try
                    {
                        ServerStateReceived?.Invoke(serverState.Payload);
                    }
                    finally
                    {
                        serverState.Dispose();
                    }

                    break;
                case S2C_GameFinished gameFinished:
                    GameFinished?.Invoke(gameFinished.Results);

                    break;
            }
        }
    }

    public void SendServerEvent(ReadOnlyMemory<byte> payload)
        => _transport.SendPacketToServer(new C2S_ClientEvent { Payload = payload.ToArray() }, reliable: true);

    internal void SendCollision(C2S_CollisionReport report)
        => _transport.SendPacketToServer(report, reliable: true);

    public void SendStageImpact(Guid playerId, StageImpact impact)
        => _transport.SendPacketToServer(new C2S_StageImpact { PlayerId = playerId, Impact = impact }, reliable: true);

    public void SendChat(string message)
    {
        var text = RaceChat.Normalize(message);
        if (IsConnected && _transport.HandshakeAccepted && text.Length > 0)
            _transport.SendPacketToServer(new C2S_RaceChat { Message = text }, reliable: true);
    }

    public void SendVoiceFrame(ushort sequence, byte[] opus)
    {
        if (IsConnected && _transport.HandshakeAccepted)
            _transport.SendPacketToServer(new C2S_VoiceFrame { Sequence = sequence, Opus = opus }, reliable: false);
    }

    public void NotifyStateReset(Guid? playerId = null)
    {
        var id = playerId ?? Guid.Empty;
        _senderResetSequences.TryGetValue(id, out var sequence);
        _senderResetSequences[id] = unchecked(sequence + 1);
    }

    public void SendPlayerState(PlayerState state, Guid? playerId = null)
    {
        var captureMs = MonotonicClock.NowMilliseconds();
        var captureServerMs = _clockEstimator.HasEstimate ? captureMs + _clockEstimator.OffsetMilliseconds : 0;
        _transport.SendPacketToServer(
            new C2S_PlayerState
            {
                State = state,
                // Null is the sender's own car; a bot the client simulates sends its own id.
                PlayerId = playerId ?? Guid.Empty,
                SenderCaptureMonotonicMs = captureMs,
                SenderCaptureServerTimeMs = captureServerMs,
                SenderStreamGeneration = _senderStreamGeneration,
                SenderResetSequence = _senderResetSequences.GetValueOrDefault(playerId ?? Guid.Empty)
            },
            false
        );
    }

    public void Dispose()
    {
        ChatReceived = null;
        VoiceReceived = null;
        VoiceServerMuteReceived = null;
        PredictionStateReceived = null;
        CollisionResolved = null;
        PlayerLeft = null;
        StagePieceStateReceived = null;
        _transport.Reconnected -= OnReconnected;
        _transport.Stop();
    }
}
