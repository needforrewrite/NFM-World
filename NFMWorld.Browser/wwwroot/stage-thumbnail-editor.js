import { captureEditorThumbnail } from './preview-thumbnail.js';

export function connectStageEditor(canvas, archive, hash) {
    const origin = new URL(archive).origin;
    const send = payload => window.parent.postMessage({ ...payload, hash }, origin);
    const trusted = event => event.source === window.parent && event.origin === origin && event.data?.hash === hash;
    const source = new Promise(resolve => {
        function receive(event) {
            if (!trusted(event) || event.data.type !== 'stage-editor-source') return;
            removeEventListener('message', receive);
            const bytes = event.data.bytes;
            resolve(bytes instanceof ArrayBuffer && bytes.byteLength <= 64 * 1024 * 1024
                ? new Uint8Array(bytes) : null);
        }
        addEventListener('message', receive);
        send({ type: 'stage-editor-ready' });
    });

    const keys = new Set();
    const movementKeys = new Set(['KeyW', 'KeyA', 'KeyS', 'KeyD', 'KeyQ', 'KeyE',
        'ArrowUp', 'ArrowDown', 'ArrowLeft', 'ArrowRight', 'ShiftLeft', 'ShiftRight']);
    let pointer = null, dx = 0, dy = 0;
    let capture, reset = false, previousTime, previousStatus;

    canvas.addEventListener('pointerdown', event => {
        if (event.button !== 0 || pointer !== null) return;
        pointer = event.pointerId;
        canvas.setPointerCapture(pointer);
    });
    canvas.addEventListener('pointermove', event => {
        if (event.pointerId !== pointer) return;
        dx += event.movementX;
        dy += event.movementY;
    });
    canvas.addEventListener('lostpointercapture', () => { pointer = null; });
    addEventListener('keydown', event => {
        if (!movementKeys.has(event.code) || event.altKey || event.ctrlKey || event.metaKey) return;
        event.preventDefault();
        keys.add(event.code);
    });
    addEventListener('keyup', event => keys.delete(event.code));
    addEventListener('blur', () => keys.clear());
    addEventListener('message', event => {
        if (!trusted(event)) return;
        if (event.data.type === 'stage-editor-capture') capture = event.data;
        if (event.data.type === 'stage-editor-reset-camera') reset = true;
    });

    const axis = (positive, negative) => Number(positive) - Number(negative);
    function tick(game, time) {
        if (reset) {
            reset = false;
            game.ResetThumbnailCamera();
        }
        const forward = axis(keys.has('KeyW') || keys.has('ArrowUp'), keys.has('KeyS') || keys.has('ArrowDown'));
        const strafe = axis(keys.has('KeyD') || keys.has('ArrowRight'), keys.has('KeyA') || keys.has('ArrowLeft'));
        const rise = axis(keys.has('KeyE'), keys.has('KeyQ'));
        if (forward || strafe || rise || dx || dy) {
            game.MoveThumbnailCamera(forward, strafe, rise, dx, dy, (time - (previousTime ?? time)) / 1000,
                keys.has('ShiftLeft') || keys.has('ShiftRight'));
        }
        previousTime = time;
        dx = dy = 0;
        game.Tick();

        const status = game.ThumbnailStatus();
        if (status !== previousStatus && status !== 0) send({ type: 'stage-editor-status', status });
        previousStatus = status;
        if (status !== 1 || !capture) return;

        const { id, isolatedLayout } = capture;
        capture = undefined;
        captureEditorThumbnail(canvas, game.ThumbnailLayout, isolatedLayout === true)
            .then(result => send({ type: 'stage-editor-image', id, ...result }))
            .catch(() => send({ type: 'stage-editor-image', id }));
    }

    return { source, tick };
}
