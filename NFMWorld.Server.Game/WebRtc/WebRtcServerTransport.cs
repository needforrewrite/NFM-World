using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using Maxine.DataChannel;

namespace NFMWorldLibrary.Multiplayer;

public enum WebRtcOfferStatus
{
    Success,
    Disabled,
    InvalidToken,
    TooManyPeers,
    TokenAlreadyConnected,
    InvalidOffer,
    TimedOut,
    NativeFailure,
}

public readonly record struct WebRtcOfferResult(WebRtcOfferStatus Status, string? AnswerSdp);

// Server transport for browser racers over WebRTC data channels, implementing the same
// IMultiplayerServerTransport contract (and the same handshake/opcode handling, via
// BaseMultiplayerServerTransport) as the ENet transport. The browser creates two data
// channels, "reliable" (ordered, reliable) and "unreliable" (unordered, maxRetransmits=0);
// reliable packets go to the first, unreliable packets to the second. The connection is
// only reported connected once both channels are open; packets arriving earlier are queued
// (bounded) and flushed in arrival order.
//
// Signaling is non-trickle: the browser POSTs one offer SDP with complete ICE candidates,
// this transport answers and waits for its own ICE gathering to complete so the returned
// answer SDP also embeds complete candidates.
//
// Test seam: the join-token validator is injected, never hard-wired to the orchestrator.
// Production (Program.cs) passes RaceOrchestrator.IsJoinTokenValid, which is mandatory
// there; a loopback harness can construct this transport directly with its own validator
// and drive AcceptOfferAsync plus the IMultiplayerServerTransport events without booting
// the archive, lobby or a full GM. The validator runs before any peer is allocated, and
// the token is never logged.
public sealed class WebRtcServerTransport : BaseMultiplayerServerTransport, IDisposable
{
    internal const string ReliableLabel = "reliable";
    internal const string UnreliableLabel = "unreliable";
    private const int MaxMessageBytes = 1 * 1024 * 1024;
    private const int MaxQueuedMessages = 64;
    private const int MaxQueuedBytes = 1 * 1024 * 1024;
    private const uint FirstIndex = 1_000_000;
    private static readonly object NativeLoadGate = new();
    private static string? _nativePath;
    private static nint _nativeHandle;

    private readonly WebRtcOptions _options;
    private readonly int _maxPeers;
    private readonly int _maxPeersPerToken;
    private readonly TimeSpan _signalingTimeout;
    private readonly TimeSpan _connectTimeout;
    private Func<Guid, bool> _validateJoinToken;
    private readonly ConcurrentDictionary<uint, WebRtcPeer> _peers = new();
    private readonly object _gate = new();
    private readonly Dictionary<Guid, HashSet<uint>> _byToken = new();
    private bool _stopped;
    private uint _nextIndex = FirstIndex - 1;

    public override event EventHandler<uint>? ClientConnecting;
    public override event EventHandler<uint>? ClientConnected;
    public override event EventHandler<uint>? ClientDisconnected;

    public override IReadOnlyCollection<uint> Connections => _peers.Keys.ToArray();

    public WebRtcServerTransport(WebRtcOptions options, Func<Guid, bool>? validateJoinToken = null)
    {
        ArgumentNullException.ThrowIfNull(options);
        _options = options;
        _maxPeers = Math.Clamp(options.MaxPeers, 1, 4096);
        _maxPeersPerToken = Math.Clamp(options.MaxPeersPerToken, 1, 8);
        _signalingTimeout = TimeSpan.FromSeconds(Math.Clamp(options.SignalingTimeoutSeconds, 1, 60));
        _connectTimeout = TimeSpan.FromSeconds(Math.Clamp(options.ConnectTimeoutSeconds, 5, 300));
        // Fail closed until the host installs the real (orchestrator) validator.
        _validateJoinToken = validateJoinToken ?? (_ => false);
    }

    // Installs the production join-token validator. Until this is called every offer is
    // rejected as an invalid token, so a transport can never accept signaling unvalidated.
    public void SetJoinTokenValidator(Func<Guid, bool> validateJoinToken)
    {
        ArgumentNullException.ThrowIfNull(validateJoinToken);
        Volatile.Write(ref _validateJoinToken, validateJoinToken);
    }

    // Probes the native libdatachannel 0.25.0 library (explicit GM_WEBRTC_NATIVE_PATH if
    // configured, else the platform loader search beside the executable / on the library
    // path) and verifies a real peer connection can be created and disposed. Returns null
    // with a human-readable reason when the native library is not installed; callers log
    // the reason and continue with ENet only. Nothing native is touched before this call,
    // so a GM with WebRTC disabled never depends on the library being present.
    public static WebRtcServerTransport? TryCreate(WebRtcOptions options, out string? error)
        => TryCreate(options, null, out error);

