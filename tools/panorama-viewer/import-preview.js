import { drawLayout, layoutChildren, parseLayout } from './layout.js';
import { gunGameBlockNames, gunGameClasses, gunGameExamples } from './gungame.js';

const variablePattern = /\{s:([^{}]+)\}/g;

function buildTree(layout) {
    const entries = new Map();
    const byNode = new Map();
    const ids = new Map();
    const variables = new Set();
    for (const node of layout.querySelectorAll('[id]')) {
        ids.set(node.id, (ids.get(node.id) ?? 0) + 1);
    }
    const gunGame = layout.getElementById('gungame_root');
    const blocks = [];

    function walk(node, parent, path) {
        const id = node.getAttribute('id');
        const key = id && ids.get(id) === 1 ? 'id:' + id : 'path:' + path;
        const firstClass = node.classList.item(0);
        const name = node.localName + (id ? ' #' + id : firstClass ? ' .' + firstClass : '');
        const entry = { key, node, parent, name };
        entries.set(key, entry);
        byNode.set(node, entry);
        if (gunGame?.contains(node) && node.classList.contains('gg-hidden') &&
            !node.parentElement.closest('.gg-hidden')) {
            entry.name = (gunGameBlockNames.get(id) ?? node.localName) + (id ? ' · #' + id : '');
            blocks.push(entry);
        }
        for (const match of (node.getAttribute('text') ?? '').matchAll(variablePattern)) variables.add(match[1]);
        entry.children = layoutChildren(node).map((child, index) => walk(child, entry, path + '.' + index));
        return entry;
    }

    const roots = layoutChildren(layout.documentElement).map((node, index) => walk(node, null, String(index)));
    const primary = blocks.length ? blocks : roots.length === 1 && roots[0].children.length ?
        roots[0].children : roots;
    return { entries, byNode, roots, primary, primaryEntries: new Set(primary), gunGame: Boolean(gunGame), variables };
}

function includes(entry, selected) {
    for (let current = entry; current; current = current.parent) {
        if (selected.has(current.key)) return true;
    }
    return false;
}

function ancestors(entries, selected) {
    const keys = new Set();
    for (const key of selected) {
        for (let current = entries.get(key)?.parent; current; current = current.parent) keys.add(current.key);
    }
    return keys;
}

