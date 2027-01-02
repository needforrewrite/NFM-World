// Partial navigation for the archive.
//
// The 3D preview is an entire .NET runtime inside a frame: about a second of CPU to start, and a
// fraction of that to load another radpack once it is running. A normal page load throws the frame
// away and pays that second again, so internal navigations fetch the next document and swap its
// content in place, leaving one frame alive for the session.
//
// The frame is a sibling of the swap target and is never moved, removed or re-sourced: any of the
// three destroys its browsing context, which is the cost this whole file exists to avoid. Another
// asset is handed to it as a message instead.

const host = document.getElementById('preview-host');
const supplement = document.getElementById('preview-supplement');
const columns = document.getElementById('page-columns');
const pageSupplement = document.getElementById('page-supplement');

let frame = host.querySelector('iframe');

// The game origin: the only origin a message to that frame may name. Null until the first preview.
let gameOrigin = frame ? new URL(frame.src).origin : null;

// The asset the frame is showing, so a repeat visit only has to un-hide it. Only what has actually
// been handed over counts: a request made before the runtime answered `ready` is still pending, and
// treating it as shown would strand the frame on the previous asset.
let shownKey = readKey(frame);

// The frame answers `ready` once its runtime is up, which is when a message starts being delivered.
// Anything sent earlier would be dropped, so the last request waits here.
let ready = false;
let pending = null;

function keyOf(params) {
    const replay = params.get('replay') ?? '';
    const mode = (params.get('preview') ?? '').toLowerCase();
    return (mode === 'timetrial' || mode === 'replay') && replay ? `timetrial:${replay}` : params.get('hash') ?? '';
}

function readKey(node) {
    if (!node) return '';
    const src = node.getAttribute('src');
    return src ? keyOf(new URL(src, document.baseURI).searchParams) : '';
}

function deliver(request) {
    shownKey = request.key;
    pending = null;
    frame?.contentWindow?.postMessage(request, gameOrigin);
}

addEventListener('message', event => {
    if (!frame || event.source !== frame.contentWindow || event.origin !== gameOrigin) return;
    if (event.data?.type === 'preview-failed') shownKey = '';
});

// Points the live frame at another asset. Nothing here reloads it: the runtime swaps its own phase.
function show(request) {
    if (!frame) return;

    frame.title = request.title || frame.title;
    if (request.key === shownKey && !pending) return;

    if (ready) deliver(request);
    else pending = request;
}

// The first previewable page of the session has no frame yet, so this one boot is unavoidable.
// The src is the page's own cold-load URL, which keeps AssetPreview.Request the only place that
// knows how a preview is addressed.
function create(request) {
    frame = document.createElement('iframe');
    frame.id = 'preview-frame';
    frame.src = request.url;
    frame.title = request.title;
    frame.setAttribute('allowfullscreen', '');
    gameOrigin = new URL(request.url, document.baseURI).origin;
    shownKey = request.key;
    ready = false;
    pending = null;
    host.insertBefore(frame, supplement);
}

// Applies the preview state of the page being entered, read from the document that will replace
// the current one. Its own frame is never attached - that would boot a second runtime.
function adopt(nextHost) {
    supplement.querySelector('.asset-soundtrack audio')?.pause();
    supplement.innerHTML = nextHost?.querySelector('#preview-supplement')?.innerHTML ?? '';

    if (!nextHost || nextHost.hasAttribute('hidden')) {
        host.hidden = true;
        columns.classList.remove('preview-on');
        pending = null;
        shownKey = '';
        return;
    }

    const source = nextHost.querySelector('iframe');
    const src = source?.getAttribute('src');
    if (!src) return;

    host.hidden = false;
    columns.classList.add('preview-on');

    const query = new URL(src, document.baseURI).searchParams;
    const request = {
        type: 'preview',
        hash: query.get('hash') ?? '',
        replay: query.get('replay') ?? '',
        mode: query.get('preview') ?? '',
        archive: query.get('archive') ?? '',
        title: source.getAttribute('title') ?? '',
        key: keyOf(query)
    };

    if (frame) show(request);
    else create({ ...request, url: src });
}

let hoverArt = null;
let hoverTimer = null;

function positionHoverPreview() {
    if (!hoverArt || !host.classList.contains('hover-preview')) return;
    const rect = hoverArt.getBoundingClientRect();
    Object.assign(host.style, {
        left: `${rect.left}px`, top: `${rect.top}px`,
        width: `${rect.width}px`, height: `${rect.height}px`
    });
}