    public static WebRtcServerTransport? TryCreate(WebRtcOptions options, Func<Guid, bool>? validateJoinToken, out string? error)
    {
        ArgumentNullException.ThrowIfNull(options);
        error = null;

        try
        {
            if (!string.IsNullOrWhiteSpace(options.NativePath))
            {
                if (!File.Exists(options.NativePath))
                {
                    error = $"GM_WEBRTC_NATIVE_PATH does not exist: {options.NativePath}";

                    return null;
                }

                lock (NativeLoadGate)
                {
                    var path = Path.GetFullPath(options.NativePath);

                    if (_nativeHandle != 0 && _nativePath != path)
                        throw new InvalidOperationException("libdatachannel is already configured with a different native path.");

                    if (_nativeHandle == 0)
                    {
                        var handle = NativeLibrary.Load(path);

                        try
                        {
                            NativeLibrary.SetDllImportResolver(
                                typeof(DataChannelRuntime).Assembly,
                                (name, _, _) => name == "datachannel" ? handle : 0
                            );
                        }
                        catch
                        {
                            NativeLibrary.Free(handle);

                            throw;
                        }

                        _nativePath = path;
                        _nativeHandle = handle;
                    }
                }
            }

            DataChannelRuntime.Initialize(RtcLogLevel.Warning, (level, message) =>
                Logging.Warning($"[WebRTC][{level}] {message}"));

            if (!DataChannelRuntime.Preload())
            {
                error = "libdatachannel preload failed (rtcPreload returned false)";

                return null;
            }

            using (var probe = new PeerConnection(options.ToPeerConnectionOptions()))
            {
                _ = probe.Id;
            }
        }
        catch (Exception ex) when (ex is DllNotFoundException or BadImageFormatException
                                   or EntryPointNotFoundException or DataChannelException
                                   or InvalidOperationException or IOException)
        {
            error =
                $"libdatachannel {DataChannelRuntime.NativeVersion} native library unavailable ({ex.GetType().Name}: {ex.Message}). "
                + "Install datachannel.dll/libdatachannel.so (or libdatachannel 0.25.0) beside the executable, "
                + "on the system library path, or set GM_WEBRTC_NATIVE_PATH to it.";

            return null;
        }

        return new WebRtcServerTransport(options, validateJoinToken);
    }