export function createImportPreview(panel, render, mapPreviewUrl) {
    const tree = panel.querySelector('#layout-tree');
    const all = panel.querySelector('#show-all-blocks');
    const variable = panel.querySelector('#preview-variable');
    const value = panel.querySelector('#preview-value');
    const progress = panel.querySelector('#preview-progress');
    let draft;
    let model;
    let selected = new Set();
    let values = new Map();
    let parsed;
    let parsedSource;
    let lastCss = '';
    let checks = new Map();

    function updateChecks() {
        const context = ancestors(model.entries, selected);
        for (const [entry, checkbox] of checks) {
            checkbox.checked = includes(entry, selected);
            checkbox.indeterminate = !checkbox.checked && context.has(entry.key);
        }
    }

    function toggle(entry, checked) {
        if (checked) {
            selected.add(entry.key);
        } else {
            // If a container was selected, retain its other primary blocks when clearing this one.
            for (let current = entry.parent; current; current = current.parent) {
                if (!selected.delete(current.key)) continue;
                for (const other of model.primary) {
                    if (other !== entry && current.node.contains(other.node)) selected.add(other.key);
                }
            }
            for (const key of selected) {
                if (entry.node.contains(model.entries.get(key).node)) selected.delete(key);
            }
        }
        updateChecks();
        render();
    }

    function updateTree() {
        const openBranches = ancestors(model.entries, new Set(model.primary.map(entry => entry.key)));
        checks = new Map();

        function makeList(entries) {
            const list = document.createElement('ul');
            for (const entry of entries) {
                const item = document.createElement('li');
                const row = document.createElement('div');
                row.className = 'object-row';
                const name = document.createElement('span');
                name.textContent = entry.name;
                if (model.primaryEntries.has(entry)) {
                    const checkbox = document.createElement('input');
                    checkbox.type = 'checkbox';
                    const label = document.createElement('label');
                    label.append(checkbox, name);
                    checkbox.addEventListener('change', () => toggle(entry, checkbox.checked));
                    checks.set(entry, checkbox);
                    row.append(label);
                } else {
                    row.append(name);
                }
                const solo = document.createElement('button');
                solo.type = 'button';
                solo.textContent = 'Only';
                solo.setAttribute('aria-label', 'Show only ' + entry.name);
                if (entry.node.id) solo.dataset.panelId = entry.node.id;
                solo.addEventListener('click', () => {
                    selected = new Set([entry.key]);
                    updateChecks();
                    render();
                });
                row.append(solo);
                item.append(row);
                if (entry.children.length) {
                    const children = makeList(entry.children);
                    if (openBranches.has(entry.key)) {
                        item.append(children);
                    } else {
                        const details = document.createElement('details');
                        const summary = document.createElement('summary');
                        summary.textContent = 'Contents';
                        details.append(summary, children);
                        item.append(details);
                    }
                }
                list.append(item);
            }
            return list;
        }

        tree.replaceChildren(makeList(model.roots));
        if (!model.roots.length) tree.textContent = 'The XML has no panels to preview.';
        all.disabled = !model.primary.length;
        updateChecks();
    }

    function updateValue() {
        value.value = values.get(variable.value) ?? '';
    }

    function updateVariables() {
        const previous = variable.value;
        variable.replaceChildren(...Array.from(model.variables, key => new Option(key, key)));
        if (model.variables.has(previous)) variable.value = previous;
        variable.disabled = value.disabled = !model.variables.size;
        progress.closest('label').hidden = !model.gunGame;
        updateValue();
    }

    function setLayout(source, layout, reset) {
        const next = buildTree(layout);
        if (reset || model?.gunGame !== next.gunGame) {
            values = next.gunGame ? gunGameExamples() : new Map();
            progress.value = '8';
        }
        selected = reset ? new Set((next.gunGame ? next.primary.slice(0, 1) : next.primary).map(entry => entry.key)) :
            new Set([...selected].filter(key => next.entries.has(key)));
        model = next;
        parsed = layout;
        parsedSource = source;
        updateTree();
        updateVariables();
    }

    all.addEventListener('click', () => {
        selected = new Set(model.primary.map(entry => entry.key));
        updateChecks();
        render();
    });
    variable.addEventListener('change', updateValue);
    value.addEventListener('input', () => {
        values.set(variable.value, value.value);
        render();
    });
    progress.addEventListener('input', render);

    return {
        get draft() { return draft; },
        open(files) {
            const layout = parseLayout(files.xml);
            draft = { ...files, original: files };
            setLayout(files.xml, layout, true);
            lastCss = draft.css;
        },
        reset() {
            this.open(draft.original);
        },
        draw(doc, styled) {
            let xmlError;
            if (draft.xml !== parsedSource) {
                try {
                    setLayout(draft.xml, parseLayout(draft.xml), false);
                } catch (error) {
                    if (doc.body.classList.contains('imported-layout')) throw error;
                    xmlError = error;
                }
            }
            if (!xmlError) lastCss = draft.css;
            const context = ancestors(model.entries, selected);
            const step = Math.max(0, Math.min(20, Math.round(Number(progress.value))));
            drawLayout(doc, parsed, styled ? lastCss : '', node => {
                const entry = model.byNode.get(node);
                const included = includes(entry, selected);
                const reveal = selected.has(entry.key) || context.has(entry.key) ||
                    (included && model.primaryEntries.has(entry));
                const templateText = node.getAttribute('text');
                return {
                    hidden: !reveal && !included,
                    reveal,
                    className: model.gunGame ? gunGameClasses(node, values, step, reveal) : undefined,
                    text: templateText?.replaceAll(variablePattern, (token, key) => values.get(key) ?? token),
                };
            }, { mapPreviewUrl, imported: true });
            if (xmlError) throw xmlError;
            const resources = styled && /s2r:\/\/panorama\/images\/|\bStratum2\b/i.test(lastCss);
            return draft.xmlName + ' / ' + draft.cssName +
                (resources ? ' · Game images and fonts may use browser substitutes.' : '');
        },
    };
}