function clearHoverPreview() {
    clearTimeout(hoverTimer);
    hoverArt = null;
    if (!host.classList.contains('hover-preview')) return;
    host.classList.remove('hover-preview', 'visible');
    host.removeAttribute('style');
    host.hidden = true;
    pending = null;
}

document.addEventListener('mouseover', event => {
    const art = event.target.closest?.('.browse-art[data-hover-preview]');
    if (!art || !art.dataset.hoverPreview || art === hoverArt) return;
    clearHoverPreview();
    hoverArt = art;
    hoverTimer = setTimeout(() => {
        if (hoverArt !== art || !art.isConnected) return;
        const url = new URL(art.dataset.hoverPreview, document.baseURI);
        const request = {
            type: 'preview', url: url.href,
            hash: url.searchParams.get('hash') ?? '',
            replay: url.searchParams.get('replay') ?? '',
            key: keyOf(url.searchParams),
            mode: url.searchParams.get('preview') ?? '',
            archive: url.searchParams.get('archive') ?? '',
            title: `3D preview of ${art.closest('.browse-card')?.querySelector('.browse-name')?.textContent ?? 'asset'}`
        };
        host.classList.add('hover-preview');
        positionHoverPreview();
        host.hidden = false;
        if (frame) show(request);
        else create(request);
        if (ready) requestAnimationFrame(() => {
            if (hoverArt === art) host.classList.add('visible');
        });
    }, 2500);
});

document.addEventListener('mouseout', event => {
    if (hoverArt && !hoverArt.contains(event.relatedTarget)) clearHoverPreview();
});
addEventListener('scroll', positionHoverPreview, true);
addEventListener('resize', positionHoverPreview);


let latest = 0;

async function navigate(url, push, restoreState) {
    const token = ++latest;

    let next;
    try {
        const response = await fetch(url, { headers: { Accept: 'text/html' } });
        const type = response.headers.get('Content-Type') ?? '';
        if (!response.ok || !type.includes('text/html')) {
            location.assign(url);
            return false;
        }

        next = new DOMParser().parseFromString(await response.text(), 'text/html');
    } catch {
        // No fetch, no partial navigation: the browser's own is the fallback for everything.
        location.assign(url);
        return false;
    }

    if (token !== latest) return false;

    const nextMain = next.getElementById('main-content');
    const nextSupplement = next.getElementById('page-supplement');
    const nextHeader = next.querySelector('header.site-header');
    const main = document.getElementById('main-content');
    const header = document.querySelector('header.site-header');
    if (!nextMain || !nextSupplement || !nextHeader || !main || !header) {
        location.assign(url);
        return false;
    }

    // innerHTML does not run scripts, so a page that brings its own (the sign-in page's Turnstile
    // widget) needs the real thing. Asked of the document rather than marked on each link: a page
    // that grows a script keeps working without anyone remembering this file.
    if (nextMain.querySelector('script') || nextSupplement.querySelector('script')) {
        location.assign(url);
        return false;
    }

    const stageListScrollTop = main.querySelector('.tt-stage-list')?.scrollTop ?? 0;
    const stageQuery = main.querySelector('#tt-query')?.defaultValue;
    const previousScrollY = scrollY;

    clearHoverPreview();
    adopt(next.getElementById('preview-host'));

    main.querySelector('.asset-soundtrack audio')?.pause();
    main.innerHTML = nextMain.innerHTML;
    pageSupplement.innerHTML = nextSupplement.innerHTML;
    pageSupplement.hidden = nextSupplement.hidden;
    document.title = next.title;

    const stageList = main.querySelector('.tt-stage-list');
    if (stageList) {
        const sameStageQuery = main.querySelector('#tt-query')?.defaultValue === stageQuery;
        stageList.scrollTop = restoreState?.stageListScrollTop ?? (sameStageQuery ? stageListScrollTop : 0);
    }

    // The tab highlight is server-rendered, so copy it across rather than rebuilding the header -
    // rebuilding would re-create the sign-out form, and any focus in it, on every click.
    for (const link of header.querySelectorAll('[aria-current]')) link.removeAttribute('aria-current');
    for (const link of nextHeader.querySelectorAll('a[aria-current]')) {
        const mine = header.querySelector(`a[href="${CSS.escape(link.getAttribute('href') ?? '')}"]`);
        mine?.setAttribute('aria-current', link.getAttribute('aria-current') ?? 'page');
    }

    if (push) {
        history.replaceState({ ...history.state, scrollY: previousScrollY, stageListScrollTop }, '');
        history.pushState({ url, scrollY: 0, stageListScrollTop: stageList?.scrollTop ?? 0 }, '', url);
        const target = document.getElementById(new URL(url).hash.slice(1));
        (target ?? main).focus({ preventScroll: true });
        if (target) target.scrollIntoView();
        else scrollTo(0, 0);
    }

    return true;
}