    // Validates the join token, enforces the global and per-token peer caps, then allocates
    // exactly one peer and answers the SDP offer. A reconnect with the same token displaces
    // the oldest still-pending (not fully connected) peer for that token; a token that is
    // already fully connected is rejected, so pending peers stay bounded by construction.
    public async Task<WebRtcOfferResult> AcceptOfferAsync(Guid joinToken, string offerSdp, CancellationToken ct = default)
    {
        if (joinToken == Guid.Empty
            || string.IsNullOrWhiteSpace(offerSdp)
            || offerSdp.Length > WebRtcOptions.MaxRequestBytes
            || !offerSdp.TrimStart().StartsWith("v=", StringComparison.Ordinal))
            return new WebRtcOfferResult(WebRtcOfferStatus.InvalidOffer, null);

        bool tokenValid;

        try
        {
            tokenValid = Volatile.Read(ref _validateJoinToken)(joinToken);
        }
        catch (Exception ex)
        {
            Logging.Warning($"[WebRTC] Join-token validation threw for a signaling attempt: {ex.Message}");
            tokenValid = false;
        }

        if (!tokenValid)
            return new WebRtcOfferResult(WebRtcOfferStatus.InvalidToken, null);

        WebRtcPeer? displaced = null;
        WebRtcPeer peer;

        lock (_gate)
        {
            if (_stopped)
                return new WebRtcOfferResult(WebRtcOfferStatus.Disabled, null);
            if (_peers.Count >= _maxPeers)
                return new WebRtcOfferResult(WebRtcOfferStatus.TooManyPeers, null);

            if (_byToken.TryGetValue(joinToken, out var tokenPeers) && tokenPeers.Count >= _maxPeersPerToken)
            {
                foreach (var existingIndex in tokenPeers)
                {
                    if (_peers.TryGetValue(existingIndex, out var existing)
                        && !existing.FullyConnected
                        && (displaced is null || existing.Index < displaced.Index))
                        displaced = existing;
                }

                if (displaced is null)
                    return new WebRtcOfferResult(WebRtcOfferStatus.TokenAlreadyConnected, null);
                RemoveLocked(displaced);
            }

            peer = new WebRtcPeer(this, Interlocked.Increment(ref _nextIndex), joinToken);
            _peers[peer.Index] = peer;

            if (!_byToken.TryGetValue(joinToken, out var set))
            {
                set = new HashSet<uint>();
                _byToken[joinToken] = set;
            }

            set.Add(peer.Index);
        }

        displaced?.Teardown("replaced-by-reconnect");
        ClientConnecting?.Invoke(this, peer.Index);
        Logging.Info($"[WebRTC] Peer {peer.Index} allocated from signaling (pending={_peers.Count}).");

        PeerConnection pc;

        try
        {
            pc = new PeerConnection(_options.ToPeerConnectionOptions());
        }
        catch (Exception ex) when (ex is DllNotFoundException or BadImageFormatException
                                   or EntryPointNotFoundException or DataChannelException or InvalidOperationException)
        {
            Logging.Error($"[WebRTC] Peer {peer.Index} could not create a native peer connection: {ex}");
            peer.Teardown("native-create-failed");

            return new WebRtcOfferResult(WebRtcOfferStatus.NativeFailure, null);
        }

        peer.Attach(pc);
        peer.StartConnectDeadline(_connectTimeout);

        try
        {
            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeoutCts.CancelAfter(_signalingTimeout);
            var answer = await pc.SetRemoteDescriptionAndCreateAnswerAsync(
                new SessionDescription(offerSdp, SessionDescription.Offer),
                timeoutCts.Token
            ).ConfigureAwait(false);

            // Non-trickle: hold the HTTP response until gathering is complete so the answer
            // SDP embeds this side's candidates too.
            while (pc.GatheringState != IceGatheringState.Complete)
            {
                if (peer.IsDead)
                    return new WebRtcOfferResult(WebRtcOfferStatus.InvalidOffer, null);
                await Task.Delay(20, timeoutCts.Token).ConfigureAwait(false);
            }

            var answerSdp = pc.GetLocalDescription()?.Sdp ?? answer.Sdp;

            if (string.IsNullOrEmpty(answerSdp) || !answerSdp.Contains("a=candidate", StringComparison.Ordinal))
            {
                peer.Teardown("no-local-candidates");

                return new WebRtcOfferResult(WebRtcOfferStatus.TimedOut, null);
            }

            return new WebRtcOfferResult(WebRtcOfferStatus.Success, answerSdp);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            peer.Teardown("signaling-cancelled");

            throw;
        }
        catch (OperationCanceledException)
        {
            peer.Teardown("signaling-timeout");

            return new WebRtcOfferResult(WebRtcOfferStatus.TimedOut, null);
        }
        catch (Exception ex) when (ex is DataChannelException or InvalidOperationException or ArgumentException)
        {
            Logging.Warning($"[WebRTC] Peer {peer.Index} rejected the remote offer: {ex.Message}");
            peer.Teardown("invalid-offer");

            return new WebRtcOfferResult(WebRtcOfferStatus.InvalidOffer, null);
        }
    }

    public override void SendRawPacketToClients(ReadOnlySpan<uint> clientIndices, ReadOnlySpan<byte> span, bool reliable)
    {
        foreach (var clientIndex in clientIndices)
        {
            if (_peers.TryGetValue(clientIndex, out var peer))
                peer.Send(span, reliable);
        }
    }

    public override void DisconnectClient(uint clientIndex)
    {
        if (_peers.TryGetValue(clientIndex, out var peer))
            peer.Teardown("disconnect-requested");
    }

    public override void Start()
    {
    }

    public override void Stop()
    {
        WebRtcPeer[] peers;

        lock (_gate)
        {
            _stopped = true;
            peers = _peers.Values.ToArray();
        }

        foreach (var peer in peers)
            peer.Teardown("transport-stop");
    }

    public void Dispose() => Stop();

    internal void DeliverPacket(uint clientIndex, ReadOnlyMemory<byte> message)
    {
        try
        {
            ReceivePacket(clientIndex, message);
        }
        catch (Exception ex)
        {
            Logging.Error($"[WebRTC] Error receiving a packet from peer {clientIndex}: {ex}");
        }
    }

    internal void ForgetPeer(uint clientIndex) => ForgetConnection(clientIndex);

    internal void RaiseConnected(uint clientIndex) => ClientConnected?.Invoke(this, clientIndex);

    internal void RaiseDisconnected(uint clientIndex) => ClientDisconnected?.Invoke(this, clientIndex);

    private void OnPeerTeardown(WebRtcPeer peer)
    {
        lock (_gate)
        {
            RemoveLocked(peer);
        }
    }

