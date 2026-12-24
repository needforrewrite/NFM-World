// Browser race transport over WebRTC data channels; the page owns the peer (webrtc.js).

#if WEB_AUDIO
using System.Collections.Concurrent;
using System.Runtime.InteropServices.JavaScript;
using System.Runtime.Versioning;
using System.Text;
using NFMWorldLibrary;
using NFMWorldLibrary.Multiplayer;
using NFMWorldLibrary.Multiplayer.Packets.C2S;

namespace NFMWorld.Gameplay;

[SupportedOSPlatform("browser")]
public sealed partial class BrowserWebRtcClientTransport : BaseMultiplayerClientTransport
{
    private const string Module = "webrtc.js";

    // Ceilings so a stuck or hostile peer cannot grow managed memory without bound.
    private const int MaxMessageBytes = 16 * 1024 * 1024;
    private const int MaxQueuedBytes = 16 * 1024 * 1024;
    private const int MaxUnreliableQueuedBytes = 1024 * 1024;

    // How long one offer may wait for the lobby to relay it to the game master and back.
    // Each reconnect attempt sends a fresh offer, so a lost answer bounds one attempt only.
    private static readonly TimeSpan SignalingTimeout = TimeSpan.FromSeconds(20);

    private static int _nextId;
    private static readonly ConcurrentDictionary<int, BrowserWebRtcClientTransport> Active = new();

    private readonly int _id;
    private readonly IMultiplayerClientTransport _lobbyTransport;
    private readonly Guid _joinToken;
    private readonly uint _sessionId;
    private readonly Queue<byte[]> _reliableQueue = new();
    private readonly Queue<byte[]> _unreliableQueue = new();
    private readonly object _sendLock = new();
    private int _reliableBytes;
    private int _unreliableBytes;
    private volatile bool _stopping;
    private volatile bool _open;
    private volatile bool _peerClosed;
    private volatile bool _failSignaled;

    public BrowserWebRtcClientTransport(IMultiplayerClientTransport lobbyTransport, Guid joinToken, uint sessionId)
        : base(new TransportSecurity(lobbyTransport.IsSecured, joinToken))
    {
        _lobbyTransport = lobbyTransport;
        _joinToken = joinToken;
        _sessionId = sessionId;
        _id = Interlocked.Increment(ref _nextId);
        Active[_id] = this;
        _ = ConnectInitialAsync();
    }

    private async Task ConnectInitialAsync()
    {
        // TryConnectAsync sends the protocol handshake on Connected; a failed first dial
        // falls into the same reconnect loop a dropped ENet peer does.
        if (!await TryConnectAsync() && !_stopping)
            BeginReconnect();
    }

    protected override async Task<bool> ConnectAsync(CancellationToken ct)
    {
        if (_stopping)
            return false;

        _peerClosed = false;
        _failSignaled = false;
        _open = false;
        CloseNativeQuietly();
        ClearQueues();

        try
        {
            // The page creates the (non-trickle) offer; the answer is relayed back over the
            // lobby socket, so no signaling URL is ever exposed to the browser page. A fresh
            // request id per attempt keeps a late answer from an earlier attempt from being
            // mistaken for this one.
            var offerSdp = await CreateOfferNative(_id);

            if (string.IsNullOrEmpty(offerSdp)
                || Encoding.UTF8.GetByteCount(offerSdp)
                > BaseMultiplayerClientTransport
                .MaxWebRtcSdpBytes)
                throw new InvalidOperationException("The browser produced an unusable WebRTC offer.");

            var answer = await _lobbyTransport.SendWebRtcOfferAsync(
                new C2S_WebRtcOffer
                {
                    RequestId = Guid.NewGuid(),
                    SessionId = _sessionId,
                    JoinToken = _joinToken,
                    Sdp = offerSdp,
                },
                SignalingTimeout,
                ct
            );

            if (!string.IsNullOrEmpty(answer.Error))
                throw new InvalidOperationException($"Signaling failed: {answer.Error}");

            if (string.IsNullOrEmpty(answer.Sdp)
                || Encoding.UTF8.GetByteCount(answer.Sdp)
                > BaseMultiplayerClientTransport
                .MaxWebRtcSdpBytes)
                throw new InvalidOperationException("The signaling answer carried no usable SDP.");

            // Resolves once both channels are open; rejects naming the step that failed.
            await ApplyAnswerNative(_id, answer.Sdp);
        }
        catch (Exception ex)
        {
            Logging.Warning($"WebRTC race connection failed: {ex.Message}");

            return false;
        }

        // The channels closed again between the page reporting open and this continuation
        // running; report the attempt as failed so the reconnect loop drives the next one.
        if (_stopping || _peerClosed)
            return false;

        _open = true;
        Logging.Info("WebRTC race connection open");
        Flush();

        return true;
    }