addEventListener('message', event => {
    if (!frame || event.source !== frame.contentWindow) return;
    if (event.origin !== gameOrigin) return;

    const message = event.data;
    if (!message || typeof message !== 'object' || message.type !== 'ready') return;

    ready = true;
    if (pending) deliver(pending);
    if (hoverArt && host.classList.contains('hover-preview')) host.classList.add('visible');
});

document.addEventListener('error', event => {
    const audio = event.target;
    if (audio instanceof HTMLAudioElement && audio.matches('.asset-soundtrack audio')) {
        audio.parentElement.querySelector('[role="status"]').hidden = false;
    }
}, true);

async function submitRating(form, value) {
    if (form.hasAttribute('aria-busy')) return;

    const body = new FormData(form);
    body.set('value', value);
    const status = form.parentElement.querySelector('[role="status"]');
    status.textContent = '';
    form.setAttribute('aria-busy', 'true');

    try {
        const response = await fetch(form.action, {
            method: 'POST',
            headers: { Accept: 'application/json' },
            body
        });
        const rating = await response.json();
        if (!form.isConnected) return;

        status.textContent = rating.message;
        if (!response.ok) return;

        for (const button of form.querySelectorAll('button[name="value"]')) {
            const selected = Number(button.value) === rating.viewerVote;
            button.setAttribute('aria-pressed', String(selected));
            button.classList.toggle('secondary', !selected);
            button.classList.toggle('outline', !selected);
        }

        const summary = document.querySelector('.rating-summary');
        const stars = summary.querySelector('.asset-rating-stars');
        stars.setAttribute('aria-label', rating.ratingLabel);
        stars.title = rating.countLabel;
        stars.querySelector('.asset-rating-stars-fill').style.width = `${rating.ratingPercent}%`;
        summary.querySelector('[data-rating-count]').textContent = rating.countLabel;
    } catch {
        status.textContent = 'Could not update your rating.';
    } finally {
        form.removeAttribute('aria-busy');
    }
}

async function moveListMember(form, fields) {
    const body = form.closest('[data-list-reorder]');
    if (body.hasAttribute('aria-busy')) return;

    const status = form.parentElement.querySelector('[data-list-order-status]');
    body.querySelectorAll('[data-list-order-status]').forEach(output => output.textContent = '');
    body.setAttribute('aria-busy', 'true');
    try {
        const response = await fetch(form.action, {
            method: 'POST', headers: { Accept: 'application/json' }, body: fields, redirect: 'error'
        });
        if (!response.ok) throw new Error('List reorder failed');
        const ids = await response.json();
        if (!body.isConnected) return;

        const rows = new Map(Array.from(body.rows, row => [Number(row.dataset.listEntry), row]));
        if (ids.length !== rows.size || ids.some(id => !rows.has(id))) {
            status.textContent = 'List membership changed. Reload to see the current order.';
            return;
        }

        const focused = document.activeElement;
        const top = window.scrollY;
        let next = body.firstElementChild;
        ids.forEach((id, index) => {
            const row = rows.get(id);
            if (row === next) next = next.nextElementSibling;
            else body.insertBefore(row, next);
            row.querySelector('[data-list-position]').textContent = index + 1;
        });
        if (body.contains(focused) && document.activeElement !== focused) focused.focus({ preventScroll: true });
        if (window.scrollY !== top) window.scrollTo({ top, behavior: 'instant' });
    } catch {
        status.textContent = 'Could not confirm the new order. Reload to check the saved order.';
    } finally {
        body.removeAttribute('aria-busy');
    }
}

let draggedListMember = null;
let listDropTarget = null;

function clearListDropTarget() {
    listDropTarget?.removeAttribute('data-list-drop');
    listDropTarget = null;
}

document.addEventListener('dragstart', event => {
    const row = event.target.closest?.('[data-list-grip]')?.closest('[data-list-entry]');
    if (!row) return;
    if (row.parentElement.hasAttribute('aria-busy')) {
        event.preventDefault();
        return;
    }

    draggedListMember = row;
    event.dataTransfer.effectAllowed = 'move';
    event.dataTransfer.setData('text/plain', row.dataset.listEntry);
    const bounds = row.getBoundingClientRect();
    event.dataTransfer.setDragImage(row, event.clientX - bounds.left, event.clientY - bounds.top);
    row.classList.add('is-dragging');
});

