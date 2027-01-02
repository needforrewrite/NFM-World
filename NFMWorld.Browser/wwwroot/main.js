// Boots the game, then drives one frame per animation frame. The game's own loop cannot run in
// the browser: it sleeps and spins, which on the main thread would block the page.

import { dotnet } from './_framework/dotnet.js';

const canvas = document.getElementById('canvas');
const boot = document.getElementById('boot');
const bootStatus = document.getElementById('boot-status');
const bootFill = document.getElementById('boot-fill');
const query = new URLSearchParams(location.search);
const previewHash = query.get('hash') ?? '';
let currentPreviewHash = previewHash;
let lastPreviewFailed = false;
let bootErrorListening = true;
const reviewMode = previewHash && query.get('review') === '1';
const thumbnailMode = previewHash && query.get('thumbnail') === '1' && window.parent !== window;
const editorMode = previewHash && query.get('preview') === 'stage' && query.get('thumbnail-editor') === '1'
    && query.has('archive') && window.parent !== window;
const replayMode = ['timetrial', 'replay'].includes((query.get('preview') ?? '').toLowerCase())
    && /^[1-9]\d*$/.test(query.get('replay') ?? '');

// The bar eases towards the end of the current step: compressed downloads give no usable byte
// total, and the last step blocks the page, where only a CSS transition can still move.
function bootStep(label, percent, seconds) {
    bootStatus.textContent = label;
    bootFill.style.transition = `transform ${seconds}s cubic-bezier(.1, .7, .3, 1)`;
    bootFill.style.transform = `translateX(${percent - 100}%)`;
}

function bootFailed(message) {
    boot.classList.add('failed');
    bootStatus.textContent = message;
}

// Lets the page paint before a blocking call. The timeout covers hidden pages, which get no frames.
function painted() {
    return new Promise(resolve => {
        requestAnimationFrame(() => requestAnimationFrame(resolve));
        setTimeout(resolve, 100);
    });
}

function dismissBoot() {
    if (boot.classList.contains('done')) return;
    boot.classList.add('done');
    setTimeout(() => boot.remove(), 400);
}

// Anything that throws at the top level of this module ends the boot.
const onBootError = event => bootFailed(`Could not start the game: ${event.error?.message ?? event.message}`);
addEventListener('error', onBootError);

// Started before the runtime rather than after it: the archive is ~15 MB and the runtime's
// hundreds of wasm modules take longer, so fetching it here makes the download overlap the
// runtime's own startup instead of adding to it. The response is only consumed once the
// assembly exports exist.
const bootAssets = fetch('./data.boot.zip');
const stageEditor = editorMode
    ? (await import('./stage-thumbnail-editor.js')).connectStageEditor(canvas, query.get('archive'), previewHash)
    : null;
const reviewSource = reviewMode
    ? (await import('./review-preview.js')).receiveReviewPreview(query.get('archive'), previewHash)
    : null;

bootStep('Loading engine', 70, 30);

// The WebGPU device is requested here, before the game boots, because a request answers through a
// promise and the game's boot is synchronous: it can await nothing. The device is parked on the
// module below and `emscripten_webgpu_get_device` imports it with no future to wait on.
//
// Float32 filtering is requested rather than optional - the shadow cascade is a Single-format
// texture, and without the feature its sampler is unfilterable. Browsers that do not offer it
// still get a device; the backend reports the shortfall in its boot line.
let webgpu = null;
if (navigator.gpu) {
    try {
        const adapter = await navigator.gpu.requestAdapter({ powerPreference: 'high-performance' });
        if (adapter) {
            const requiredFeatures = ['float32-filterable', 'texture-compression-bc'].filter(f => adapter.features.has(f));
            webgpu = await adapter.requestDevice({ requiredFeatures });
        }
    } catch (e) {
        console.warn('[nfmw] no WebGPU device:', e);
    }
}

// CoreCLR: the runtime object is what carries the interop surface (getAssemblyExports,
// setModuleImports and the emscripten Module), not the `dotnet` namespace. Mono's `dotnet.instance`
// does not exist here, so everything below goes through this object.
const runtime = await dotnet.create();

// SDL's emscripten backend and Silk.NET's extension query both look for the canvas by this name.
runtime.Module['canvas'] = canvas;

