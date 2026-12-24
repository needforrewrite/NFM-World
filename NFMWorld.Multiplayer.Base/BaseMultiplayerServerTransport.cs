using System.Collections.Concurrent;
using System.Security.Cryptography;
using CommunityToolkit.HighPerformance;
using CommunityToolkit.HighPerformance.Buffers;
using NFMWorldLibrary.Anticheat;
using NFMWorldLibrary.Multiplayer.Packets.C2S;
using NFMWorldLibrary.Multiplayer.Packets.S2C;
using TightPack;

namespace NFMWorldLibrary.Multiplayer;

public abstract class BaseMultiplayerServerTransport : IMultiplayerServerTransport
{
    public const string NotDeclared = "This connection did not declare its protocol version. Update the game and try again.";
    private const int MaxOutstandingChecks = 8;

    private sealed class Peer
    {
        /// <summary>Orders sequence numbers with the send queue. Held while a frame is sealed and queued.</summary>
        public readonly Lock SendLock = new();

        public byte[]? ServerNonce;
        public volatile bool Accepted;
        public bool Secured;
        public string BuildId = "";
        public SecureChannel? Channel;
        public GuardFlags Reported;

        // Heartbeat state, all under Checks' lock.
        public readonly List<(byte[] Nonce, long SentMs)> Checks = [];
        public long LastAnswerMs;
        public (long ClientMs, long SentMs, long ReceivedMs)? ClockStart;
    }

    /// <summary>
    /// State of each connection that has declared a matching wire version. Keyed by connection index, so
    /// a transport that reuses an index after a disconnect has to call <see cref="ForgetConnection"/>.
    /// </summary>
    private readonly ConcurrentDictionary<uint, Peer> _peers = new();

    private readonly Lock _heartbeatLock = new();
    private ITimer? _heartbeat;

    /// <summary>With a guard module every client has to prove it is an official build.</summary>
    public IServerAnticheat Guard { protected get; set; } = AnticheatRuntime.Server;

    /// <summary>Finds the join token a client named by its id; only encrypting transports use it.</summary>
    public Func<byte[], Guid?>? JoinTokenById { protected get; set; }

    internal TimeProvider Clock { get; set; } = TimeProvider.System;

    /// <summary>True on links with no encryption of their own.</summary>
    protected virtual bool EncryptsPayloads => false;

    /// <summary>A connected client's guard reported something staff may want to see.</summary>
    public event Action<uint, GuardFlags>? GuardReported;

    private long NowMs => Clock.GetTimestamp() * 1000 / Clock.TimestampFrequency;

    public abstract IReadOnlyCollection<uint> Connections { get; }

    public event EventHandler<(uint ClientIndex, IPacketClientToServer Packet)>? PacketReceived;
    public abstract event EventHandler<uint>? ClientConnecting;
    public abstract event EventHandler<uint>? ClientConnected;
    public abstract event EventHandler<uint>? ClientDisconnected;
    public virtual PlayerDepartureReason GetDisconnectReason(uint clientIndex) => PlayerDepartureReason.Disconnected;

    public abstract void SendRawPacketToClients(ReadOnlySpan<uint> clientIndices, ReadOnlySpan<byte> span, bool reliable);

    /// <summary>Closes one client's connection. Defaults to dropping it from the write path.</summary>
    public virtual void DisconnectClient(uint clientIndex)
    {
    }

    /// <summary>
    /// Drops the protocol state held for a connection index. Call it wherever the subclass
    /// raises <c>ClientDisconnected</c>; a transport that reuses indices (ENet does) would
    /// otherwise let the next connection inherit a handshake that never happened.
    /// </summary>
    protected void ForgetConnection(uint clientIndex) => _peers.TryRemove(clientIndex, out _);

    private void Dispatch(ReadOnlySpan<uint> clientIndices, ReadOnlySpan<byte> packet, bool reliable)
    {
        if (!Guard.Available)
        {
            SendRawPacketToClients(clientIndices, packet, reliable);

            return;
        }

        var isHandshake = (sbyte)packet[0] is Protocol.ServerHandshakeOpcode or Protocol.HandshakeChallengeOpcode;

        foreach (var clientIndex in clientIndices)
        {
            if (isHandshake)
            {
                SendRawPacketToClients([clientIndex], packet, reliable);

                continue;
            }

            // Nothing leaves for a client that has not proven itself yet.
            if (!_peers.TryGetValue(clientIndex, out var peer) || !peer.Accepted)
                continue;

            lock (peer.SendLock)
                SendRawPacketToClients(
                    [clientIndex],
                    peer.Channel is { } channel ? channel.Seal(packet, reliable) : packet,
                    reliable
                );
        }
    }

