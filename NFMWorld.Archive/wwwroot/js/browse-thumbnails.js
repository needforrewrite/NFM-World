(() => {
    let active;
    let storage;
    const cacheName = 'nfmw-browse-thumbnails-v1';

    function cache() {
        return storage ??= window.caches?.open(cacheName).catch(() => null) ?? Promise.resolve(null);
    }

    class BrowseThumbnails {
        constructor(cards) {
            this.queue = [];
            this.images = [];
            this.observer = new IntersectionObserver(entries => {
                for (const entry of entries) {
                    if (entry.isIntersecting) this.load(entry.target);
                }
            }, { rootMargin: '100px 0px' });
            for (const card of cards) this.observer.observe(card);
            this.onMessage = event => this.receive(event);
            window.addEventListener('message', this.onMessage);
        }

        async load(card) {
            this.observer.unobserve(card);
            const preview = new URL(card.dataset.thumbnail);
            const hash = preview.searchParams.get('hash');
            const mode = preview.searchParams.get('preview');
            const archive = preview.searchParams.get('archive');
            const key = new URL('/browse/thumbnail-cache/' + mode + '/' + hash, location.href);
            const store = await cache();
            const saved = await store?.match(key).then(response => response?.blob()).catch(() => null);
            if (this.disposed) return;
            if (saved) {
                this.show(card, saved);
                return;
            }
            if (this.unavailable) return;
            this.queue.push({ card, preview, hash, mode, archive, key });
            this.next();
        }

        next() {
            if (this.disposed || this.unavailable || this.job || this.queue.length === 0) return;
            const job = this.job = this.queue.shift();
            if (this.frame) {
                const { hash, mode, archive } = job;
                this.frame.contentWindow.postMessage({ type: 'preview', hash, mode, archive }, job.preview.origin);
            } else {
                const frame = this.frame = document.createElement('iframe');
                frame.className = 'browse-capture-frame';
                frame.title = 'Asset thumbnail renderer';
                frame.tabIndex = -1;
                frame.inert = true;
                frame.setAttribute('aria-hidden', 'true');
                frame.src = job.preview.href;
                document.body.append(frame);
            }
            this.timer = setTimeout(() => {
                this.unavailable = !this.ready;
                this.resetFrame();
                this.job = null;
                this.next();
            }, this.ready ? 20000 : 45000);
        }

        receive(event) {
            const job = this.job;
            if (!job || event.source !== this.frame?.contentWindow || event.origin !== job.preview.origin) return;
            if (event.data?.type === 'ready') {
                clearTimeout(this.timer);
                this.job = null;
                this.unavailable = true;
                this.resetFrame();
                return;
            }
            if (event.data?.type === 'thumbnail-ready') {
                this.ready = true;
                return;
            }
            const { type, hash, image } = event.data ?? {};
            if (type !== 'thumbnail' || hash !== job.hash) return;
            clearTimeout(this.timer);
            this.job = null;
            if (image instanceof Blob && image.size > 0 && (image.type === 'image/webp' || image.type === 'image/png')) {
                this.show(job.card, image);
                this.save(job.key, image);
            }
            this.next();
        }

        show(card, image) {
            const img = document.createElement('img');
            img.alt = '';
            img.width = 640;
            img.height = 360;
            img.decoding = 'async';
            img.src = URL.createObjectURL(image);
            this.images.push(img.src);
            card.prepend(img);
        }

        async save(key, image) {
            const store = await cache();
            if (!store) return;
            try {
                await store.put(key, new Response(image, { headers: { 'Content-Type': image.type } }));
                const keys = await store.keys();
                await Promise.all(keys.slice(0, Math.max(0, keys.length - 200)).map(old => store.delete(old)));
            } catch {
                // A disabled or full cache still lets the current page display the image.
            }
        }

        resetFrame() {
            this.frame?.remove();
            this.frame = null;
            this.ready = false;
        }

        dispose() {
            this.disposed = true;
            this.observer.disconnect();
            window.removeEventListener('message', this.onMessage);
            clearTimeout(this.timer);
            this.resetFrame();
            for (const image of this.images) URL.revokeObjectURL(image);
        }
    }

    function refresh() {
        active?.dispose();
        const cards = document.querySelectorAll('.browse-art[data-thumbnail]');
        active = cards.length && 'IntersectionObserver' in window ? new BrowseThumbnails(cards) : null;
    }

    document.addEventListener('archive-content-changed', refresh);
    refresh();
})();