if (webgpu) {
    // Read by emscripten_webgpu_get_device on the first call, which is the game's boot.
    runtime.Module['preinitializedWebGPUDevice'] = webgpu;
}

// WebGL2 has no glGetStringi, so the extension list Silk.NET probes during GetApi comes from here.
// Lazy on purpose: this is only called when the game actually takes the WebGL2 path. Calling it at
// load would bind the canvas to WebGL2, and a canvas holds one context type - the WebGPU surface
// would then find `getContext('webgpu')` returning null.
window.__nfmwGlExtensions = () => {
    const gl = canvas.getContext('webgl2');
    return gl ? gl.getSupportedExtensions() : [];
};

// The game's audio plays through Web Audio. The runtime resolves [JSImport] against modules it
// has imported itself, so this registers the file with it rather than a plain ES import.
const audio = await import('./audio.js');
runtime.setModuleImports('audio.js', audio);

// The music archive is parsed by ZipArchive, which is synchronous - see http.js.
const http = await import('./http.js');
runtime.setModuleImports('http.js', http);

// The browser race transport: the game's WebRTC peer lives in this module, and the
// transport's [JSImport]s resolve against it the same way audio and http do.
const webrtc = await import('./webrtc.js');
runtime.setModuleImports('webrtc.js', webrtc);

const voice = await import('./voice.js');
runtime.setModuleImports('voice.js', voice);

const config = runtime.getConfig();
const exports = await runtime.getAssemblyExports(config.mainAssemblyName);

// Saves: the game's write root is MEMFS, which dies with the page. IndexedDB is its mirror -
// preloaded into the write root before boot, and kept current by Program.FlushWrites, which the
// game calls every 30 frames and this page calls again on pagehide.
let saveDbPromise = null;
function saveDb() {
    if (!saveDbPromise) {
        saveDbPromise = new Promise((resolve, reject) => {
            const req = indexedDB.open('nfmw-save-v1', 1);
            req.onupgradeneeded = () => req.result.createObjectStore('files', { keyPath: 'path' });
            req.onsuccess = () => {
                const db = req.result;
                db.onversionchange = () => { db.close(); saveDbPromise = null; };
                resolve(db);
            };
            req.onerror = () => reject(req.error);
        }).catch((e) => {
            saveDbPromise = null;
            throw e;
        });
    }
    return saveDbPromise;
}

function runSaveTransaction(mode, operation) {
    return saveDb().then((db) => new Promise((resolve, reject) => {
        let tx;
        try {
            tx = db.transaction('files', mode);
            tx.oncomplete = () => resolve();
            tx.onerror = () => reject(tx.error ?? new Error('IndexedDB transaction failed'));
            tx.onabort = () => reject(tx.error ?? new Error('IndexedDB transaction aborted'));
            operation(tx.objectStore('files'));
        } catch (e) {
            try { tx?.abort(); } catch { }
            reject(e);
        }
    })).catch((e) => {
        if (e?.name === 'InvalidStateError' || e?.name === 'NotFoundError' || e?.name === 'VersionError')
            saveDbPromise = null;
        throw e;
    });
}

async function loadPersistedWrites() {
    try {
        const db = await saveDb();
        return await new Promise((resolve, reject) => {
            const req = db.transaction('files', 'readonly').objectStore('files').getAll();
            req.onsuccess = () => resolve(req.result.map((entry) => [entry.path, entry.bytes]));
            req.onerror = () => reject(req.error);
        });
    } catch (e) {
        console.warn('[nfmw] could not load persisted saves:', e);
        return [];
    }
}

globalThis.__nfmwPersistFile = (path, bytes) => {
    if (thumbnailMode) {
        exports.NFMWorld.Browser.Program.AcknowledgeWrite(path, true);
        return;
    }
    runSaveTransaction('readwrite', (store) => store.put({ path, bytes: new Uint8Array(bytes) }))
        .then(() => exports.NFMWorld.Browser.Program.AcknowledgeWrite(path, true))
        .catch((e) => {
            console.warn('[nfmw] could not persist', path, e);
            exports.NFMWorld.Browser.Program.AcknowledgeWrite(path, false);
        });
};

