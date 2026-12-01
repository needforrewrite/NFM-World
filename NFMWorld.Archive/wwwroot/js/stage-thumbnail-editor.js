function stageThumbnailEditor(editor) {
    const frame = editor.querySelector('iframe');
    const form = editor.querySelector('form');
    const title = form.querySelector('[data-thumbnail-title]');
    const showText = form.querySelector('[data-thumbnail-text]');
    const showLayout = form.querySelector('[data-thumbnail-layout]');
    const capture = form.querySelector('[data-thumbnail-capture]');
    const camera = form.querySelector('[data-thumbnail-camera]');
    const save = form.querySelector('[data-thumbnail-save]');
    const reset = form.querySelector('[data-thumbnail-reset]');
    const status = form.querySelector('[data-thumbnail-status]');
    const result = editor.querySelector('[data-thumbnail-result]');
    const resultTitle = result.querySelector('h2');
    const canvas = result.querySelector('canvas');
    const ctx = canvas.getContext('2d', { alpha: false });
    const frameUrl = new URL(editor.dataset.frame);
    const hash = frameUrl.searchParams.get('hash');
    frameUrl.searchParams.set('archive', location.origin);

    const send = (payload, transfers = []) => frame.contentWindow.postMessage(
        { ...payload, hash }, frameUrl.origin, transfers);
    const fonts = document.fonts.load('68px Adventure').catch(() => []);
    let scene, layout, captureId = 0, captureTimer, ready = false, writing = false;
    let loadTimer;

    function render() {
        if (!scene) return;
        ctx.drawImage(scene, 0, 0, canvas.width, canvas.height);
        if (showLayout.checked) ctx.drawImage(layout, 0, 0, canvas.width, canvas.height);
        const text = title.value.trim().slice(0, 80).toUpperCase();
        if (showText.checked && text) drawTitle(ctx, text);
        resultTitle.textContent = 'Thumbnail preview';
        result.hidden = false;
    }

    async function provideSource() {
        try {
            const response = await fetch(editor.dataset.source, { cache: 'no-store' });
            if (!response.ok) throw new Error();
            const bytes = await response.arrayBuffer();
            send({ type: 'stage-editor-source', bytes }, [bytes]);
        } catch {
            clearTimeout(loadTimer);
            send({ type: 'stage-editor-source' });
            status.textContent = 'The stage could not be opened. Reload the editor and try again.';
        }
    }

    window.addEventListener('message', async event => {
        if (event.source !== frame.contentWindow || event.origin !== frameUrl.origin) return;
        const data = event.data;
        if (data?.type === 'ready') {
            clearTimeout(loadTimer);
            status.textContent = 'The browser preview needs to be updated to edit thumbnails.';
            return;
        }
        if (data?.hash !== hash) return;
        if (data.type === 'stage-editor-ready') {
            await provideSource();
        } else if (data.type === 'stage-editor-status') {
            clearTimeout(loadTimer);
            ready = data.status === 1;
            capture.disabled = camera.disabled = !ready;
            status.textContent = ready ? 'Choose a view and preview the thumbnail.' : 'The stage could not be loaded.';
        } else if (data.type === 'stage-editor-image' && data.id === captureId && captureTimer) {
            clearTimeout(captureTimer);
            captureTimer = null;
            try {
                if (!(data.image instanceof Blob) || !(data.layout instanceof Blob)) throw new Error();
                const nextScene = await createImageBitmap(data.image);
                let nextLayout;
                try {
                    nextLayout = await createImageBitmap(data.layout);
                } catch (error) {
                    nextScene.close();
                    throw error;
                }
                await fonts;
                scene?.close();
                layout?.close();
                scene = nextScene;
                layout = nextLayout;
                render();
                status.textContent = 'Preview ready to save.';
            } catch {
                status.textContent = 'The preview could not be captured. Try capturing it again.';
            } finally {
                save.disabled = !scene;
                capture.disabled = !ready;
            }
        }
    });

    if (editor.dataset.current) {
        fetch(editor.dataset.current, { cache: 'no-store' })
            .then(response => response.ok ? response.blob() : null)
            .then(blob => blob && createImageBitmap(blob))
            .then(bitmap => {
                if (!bitmap) return;
                if (!scene && !reset.hidden) {
                    ctx.drawImage(bitmap, 0, 0, canvas.width, canvas.height);
                    resultTitle.textContent = 'Current thumbnail';
                    result.hidden = false;
                }
                bitmap.close();
            })
            .catch(() => {});
    }

    for (const control of [title, showText, showLayout]) control.addEventListener('input', render);
    camera.addEventListener('click', () => send({ type: 'stage-editor-reset-camera' }));
    capture.addEventListener('click', () => {
        capture.disabled = save.disabled = true;
        status.textContent = 'Capturing the current view…';
        send({ type: 'stage-editor-capture', id: ++captureId });
        captureTimer = setTimeout(() => {
            captureTimer = null;
            capture.disabled = !ready;
            save.disabled = !scene;
            status.textContent = 'The capture timed out. Try again.';
        }, 15000);
    });

    async function update(url, uploading) {
        if (writing || uploading && (!scene || captureTimer)) return;
        writing = true;
        save.disabled = reset.disabled = true;
        status.textContent = uploading ? 'Saving thumbnail…' : 'Restoring the automatic thumbnail…';
        try {
            const data = new FormData(form);
            if (uploading) {
                const image = await encodeThumbnail(canvas);
                data.set('Image', image, 'thumbnail.webp');
            }
            const response = await fetch(url, { method: 'POST', body: data });
            if (!response.ok) throw new Error(response.status === 409
                ? 'This stage changed. Reload the editor and capture it again.'
                : 'The thumbnail could not be updated.');
            reset.hidden = !uploading;
            if (!uploading && !scene) result.hidden = true;
            status.textContent = uploading ? 'Thumbnail saved.' : 'Automatic thumbnail restored.';
        } catch (error) {
            status.textContent = error.message || 'The thumbnail could not be updated.';
        } finally {
            writing = reset.disabled = false;
            save.disabled = !scene || !!captureTimer;
        }
    }

    form.addEventListener('submit', event => {
        event.preventDefault();
        void update(form.action, true);
    });
    reset.addEventListener('click', () => void update(editor.dataset.reset, false));
    loadTimer = setTimeout(() => {
        status.textContent = 'The stage preview is taking longer than expected to load.';
    }, 60000);
    frame.src = frameUrl.href;
}