    private void RemoveLocked(WebRtcPeer peer)
    {
        _peers.TryRemove(peer.Index, out _);

        if (_byToken.TryGetValue(peer.Token, out var set))
        {
            set.Remove(peer.Index);
            if (set.Count == 0)
                _byToken.Remove(peer.Token);
        }
    }

    private enum ChannelKind
    {
        Reliable,
        Unreliable,
    }

    private sealed class WebRtcPeer
    {
        private readonly WebRtcServerTransport _owner;
        private readonly object _gate = new();
        private readonly Queue<ReadOnlyMemory<byte>> _pending = new();
        private PeerConnection? _pc;
        private DataChannel? _reliable;
        private DataChannel? _unreliable;
        private bool _reliableOpen;
        private bool _unreliableOpen;
        private bool _connected;

        // Set while the pre-connect queue is being delivered; later messages queue behind it.
        private bool _draining;
        private int _pendingBytes;
        private int _dead;
        private int _teardownQueued;
        private int _disconnectFired;
        private int _sendWarned;
        private int _textWarned;
        private CancellationTokenSource? _lifetimeCts;

        internal WebRtcPeer(WebRtcServerTransport owner, uint index, Guid token)
        {
            _owner = owner;
            Index = index;
            Token = token;
        }

        internal uint Index { get; }
        internal Guid Token { get; }
        internal bool IsDead => Volatile.Read(ref _dead) != 0;

        internal bool FullyConnected
        {
            get
            {
                lock (_gate)
                {
                    return _connected;
                }
            }
        }

        internal void Attach(PeerConnection pc)
        {
            _pc = pc;
            pc.DataChannelReceived += OnDataChannelReceived;
            pc.StateChanged += (_, e) =>
            {
                if (e.Current is PeerConnectionState.Failed or PeerConnectionState.Closed)
                    Teardown($"peer-{e.Current}");
            };
            pc.IceStateChanged += (_, e) =>
            {
                if (e.Current == IceState.Failed)
                    Teardown("ice-failed");
            };
        }

        internal void StartConnectDeadline(TimeSpan timeout)
        {
            _lifetimeCts = new CancellationTokenSource();
            var token = _lifetimeCts.Token;
            _ = Task.Run(async () =>
                {
                    try
                    {
                        await Task.Delay(timeout, token).ConfigureAwait(false);
                        Teardown("connect-timeout");
                    }
                    catch (OperationCanceledException)
                    {
                    }
                }
            );
        }

        internal void Send(ReadOnlySpan<byte> span, bool reliable)
        {
            if (IsDead)
                return;
            DataChannel? channel;

            lock (_gate)
            {
                channel = reliable ? _reliable : _unreliable;
            }

            if (channel is null || channel.IsDisposed)
                return;
            bool sent;

            try
            {
                var bufferedLimit = reliable ? 1024 * 1024 : 256 * 1024;

                if (channel.BufferedAmount >= bufferedLimit)
                {
                    if (reliable)
                        TeardownLater("reliable-send-overflow");

                    return;
                }

                sent = channel.TrySend(span);
            }
            catch (Exception ex)
            {
                WarnOnce(ref _sendWarned, $"send failed: {ex.Message}");
                TeardownLater("send-failed");

                return;
            }

            if (!sent && reliable)
                TeardownLater("reliable-send-failed");
        }

        // Senders can hold game-master locks that this peer's message callback is waiting on,
        // and native deletion blocks until that callback returns, so a send never tears down inline.
        private void TeardownLater(string reason)
        {
            if (IsDead || Interlocked.Exchange(ref _teardownQueued, 1) != 0)
                return;

            ThreadPool.QueueUserWorkItem(static state => state.Peer.Teardown(state.Reason), (Peer: this, Reason: reason), false);
        }

        internal void Teardown(string reason)
        {
            if (Interlocked.Exchange(ref _dead, 1) != 0)
                return;

            try
            {
                _lifetimeCts?.Cancel();
            }
            catch (ObjectDisposedException)
            {
            }

            DataChannel? reliable;
            DataChannel? unreliable;

            lock (_gate)
            {
                reliable = _reliable;
                unreliable = _unreliable;
            }

            DisposeQuietly(reliable);
            DisposeQuietly(unreliable);
            DisposeQuietly(_pc);
            _owner.OnPeerTeardown(this);
            _owner.ForgetPeer(Index);
            if (Interlocked.Exchange(ref _disconnectFired, 1) == 0)
                _owner.RaiseDisconnected(Index);
            Logging.Info($"[WebRTC] Peer {Index} torn down ({reason}).");
        }