globalThis.__nfmwDeletePersistedFile = (path) => {
    if (thumbnailMode) {
        exports.NFMWorld.Browser.Program.AcknowledgeDelete(path, true);
        return;
    }
    runSaveTransaction('readwrite', (store) => store.delete(path))
        .then(() => exports.NFMWorld.Browser.Program.AcknowledgeDelete(path, true))
        .catch((e) => {
            console.warn('[nfmw] could not delete persisted', path, e);
            exports.NFMWorld.Browser.Program.AcknowledgeDelete(path, false);
        });
};

// Race packets arrive from the WebRTC peer on the page's own events, outside any game
// frame; the handlers hand them to the transport the game is currently driving.
webrtc.setHandlers({
    onMessage(id, reliable, data) {
        exports.NFMWorld.Browser.Program.WebRtcMessage(id, reliable, data);
    },
    onClosed(id, error) {
        exports.NFMWorld.Browser.Program.WebRtcClosed(id, error);
    },
    onDrain(id) {
        exports.NFMWorld.Browser.Program.WebRtcDrain(id);
    },
});

voice.setHandlers({
    onFrame(samples) {
        exports.NFMWorld.Browser.Program.VoiceCaptureFrame(samples);
    },
    onDevices(devices) {
        exports.NFMWorld.Browser.Program.VoiceCaptureDevices(devices);
    },
});


bootStep('Loading game data', 85, 10);

// The browser has no install directory, so the game's data comes from this archive. Music is
// deliberately not in it - it is most of the tree and is fetched per track instead.
// Already in flight from the top of the file.
const assets = await bootAssets;
if (!assets.ok) throw new Error(`data.boot.zip did not load (${assets.status})`);
// The music archive is read on demand over range requests, so the head only needs its URL.
const musicUrl = new URL('./data.music.zip', document.baseURI).toString();
exports.NFMWorld.Browser.Program.MountAssets(new Uint8Array(await assets.arrayBuffer()), musicUrl);

// IndexedDB can stall under the thumbnail worker's about:blank parent.
if (!thumbnailMode) {
    for (const [path, bytes] of await loadPersistedWrites()) {
        try {
            if (typeof path === 'string' && bytes)
                exports.NFMWorld.Browser.Program.RestoreWriteFile(path, bytes);
        } catch (e) {
            console.warn('[nfmw] could not restore persisted file', path, e);
        }
    }
}

bootStep('Starting game', 97, 15);
await painted();

// `?hash=<sha256>` boots a single archive asset instead of the game: `preview=stage|model` picks
// the view, otherwise the radpack's own kind decides, and `archive=<url>` names another host.
//
// The size is handed over before boot rather than applied afterwards: the first phase sizes its
// camera from the window when it is entered, so a window created at the default 1280x720 and
// resized a moment later leaves the camera with a 1280x720 aspect until something resizes the
// page again. Main itself stays parameterless - it is the assembly entry point, and the runtime
// calls it with no arguments.
exports.NFMWorld.Browser.Program.SetBootSize(innerWidth, innerHeight);
// The renderer list and the renderer itself both come from this, so it lands before Main.
exports.NFMWorld.Browser.Program.SetWebGpuAvailable(webgpu !== null);
if (thumbnailMode || stageEditor) exports.NFMWorld.Browser.Program.SetThumbnailMode(true);
if (stageEditor) {
    const source = await stageEditor.source;
    if (!source) throw new Error('The Archive could not provide the stage file.');
    exports.NFMWorld.Browser.Program.SetPreviewSource(source, true);
} else if (reviewSource) {
    const source = await reviewSource;
    if (!source) throw new Error('Open this review preview from the moderation queue.');
    exports.NFMWorld.Browser.Program.SetPreviewSource(source, false);
}
exports.NFMWorld.Browser.Program.SetPreview(
    query.get('preview'), previewHash, query.get('archive'), query.get('replay'), query.get('item')
);
// `?attract=1` boots the full game into its menu attract shots and never advances: the archive
// landing page frames it as a living hero behind a pointer-events-none iframe.
if (query.get('attract') === '1') exports.NFMWorld.Browser.Program.SetAttractMode(true);
try {
    exports.NFMWorld.Browser.Program.Main();
} catch (e) {
    bootFailed(`Could not start the game: ${e?.message ?? e}`);
    throw e;
}

