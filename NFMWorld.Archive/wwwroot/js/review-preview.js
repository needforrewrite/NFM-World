{
    const dialog = document.getElementById('review-preview');
    const frame = dialog.querySelector('iframe');
    const status = dialog.querySelector('[role="status"]');
    let active;

    document.addEventListener('click', event => {
        const button = event.target.closest('[data-review-preview]');
        if (!button || !dialog.isConnected || dialog.open) return;

        const url = new URL(button.dataset.reviewPreview, location.href);
        url.searchParams.set('review', '1');
        url.searchParams.set('archive', location.origin);
        const controller = new AbortController();
        const timeout = setTimeout(() => {
            controller.abort();
            status.textContent = 'The preview did not start. Close it and try again.';
            frame.removeAttribute('src');
        }, 60000);
        active = { url, source: button.dataset.reviewSource, controller, timeout, requested: false };
        dialog.querySelector('h2').textContent = button.dataset.assetName;
        status.textContent = 'Opening preview…';
        dialog.showModal();
        frame.src = url.href;
    });

    addEventListener('message', async event => {
        const request = active;
        const hash = request?.url.searchParams.get('hash');
        if (!request || !dialog.isConnected || request.requested || request.controller.signal.aborted
            || event.source !== frame.contentWindow || event.origin !== request.url.origin
            || event.data?.type !== 'review-preview-ready' || event.data.hash !== hash) return;

        request.requested = true;
        try {
            const response = await fetch(request.source, {
                cache: 'no-store', signal: request.controller.signal
            });
            if (!response.ok) throw new Error();
            const bytes = await response.arrayBuffer();
            if (active !== request || request.controller.signal.aborted) return;
            frame.contentWindow.postMessage({ type: 'review-preview-source', hash, bytes }, request.url.origin, [bytes]);
            status.textContent = '';
        } catch {
            if (active !== request || request.controller.signal.aborted) return;
            frame.removeAttribute('src');
            status.textContent = 'The submitted file is unavailable. Refresh the moderation queue and try again.';
        } finally {
            clearTimeout(request.timeout);
        }
    });

    dialog.addEventListener('close', () => {
        clearTimeout(active?.timeout);
        active?.controller.abort();
        active = undefined;
        frame.removeAttribute('src');
    });
}
