import assert from 'node:assert/strict';
import { readFile } from 'node:fs/promises';
import { test } from 'node:test';

class FakeNode {
    connections = [];
    gain = undefined;
    connect(target) { this.connections.push(target); }
    disconnect() { this.connections = []; }
}

class FakeParam {
    ramp = null;
    cancels = 0;
    constructor(value) { this.value = value; }
    cancelScheduledValues() { this.cancels++; this.ramp = null; }
    setValueAtTime(value) { this.value = value; }
    linearRampToValueAtTime(value, time) { this.ramp = { value, time }; this.value = value; }
}

class FakeSource extends FakeNode {
    playbackRate = { value: 1 };
    stopped = false;
    start(when, offset) { this.startOffset = offset; }
    // A stop scheduled in the future ends at that time, so onended only fires then.
    stop(when) {
        this.stopped = true;
        this.stopWhen = when;
        if (!(when > this.context.currentTime)) this.onended?.();
    }
}

class FakeContext {
    currentTime = 0;
    destination = {};
    sources = [];
    panners = [];
    listener = Object.fromEntries(['positionX', 'positionY', 'positionZ', 'forwardX', 'forwardY', 'forwardZ',
        'upX', 'upY', 'upZ'].map(key => [key, { value: 0 }]));
    createBuffer(channels, frames, rate) {
        const data = Array.from({ length: channels }, () => new Float32Array(frames));
        return {
            duration: frames / rate, length: frames, numberOfChannels: channels, sampleRate: rate,
            getChannelData: channel => data[channel]
        };
    }
    createBufferSource() {
        const node = new FakeSource();
        node.context = this;
        this.sources.push(node);
        return node;
    }
    createGain() {
        const node = new FakeNode();
        node.gain = new FakeParam(1);
        return node;
    }
    createPanner() {
        const node = new FakeNode();
        node.positionX = { value: 0 };
        node.positionY = { value: 0 };
        node.positionZ = { value: 0 };
        this.panners.push(node);
        return node;
    }
    async decodeAudioData(data) {
        if (!data.byteLength) throw new Error('empty');
        return this.createBuffer(2, data.byteLength / 2, 48000);
    }
}

const contexts = [];
globalThis.AudioContext = class extends FakeContext {
    constructor() { super(); contexts.push(this); }
};
globalThis.addEventListener = () => { };
const source = await readFile(new URL('../wwwroot/audio.js', import.meta.url), 'utf8');
const audio = await import(`data:text/javascript;base64,${Buffer.from(source).toString('base64')}`);
const buffer = audio.createBuffer(new Uint8Array([0, 0, 0xff, 0x7f]), 8000, 1);
const context = contexts[0];

test('cars share samples but have independent voices, positions and volume', () => {
    const a = audio.startBuffer(buffer, 0.4, 1, true);
    const b = audio.startBuffer(buffer, 0.7, 1, true);
    audio.setSourcePosition(a, -1000, -100, 2000);
    audio.setSourcePosition(b, 1000, 0, 500);
    const [first, second] = context.sources.slice(-2);
    assert.equal(first.buffer, second.buffer);
    assert.notEqual(first.panner, second.panner);
    assert.equal(first.panner.positionX.value, -1000);
    assert.equal(second.panner.positionX.value, 1000);
    assert.equal(first.panner.panningModel, 'HRTF');
    assert.equal(first.panner.rolloffFactor, 0);
    assert.deepEqual(first.connections, [first.gain]);
    assert.deepEqual(first.gain.connections, [first.panner]);
    audio.setSourceVolume(a, 0.1);
    assert.equal(first.gain.gain.value, 0.1);
    assert.equal(second.gain.gain.value, 0.7);
    audio.stopSource(a);
    assert.equal(second.stopped, false);
    assert.equal(audio.isSourceActive(b), true);
    assert.equal(audio.isSourceActive(a), false);
    // Still connected while the fade-out plays; onended at its end disconnects.
    assert.notDeepEqual(first.panner.connections, []);
    first.onended();
    assert.deepEqual(first.panner.connections, []);
    audio.stopSource(b);
});

test('listener follows the game camera including its negative Y up direction', () => {
    audio.setListener(5, -20, 15, 0, 0, 1, 0, -1, 0);
    assert.equal(context.listener.positionY.value, -20);
    assert.equal(context.listener.forwardZ.value, 1);
    assert.equal(context.listener.upY.value, -1);
});

test('pause and volume changes preserve the positional routing', () => {
    const id = audio.startBuffer(buffer, 0.8, 1, true);
    audio.setSourcePosition(id, 200, 0, 100);
    const node = context.sources.at(-1);
    audio.setSourcePaused(id, true);
    audio.setSourceVolume(id, 0.3);
    assert.equal(node.gain.gain.value, 0);
    audio.setSourcePaused(id, false);
    assert.equal(node.gain.gain.value, 0.3);
    assert.deepEqual(node.gain.connections, [node.panner]);
    audio.stopSource(id);
});