function drawTitle(ctx, text) {
    const width = 704;
    ctx.font = '68px Adventure, Impact, sans-serif';
    ctx.textBaseline = 'top';
    ctx.lineJoin = 'round';
    ctx.lineWidth = 12;
    ctx.strokeStyle = '#0a101d';
    ctx.fillStyle = '#fff';

    const lines = [];
    for (const word of text.split(/\s+/)) {
        const last = lines.at(-1);
        if (last && ctx.measureText(last + ' ' + word).width <= width)
            lines[lines.length - 1] += ' ' + word;
        else
            lines.push(word);
    }
    if (lines.length > 2) lines[1] += '…';
    for (const [index, raw] of lines.slice(0, 2).entries()) {
        let line = raw;
        const characters = [...raw];
        while (ctx.measureText(line).width > width) {
            characters.pop();
            line = characters.join('') + '…';
        }
        ctx.strokeText(line, 72, 76 + 74 * index);
        ctx.fillText(line, 72, 76 + 74 * index);
    }
}

async function encodeThumbnail(source) {
    const canvas = document.createElement('canvas');
    canvas.width = 480;
    canvas.height = 270;
    const ctx = canvas.getContext('2d', { alpha: false });
    ctx.imageSmoothingQuality = 'high';
    ctx.drawImage(source, 0, 0, canvas.width, canvas.height);
    for (const quality of [0.82, 0.65, 0.45]) {
        const blob = await new Promise(resolve => canvas.toBlob(resolve, 'image/webp', quality));
        if (blob?.type !== 'image/webp') break;
        const image = await opaqueWebpFrame(blob);
        if (image && image.size <= 64 * 1024) return image;
    }
    throw new Error('This browser could not encode a WebP thumbnail under 64 KB.');
}

async function opaqueWebpFrame(blob) {
    // Canvas encoders can wrap the sRGB frame in an extended WebP with a color profile.
    const bytes = await blob.arrayBuffer();
    const view = new DataView(bytes);
    let frame;
    for (let offset = 12; offset + 8 <= bytes.byteLength;) {
        const kind = view.getUint32(offset);
        const length = view.getUint32(offset + 4, true);
        const end = offset + 8 + length + (length & 1);
        if (end > bytes.byteLength) return null;
        if (kind === 0x56503820 && !frame) { // VP8
            frame = bytes.slice(offset, end);
        } else if (kind !== 0x56503858 && kind !== 0x49434350) { // VP8X, ICCP
            return null;
        }
        offset = end;
    }
    if (!frame) return null;
    const header = bytes.slice(0, 12);
    new DataView(header).setUint32(4, frame.byteLength + 4, true);
    return new Blob([header, frame], { type: 'image/webp' });
}

const editor = document.querySelector('[data-stage-thumbnail-editor]');
if (editor) stageThumbnailEditor(editor);
