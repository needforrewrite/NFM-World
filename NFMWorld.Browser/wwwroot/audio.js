// Web Audio output for the game's decoded PCM.
//
// FAudio has no wasm build, so the game's clips and music play through AudioBufferSourceNodes.
// The decoded samples arrive as 16-bit PCM and are converted here; everything about how a sound is
// produced (decoding, tempo stretching, looping decisions) stays in managed code, which is why
// this file is only buffers and nodes.

let ctx = null;

// Browsers refuse to start an AudioContext outside a user gesture. The game boots before any
// interaction, so the context is created lazily and resumed on the first input event.
function context() {
    if (ctx) return ctx;
    const Ctor = globalThis.AudioContext || globalThis.webkitAudioContext;
    if (!Ctor) return null;
    ctx = new Ctor();
    const resume = () => { if (ctx.state !== 'running') ctx.resume(); };
    for (const e of ['pointerdown', 'keydown', 'touchstart']) {
        globalThis.addEventListener(e, resume, { passive: true });
    }
    return ctx;
}

// Fade lengths. The out-fade matches the desktop backend's 100 ms voice fade
// (FaudioEngine.FadeMilliseconds), measured against clicks there; the in-fade only has to cover
// the first sample's step, and a longer one would soften percussive attacks.
const FADE_IN_SECONDS = 0.01;
const FADE_OUT_SECONDS = 0.1;

const buffers = new Map();
const sources = new Map();
let nextId = 1;

export function audioAvailable() {
    return context() !== null;
}

export function createBuffer(pcm, sampleRate, channels) {
    const c = context();
    if (!c || !pcm || !pcm.length) return 0;

    const frames = Math.floor(pcm.length / (2 * channels));
    const buffer = c.createBuffer(channels, frames, sampleRate);
    for (let ch = 0; ch < channels; ch++) {
        const out = buffer.getChannelData(ch);
        // Interleaved little-endian int16 to per-channel floats.
        for (let i = 0; i < frames; i++) {
            const o = (i * channels + ch) * 2;
            const v = (pcm[o] | (pcm[o + 1] << 8)) << 16 >> 16;
            out[i] = v / 32768;
        }
    }

    const id = nextId++;
    buffers.set(id, buffer);
    return id;
}

// Ogg Vorbis and Opus have no managed decoder in the wasm build (libsndfile is desktop-only), so
// those files are decoded by the page itself and the result kept as an ordinary buffer handle.
export async function decodeAudio(bytes) {
    const c = context();
    if (!c || !bytes || !bytes.length) return 0;
    try {
        // decodeAudioData detaches the input, so hand it a copy of the marshalled array.
        const buffer = await c.decodeAudioData(bytes.slice().buffer);
        const id = nextId++;
        buffers.set(id, buffer);
        return id;
    } catch {
        return 0;
    }
}

export function decodedSampleRate(id) { return buffers.get(id)?.sampleRate ?? 0; }
export function decodedChannels(id) { return buffers.get(id)?.numberOfChannels ?? 0; }
export function bufferDuration(id) { return buffers.get(id)?.duration ?? 0; }
export function decodedFloatFrames(id, startFrame, frameCount) {
    const buffer = buffers.get(id);
    if (!buffer || startFrame >= buffer.length) return new Uint8Array(0);

    const count = Math.min(frameCount, buffer.length - startFrame);
    const channels = buffer.numberOfChannels;
    const out = new Float32Array(count * channels);
    for (let ch = 0; ch < channels; ch++) {
        const samples = buffer.getChannelData(ch);
        for (let i = 0; i < count; i++)
            out[i * channels + ch] = samples[startFrame + i];
    }
    return new Uint8Array(out.buffer);
}

export function decodedPcm16(id) {
    const buffer = buffers.get(id);
    if (!buffer || buffer.numberOfChannels > 2) return new Uint8Array(0);
    const channels = buffer.numberOfChannels;
    const out = new Uint8Array(buffer.length * channels * 2);
    const view = new DataView(out.buffer);
    for (let ch = 0; ch < channels; ch++) {
        const samples = buffer.getChannelData(ch);
        for (let i = 0; i < buffer.length; i++)
            view.setInt16((i * channels + ch) * 2, Math.max(-1, Math.min(1, samples[i])) * 32767, true);
    }
    return out;
}

export function startBuffer(buffer, volume, rate, loop) {
    return startBufferAt(buffer, volume, rate, loop, 0);
}