    public void SendPacketToClient<T>(uint clientIndex, T packet, bool reliable = true) where T : IPacketServerToClient<T>
    {
        using var arrayWriter = new ArrayPoolBufferWriter<byte>();
        arrayWriter.Write(packet.Opcode);
        packet.Write(arrayWriter);
        Dispatch([clientIndex], arrayWriter.WrittenSpan, reliable);
    }

    public void SendPacketToClients<T>(ReadOnlySpan<uint> clientIndices, T packet, bool reliable = true)
        where T : IPacketServerToClient<T>
    {
        using var arrayWriter = new ArrayPoolBufferWriter<byte>();
        arrayWriter.Write(packet.Opcode);
        packet.Write(arrayWriter);
        Dispatch(clientIndices, arrayWriter.WrittenSpan, reliable);
    }

    public void BroadcastPacket<T>(T packet, bool reliable = true) where T : IPacketServerToClient<T>
    {
        using var arrayWriter = new ArrayPoolBufferWriter<byte>();
        arrayWriter.Write(packet.Opcode);
        packet.Write(arrayWriter);
        Dispatch(Connections.ToArray(), arrayWriter.WrittenSpan, reliable);
    }

    protected void ReceivePacket(uint clientIndex, ReadOnlyMemory<byte> memory)
    {
        // An empty datagram has no opcode; remote input, so it must not throw here.

        if (memory.IsEmpty)
        {
            Logging.Warning($"Client {clientIndex} sent an empty packet");

            return;
        }

        var opcode = (sbyte)memory.Span[0];
        _peers.TryGetValue(clientIndex, out var peer);

        // The version and the build are settled before anything else is looked at, so no handler ever
        // sees a packet from a client that has not passed both.

        if (opcode == Protocol.ClientHandshakeOpcode)
        {
            HandleHandshake(clientIndex, memory[1..]);

            return;
        }

        if (opcode == Protocol.HandshakeResponseOpcode && peer is not null)
        {
            HandleHandshakeResponse(clientIndex, peer, memory[1..]);

            return;
        }

        if (peer is not { Accepted: true })
        {
            Logging.Warning($"Client {clientIndex} sent opcode {opcode} before its handshake was accepted");
            RefuseProtocol(clientIndex, NotDeclared);

            return;
        }

        if (peer.Channel is { } channel)
        {
            var status = channel.Open(memory.Span, out var plain);

            if (status == FrameStatus.Stale)
                return;

            if (status == FrameStatus.Invalid || plain.Length == 0)
            {
                Logging.Warning($"Client {clientIndex} sent traffic that could not be verified");
                RefuseProtocol(clientIndex, BaseMultiplayerClientTransport.UnverifiedTraffic);

                return;
            }

            memory = plain;
            opcode = (sbyte)plain[0];
        }

        var message = memory[1..];

        if (opcode == Protocol.GuardHeartbeatOpcode)
        {
            if (peer.Secured)
                HandleHeartbeat(clientIndex, peer, message);

            return;
        }

        IPacketClientToServer? packet;

        try
        {
            packet = MultiplayerUtils.TryDeserializeC2SPacket(opcode, message);
        }
        catch (Exception ex)
        {
            Logging.Warning($"Client {clientIndex} sent an unreadable packet (opcode {opcode})", exception: ex);

            return;
        }

        if (packet is { } p)
        {
            // A throwing handler must not take down the receive thread for every client.

            try
            {
                PacketReceived?.Invoke(this, (clientIndex, p));
            }
            catch (Exception ex)
            {
                Logging.Error($"Error handling packet from client {clientIndex}", exception: ex);
            }
        }
        else
        {
            Logging.Info($"Client {clientIndex} has received a message with unknown opcode {opcode}");
        }
    }

