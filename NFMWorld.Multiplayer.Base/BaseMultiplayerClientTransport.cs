using System.Collections.Concurrent;
using System.Text;
using CommunityToolkit.HighPerformance;
using CommunityToolkit.HighPerformance.Buffers;
using System.Security.Cryptography;
using NFMWorldLibrary.Anticheat;
using NFMWorldLibrary.Multiplayer.Packets.C2S;
using NFMWorldLibrary.Multiplayer.Packets.S2C;
using TightPack;

namespace NFMWorldLibrary.Multiplayer;

public abstract class BaseMultiplayerClientTransport(TransportSecurity? security = null) : IMultiplayerClientTransport
{
    public const string UnverifiedTraffic = "The connection was closed because its traffic could not be verified.";
    public const string OfficialBuildsOnly = "This server only accepts official builds of NFM World.";
    public const string UnprovenServer = "This server could not prove it is an official server.";

    private readonly TransportSecurity _security = security ?? new TransportSecurity();

    /// <summary>True on links with no encryption of their own.</summary>
    protected virtual bool EncryptsPayloads => false;

    // Guards the channel, the pending list and the order in which frames reach the send queue.
    private readonly Lock _secureLock = new();
    private readonly List<byte[]> _pendingReliable = [];
    private const int MaxPendingReliable = 256;
    private SecureChannel? _channel;
    private byte[]? _challenge;
    private C2S_HandshakeResponse _response;

    /// <summary>True once the server checked this build and accepted it.</summary>
    public bool IsSecured { get; private set; }

    /// <summary>Why this connection was given up for good. Retrying would only repeat it.</summary>
    public string? FatalError { get; private set; }

    /// <summary>Ends the connection. There is no retry and no unprotected fallback.</summary>
    private void Fail(string error)
    {
        if (FatalError is not null)
            return;

        FatalError = error;
        HandshakeError = error;
        Logging.Error($"Connection stopped: {error}");
        StopReconnecting();
        State = ClientState.Disconnected;
    }

    private void ResetSecurity()
    {
        lock (_secureLock)
        {
            HandshakeAccepted = false;
            IsSecured = false;
            _challenge = null;
            _pendingReliable.Clear();
            // Not disposed: the receive thread may be inside Open.
            _channel = null;
        }
    }

    private void HandleChallenge(ReadOnlyMemory<byte> message)
    {
        S2C_HandshakeChallenge challenge;

        try
        {
            challenge = TightPackSerializer.Deserialize<S2C_HandshakeChallenge>(message.Span);
        }
        catch (Exception ex)
        {
            Logging.Warning($"Server sent an unreadable challenge ({message.Length} bytes)", exception: ex);
            Fail(UnverifiedTraffic);

            return;
        }

        if (HandshakeAccepted || challenge.ServerNonce is not { Length: ProofMessage.NonceSize } serverNonce)
        {
            Fail(UnverifiedTraffic);

            return;
        }

        var guard = _security.Guard ?? AnticheatRuntime.Client;

        if (!guard.Available)
        {
            Fail(guard.UnavailableReason == UnavailableAnticheat.NotLoaded ? UnavailableAnticheat.NotLoaded : OfficialBuildsOnly);

            return;
        }

        // The server repeats its challenge when our version was declared twice.
        if (_challenge is null || !_challenge.AsSpan().SequenceEqual(serverNonce))
        {
            var clientNonce = RandomNumberGenerator.GetBytes(ProofMessage.NonceSize);
            var flags = (ushort)guard.Flags;
            byte[] keyId = [];

            if (EncryptsPayloads)
            {
                if (_security.JoinToken is not { } token)
                {
                    Fail(UnverifiedTraffic);

                    return;
                }

                keyId = SecureChannel.TokenId(token);
                byte[] nonces = [.. serverNonce, .. clientNonce];
                lock (_secureLock)
                    _channel = new SecureChannel(
                        SecureChannel.DeriveKey(guard.DeriveKey("gm", nonces), token, nonces),
                        isServer: false
                    );
            }

            _challenge = serverNonce;
            _response = new C2S_HandshakeResponse
            {
                BuildId = guard.BuildId,
                ClientNonce = clientNonce,
                Flags = flags,
                TransportKeyId = keyId,
                Proof = guard.Prove(
                    ProofPurpose.Handshake,
                    ProofMessage.Handshake(serverNonce, clientNonce, Protocol.Version, guard.BuildId, flags, keyId)
                )
            };
        }

        SendPacketToServer(_response);
    }

