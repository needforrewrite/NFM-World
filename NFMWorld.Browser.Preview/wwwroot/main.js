// Boots the asset preview, then drives one frame per animation frame.
//
// Everything that does not depend on another step starts at once: the runtime, the WebGPU device,
// the data archive and the asset itself. The game boots when the slowest of them is in.

import { dotnet } from './_framework/dotnet.js';

const canvas = document.getElementById('canvas');
const boot = document.getElementById('boot');

const query = new URLSearchParams(location.search);
const hash = (query.get('hash') ?? '').toLowerCase();
let currentPreviewHash = hash;
let lastPreviewFailed = false;
const archive = query.get('archive');
const reviewMode = query.get('review') === '1';
const thumbnailMode = hash && query.get('thumbnail') === '1' && window.parent !== window;
const editorMode = hash && query.get('preview') === 'stage' && query.get('thumbnail-editor') === '1'
    && query.has('archive') && window.parent !== window;
const replayMode = ['timetrial', 'replay'].includes((query.get('preview') ?? '').toLowerCase())
    && /^[1-9]\d*$/.test(query.get('replay') ?? '');

// This build renders through WebGPU only. A browser without it gets the full game, which takes the
// same query and answers the same postMessage swaps, so the embedding page sees no difference.
function fallBack(reason) {
    console.warn(`[nfmw] ${reason}; using the full build`);
    location.replace(new URL('../index.html' + location.search, location.href));
}

if (!replayMode && !/^[0-9a-f]{64}$/.test(hash)) {
    boot.textContent = 'no asset: pass ?hash=<sha256>';
    throw new Error('no asset hash');
}

if (!navigator.gpu) {
    fallBack('no WebGPU');
    throw new Error('no WebGPU');
}

const previewPath = replayMode ? `tt/replay/${query.get('replay')}` : `assets/${hash}`;
const assetUrl = (path, archiveUrl) =>
    `${archiveUrl.replace(/\/+$/, '')}/${path}`;

// The asset this page was opened for, requested before anything else. The game asks for it again
// when it is ready (see the fetch bridge below) and takes this request over rather than repeating it.
const earlyController = new AbortController();
const early = archive && !reviewMode && !editorMode
    ? {
        url: assetUrl(previewPath, archive),
        controller: earlyController,
        request: fetch(assetUrl(previewPath, archive), { signal: earlyController.signal })
    }
    : null;
if (early) early.request.catch(() => {});

// Started before the runtime so its `stage-editor-ready` reaches the archive, which answers with
// the stage file the editor captured from.
const stageEditor = editorMode
    ? (await import('./stage-thumbnail-editor.js')).connectStageEditor(canvas, archive, hash)
    : null;

const bootAssets = fetch('./data.boot.zip');
const runtimePromise = dotnet.create();

// Float32 filtering is requested rather than optional - the shadow cascade is a Single-format
// texture, and without the feature its sampler is unfilterable.
async function requestDevice() {
    const adapter = await navigator.gpu.requestAdapter({ powerPreference: 'high-performance' });
    if (!adapter) return null;
    const requiredFeatures = ['float32-filterable', 'texture-compression-bc'].filter(f => adapter.features.has(f));
    return adapter.requestDevice({ requiredFeatures });
}

boot.textContent = 'loading runtime…';

const [runtime, device] = await Promise.all([
    runtimePromise,
    requestDevice().catch(e => { console.warn('[nfmw] no WebGPU device:', e); return null; }),
]);

performance.mark('nfmw:runtime+device');

if (!device) {
    fallBack('no WebGPU device');
    throw new Error('no WebGPU device');
}

const reviewSource = reviewMode
    ? (await import('./review-preview.js')).receiveReviewPreview(archive, hash)
    : null;

// SDL's emscripten backend looks for the canvas by this name; emscripten_webgpu_get_device imports
// the parked device with no future to wait on.
runtime.Module['canvas'] = canvas;
runtime.Module['preinitializedWebGPUDevice'] = device;

