// Shows only the item fields that the chosen kind and source use.
(() => {
    // Labels of the colours each kind takes, in Color1, Color2 order.
    const colors = {
        Pattern: ['Pattern ink'],
        ThreeStopGradient: ['Middle stop', 'Last stop'],
        OutlineColor: ['Outline'],
        OutlineGradient: ['Middle stop', 'Last stop'],
        Trail: ['Trail', 'Second colour'],
        SkidMarks: ['Skid marks'],
        DustColor: ['Dust'],
        Wasted: ['Effect tint']
    };
    const sources = {
        Donator: 'Granted to every Ko-fi supporter.',
        Achievement: 'Unlocks when a player reaches the threshold.',
        Campaign: 'Awarded for campaign completion.',
        Drop: 'Drops from online matches and is sold in the shop.',
        Event: 'Drops only between the two dates.',
        AdminGrant: 'Only given out by hand.',
        Dev: 'Given after playing a match with an admin.'
    };

    // Runs the game's preview build in a frame and tells it what the form currently describes.
    function connectViewer(viewer) {
        const frame = viewer.querySelector('iframe');
        const car = viewer.querySelector('[data-viewer-car]');
        const origin = new URL(viewer.dataset.frame, location.href).origin;
        let ready = false;
        let shown = '';
        let sending = '';
        let item = '';
        let timer = 0;

        const send = async () => {
            const key = `${car.value} ${item}`;
            if (key === shown || key === sending) return;
            const wheel = /^Wheel;;archive\/([0-9a-f]{64})$/.exec(item)?.[1];
            const skin = /^Skin;;[^|]*\|archive\/([0-9a-f]{64})$/.exec(item)?.[1];
            const upload = wheel ?? skin;
            if (!frame.src) {
                // An archive upload has to be sent along, so the car starts plain and changes once it can listen.
                shown = upload ? '' : key;
                frame.src = `${viewer.dataset.frame}&hash=${car.value}&item=${encodeURIComponent(upload ? '' : item)}`;
                return;
            }
            if (!ready) return;
            sending = key;
            try {
                const message = { type: 'preview', mode: 'cosmetic', hash: car.value, archive: viewer.dataset.archive, item };
                if (upload) {
                    // An upload awaiting review is only readable with this page's session.
                    const handler = wheel ? 'Wheel' : 'Skin';
                    const response = await fetch(`/admin/cosmetics?handler=${handler}&hash=${upload}`).catch(() => null);
                    if (key !== sending) return;
                    if (!response?.ok) {
                        timer = setTimeout(send, 1000);
                        return;
                    }
                    message.file = await response.arrayBuffer();
                    message.fileHash = upload;
                    if (key !== sending) return;
                }
                shown = key;
                frame.contentWindow.postMessage(message, origin);
            } finally {
                if (sending === key) sending = '';
            }
        };

        addEventListener('message', event => {
            if (event.source !== frame.contentWindow || event.origin !== origin || event.data?.type !== 'ready') return;
            ready = true;
            send();
        });

        return (kind, value, colors) => {
            // A skin only exists on its own car.
            const owner = kind === 'Skin' ? value.split('|')[0] : '';
            const match = owner && [...car.options].find(o => o.dataset.car.toLowerCase() === owner);
            if (match) match.selected = true;
            car.disabled = !!match;

            item = `${kind};${colors.map(c => c.slice(1).toUpperCase()).join(',')};${value}`;
            // Dragging in the colour picker fires continuously.
            clearTimeout(timer);
            timer = setTimeout(send, frame.src ? 120 : 0);
        };
    }

    for (const form of document.querySelectorAll('[data-cosmetic-form]')) {
        const find = selector => form.querySelector(selector);
        const input = name => find(`[name="Form.${name}"]`);
        const field = name => find(`[data-field="${name}"]`);
        const kind = input('Kind');
        const source = input('Source');
        const value = input('Value');
        const groups = [...value.querySelectorAll('optgroup')];
        const viewer = find('[data-viewer]');
        const show = viewer && connectViewer(viewer);

        const update = () => {
            const group = groups.find(g => g.dataset.kind === kind.value);
            const previous = value.value;

            value.replaceChildren(...(group ? [group] : []));
            if (group && [...group.children].some(o => o.value === previous))
                value.value = previous;

            const takesValue = groups.some(g => g.dataset.kind === kind.value)
                || kind.value === 'Wheel' || kind.value === 'Skin';
            field('value').hidden = !takesValue;
            find('[data-empty-value]').hidden = !takesValue || !!group;

            const labels = colors[kind.value] ?? [];
            const threeStop = kind.value === 'ThreeStopGradient';
            const lockStart = threeStop && input('LockStart').checked;
            field('colors').hidden = labels.length === 0;
            field('lock-start').hidden = !threeStop;
            field('start').hidden = !lockStart;
            for (const number of [1, 2]) {
                field(`color${number}`).hidden = labels.length < number;
                find(`[data-color-label="${number}"]`).textContent = labels[number - 1] ?? '';
            }

            if (show) {
                const chosen = labels.map((_, i) => input(`Color${i + 1}`).value);
                // The item stores a locked first stop after the other two.
                if (lockStart) chosen.push(input('StartColor').value);
                show(kind.value, takesValue && group ? value.value : '', chosen);
            }

            const stops = labels.map((_, i) => input(`Color${i + 1}`).value);
            if (lockStart)
                stops.unshift(input('StartColor').value);
            // A gradient without a locked first stop starts from whatever the car is painted.
            else if (threeStop)
                stops.unshift('#808080');
            const preview = find('[data-preview]');
            preview.hidden = stops.length === 0;
            preview.style.background = stops.length > 1 ? `linear-gradient(90deg, ${stops.join(', ')})` : stops[0] ?? '';

            for (const element of form.querySelectorAll('[data-source]')) {
                element.hidden = element.dataset.source !== source.value;
                for (const control of element.querySelectorAll('input, select'))
                    control.disabled = element.hidden;
            }

            const summary = find('[data-summary]');
            summary.hidden = false;
            summary.textContent = sources[source.value] ?? '';
        };

        form.addEventListener('input', update);
        form.addEventListener('change', update);
        update();
    }
})();