    // Answered from the receive path: a loading screen or a background tab does not tick the game.
    private void HandleGuardChallenge(ReadOnlyMemory<byte> message)
    {
        if (!IsSecured)
            return;

        S2C_GuardChallenge challenge;

        try
        {
            challenge = TightPackSerializer.Deserialize<S2C_GuardChallenge>(message.Span);
        }
        catch (Exception)
        {
            Fail(UnverifiedTraffic);

            return;
        }

        var guard = _security.Guard ?? AnticheatRuntime.Client;
        var flags = (ushort)guard.Flags;
        var clientMs = Environment.TickCount64;
        var nonce = challenge.Nonce ?? [];
        SendPacketToServer(
            new C2S_GuardHeartbeat
            {
                Nonce = nonce,
                Flags = flags,
                ClientMs = clientMs,
                Proof = guard.Prove(ProofPurpose.Heartbeat, ProofMessage.Heartbeat(nonce, flags, clientMs))
            }
        );
    }

    private void Send(ReadOnlySpan<byte> packet, bool reliable)
    {
        lock (_secureLock)
        {
            if ((sbyte)packet[0] is Protocol.ClientHandshakeOpcode or Protocol.HandshakeResponseOpcode)
            {
                SendRawPacketToServer(packet, reliable);

                return;
            }

            // Anything sent now would reach the server ahead of its answer and be refused.
            if (!HandshakeAccepted)
            {
                if (reliable && State == ClientState.Connected && _pendingReliable.Count < MaxPendingReliable)
                    _pendingReliable.Add(packet.ToArray());

                return;
            }

            SendRawPacketToServer(_channel is { } channel ? channel.Seal(packet, reliable) : packet, reliable);
        }
    }

    private void Accept()
    {
        lock (_secureLock)
        {
            HandshakeError = null;
            IsSecured = _challenge is not null;
            HandshakeAccepted = true;

            // Copied: a send that fails the connection clears the list.
            var pending = _pendingReliable.ToArray();
            _pendingReliable.Clear();
            foreach (var packet in pending)
                SendRawPacketToServer(_channel is { } channel ? channel.Seal(packet, true) : packet, true);
        }
    }

    private ConcurrentQueue<IPacketServerToClient> _receivedPacketQueue = new();

    private ClientState _state = ClientState.Connecting;

    public ClientState State
    {
        get => _state;
        protected set
        {
            // The version goes first on every fresh connection. A peer that does not know it
            // would read every later packet with the wrong layout, so nothing else is sent
            // until it has been answered.
            var isNewConnection = value == ClientState.Connected && _state != ClientState.Connected;
            _state = value;

            // A dropped connection will never answer a signaling offer still in flight;
            // fail those waiters now instead of leaving them to run out their timeout.
            if (value != ClientState.Connected)
            {
                ResetSecurity();
                FailPendingWebRtcOffers("The connection dropped while a WebRTC offer was pending.");
            }

            if (isNewConnection)
                BeginHandshake();
        }
    }

    /// <summary>True once the server confirmed it reads this build's wire version.</summary>
    public bool HandshakeAccepted { get; private set; }
    public int? ServerProtocolVersion { get; private set; }

    /// <summary>
    /// Why the server refused this build, or null while it may still answer. Set on a refusal
    /// and after a handshake that was never answered.
    /// </summary>
    public string? HandshakeError { get; private set; }

    /// <summary>
    /// Declares the wire version again. The transport does this itself on connect; a caller
    /// repeats it only to give a server that never answered another chance.
    /// </summary>
    public void SendHandshake() => SendPacketToServer(new C2S_Handshake { Version = Protocol.Version });

    /// <summary>How long to wait for the version answer before declaring it again.</summary>
    protected virtual int HandshakeRetryDelayMs => 5000;

    /// <summary>
    /// How many declarations to send before giving up. A server from before this handshake exists
    /// ignores the opcode, so it never answers - silence is the only sign it is too old.
    /// </summary>
    protected virtual int MaxHandshakeAttempts => 3;

    /// <summary>Bumped on every connection, so a stale retry loop stops touching live state.</summary>
    private int _handshakeGeneration;

    private void BeginHandshake()
    {
        ResetSecurity();
        HandshakeError = null;
        ServerProtocolVersion = null;

        var generation = Interlocked.Increment(ref _handshakeGeneration);
        SendHandshake();
        _ = RetryHandshakeAsync(generation);
    }

