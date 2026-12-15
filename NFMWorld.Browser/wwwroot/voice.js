// Microphone capture for in-race voice. RNNoise suppression happens in C# (the Rnnoise
// package), so getUserMedia asks for echo cancellation only.
let frameHandler = null;
let devicesHandler = null;
let context = null;
let stream = null;
let node = null;

export function setHandlers(handlers) {
    frameHandler = handlers.onFrame ?? null;
    devicesHandler = handlers.onDevices ?? null;
}

let deviceChangeHooked = false;

export function enumerateDevices() {
    const report = async () => {
        try {
            const devices = await navigator.mediaDevices.enumerateDevices();
            const labels = devices.filter(d => d.kind === 'audioinput').map(d => d.label || 'Default microphone');
            if (labels.length && devicesHandler)
                devicesHandler(labels);
        } catch { }
    };
    if (!deviceChangeHooked) {
        deviceChangeHooked = true;
        navigator.mediaDevices.addEventListener('devicechange', report);
    }
    report();
}

export async function startCapture(deviceName) {
    stopCapture();
    try {
        const audio = { echoCancellation: true, noiseSuppression: false, autoGainControl: false };
        if (deviceName && deviceName !== 'Default microphone')
            audio.deviceId = { exact: deviceName };
        try {
            stream = await navigator.mediaDevices.getUserMedia({ audio });
        } catch (e) {
            // A stored device name may no longer resolve (unplugged, or a label rather
            // than a deviceId on this platform): fall back to the default microphone.
            if (!audio.deviceId) throw e;
            delete audio.deviceId;
            stream = await navigator.mediaDevices.getUserMedia({ audio });
        }
        try {
            const devices = await navigator.mediaDevices.enumerateDevices();
            const labels = devices.filter(d => d.kind === 'audioinput').map(d => d.label || 'Default microphone');
            if (labels.length && devicesHandler)
                devicesHandler(labels);
        } catch { }
        context = new AudioContext({ sampleRate: 48000 });
        await context.resume();
        const worklet = `
            class VoiceCaptureProcessor extends AudioWorkletProcessor {
                constructor() { super(); this.buf = new Float32Array(960); this.n = 0; }
                process(inputs) {
                    const ch = inputs[0] && inputs[0][0];
                    if (!ch) return true;
                    for (let i = 0; i < ch.length; i++) {
                        this.buf[this.n++] = ch[i];
                        if (this.n === 960) { this.port.postMessage(this.buf); this.buf = new Float32Array(960); this.n = 0; }
                    }
                    return true;
                }
            }
            registerProcessor('voice-capture', VoiceCaptureProcessor);
        `;
        const url = URL.createObjectURL(new Blob([worklet], { type: 'application/javascript' }));
        await context.audioWorklet.addModule(url);
        URL.revokeObjectURL(url);
        node = new AudioWorkletNode(context, 'voice-capture');
        node.port.onmessage = e => { if (frameHandler) frameHandler(e.data); };
        const source = context.createMediaStreamSource(stream);
        const muted = context.createGain();
        muted.gain.value = 0;
        source.connect(node);
        node.connect(muted);
        muted.connect(context.destination);
        return true;
    } catch (e) {
        console.warn('[nfmw] voice capture failed:', e);
        return false;
    }
}

export function stopCapture() {
    if (stream) { stream.getTracks().forEach(t => t.stop()); stream = null; }
    if (node) { node.disconnect(); node = null; }
    if (context) { context.close().catch(() => { }); context = null; }
}
