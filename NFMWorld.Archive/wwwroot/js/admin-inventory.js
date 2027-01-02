(() => {
    const form = document.getElementById('inventory-batch');
    const rows = Array.from(form.querySelectorAll('tbody tr'), row => ({
        row, box: row.querySelector('input'), text: row.textContent.toLowerCase()
    }));
    const search = form.querySelector('#inventory-search');
    const ownership = form.querySelector('#ownership');
    const kind = form.querySelector('#kind');
    const tier = form.querySelector('#tier');
    const grant = form.querySelector('[value="grant"]');
    const revoke = form.querySelector('[value="revoke"]');

    function refresh() {
        const query = search.value.trim().toLowerCase();
        let visible = 0, owned = 0, missing = 0;
        for (const { row, box, text } of rows) {
            const data = row.dataset;
            const matches = ownership.value === 'selected' ? box.checked
                : !ownership.value || ownership.value === data.ownership;
            row.hidden = !matches || !text.includes(query)
                || (!!kind.value && kind.value !== data.kind)
                || (!!tier.value && tier.value !== data.tier);
            if (!row.hidden) visible++;
            if (box.checked) {
                if (data.ownership === 'owned') owned++;
                else missing++;
            }
        }
        form.querySelector('#selection-count').value = `${visible} visible · ${owned + missing} selected across all filters`;
        grant.disabled = !missing;
        revoke.disabled = !owned;
        grant.textContent = `Grant selected (${missing})`;
        revoke.textContent = `Revoke selected (${owned})`;
        revoke.dataset.confirmation = `Revoke ${owned} owned item(s) across all filters from ${form.dataset.username}?`;
    }

    function select(checked, all = false) {
        for (const { row, box } of rows)
            if (all || !row.hidden) box.checked = checked;
        refresh();
    }

    form.querySelector('#select-visible').onclick = () => select(true);
    form.querySelector('#clear-visible').onclick = () => select(false);
    form.querySelector('#clear-all').onclick = () => select(false, true);
    form.addEventListener('input', refresh);
    search.addEventListener('keydown', event => {
        if (event.key === 'Enter') event.preventDefault();
    });
    refresh();
})();
