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

    for (const form of document.querySelectorAll('[data-cosmetic-form]')) {
        const find = selector => form.querySelector(selector);
        const input = name => find(`[name="Form.${name}"]`);
        const field = name => find(`[data-field="${name}"]`);
        const kind = input('Kind');
        const source = input('Source');
        const value = input('Value');
        const groups = [...value.querySelectorAll('optgroup')];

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
