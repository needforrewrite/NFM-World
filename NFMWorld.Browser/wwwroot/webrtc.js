// The browser race connection to a Game Master over WebRTC: this module owns the peer
// ('reliable' ordered, 'unreliable' unordered maxRetransmits=0). createOffer builds a
// complete non-trickle offer; the managed side relays it to the game master over the lobby
// socket (never a URL from this page) and hands the answer to applyAnswer, which applies it
// and resolves once both channels are open. Packets and drops go back through the handlers
// main.js wired up.

const peers = new Map();
let handlers = null;

export function setHandlers(h) {
    handlers = h;
}

// Every step is bounded, so a stuck gather or channel open rejects. The signaling wait
// itself is bounded on the managed side, where the lobby relay lives.
const GATHER_TIMEOUT_MS = 10000;
const OPEN_TIMEOUT_MS = 20000;
const MAX_MESSAGE_BYTES = 16 * 1024 * 1024;
// The lobby socket caps a whole packet at 64 KiB, so SDP is bounded well under that in
// UTF-8 bytes (not characters), matching the managed transport and the lobby.
const MAX_SDP_BYTES = 48 * 1024;
const utf8Encoder = new TextEncoder();

function sdpByteLength(sdp) {
    return utf8Encoder.encode(sdp).byteLength;
}

// Reliable sends past the high-water mark stay in the managed queue (resumed on
// bufferedamountlow); unreliable past its mark is dropped as stale.
const RELIABLE_HIGH_WATER_BYTES = 1024 * 1024;
const UNRELIABLE_HIGH_WATER_BYTES = 256 * 1024;
const DRAIN_THRESHOLD_BYTES = 256 * 1024;

function withTimeout(promise, ms, label) {
    return Promise.race([
        promise,
        new Promise((_, reject) => setTimeout(
            () => reject(new Error(`${label} timed out after ${ms} ms`)), ms)),
    ]);
}

function waitForIceComplete(pc) {
    if (pc.iceGatheringState === 'complete') return Promise.resolve();
    return new Promise(resolve => {
        pc.addEventListener('icegatheringstatechange', () => {
            if (pc.iceGatheringState === 'complete') resolve();
        });
    });
}

export async function createOffer(id) {
    // A reconnect replaces the previous attempt for this id wholesale.
    closePeer(id);

    if (typeof RTCPeerConnection === 'undefined') {
        throw new Error('WebRTC is not available in this browser');
    }

    const pc = new RTCPeerConnection();
    const reliable = pc.createDataChannel('reliable', { ordered: true });
    const unreliable = pc.createDataChannel('unreliable', { ordered: false, maxRetransmits: 0 });
    const peer = { pc, reliable, unreliable, closed: false, opened: false, abort: null };
    peers.set(id, peer);

    let openResolve;
    let openReject;
    const bothOpen = new Promise((resolve, reject) => { openResolve = resolve; openReject = reject; });
    // The rejection is consumed by the race below; this only keeps a failure that lands
    // before that race is reached from logging as an unhandled rejection.
    bothOpen.catch(() => {});
    peer.bothOpen = bothOpen;
    peer.abort = error => openReject(error);

    // One funnel for every way this peer can die. Before applyAnswer resolves it only
    // rejects the pending open; afterwards it also tells the game the connection is gone.
    const fail = error => {
        if (peer.closed) return;
        peer.closed = true;
        const err = error instanceof Error ? error : new Error(String(error));
        openReject(err);
        if (peers.get(id) === peer) peers.delete(id);
        try { pc.close(); } catch { /* already closed */ }
        if (peer.opened) handlers?.onClosed(id, err.message);
    };

    let reliableOpen = reliable.readyState === 'open';
    let unreliableOpen = unreliable.readyState === 'open';
    const checkOpen = () => { if (reliableOpen && unreliableOpen) openResolve(); };

    const wire = (channel, isReliable, markOpen) => {
        channel.binaryType = 'arraybuffer';
        channel.bufferedAmountLowThreshold = DRAIN_THRESHOLD_BYTES;
        channel.onopen = () => { markOpen(); checkOpen(); };
        channel.onmessage = event => {
            if (peer.closed) return;
            const data = event.data instanceof ArrayBuffer ? new Uint8Array(event.data) : null;
            if (!data || data.byteLength === 0 || data.byteLength > MAX_MESSAGE_BYTES) return;
            handlers?.onMessage(id, isReliable, data);
        };
        channel.onclose = () => fail(new Error('WebRTC data channel closed'));
        channel.onerror = () => fail(new Error('WebRTC data channel error'));
        channel.onbufferedamountlow = () => handlers?.onDrain(id);
    };
    wire(reliable, true, () => { reliableOpen = true; });
    wire(unreliable, false, () => { unreliableOpen = true; });

    pc.oniceconnectionstatechange = () => {
        if (pc.iceConnectionState === 'failed' || pc.iceConnectionState === 'closed') {
            fail(new Error(`ICE connection ${pc.iceConnectionState}`));
        }
    };
    pc.onconnectionstatechange = () => {
        if (pc.connectionState === 'failed' || pc.connectionState === 'closed') {
            fail(new Error(`peer connection ${pc.connectionState}`));
        }
    };

    try {
        await pc.setLocalDescription(await pc.createOffer());
        await withTimeout(waitForIceComplete(pc), GATHER_TIMEOUT_MS, 'ICE gathering');

        const offer = pc.localDescription?.sdp;
        if (!offer || sdpByteLength(offer) > MAX_SDP_BYTES) throw new Error('WebRTC offer has no usable SDP');
        // The peer may have died (or been replaced) while gathering: never hand back an
        // offer whose channels will never open.
        if (peer.closed) throw new Error('WebRTC peer closed while gathering ICE');

        return offer;
    } catch (e) {
        // Our own step failed rather than the peer dying on its own: clean up the same way
        // fail() does, but never report a disconnect for a connection that never opened.
        if (!peer.closed) {
            peer.closed = true;
            if (peers.get(id) === peer) peers.delete(id);
            try { pc.close(); } catch { /* already closed */ }
            openReject(e);
        }
        throw e;
    }

}