    private async Task RetryHandshakeAsync(int generation)
    {
        for (var attempt = 1; attempt < MaxHandshakeAttempts; attempt++)
        {
            await Task.Delay(HandshakeRetryDelayMs);

            if (generation != Volatile.Read(ref _handshakeGeneration) || HandshakeAccepted)
                return;

            if (State != ClientState.Connected)
                return;

            SendHandshake();
        }

        await Task.Delay(HandshakeRetryDelayMs);

        if (generation != Volatile.Read(ref _handshakeGeneration) || HandshakeAccepted)
            return;

        // Refuse to talk to a server whose layout cannot be confirmed. An older build ignores the
        // opcode instead of refusing it, so "never answered" is the only thing it can say.
        HandshakeError =
            $"The server did not answer the protocol v{Protocol.Version} handshake. It may be running an older protocol.";
        Logging.Warning($"The server never acknowledged protocol {Protocol.Version}.");
        StopReconnecting();
        State = ClientState.Disconnected;
    }

    /// <summary>
    /// Reads the server's answer. Accepting an old refusal's error string is what lets the
    /// player see which side is out of date rather than "connection lost".
    /// </summary>
    private void HandleHandshake(ReadOnlyMemory<byte> message)
    {
        S2C_Handshake handshake;

        try
        {
            handshake = TightPackSerializer.Deserialize<S2C_Handshake>(message.Span);
        }
        catch (Exception ex)
        {
            Logging.Warning($"Server sent an unreadable handshake ({message.Length} bytes)", exception: ex);

            return;
        }

        ServerProtocolVersion = handshake.Version;

        if (handshake.Accepted && handshake.Version == Protocol.Version)
        {
            if (HandshakeAccepted)
                return;

            if (_security.RequireSecured && _challenge is null)
                Fail(UnprovenServer);
            else
                Accept();

            return;
        }

        if (handshake.Version == Protocol.Version)
        {
            Fail(handshake.Error is { Length: > 0 } error ? error : $"The server refused protocol v{Protocol.Version}.");

            return;
        }

        HandshakeAccepted = false;
        HandshakeError =
            $"This server uses protocol v{handshake.Version}; this build uses protocol v{Protocol.Version}. Update the game and try again.";
        Logging.Warning($"Server refused the connection: {HandshakeError}");

        // Reconnecting reaches the same server, which will refuse it again.
        StopReconnecting();
        State = ClientState.Disconnected;
    }

    private readonly CancellationTokenSource _reconnectCts = new();
    private Task? _reconnectLoop;

    /// <summary>How many times to retry a dropped connection before giving up.</summary>
    protected virtual int MaxReconnectAttempts => 10;

    /// <summary>Base delay between attempts, doubling each time.</summary>
    protected virtual TimeSpan ReconnectDelay => TimeSpan.FromSeconds(2);

    public bool IsReconnecting => _reconnectLoop is { IsCompleted: false };

    /// <summary>Set when a retry would only repeat the reason the server dropped us.</summary>
    protected bool ReconnectDisabled { get; private set; }

    public void StopReconnecting()
    {
        ReconnectDisabled = true;
        _reconnectCts.Cancel();
    }

    public bool ReconnectFailed { get; private set; }

    public event Action? Reconnected;

    /// <summary>Raises <see cref="Reconnected"/> for a subclass that detects the reconnect itself.</summary>
    protected void RaiseReconnected() => Reconnected?.Invoke();

    /// <summary>
    /// Opens the underlying connection. Returns false if the attempt failed. A transport that
    /// does not support reconnecting leaves this at the default, which never succeeds.
    /// </summary>
    protected virtual Task<bool> ConnectAsync(CancellationToken ct) => Task.FromResult(false);

    /// <summary>
    /// Called when a connection attempt failed with an exception.
    /// </summary>
    protected virtual void OnConnectException(Exception ex)
    {
        Logging.Error($"Connect failed: {ex.Message}");
    }

    /// <summary>
    /// Starts the retry loop after the connection dropped. A subclass whose connection
    /// cannot be re-established leaves this alone.
    /// </summary>
    protected void BeginReconnect()
    {
        if (ReconnectDisabled
            || _reconnectLoop is { IsCompleted: false }
            || _reconnectCts.IsCancellationRequested)
            return;

        ReconnectFailed = false;
        _reconnectLoop = Task.Run(ReconnectLoopAsync);
    }