// From here the game's own loading pill reports progress, which is what a preview needs while its
// asset is still downloading. Otherwise the screen stays until the game has drawn a frame.
if (thumbnailMode || stageEditor) boot.remove();

// A preview frame can be kept alive by the page that embeds it: the archive swaps assets in place
// instead of navigating the frame, which is what saves this whole boot. Only the parent may ask,
// and only with a well-formed request - the payload names an asset the src could have named anyway,
// so a hostile embedder gains nothing it did not already have.
addEventListener('message', event => {
    if (stageEditor || reviewMode || event.source === window || event.source !== window.parent) return;
    const data = event.data;
    if (!data || data.type !== 'preview') return;
    const replay = typeof data.replay === 'string' && /^[1-9]\d*$/.test(data.replay) ? data.replay : null;
    const swapHash = typeof data.hash === 'string' && /^[0-9a-f]{64}$/i.test(data.hash) ? data.hash.toLowerCase() : '';
    if (!replay && !swapHash) return;

    const supplied = data.file instanceof ArrayBuffer ? new Uint8Array(data.file) : null;
    const suppliedHash = typeof data.fileHash === 'string' && /^[0-9a-f]{64}$/i.test(data.fileHash)
        ? data.fileHash.toLowerCase()
        : null;
    if (swapHash) currentPreviewHash = swapHash;
    lastPreviewFailed = false;

    exports.NFMWorld.Browser.Program.SetPreviewAsset(
        typeof data.mode === 'string' ? data.mode : null,
        swapHash,
        typeof data.archive === 'string' ? data.archive : null,
        replay,
        typeof data.item === 'string' ? data.item : null,
        supplied,
        suppliedHash
    );
    if (thumbnailMode) {
        thumbnailHash = swapHash;
        scheduleFrame();
    }
});

// The parent waits for this before sending anything: a message posted earlier would have arrived
// before the listener above existed.
if ((previewHash || replayMode) && !stageEditor && !reviewMode) window.parent.postMessage({
    type: thumbnailMode ? 'thumbnail-ready' : 'ready'
}, '*');