test('a looping preview tracks seek offsets, rate changes and resume', () => {
    const track = audio.createBuffer(new Uint8Array(20 * 8000 * 2), 8000, 1);
    assert.equal(audio.bufferDuration(track), 20);

    const preview = audio.startBufferAt(track, 0.8, 1, true, 14);
    assert.equal(context.sources.at(-1).startOffset, 14);
    context.currentTime += 2;
    audio.setSourceRate(preview, 2);
    assert.equal(audio.sourcePlaybackPosition(preview), 16);
    context.currentTime += 3;
    const offset = audio.sourcePlaybackPosition(preview);
    assert.equal(offset, 2);

    audio.stopSource(preview);
    context.currentTime += 10;
    const resumed = audio.startBufferAt(track, 0.8, 2, true, offset);
    assert.equal(audio.sourcePlaybackPosition(resumed), offset);
    context.currentTime += 1;
    assert.equal(audio.sourcePlaybackPosition(resumed), 4);
    audio.stopSource(resumed);
    audio.releaseBuffer(track);
});

test('a tracker intro plays once and the preview wraps to the authored loop', () => {
    const track = audio.createBuffer(new Uint8Array(20 * 8000 * 2), 8000, 1);
    const preview = audio.startBufferAt(track, 0.8, 1, true, 0, 8);
    const node = context.sources.at(-1);
    assert.equal(node.startOffset, 0);
    assert.equal(node.loopStart, 8);

    context.currentTime += 4;
    assert.equal(audio.sourcePlaybackPosition(preview), 4);
    context.currentTime += 16;
    assert.equal(audio.sourcePlaybackPosition(preview), 8);
    context.currentTime += 13;
    audio.setSourceRate(preview, 2);
    assert.equal(audio.sourcePlaybackPosition(preview), 9);

    const offset = audio.sourcePlaybackPosition(preview);
    audio.stopSource(preview);
    const resumed = audio.startBufferAt(track, 0.8, 2, true, offset, 8);
    context.currentTime += 6;
    assert.equal(audio.sourcePlaybackPosition(resumed), 9);
    audio.stopSource(resumed);
    audio.releaseBuffer(track);
});

test('a track jumps back at the authored loop end', () => {
    const track = audio.createBuffer(new Uint8Array(20 * 8000 * 2), 8000, 1);
    const preview = audio.startBufferAt(track, 1, 1, true, 0, 2, 5);
    assert.equal(context.sources.at(-1).loopEnd, 5);
    context.currentTime += 6;
    assert.equal(audio.sourcePlaybackPosition(preview), 3);
    audio.stopSource(preview);
    audio.releaseBuffer(track);
});

test('finished one-shots release their panner and leave other playback alone', () => {
    const effect = audio.startBuffer(buffer, 0.5, 1, false);
    audio.setSourcePosition(effect, 1, 2, 3);
    const node = context.sources.at(-1);
    const music = audio.startBuffer(buffer, 0.6, 1, true);
    const musicNode = context.sources.at(-1);
    node.onended();
    assert.equal(audio.isSourceActive(effect), false);
    assert.deepEqual(node.gain.connections, []);
    assert.deepEqual(node.panner.connections, []);
    assert.equal(musicNode.panner, undefined);
    assert.equal(audio.isSourceActive(music), true);
    audio.stopSource(music);
});

test('the page decoder turns compressed bytes into a playable buffer handle', async () => {
    const decoded = await audio.decodeAudio(new Uint8Array([1, 2, 3, 4, 5, 6, 7, 8]));
    assert.notEqual(decoded, 0);
    const source = audio.startBuffer(decoded, 0.5, 1, true);
    assert.equal(audio.isSourceActive(source), true);
    assert.equal(context.sources.at(-1).buffer.duration > 0, true);
    audio.stopSource(source);
    assert.equal(await audio.decodeAudio(new Uint8Array(0)), 0);
});

test('native music analysis reads bounded interleaved frames without clipping float peaks', async () => {
    const handle = await audio.decodeAudio(new Uint8Array(8));
    const source = audio.startBuffer(handle, 0, 1, true);
    const native = context.sources.at(-1).buffer;
    native.getChannelData(0).set([0.25, 1.125, -0.5, 0]);
    native.getChannelData(1).set([0.5, -0.75, 0.125, -0.25]);

    const frames = audio.decodedFloatFrames(handle, 1, 2);
    assert.deepEqual([...new Float32Array(frames.buffer)], [1.125, -0.75, -0.5, 0.125]);
    const tail = audio.decodedFloatFrames(handle, 3, 10);
    assert.deepEqual([...new Float32Array(tail.buffer)], [0, -0.25]);
    assert.equal(audio.decodedFloatFrames(handle, 4, 2).byteLength, 0);

    audio.stopSource(source);
    audio.releaseBuffer(handle);
});

test('start pause and stop ramp the gain instead of stepping it', () => {
    context.currentTime = 10;
    const id = audio.startBuffer(buffer, 0.6, 1, false);
    const node = context.sources.at(-1);
    const param = node.gain.gain;
    assert.deepEqual(param.ramp, { value: 0.6, time: 10 + 0.01 });

    audio.setSourcePaused(id, true);
    assert.deepEqual(param.ramp, { value: 0, time: 10 + 0.01 });
    audio.setSourcePaused(id, false);
    assert.deepEqual(param.ramp, { value: 0.6, time: 10 + 0.01 });

    const cancels = param.cancels;
    audio.setSourceVolume(id, 0.2);
    assert.equal(param.cancels, cancels + 1);
    assert.equal(param.ramp, null);
    assert.equal(param.value, 0.2);

    audio.stopSource(id);
    assert.equal(audio.isSourceActive(id), false);
    assert.equal(node.stopWhen, 10 + 0.1);
    assert.deepEqual(param.ramp, { value: 0, time: 10 + 0.1 });
    assert.equal(node.connections.length, 1);
    node.onended();
    assert.deepEqual(node.connections, []);
});