    private async Task ReconnectLoopAsync()
    {
        var delay = ReconnectDelay;

        for (var attempt = 0; attempt < MaxReconnectAttempts; attempt++)
        {
            try
            {
                await Task.Delay(delay, _reconnectCts.Token);
            }
            catch (OperationCanceledException)
            {
                return;
            }

            if (await TryConnectAsync())
            {
                RaiseReconnected();

                return;
            }

            delay = TimeSpan.FromSeconds(Math.Min(delay.TotalSeconds * 2, 30));
        }

        ReconnectFailed = true;
        State = ClientState.Disconnected;
        Logging.Warning("Gave up reconnecting.");
    }

    /// <summary>
    /// One reconnect attempt. Swallows a failed connection so the loop can keep going.
    /// </summary>
    protected async Task<bool> TryConnectAsync()
    {
        try
        {
            if (await ConnectAsync(_reconnectCts.Token))
            {
                State = ClientState.Connected;

                return true;
            }
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            OnConnectException(ex);
        }

        State = ClientState.Disconnected;

        return false;
    }

    protected abstract void SendRawPacketToServer(ReadOnlySpan<byte> span, bool reliable);

    public IPacketServerToClient[] GetNewPackets()
    {
        var packets = new List<IPacketServerToClient>();

        while (_receivedPacketQueue.TryDequeue(out var packet))
        {
            packets.Add(packet);
        }

        return packets.Count > 0 ? packets.ToArray() : [];
    }

    protected void ReceivePacket(ReadOnlyMemory<byte> memory)
    {
        if (FatalError is not null)
            return;

        if (memory.IsEmpty)
        {
            Logging.Warning("Server sent an empty packet");

            return;
        }

        var opcode = (sbyte)memory.Span[0];

        // Once there is a key, only the handshake itself may arrive in the clear.
        if (_channel is { } channel && opcode is not (Protocol.ServerHandshakeOpcode or Protocol.HandshakeChallengeOpcode))
        {
            var status = channel.Open(memory.Span, out var plain);

            if (status == FrameStatus.Stale)
                return;

            if (status == FrameStatus.Invalid || plain.Length == 0)
            {
                Fail(UnverifiedTraffic);

                return;
            }

            memory = plain;
            opcode = (sbyte)plain[0];
        }

        var message = memory[1..];

        // Answered here and never queued: it is the transport's own business, and a caller that
        // saw it would have to know to ignore it.

        if (opcode == Protocol.ServerHandshakeOpcode)
        {
            HandleHandshake(message);

            return;
        }

        if (opcode == Protocol.HandshakeChallengeOpcode)
        {
            HandleChallenge(message);

            return;
        }

        if (opcode == Protocol.GuardChallengeOpcode)
        {
            HandleGuardChallenge(message);

            return;
        }

        IPacketServerToClient? packet;

        try
        {
            packet = MultiplayerUtils.TryDeserializeS2CPacket(opcode, message);
        }
        catch (Exception ex)
        {
            Logging.Warning($"Server sent an unreadable packet (opcode {opcode})", exception: ex);

            return;
        }

        // Answered here and never queued, like the handshake: during a race the lobby phase
        // is not ticked, so an answer left in the queue would never resolve the offer that
        // is waiting on it. HandleWebRtcAnswer drops answers nobody is waiting for.
        if (packet is S2C_WebRtcAnswer webRtcAnswer)
        {
            HandleWebRtcAnswer(webRtcAnswer);

            return;
        }

        if (packet is { } p)
        {
            _receivedPacketQueue.Enqueue(p);
        }
        else
        {
            Logging.Info($"Client received a message with unknown opcode {opcode}");
        }
    }

    /// <summary>The largest SDP either signaling direction may carry, in UTF-8 bytes. The lobby
    /// socket caps a whole packet at 64 KiB, so this leaves the packet framing room to spare;
    /// it matches the bound the lobby applies before relaying to the game master.</summary>
    public const int MaxWebRtcSdpBytes = 48 * 1024;

    /// <summary>
    /// How many offers may be awaiting an answer at once. A browser race has one in flight;
    /// the cap only keeps a misbehaving caller from growing this without bound.
    /// </summary>
    private const int MaxPendingWebRtcOffers = 4;

    private readonly ConcurrentDictionary<Guid, TaskCompletionSource<S2C_WebRtcAnswer>> _pendingWebRtcOffers = new();