    protected override void SendRawPacketToServer(ReadOnlySpan<byte> span, bool reliable)
    {
        if (_stopping || span.IsEmpty)
            return;

        var data = span.ToArray();
        var fail = false;

        lock (_sendLock)
        {
            if (reliable)
            {
                // Reliable overflow loses packets, so it must not drop silently: flag the
                // failure and fail the connection below, outside the lock.
                if (_reliableBytes + data.Length > MaxQueuedBytes)
                    fail = true;
                else
                {
                    _reliableQueue.Enqueue(data);
                    _reliableBytes += data.Length;
                }
            }
            else if (_unreliableBytes + data.Length > MaxUnreliableQueuedBytes)
            {
                // Unreliable overflow drops: fresher state supersedes the dropped packet.
            }
            else
            {
                _unreliableQueue.Enqueue(data);
                _unreliableBytes += data.Length;
            }
        }

        if (fail)
            FailConnection("reliable send queue overflow; the Game Master is not draining");
        else
            Flush();
    }

    // The queues are separate: unreliable state never waits behind a blocked reliable
    // head, and each queue flushes until its own backpressure signal stops it.
    private void Flush()
    {
        if (!_open || _stopping)
            return;

        FlushQueue(true);
        FlushQueue(false);
    }

    private void FlushQueue(bool reliable)
    {
        var queue = reliable ? _reliableQueue : _unreliableQueue;

        while (true)
        {
            byte[] data;

            lock (_sendLock)
            {
                if (queue.Count == 0)
                    return;
                data = queue.Peek();
            }

            int result;

            try
            {
                result = SendPacketNative(_id, reliable, data);
            }
            catch (Exception ex)
            {
                if (reliable)
                    FailConnection($"send to the Game Master failed: {ex.Message}");
                else
                    Logging.Warning($"WebRTC unreliable send failed: {ex.Message}");

                return;
            }

            // 0 = sent (or dropped in the page as stale unreliable), 1 = channel not open,
            // 2 = reliable backpressure. Unreliable stops nothing: a not-open head is
            // dropped stale rather than held. Reliable stops only its own queue.
            if (result == 0)
            {
                Dequeue(reliable);

                continue;
            }

            if (reliable)
                return;

            Dequeue(reliable);
        }
    }

    private void Dequeue(bool reliable)
    {
        lock (_sendLock)
        {
            var queue = reliable ? _reliableQueue : _unreliableQueue;
            var data = queue.Dequeue();

            if (reliable)
                _reliableBytes -= data.Length;
            else
                _unreliableBytes -= data.Length;
        }
    }

    private void ClearQueues()
    {
        lock (_sendLock)
        {
            _reliableQueue.Clear();
            _unreliableQueue.Clear();
            _reliableBytes = 0;
            _unreliableBytes = 0;
        }
    }

    // Fails the connection outside the send lock: drops queued packets, closes the native
    // peer, and when connected enters the normal reconnect loop - callers never keep
    // sending into a dead peer after a reliable loss. While still connecting, closing the
    // native peer rejects the pending connect and that path owns the retry.
    private void FailConnection(string reason)
    {
        if (_stopping || _failSignaled)
            return;

        _failSignaled = true;
        _peerClosed = true;
        _open = false;
        Logging.Warning($"WebRTC race connection failed: {reason}");
        ClearQueues();
        CloseNativeQuietly();

        if (State == ClientState.Connected)
        {
            State = ClientState.Disconnected;
            BeginReconnect();
        }
    }

    // The page callbacks, forwarded from the browser head: queue, flag the drop, resume.

    public static void DispatchMessage(int id, bool reliable, byte[] data)
    {
        if (!Active.TryGetValue(id, out var transport) || transport._stopping)
            return;

        if (data.Length == 0 || data.Length > MaxMessageBytes)
        {
            Logging.Warning($"Game Master sent an oversized WebRTC packet ({data.Length} bytes); dropping it.");

            return;
        }

        transport.ReceivePacket(data);
    }

    public static void DispatchClosed(int id, string error)
    {
        if (Active.TryGetValue(id, out var transport))
            transport.FailConnection(error);
    }

    public static void DispatchDrain(int id)
    {
        if (Active.TryGetValue(id, out var transport))
            transport.Flush();
    }

    public override void Stop()
    {
        _stopping = true;
        _open = false;
        Active.TryRemove(_id, out _);
        base.Stop();
        CloseNativeQuietly();

        ClearQueues();

        State = ClientState.Disconnected;
    }

    private void CloseNativeQuietly()
    {
        try
        {
            ClosePeerNative(_id);
        }
        catch (Exception ex)
        {
            Logging.Debug($"Closing the WebRTC peer failed: {ex.Message}");
        }
    }

    [JSImport("createOffer", Module)]
    private static partial Task<string> CreateOfferNative(int id);

    [JSImport("applyAnswer", Module)]
    private static partial Task ApplyAnswerNative(int id, string answerSdp);

    [JSImport("sendPacket", Module)]
    private static partial int SendPacketNative(int id, bool reliable, byte[] data);

    [JSImport("closePeer", Module)]
    private static partial void ClosePeerNative(int id);
}
#endif