export function startBufferAt(buffer, volume, rate, loop, offset, loopStart = 0, loopEnd = 0) {
    const c = context();
    const b = buffers.get(buffer);
    if (!c || !b) return 0;

    const node = c.createBufferSource();
    node.buffer = b;
    node.loop = !!loop;
    // Music loops and sound effects do not, which is how stopAll tells them apart.
    node.looping = !!loop;
    if (loop) {
        // A looping track that should already be partway through starts at that point instead of
        // from the beginning, which is what makes a late-started track feel continuous.
        node.loopStart = loopStart >= 0 && loopStart < b.duration ? loopStart : 0;
        node.loopEnd = loopEnd > node.loopStart && loopEnd <= b.duration ? loopEnd : b.duration;
        offset = wrapLoopPosition(offset, node.loopEnd, node.loopStart);
    }
    node.playbackRate.value = rate > 0 ? rate : 1;
    node.playbackOffset = loop ? offset : 0;
    node.playbackTime = c.currentTime;
    // The gain goes up with the source rather than on the first setSourceVolume: a track would
    // otherwise play its first moment at full volume whatever it was started with. It ramps up
    // from silence for the same reason - a first sample (or seek offset) mid-waveform otherwise
    // steps straight to that value and clicks.
    node.userVolume = Math.max(0, volume);
    node.connect(c.destination);
    const gain = gainOf(node).gain;
    const now = c.currentTime;
    gain.cancelScheduledValues?.(now);
    gain.setValueAtTime?.(0, now);
    gain.linearRampToValueAtTime?.(node.userVolume, now + FADE_IN_SECONDS);

    const id = nextId++;
    node.onended = () => {
        sources.delete(id);
        disconnectSource(node);
    };
    sources.set(id, node);
    node.start(0, node.playbackOffset);
    return id;
}

export function stopSource(id) {
    const node = sources.get(id);
    if (!node) return;
    sources.delete(id);
    // Fade out before stopping: cutting a source at an arbitrary sample value clicks, and
    // disconnecting here would cut the fade itself off, so the node stays connected until
    // onended fires at the end of the ramp.
    rampGain(node, 0, FADE_OUT_SECONDS);
    try { node.stop(node.context.currentTime + FADE_OUT_SECONDS); }
    catch { disconnectSource(node); }
}

function disconnectSource(node) {
    node.disconnect();
    node.gain?.disconnect();
    node.panner?.disconnect();
}

// AudioBufferSourceNode has no gain of its own, so a per-source node is inserted on demand. Every
// volume change goes through it, and pausing rides the same node as a mute - see setSourcePaused.
function gainOf(node) {
    if (!node.gain) {
        const g = node.context.createGain();
        node.disconnect();
        node.connect(g);
        g.connect(node.context.destination);
        node.gain = g;
    }
    return node.gain;
}

// Ramps a source's gain to a target instead of stepping it: a step in gain at a non-zero sample
// value is exactly the click a hard start/stop makes. Any ramp already scheduled is cancelled
// first so it cannot override this one afterwards.
function rampGain(node, target, seconds) {
    const param = gainOf(node).gain;
    const now = node.context.currentTime;
    param.cancelScheduledValues?.(now);
    param.setValueAtTime?.(param.value, now);
    param.linearRampToValueAtTime?.(target, now + seconds);
}

export function setSourcePosition(id, x, y, z) {
    const node = sources.get(id);
    if (!node) return;
    if (!node.panner) {
        const panner = node.context.createPanner();
        panner.panningModel = 'HRTF';
        // Both backends use the game's distance curve in managed code.
        panner.rolloffFactor = 0;
        const gain = gainOf(node);
        gain.disconnect();
        gain.connect(panner);
        panner.connect(node.context.destination);
        node.panner = panner;
    }
    if (node.panner.positionX) {
        node.panner.positionX.value = x;
        node.panner.positionY.value = y;
        node.panner.positionZ.value = z;
    } else {
        node.panner.setPosition(x, y, z);
    }
}

export function setListener(x, y, z, fx, fy, fz, ux, uy, uz) {
    const listener = context()?.listener;
    if (!listener) return;
    if (listener.positionX) {
        listener.positionX.value = x;
        listener.positionY.value = y;
        listener.positionZ.value = z;
        listener.forwardX.value = fx;
        listener.forwardY.value = fy;
        listener.forwardZ.value = fz;
        listener.upX.value = ux;
        listener.upY.value = uy;
        listener.upZ.value = uz;
    } else {
        listener.setPosition(x, y, z);
        listener.setOrientation(fx, fy, fz, ux, uy, uz);
    }
}