// The game's download goes through here. The first request for the page's own asset is the one
// already in flight; any later one (a swapped-in asset) starts fresh.
let exports;
let earlyUsed = false;
// Files the embedding page sent along, by hash: the archive's staff can preview an unpublished one.
const supplied = new Map();
const activeFetches = new Map();

async function readBounded(response, controller, maxBytes) {
    const declared = Number(response.headers.get('content-length') ?? '');
    if (Number.isFinite(declared) && declared > maxBytes)
        return null;

    if (!response.body)
        return null;

    const reader = response.body.getReader();
    const chunks = [];
    let total = 0;
    while (true) {
        const { done, value } = await reader.read();
        if (done)
            break;
        total += value.byteLength;
        if (total > maxBytes) {
            controller.abort();
            try { await reader.cancel(); } catch { }
            return null;
        }
        chunks.push(value);
    }

    const bytes = new Uint8Array(total);
    let offset = 0;
    for (const chunk of chunks) {
        bytes.set(chunk, offset);
        offset += chunk.byteLength;
    }
    return bytes;
}

runtime.setModuleImports('fetch.js', {
    start(id, path, archiveUrl, maxBytes) {
        const url = assetUrl(path, archiveUrl);
        let controller = new AbortController();
        let request;
        const own = path.startsWith('assets/') ? supplied.get(path.slice('assets/'.length)) : null;
        if (own) {
            request = Promise.resolve(new Response(own));
        } else if (!earlyUsed && early && early.url === url) {
            earlyUsed = true;
            controller = early.controller;
            request = early.request;
        } else {
            request = fetch(url, { signal: controller.signal });
        }
        activeFetches.set(id, controller);

        request
            .then(async response => {
                if (!response.ok) {
                    activeFetches.delete(id);
                    return exports.NFMWorld.Browser.Preview.PreviewFetch.Complete(id, null, response.status);
                }

                const bytes = await readBounded(response, controller, maxBytes);
                if (activeFetches.get(id) !== controller)
                    return;
                activeFetches.delete(id);
                if (bytes === null)
                    return exports.NFMWorld.Browser.Preview.PreviewFetch.Complete(id, null, 413);
                exports.NFMWorld.Browser.Preview.PreviewFetch.Complete(id, bytes, response.status);
            })
            .catch(() => {
                if (activeFetches.get(id) !== controller)
                    return;
                activeFetches.delete(id);
                exports.NFMWorld.Browser.Preview.PreviewFetch.Complete(id, null, 0);
            });
    },
    cancel(id) {
        const controller = activeFetches.get(id);
        if (controller) {
            activeFetches.delete(id);
            controller.abort();
        }
    },
});

const config = runtime.getConfig();
exports = await runtime.getAssemblyExports(config.mainAssemblyName);
const program = exports.NFMWorld.Browser.Preview.Program;

boot.textContent = 'loading assets…';
const assets = await bootAssets;
if (!assets.ok) {
    boot.textContent = `could not load the preview data (${assets.status})`;
    throw new Error(`data.boot.zip: ${assets.status}`);
}
program.MountAssets(new Uint8Array(await assets.arrayBuffer()));

performance.mark('nfmw:assets');
boot.textContent = 'starting…';

try {
    // The size is handed over before boot: the first phase sizes its camera from the window when it
    // is entered, so a window created at the default and resized afterwards keeps the wrong aspect.
    program.SetBootSize(innerWidth, innerHeight);
    if (thumbnailMode || editorMode) program.SetThumbnailMode(true);
    if (stageEditor) {
        const source = await stageEditor.source;
        if (!source) throw new Error('The Archive could not provide the stage file.');
        program.SetPreviewSource(source, true);
    } else if (reviewSource) {
        const source = await reviewSource;
        if (!source) throw new Error('Open this review preview from the moderation queue.');
        program.SetPreviewSource(source, false);
    }
    program.SetPreview(query.get('preview'), hash, archive, query.get('replay'), query.get('item'));
    program.Main();
} catch (e) {
    boot.textContent = `boot failed: ${e}`;
    throw e;
}