    private void HandleHandshake(uint clientIndex, ReadOnlyMemory<byte> message)
    {
        int version;

        try
        {
            version = TightPackSerializer.Deserialize<C2S_Handshake>(message.Span).Version;
        }
        catch (Exception ex)
        {
            Logging.Warning($"Client {clientIndex} sent an unreadable handshake", exception: ex);
            RefuseProtocol(clientIndex, "This connection sent an unreadable handshake.");

            return;
        }

        if (version != Protocol.Version)
        {
            Logging.Warning(
                $"Client {clientIndex} runs protocol {version}; this server runs {Protocol.Version}"
            );
            RefuseProtocol(
                clientIndex,
                $"This server uses protocol version{Protocol.Version} and your build uses protocol version{version}. "
                + "Update the game and try again."
            );

            return;
        }

        var peer = _peers.GetOrAdd(clientIndex, _ => new Peer());

        if (Guard.Available && !peer.Accepted)
        {
            peer.ServerNonce ??= RandomNumberGenerator.GetBytes(ProofMessage.NonceSize);
            SendPacketToClient(clientIndex, new S2C_HandshakeChallenge { ServerNonce = peer.ServerNonce });

            return;
        }

        Accept(clientIndex, peer);
    }

    private void Accept(uint clientIndex, Peer peer)
    {
        // Other senders wait for the lock, so the answer is queued ahead of anything encrypted.
        lock (peer.SendLock)
        {
            peer.Accepted = true;
            SendPacketToClient(clientIndex, new S2C_Handshake { Version = Protocol.Version, Accepted = true });
        }

        Logging
            .Info($"Client {clientIndex} handshake accepted (protocol {Protocol.Version}{(peer.Secured ? ", verified" : "")})");
    }

    private void HandleHandshakeResponse(uint clientIndex, Peer peer, ReadOnlyMemory<byte> message)
    {
        // A client that saw the challenge twice answers twice.
        if (peer.Accepted || peer.ServerNonce is not { } serverNonce)
            return;

        C2S_HandshakeResponse response;

        try
        {
            response = TightPackSerializer.Deserialize<C2S_HandshakeResponse>(message.Span);
        }
        catch (Exception ex)
        {
            Logging.Warning($"Client {clientIndex} sent an unreadable handshake response", exception: ex);
            RefuseGuard(clientIndex, "the answer could not be read");

            return;
        }

        if (response is not { BuildId: { } buildId, ClientNonce: { Length: ProofMessage.NonceSize } clientNonce, Proof: { } proof }
            || !Guard.Verify(
                buildId,
                ProofPurpose.Handshake,
                ProofMessage.Handshake(
                    serverNonce,
                    clientNonce,
                    Protocol.Version,
                    buildId,
                    response.Flags,
                    response.TransportKeyId
                ),
                proof
            ))
        {
            RefuseGuard(clientIndex, "this build does not match the server. Update the game and try again");

            return;
        }

        var flags = (GuardFlags)response.Flags;

        if (flags.IsBlocking())
        {
            RefuseGuard(clientIndex, flags.Describe());

            return;
        }

        if (EncryptsPayloads)
        {
            if (response.TransportKeyId is not { Length: > 0 } keyId || JoinTokenById?.Invoke(keyId) is not { } token)
            {
                RefuseGuard(clientIndex, "the race server does not know this player");

                return;
            }

            byte[] nonces = [.. serverNonce, .. clientNonce];
            peer.Channel = new SecureChannel(
                SecureChannel.DeriveKey(Guard.DeriveKey("gm", nonces), token, nonces),
                isServer: true
            );
        }

        peer.BuildId = buildId;
        peer.Secured = true;
        peer.LastAnswerMs = NowMs;
        Accept(clientIndex, peer);

        lock (_heartbeatLock)
            _heartbeat ??= Clock.CreateTimer(_ => CheckHeartbeats(), null, HeartbeatInterval, HeartbeatInterval);
    }

    internal static readonly TimeSpan HeartbeatInterval = TimeSpan.FromSeconds(5);
    internal const long HeartbeatTimeoutMs = 30_000;
    private const long ClockWindowMs = 60_000;