// Official builds ship a signed list of their files. Hash what this page loaded, from the browser's
// cache, and let the guard compare. After boot, so it does not hold up the start.
async function checkFiles() {
    const manifest = await fetch('./nfmworld.manifest');
    if (!manifest.ok) return;
    const listed = new Uint8Array(await manifest.arrayBuffer());
    const root = new URL('./', document.baseURI).href;
    const loaded = new Set(performance.getEntriesByType('resource')
        .map(e => e.name.split(/[?#]/)[0])
        .filter(url => url.startsWith(root) && /\.(wasm|js)$/.test(url)));
    const lines = [];
    for (const url of loaded) {
        const response = await fetch(url, { cache: 'force-cache' });
        const digest = new Uint8Array(await crypto.subtle.digest('SHA-256', await response.arrayBuffer()));
        lines.push(`${Array.from(digest, b => b.toString(16).padStart(2, '0')).join('')}  ${decodeURI(url.slice(root.length))}\n`);
    }
    exports.NFMWorld.Browser.Program.CheckFiles(listed, lines.join(''));
}
checkFiles().catch(e => console.warn('[nfmw] could not check the page files:', e));

// The canvas is laid out by CSS but its backing store is not, so the game has to be told the page
// size. SDL's emscripten backend does the actual resizing from here - it sets the canvas to the
// window size scaled by the device pixel ratio - so this only forwards the size. Nothing else
// reports it: a canvas that CSS has laid out does not resize its backing store by itself.
//
// The call at boot is not optional. The game creates its context at the canvas's declared size,
// so without it the first frame draws 1280x720 into a full-window canvas and stays that way until
// something else resizes the page.
function syncSize() {
    exports.NFMWorld.Browser.Program.Resize(innerWidth, innerHeight);
}
addEventListener('resize', syncSize);
syncSize();

// Opt-in CPU capture; reading a report never runs extra simulation frames.
if (query.has('profile')) {
    const game = exports.NFMWorld.Browser.Program;
    globalThis.nfmwProfile = Object.freeze({
        start: (frames = 600) => game.StartFrameProfile(frames),
        report: () => game.ReadFrameProfile()
    });
}

// Touch driving controls: shown on coarse-pointer devices (or ?touch=1), never in a preview.
// Each button holds its named action for as long as its pointer is down, so several fingers
// drive at once (steer + gas); the game side merges them into the keyboard snapshot.
{
    const touchParam = query.get('touch');
    const coarse = matchMedia('(pointer: coarse)').matches || navigator.maxTouchPoints > 0;
    const overlay = document.getElementById('touch-controls');

    if (!previewHash && !replayMode && overlay && (touchParam === '1' || (touchParam !== '0' && coarse))) {
        overlay.classList.add('on');
        overlay.setAttribute('aria-hidden', 'false');
        const held = new Set();
        const setAction = (action, down) => exports.NFMWorld.Browser.Program.SetTouchAction(action, down);

        for (const btn of overlay.querySelectorAll('[data-action]')) {
            const action = btn.dataset.action;
            const down = e => {
                e.preventDefault();
                try { btn.setPointerCapture(e.pointerId); } catch { /* already released */ }
                held.add(action);
                btn.classList.add('active');
                setAction(action, true);
            };
            const up = e => {
                e.preventDefault();
                held.delete(action);
                btn.classList.remove('active');
                setAction(action, false);
            };
            btn.addEventListener('pointerdown', down);
            btn.addEventListener('pointerup', up);
            btn.addEventListener('pointercancel', up);
            btn.addEventListener('lostpointercapture', up);
            btn.addEventListener('contextmenu', e => e.preventDefault());
        }

        const releaseAll = () => {
            for (const action of held) setAction(action, false);
            held.clear();
            overlay.querySelectorAll('.touch-btn.active').forEach(b => b.classList.remove('active'));
        };
        addEventListener('blur', releaseAll);
        document.addEventListener('visibilitychange', () => { if (document.hidden) releaseAll(); });
    }
}

let last = 0;
let ticked = false;
let thumbnailHash = thumbnailMode ? previewHash : '';
let framePending = false;
const capture = thumbnailMode ? (await import('./preview-thumbnail.js')).captureThumbnail : null;

// Last flush on the way out; the periodic one in Tick already landed everything older than ~0.5 s.
addEventListener('pagehide', () => {
    try { exports.NFMWorld.Browser.Program.FlushWrites(); } catch { /* the page is going away */ }
});
document.addEventListener('visibilitychange', () => {
    if (!document.hidden) return;
    try { exports.NFMWorld.Browser.Program.FlushWrites(); } catch { /* best effort */ }
});

function scheduleFrame() {
    if (framePending) return;
    framePending = true;
    requestAnimationFrame(frame);
}

function frame(now) {
    framePending = false;
    if (stageEditor || !thumbnailMode) scheduleFrame();
    // requestAnimationFrame can fire twice in one millisecond, and a zero-length frame would make
    // the game's own timing divide by zero.
    if (now - last < 1) {
        scheduleFrame();
        return;
    }
    last = now;
    if (ticked) dismissBoot();
    ticked = true;
    const game = exports.NFMWorld.Browser.Program;
    if (stageEditor) {
        stageEditor.tick(game, now);
        if (bootErrorListening) { bootErrorListening = false; removeEventListener('error', onBootError); }
        return;
    }
    game.Tick();
    if (bootErrorListening) { bootErrorListening = false; removeEventListener('error', onBootError); }
    if (!thumbnailMode) {
        const failed = game.PreviewFailed();
        if (failed && !lastPreviewFailed)
            window.parent.postMessage({ type: 'preview-failed', hash: currentPreviewHash }, '*');
        lastPreviewFailed = failed;
        return;
    }

    const status = game.ThumbnailStatus();
    if (status === 0) {
        scheduleFrame();
        return;
    }

    const hash = thumbnailHash;
    if (status < 0) {
        window.parent.postMessage({ type: 'thumbnail', hash }, '*');
        return;
    }

    capture(canvas, game.ThumbnailLayout)
        .then(image => window.parent.postMessage({ type: 'thumbnail', hash, image, stageRevision: 2 }, '*'))
        .catch(() => window.parent.postMessage({ type: 'thumbnail', hash }, '*'));
}
scheduleFrame();