        private void OnDataChannelReceived(object? sender, DataChannelEventArgs e)
        {
            var channel = e.Channel;
            ChannelKind kind = ChannelKind.Reliable;
            var duplicate = false;
            var unknown = false;

            lock (_gate)
            {
                if (IsDead)
                {
                    unknown = true;
                }
                else if (channel.Label == ReliableLabel)
                {
                    kind = ChannelKind.Reliable;
                    duplicate = _reliable is not null;
                    _reliable ??= channel;
                }
                else if (channel.Label == UnreliableLabel)
                {
                    kind = ChannelKind.Unreliable;
                    duplicate = _unreliable is not null;
                    _unreliable ??= channel;
                }
                else
                {
                    kind = ChannelKind.Reliable;
                    unknown = true;
                }
            }

            if (unknown || duplicate)
            {
                Logging
                    .Warning(
                        $"[WebRTC] Peer {Index} {(unknown ? "offered an unexpected" : "duplicated a")} data channel '{channel.Label}'; closing it."
                    );
                DisposeQuietly(channel);

                return;
            }

            channel.Opened += (_, _) => OnChannelOpened(kind);
            channel.Closed += (_, _) => Teardown($"channel-{kind}-closed");
            channel.Error += (_, _) => Teardown($"channel-{kind}-error");
            channel.MessageReceived += (_, m) => OnMessage(m.Message);
        }

        private void OnChannelOpened(ChannelKind kind)
        {
            bool becameConnected;

            lock (_gate)
            {
                if (kind == ChannelKind.Reliable)
                    _reliableOpen = true;
                else
                    _unreliableOpen = true;
                becameConnected = _reliableOpen && _unreliableOpen && !_connected;

                if (becameConnected)
                {
                    _connected = true;
                    _draining = true;
                }
            }

            if (!becameConnected || IsDead)
                return;

            try
            {
                _lifetimeCts?.Cancel();
            }
            catch (ObjectDisposedException)
            {
            }

            _owner.RaiseConnected(Index);

            // Delivered outside _gate: the handlers take game-master locks whose holders may be
            // sending to this peer, and Send takes _gate.
            while (true)
            {
                ReadOnlyMemory<byte> next;

                lock (_gate)
                {
                    if (IsDead || _pending.Count == 0)
                    {
                        _draining = false;

                        return;
                    }

                    next = _pending.Dequeue();
                    _pendingBytes -= next.Length;
                }

                _owner.DeliverPacket(Index, next);
            }
        }

        private void OnMessage(DataChannelMessage message)
        {
            if (IsDead)
                return;

            if (message.IsText)
            {
                WarnOnce(ref _textWarned, "sent a text message; the race protocol is binary, ignoring it");

                return;
            }

            var data = message.Data;

            if (data.Length > MaxMessageBytes)
            {
                Logging.Warning($"[WebRTC] Peer {Index} sent an oversize message ({data.Length} bytes); tearing the peer down.");
                Teardown("oversize-message");

                return;
            }

            var overflow = false;
            var deliver = false;

            lock (_gate)
            {
                if (IsDead)
                    return;

                if (_connected && !_draining)
                {
                    deliver = true;
                }
                else if (_pending.Count >= MaxQueuedMessages || _pendingBytes + data.Length > MaxQueuedBytes)
                {
                    overflow = true;
                }
                else
                {
                    // The wrapper copies every message into its own array, so it can be kept as is.
                    _pending.Enqueue(data);
                    _pendingBytes += data.Length;
                }
            }

            if (deliver)
            {
                _owner.DeliverPacket(Index, data);

                return;
            }

            if (overflow)
            {
                Logging.Warning($"[WebRTC] Peer {Index} exceeded the pre-connect message queue; tearing the peer down.");
                Teardown("pre-connect-overflow");
            }
        }

        private void WarnOnce(ref int flag, string message)
        {
            if (Interlocked.Exchange(ref flag, 1) == 0)
                Logging.Warning($"[WebRTC] Peer {Index}: {message}.");
        }

        private void DisposeQuietly(DataChannel? channel)
        {
            try
            {
                channel?.Dispose();
            }
            catch (Exception ex)
            {
                Logging.Warning($"[WebRTC] Peer {Index} channel disposal failed: {ex.Message}");
            }
        }

        private void DisposeQuietly(PeerConnection? pc)
        {
            try
            {
                pc?.Dispose();
            }
            catch (Exception ex)
            {
                Logging.Warning($"[WebRTC] Peer {Index} disposal failed: {ex.Message}");
            }
        }
    }
}