    private void CheckHeartbeats()
    {
        var any = false;

        foreach (var (clientIndex, peer) in _peers)
        {
            if (!peer.Secured)
                continue;

            any = true;
            var nonce = RandomNumberGenerator.GetBytes(ProofMessage.NonceSize);
            bool missed;

            lock (peer.Checks)
            {
                missed = NowMs - peer.LastAnswerMs > HeartbeatTimeoutMs;
                if (peer.Checks.Count == MaxOutstandingChecks)
                    peer.Checks.RemoveAt(0);
                peer.Checks.Add((nonce, NowMs));
            }

            if (missed)
                RefuseGuard(clientIndex, "the game stopped answering");
            else
                SendPacketToClient(clientIndex, new S2C_GuardChallenge { Nonce = nonce });
        }

        if (any)
            return;

        lock (_heartbeatLock)
        {
            if (_peers.Values.Any(peer => peer.Secured))
                return;

            _heartbeat?.Dispose();
            _heartbeat = null;
        }
    }

    private void HandleHeartbeat(uint clientIndex, Peer peer, ReadOnlyMemory<byte> message)
    {
        C2S_GuardHeartbeat answer;

        try
        {
            answer = TightPackSerializer.Deserialize<C2S_GuardHeartbeat>(message.Span);
        }
        catch (Exception)
        {
            RefuseGuard(clientIndex, "the answer could not be read");

            return;
        }

        var flags = (GuardFlags)answer.Flags;
        var nonce = answer.Nonce ?? [];
        var authentic = answer.Proof is { } proof
                        && Guard.Verify(
                            peer.BuildId,
                            ProofPurpose.Heartbeat,
                            ProofMessage.Heartbeat(nonce, answer.Flags, answer.ClientMs),
                            proof
                        );
        long sentMs;

        lock (peer.Checks)
        {
            var index = peer.Checks.FindIndex(check => check.Nonce.AsSpan().SequenceEqual(nonce));

            if (!authentic || index < 0)
            {
                sentMs = -1;
            }
            else
            {
                sentMs = peer.Checks[index].SentMs;
                peer.Checks.RemoveAt(index);
                peer.LastAnswerMs = NowMs;
                if (ClockDrifted(peer, answer.ClientMs, sentMs))
                    flags |= GuardFlags.Timing;
            }
        }

        if (sentMs < 0)
        {
            RefuseGuard(clientIndex, "an answer could not be verified");

            return;
        }

        if (flags.IsBlocking())
            RefuseGuard(clientIndex, flags.Describe());
        else
            Report(clientIndex, peer, flags);
    }

    /// <summary>
    /// The client read its clock somewhere between our challenge and its answer, so the real time between
    /// two readings has a known range. Only a clock outside that range by over 5% counts as drift.
    /// </summary>
    private bool ClockDrifted(Peer peer, long clientMs, long sentMs)
    {
        var receivedMs = NowMs;

        if (peer.ClockStart is not { } start)
        {
            peer.ClockStart = (clientMs, sentMs, receivedMs);

            return false;
        }

        var shortest = sentMs - start.ReceivedMs;

        if (shortest < ClockWindowMs)
            return false;

        var longest = receivedMs - start.SentMs;
        var elapsed = clientMs - start.ClientMs;
        peer.ClockStart = (clientMs, sentMs, receivedMs);

        return elapsed < shortest * 0.95 || elapsed > longest * 1.05;
    }

    private void Report(uint clientIndex, Peer peer, GuardFlags flags)
    {
        if (flags == peer.Reported)
            return;

        peer.Reported = flags;

        if (flags != GuardFlags.None)
            GuardReported?.Invoke(clientIndex, flags);
    }

    private void RefuseGuard(uint clientIndex, string reason)
    {
        Logging.Warning($"Client {clientIndex} failed the anti-cheat check: {reason}");
        RefuseProtocol(clientIndex, $"Anti-cheat check failed: {reason}.");
    }

    /// <summary>
    /// Tells the peer which version to expect, then closes it. The answer goes out first so a
    /// client that reads it can name the mismatch instead of retrying forever.
    /// </summary>
    private void RefuseProtocol(uint clientIndex, string error)
    {
        _peers.TryRemove(clientIndex, out _);
        SendPacketToClient(
            clientIndex,
            new S2C_Handshake { Version = Protocol.Version, Accepted = false, Error = error }
        );
        DisconnectClient(clientIndex);
    }

    public abstract void Stop();
    public abstract void Start();
}
