export function receiveReviewPreview(archive, hash) {
    if (!archive || window.parent === window) return Promise.resolve(null);
    const origin = new URL(archive).origin;
    return new Promise(resolve => {
        function receive(event) {
            if (event.source !== window.parent || event.origin !== origin
                || event.data?.type !== 'review-preview-source' || event.data.hash !== hash) return;
            removeEventListener('message', receive);
            const bytes = event.data.bytes;
            resolve(bytes instanceof ArrayBuffer && bytes.byteLength <= 64 * 1024 * 1024
                ? new Uint8Array(bytes) : null);
        }
        addEventListener('message', receive);
        window.parent.postMessage({ type: 'review-preview-ready', hash }, origin);
    });
}