// From here the game's own loading pill reports progress.
performance.mark('nfmw:booted');
boot.remove();

// The embedding page keeps this frame alive and swaps assets in place, which saves this whole boot.
// Only the parent may ask, and only with a well-formed request: the payload names an asset the src
// could have named anyway, so a hostile embedder gains nothing it did not already have.
addEventListener('message', event => {
    if (editorMode || reviewMode || event.source === window || event.source !== window.parent) return;
    const data = event.data;
    if (!data || data.type !== 'preview') return;
    const replay = typeof data.replay === 'string' && /^[1-9]\d*$/.test(data.replay) ? data.replay : null;
    const swapHash = typeof data.hash === 'string' && /^[0-9a-f]{64}$/i.test(data.hash) ? data.hash.toLowerCase() : '';
    if (!replay && !swapHash) return;
    // The game checks these bytes against the hash like any download.
    if (data.file instanceof ArrayBuffer && data.file.byteLength <= 64 * 1024 * 1024
        && typeof data.fileHash === 'string' && /^[0-9a-f]{64}$/i.test(data.fileHash)) {
        if (supplied.size >= 8)
            supplied.delete(supplied.keys().next().value);
        supplied.set(data.fileHash.toLowerCase(), data.file);
    }
    if (swapHash) currentPreviewHash = swapHash;
    lastPreviewFailed = false;

    program.SetPreviewAsset(
        typeof data.mode === 'string' ? data.mode : null,
        swapHash,
        typeof data.archive === 'string' ? data.archive : null,
        replay,
        typeof data.item === 'string' ? data.item : null
    );
    if (thumbnailMode) {
        thumbnailHash = swapHash;
        scheduleFrame();
    }
});

// The parent waits for this before sending anything: a message posted earlier would have arrived
// before the listener above existed. The editor mode has its own handshake in stage-thumbnail-editor.js.
if (!editorMode && !reviewMode)
    window.parent.postMessage({ type: thumbnailMode ? 'thumbnail-ready' : 'ready' }, '*');

// The canvas is laid out by CSS but its backing store is not; SDL's emscripten backend resizes it
// from the size forwarded here.
function syncSize() {
    program.Resize(innerWidth, innerHeight);
}
addEventListener('resize', syncSize);
syncSize();

let last = 0;
let thumbnailHash = thumbnailMode ? hash : '';
let framePending = false;
const capture = thumbnailMode ? (await import('./preview-thumbnail.js')).captureThumbnail : null;

function scheduleFrame() {
    if (framePending) return;
    framePending = true;
    requestAnimationFrame(frame);
}

function frame(now) {
    framePending = false;
    if (stageEditor || !thumbnailMode) scheduleFrame();
    // requestAnimationFrame can fire twice in one millisecond; a zero-length frame would make the
    // game's own timing divide by zero.
    if (now - last < 1) {
        scheduleFrame();
        return;
    }
    last = now;
    if (stageEditor) {
        stageEditor.tick(program, now);
        return;
    }
    program.Tick();
    if (!thumbnailMode) {
        const failed = program.PreviewFailed();
        if (failed && !lastPreviewFailed)
            window.parent.postMessage({ type: 'preview-failed', hash: currentPreviewHash }, '*');
        lastPreviewFailed = failed;
        return;
    }

    const status = program.ThumbnailStatus();
    if (status === 0) {
        scheduleFrame();
        return;
    }

    const hash = thumbnailHash;
    if (status < 0) {
        window.parent.postMessage({ type: 'thumbnail', hash }, '*');
        return;
    }

    capture(canvas, program.ThumbnailLayout)
        .then(image => window.parent.postMessage({ type: 'thumbnail', hash, image, stageRevision: 2 }, '*'))
        .catch(() => window.parent.postMessage({ type: 'thumbnail', hash }, '*'));
}
scheduleFrame();