document.addEventListener('dragover', event => {
    if (!draggedListMember) return;
    const row = event.target.closest?.('[data-list-entry]');
    if (row !== listDropTarget) clearListDropTarget();
    if (!row || row === draggedListMember || row.parentElement !== draggedListMember.parentElement) return;

    event.preventDefault();
    event.dataTransfer.dropEffect = 'move';
    const bounds = row.getBoundingClientRect();
    row.dataset.listDrop = event.clientY < bounds.top + bounds.height / 2 ? 'before' : 'after';
    listDropTarget = row;
});

document.addEventListener('drop', event => {
    if (!draggedListMember || !listDropTarget?.contains(event.target)) return;

    event.preventDefault();
    const form = draggedListMember.querySelector('[data-list-move]');
    const fields = new FormData(form);
    fields.set('anchorId', listDropTarget.dataset.listEntry);
    fields.set('after', String(listDropTarget.dataset.listDrop === 'after'));
    clearListDropTarget();
    moveListMember(form, fields);
});

document.addEventListener('dragend', () => {
    draggedListMember?.classList.remove('is-dragging');
    draggedListMember = null;
    clearListDropTarget();
});

document.addEventListener('submit', event => {
    const form = event.target;
    if (event.defaultPrevented || !(form instanceof HTMLFormElement)) return;

    if (form.matches('[data-list-move]')) {
        event.preventDefault();
        moveListMember(form, new FormData(form, event.submitter));
        return;
    }

    if (form.matches('[data-asset-rating]') && event.submitter?.name === 'value') {
        event.preventDefault();
        submitRating(form, event.submitter.value);
        return;
    }

    const { assetConfirmation, assetName } = form.dataset;
    let prompt;

    if (assetConfirmation === 'delete') {
        prompt = `Permanently delete “${assetName}”?\n\n`
            + 'This removes the upload from the Archive and breaks existing links to it. '
            + 'Any time trials using this file stop ranking.';
    } else if (assetConfirmation === 'delete-stock') {
        prompt = `Remove “${assetName}” from the Archive?\n\nThis also removes it from curated lists.`;
    } else if (assetConfirmation === 'reject') {
        prompt = `Reject “${assetName}”?\n\n`
            + 'Rejecting marks the asset Rejected and hides it from public browsing and downloads. '
            + 'Any time trials using this file stop ranking. Verify changes the review decision.';
    } else if (assetConfirmation === 'takedown') {
        const checkbox = form.querySelector('input[type="checkbox"][name="IsTakedown"]');
        if (checkbox && (!checkbox.checked || checkbox.defaultChecked)) return;

        prompt = `Take down “${assetName}”?\n\n`
            + 'A takedown hides the asset from public browsing and downloads while keeping its verification status. '
            + 'Restore lifts the takedown.';
    } else {
        prompt = event.submitter?.dataset.confirmation;
    }

    if (prompt && !window.confirm(prompt)) event.preventDefault();
});

document.addEventListener('click', async event => {
    const button = event.target.closest?.('[data-copy]');
    if (!button) return;

    button.dataset.label ??= button.textContent;

    try {
        await navigator.clipboard.writeText(button.dataset.copy);
        button.textContent = 'Copied';
    } catch {
        // No clipboard permission, or a page not served over HTTPS.
        button.textContent = 'Could not copy';
    }

    clearTimeout(button.copyTimer);
    button.copyTimer = setTimeout(() => button.textContent = button.dataset.label, 2000);
});

addEventListener('click', event => {
    if (event.defaultPrevented || event.button !== 0) return;
    if (event.metaKey || event.ctrlKey || event.shiftKey || event.altKey) return;

    const anchor = event.target.closest?.('a[href]');
    if (!anchor) return;

    // A download, a new tab and an explicit opt-out are all plain navigations.
    if (anchor.hasAttribute('download') || anchor.dataset.spa === 'off') return;
    if (anchor.target && anchor.target !== '_self') return;

    const url = new URL(anchor.href, document.baseURI);
    if (url.origin !== location.origin) return;
    if (url.href === location.href) return;

    // A fragment on the current document is a scroll. The browser does that already.
    if (url.hash && url.pathname === location.pathname && url.search === location.search) return;

    event.preventDefault();
    navigate(url.href, true);
});

addEventListener('popstate', async event => {
    if (!await navigate(location.href, false, event.state)) return;

    // The scroll the entry was left at. Manual restoration, because the document that recorded it
    // is gone by the time the browser would restore it.
    scrollTo(0, event.state?.scrollY ?? 0);
});

// The restored scroll position lands on a document that no longer exists; every navigation here
// places it itself.
history.scrollRestoration = 'manual';