export function isSourceActive(id) {
    return sources.has(id);
}

export function setSourceVolume(id, volume) {
    const node = sources.get(id);
    if (!node) return;
    node.userVolume = Math.max(0, volume);
    // A paused source stays silent whatever its volume is set to; the value is remembered for
    // when it resumes. Cancelling first stops a start/pause ramp overriding this afterwards.
    const param = gainOf(node).gain;
    param.cancelScheduledValues?.(node.context.currentTime);
    param.value = node.paused ? 0 : node.userVolume;
}

export function setSourceRate(id, rate) {
    const node = sources.get(id);
    if (!node) return;
    const now = node.context.currentTime;
    node.playbackOffset = playbackPositionAt(node, now);
    node.playbackTime = now;
    node.playbackRate.value = rate > 0 ? rate : 1;
}

function playbackPositionAt(node, time) {
    const position = node.playbackOffset + (time - node.playbackTime) * node.playbackRate.value;
    return node.loop
        ? wrapLoopPosition(position, node.loopEnd, node.loopStart)
        : Math.min(position, node.buffer.duration);
}

function wrapLoopPosition(position, loopEnd, loopStart) {
    return position < loopEnd ? position : loopStart + (position - loopEnd) % (loopEnd - loopStart);
}

export function sourcePlaybackPosition(id) {
    const node = sources.get(id);
    return node ? playbackPositionAt(node, node.context.currentTime) : 0;
}

// Paused sound effects stay muted while their buffers advance. Ramped like a start/stop, since
// muting or unmuting at a non-zero sample clicks the same way.
export function setSourcePaused(id, paused) {
    const node = sources.get(id);
    if (!node) return;
    node.paused = !!paused;
    rampGain(node, node.paused ? 0 : (node.userVolume ?? 1), FADE_IN_SECONDS);
}

export function releaseBuffer(id) {
    buffers.delete(id);
}

// Sound effects only. The desktop backend's equivalent walks its clip list and leaves the music
// playing, so stopping every source here would make the browser build the odd one out.
export function stopAll() {
    for (const id of [...sources.keys()]) {
        const node = sources.get(id);
        if (node && !node.looping) stopSource(id);
    }
}

// Streaming voice playback: one persistent panner/gain per speaker id, short scheduled buffers.
const voices = new Map();

function voiceNodes(id) {
    let v = voices.get(id);
    if (!v) {
        const c = context();
        if (!c) return null;
        const panner = c.createPanner();
        panner.panningModel = 'HRTF';
        panner.rolloffFactor = 0;
        const gain = c.createGain();
        gain.connect(panner);
        panner.connect(c.destination);
        v = { panner, gain, nextTime: 0 };
        voices.set(id, v);
    }
    return v;
}

export function startVoiceFrame(id, pcmInt16Le, delaySeconds) {
    const v = voiceNodes(id);
    const c = context();
    if (!v || !c) return;
    const samples = new Int16Array(pcmInt16Le.buffer, pcmInt16Le.byteOffset, pcmInt16Le.byteLength / 2);
    const buffer = c.createBuffer(1, samples.length, 48000);
    buffer.copyToChannel(samples, 0);
    const source = c.createBufferSource();
    source.buffer = buffer;
    source.connect(v.gain);
    const now = c.currentTime + (delaySeconds || 0);
    if (v.nextTime < now) v.nextTime = now;
    source.start(v.nextTime);
    v.nextTime += samples.length / 48000;
    source.onended = () => { try { source.disconnect(); } catch { } };
}

export function setVoicePosition(id, x, y, z, gain) {
    const v = voiceNodes(id);
    if (!v) return;
    if (v.panner.positionX) {
        v.panner.positionX.value = x;
        v.panner.positionY.value = y;
        v.panner.positionZ.value = z;
    } else {
        v.panner.setPosition(x, y, z);
    }
    v.gain.gain.value = gain;
}

export function setVoiceGain(id, gain) {
    const v = voiceNodes(id);
    if (v) v.gain.gain.value = gain;
}

export function stopVoice(id) {
    const v = voices.get(id);
    if (!v) return;
    voices.delete(id);
    try { v.gain.disconnect(); } catch { }
    try { v.panner.disconnect(); } catch { }
}