export async function applyAnswer(id, answerSdp) {
    const peer = peers.get(id);
    if (!peer || peer.closed) throw new Error('WebRTC peer is not awaiting an answer');
    if (typeof answerSdp !== 'string' || !answerSdp || sdpByteLength(answerSdp) > MAX_SDP_BYTES) {
        throw new Error('signaling answer has no usable SDP');
    }

    try {
        await peer.pc.setRemoteDescription({ type: 'answer', sdp: answerSdp });
        await withTimeout(peer.bothOpen, OPEN_TIMEOUT_MS, 'data channels opening');
    } catch (e) {
        // Same cleanup as a failed step in createOffer, and likewise never a disconnect
        // report for a connection that never opened.
        if (!peer.closed) {
            peer.closed = true;
            if (peers.get(id) === peer) peers.delete(id);
            try { peer.pc.close(); } catch { /* already closed */ }
            peer.abort?.(e);
        }
        throw e;
    }

    peer.opened = true;
}

// 0 = sent (or dropped here as stale unreliable), 1 = channel not open, 2 = reliable
// backpressure: the caller keeps the packet queued and the bufferedamountlow handler
// resumes it.
export function sendPacket(id, reliable, bytes) {
    const peer = peers.get(id);
    if (!peer || peer.closed) return 1;

    const channel = reliable ? peer.reliable : peer.unreliable;
    if (channel.readyState !== 'open') return 1;

    if (reliable) {
        if (channel.bufferedAmount >= RELIABLE_HIGH_WATER_BYTES) return 2;
    } else if (channel.bufferedAmount >= UNRELIABLE_HIGH_WATER_BYTES) {
        return 0;
    }

    try {
        channel.send(bytes);
    } catch {
        return 1;
    }
    return 0;
}

export function closePeer(id) {
    const peer = peers.get(id);
    if (!peer) return;
    peers.delete(id);
    peer.closed = true;
    // Unblock a connect call still waiting on this peer; its steps then fail promptly
    // instead of running out their timeouts against a closed connection.
    peer.abort?.(new Error('WebRTC connection closed'));
    try { peer.reliable.close(); } catch { /* already closed */ }
    try { peer.unreliable.close(); } catch { /* already closed */ }
    try { peer.pc.close(); } catch { /* already closed */ }
}