    /// <summary>
    /// Sends a WebRTC offer to the lobby and resolves with its answer, correlated by
    /// <see cref="C2S_WebRtcOffer.RequestId"/>. The reply is answered at this receive layer
    /// (see <see cref="ReceivePacket"/>) rather than queued for the lobby phase, which is not
    /// ticked while a race is running and would leave the offer hanging. The wait is bounded
    /// by <paramref name="timeout"/> and <paramref name="cancellationToken"/>, and a dropped
    /// connection fails every pending offer instead of leaving callers to time out.
    /// </summary>
    public async Task<S2C_WebRtcAnswer> SendWebRtcOfferAsync(
        C2S_WebRtcOffer offer,
        TimeSpan timeout,
        CancellationToken cancellationToken = default
    )
    {
        if (offer.Sdp is not { Length: > 0 } sdp || Encoding.UTF8.GetByteCount(sdp) > MaxWebRtcSdpBytes)
            throw new ArgumentException(
                $"WebRTC offer SDP must be between 1 and {MaxWebRtcSdpBytes} UTF-8 bytes.",
                nameof(offer)
            );

        if (offer.RequestId == Guid.Empty)
            throw new ArgumentException("A WebRTC offer needs a non-empty request id to correlate its answer.", nameof(offer));

        if (timeout <= TimeSpan.Zero)
            throw new ArgumentOutOfRangeException(nameof(timeout), "A WebRTC offer needs a positive signaling timeout.");

        if (State != ClientState.Connected || !HandshakeAccepted)
            throw new InvalidOperationException("Cannot send a WebRTC offer: the lobby connection is not established.");

        if (_pendingWebRtcOffers.Count >= MaxPendingWebRtcOffers)
            throw new InvalidOperationException("Too many WebRTC offers are already awaiting an answer.");

        var completion = new TaskCompletionSource<S2C_WebRtcAnswer>(TaskCreationOptions.RunContinuationsAsynchronously);

        if (!_pendingWebRtcOffers.TryAdd(offer.RequestId, completion))
            throw new InvalidOperationException($"A WebRTC offer with request id {offer.RequestId} is already pending.");

        if (State != ClientState.Connected || !HandshakeAccepted || _reconnectCts.IsCancellationRequested)
        {
            _pendingWebRtcOffers.TryRemove(offer.RequestId, out _);

            throw new InvalidOperationException("The lobby connection closed before the WebRTC offer was sent.");
        }

        try
        {
            SendPacketToServer(offer);

            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeoutCts.CancelAfter(timeout);

            try
            {
                return await completion.Task.WaitAsync(timeoutCts.Token);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (OperationCanceledException)
            {
                throw new TimeoutException($"No WebRTC signaling answer arrived within {timeout.TotalSeconds:0} seconds.");
            }
        }
        finally
        {
            _pendingWebRtcOffers.TryRemove(offer.RequestId, out _);
        }
    }

    private void HandleWebRtcAnswer(S2C_WebRtcAnswer answer)
    {
        if (answer.Sdp is { } answerSdp && Encoding.UTF8.GetByteCount(answerSdp) > MaxWebRtcSdpBytes)
            answer = new S2C_WebRtcAnswer
            {
                RequestId = answer.RequestId,
                Sdp = null,
                Error = "The signaling answer exceeded the maximum SDP size."
            };

        if (_pendingWebRtcOffers.TryRemove(answer.RequestId, out var completion))
            completion.TrySetResult(answer);
        else
            Logging
                .Debug(
                    $"Dropped a signaling answer for unknown request {answer.RequestId}; it may have timed out or the connection dropped."
                );
    }

    private void FailPendingWebRtcOffers(string reason)
    {
        foreach (var (requestId, completion) in _pendingWebRtcOffers)
            if (_pendingWebRtcOffers.TryRemove(requestId, out _))
                completion.TrySetException(new InvalidOperationException(reason));
    }

    public void SendPacketToServer<T>(T packet, bool reliable = true) where T : IPacketClientToServer<T>
    {
        Logging.Debug($"Sending packet to server: {packet.GetType().Name}");

        using var arr = new ArrayPoolBufferWriter<byte>();
        arr.Write(packet.Opcode);
        packet.Write(arr);

        Send(arr.WrittenSpan, reliable);
    }

    /// <summary>Stops the transport. Subclasses that own a connection must call this after closing it.</summary>
    public virtual void Stop()
    {
        // Not disposed: a pending reconnect may still be reading the token, and a slightly
        // longer-lived cancellation source is not worth the race.
        _reconnectCts.Cancel();
        FailPendingWebRtcOffers("The transport stopped while a WebRTC offer was pending.");
    }
}
