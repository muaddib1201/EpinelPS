// A single listbox lives outside the responsive table so the last row can open upwards.
const mailItems = (() => {
    const catalogs = new Map();
    const picker = document.getElementById('mailItemOptions');
    const itemType = '5';
    const positiveInt = value => /^\d+$/.test(value) && +value > 0 && +value <= 2147483647;
    const t = key => i18n.t('mail.' + key);
    let owner, matches, active;

    function normalize(value) {
        // NFKC also handles full-width digits and the single code point Ⅰ.
        return value.normalize('NFKC').trim().toLowerCase()
            .replace(/(^|[^a-z])(iii|ii|i)$/u, (_, prefix, roman) => prefix + roman.length)
            .replace(/\s+/g, '').replace(/(\d)小[时時]$/, '$1h');
    }

    function load(type) {
        const key = type + ':' + i18n.currentLang;
        if (!catalogs.has(key)) {
            const url = '/adminapi/searchGameData?' + new URLSearchParams({type, lang: i18n.currentLang});
            const request = fetch(url).then(response => {
                if (!response.ok) throw new Error(response.status);
                return response.json();
            }).then(rows => rows.map(({id, name, icon, aliases = []}) => ({
                id: String(id), name, icon, keys: [name, ...aliases].filter(Boolean).map(normalize)
            }))).catch(() => {
                catalogs.delete(key);
                return null;
            });
            catalogs.set(key, request);
        }
        return catalogs.get(key);
    }

    function hide() {
        if (owner) {
            owner.setAttribute('aria-expanded', 'false');
            owner.removeAttribute('aria-activedescendant');
        }
        owner = null;
        picker.hidden = true;
        picker.replaceChildren();
    }

    function position() {
        if (!owner) return;
        const rect = owner.getBoundingClientRect();
        const below = innerHeight - rect.bottom;
        const above = below < 210 && rect.top > below;
        const width = Math.min(Math.max(rect.width, 280), innerWidth - 16);
        Object.assign(picker.style, {
            width: width + 'px',
            left: Math.max(8, Math.min(rect.left, innerWidth - width - 8)) + 'px',
            maxHeight: Math.min(272, Math.max(60, (above ? rect.top : below) - 12)) + 'px',
            top: above ? 'auto' : rect.bottom + 4 + 'px',
            bottom: above ? innerHeight - rect.top + 4 + 'px' : 'auto'
        });
    }

    function addIcon(container, item, lazy) {
        if (!item.icon || !/^[a-z0-9_.-]+$/.test(item.icon)) return;
        const image = document.createElement('img');
        image.className = 'mail-item-icon';
        image.alt = '';
        if (lazy) image.loading = 'lazy';
        image.addEventListener('error', () => image.remove(), {once: true});
        image.src = '/admin/assets/item-icons/' + item.icon + '.png';
        container.prepend(image);
    }

    function clearSelection(input) {
        delete input.dataset.id;
        input.parentElement.querySelector('.mail-item-icon')?.remove();
    }

    function choose(input, item) {
        const select = input.closest('tr').querySelector('select');
        if (select.value === '0') select.value = itemType;
        input.value = item.name + ' · ' + item.id;
        clearSelection(input);
        input.dataset.id = item.id;
        addIcon(input.parentElement, item, false);
        if (owner === input) hide();
    }

    function exact(items, query) {
        const found = items.filter(item => item.id === query || item.keys.includes(query));
        return found.length === 1 ? found[0] : null;
    }

    function show(input, items) {
        hide();
        owner = input;
        active = -1;
        const q = normalize(input.value);
        const rank = item => item.id === q || item.keys.includes(q) ? 0
            : item.id.startsWith(q) || item.keys.some(k => k.startsWith(q)) ? 1 : 2;
        matches = (items || []).filter(item => item.id.includes(q) || item.keys.some(k => k.includes(q)))
            .sort((a, b) => rank(a) - rank(b) || a.id - b.id);
        if (!matches.length) {
            picker.textContent = t(items ? 'noMatch' : 'loadFailed');
        }
        // Keep all matches reachable even when many IDs share a name.
        matches.forEach((item, i) => {
            const option = document.createElement('div');
            option.id = 'mailOption' + i;
            option.setAttribute('role', 'option');
            option.textContent = item.name;
            addIcon(option, item, true);
            const code = document.createElement('span');
            code.textContent = item.id;
            option.append(code);
            option.addEventListener('click', () => choose(input, item));
            picker.append(option);
        });
        input.setAttribute('aria-expanded', 'true');
        picker.hidden = false;
        picker.scrollTop = 0;
        position();
    }

    function bind(row) {
        const select = row.querySelector('select');
        const input = row.querySelector('.item-id-input');
        const quantity = row.querySelector('.item-count');
        let items, request;
        function search() {
            if (input.dataset.id || !input.value.trim()) return hide();
            const pending = request = load(select.value === '0' ? itemType : select.value);
            pending.then(result => {
                if (request !== pending || input.dataset.id || !input.isConnected) return;
                items = result;
                if (document.activeElement === input) show(input, items);
                else resolve();
            });
        }
        function resolve() {
            if (input.dataset.id || !items || !input.value.trim()) return;
            const item = exact(items, normalize(input.value));
            if (item) choose(input, item);
        }
        select.addEventListener('change', () => {
            request = items = null;
            input.value = '';
            clearSelection(input);
            hide();
        });
        input.addEventListener('input', () => {
            clearSelection(input);
            search();
        });
        input.addEventListener('focus', () => {
            if (input.dataset.id) input.select();
            else search();
        });
        input.addEventListener('blur', () => {
            if (owner === input) hide();
            resolve();
        });
        input.addEventListener('keydown', event => {
            if (event.isComposing || event.keyCode === 229) return;
            if (event.key === 'Enter') event.preventDefault();
            if (owner !== input) return;
            if (event.key === 'Escape') return hide();
            if (!matches.length) return;
            if (event.key === 'Enter') {
                const item = matches[active] || exact(matches, normalize(input.value)) ||
                    (matches.length === 1 ? matches[0] : null);
                if (item) {
                    choose(input, item);
                    quantity.focus();
                }
            } else if (event.key === 'ArrowDown' || event.key === 'ArrowUp') {
                event.preventDefault();
                const step = event.key === 'ArrowDown' ? 1 : -1;
                active = active < 0 ? (step === 1 ? 0 : matches.length - 1)
                    : (active + step + matches.length) % matches.length;
                picker.querySelector('[aria-selected]')?.removeAttribute('aria-selected');
                const option = picker.children[active];
                option.setAttribute('aria-selected', 'true');
                input.setAttribute('aria-activedescendant', option.id);
                option.scrollIntoView({block: 'nearest'});
            }
        });
        row.resolveItem = resolve;
    }

    function attachments(rows) {
        const result = [];
        for (const row of rows) {
            row.resolveItem();
            const type = row.querySelector('select').value;
            const input = row.querySelector('.item-id-input');
            const id = input.dataset.id || input.value.trim();
            const count = row.querySelector('.item-count').value.trim();
            if (type === '0' && !id && !count) continue;
            if (type === '0' || (id && !positiveInt(id)) || (!id && type === itemType))
                throw new Error(t('chooseItem'));
            if (!positiveInt(count)) throw new Error(t('invalidCount'));
            result.push({Type: type, Id: id || '0', Count: count});
        }
        return result;
    }

    picker.addEventListener('mousedown', e => e.preventDefault());
    window.addEventListener('resize', position);
    window.addEventListener('scroll', position, true);
    return {bind, attachments};
})();
