import { actions, configure, keyCodes, readMapPools } from './config.js';
import { drawLayout, importedLayoutStyles, parseLayout } from './layout.js';
import { createImportPreview } from './import-preview.js';
const maps = ['Ar Industrial', 'Aim Cache', 'de_dust2', 'de_inferno', 'de_mirage', 'de_nuke', 'de_ancient', 'de_anubis'];
const presets = {
    maps: {
        title: 'Maps Menu:',
        items: ['Simply Change Maps', 'Start Voting for Map', 'Vote to Change Map or Not',
            'Set Next Map', 'Switch Map Pool', 'Start Pool Vote'],
    },
};

const configForm = document.querySelector('#plugin-config');
const configuration = configure(configForm);
const poolSelect = document.querySelector('#map-pool');
let pools = new Map([['default', maps]]);
let config = configuration.read();
let sample;
let voteDeadline;
let selectedVote = -1;
let submenu = null;
let parentSelection = 0;
let timerText = '';

const template = document.querySelector('#template');
const preset = document.querySelector('#preset');
const xml = document.querySelector('#xml');
const css = document.querySelector('#css');
const styled = document.querySelector('#styled');
const status = document.querySelector('#status');
const refresh = document.querySelector('#refresh');
const saveXml = document.querySelector('#save-xml');
const saveCss = document.querySelector('#save-css');
const saveConfig = document.querySelector('#save-config');
const mode = document.querySelector('#preview-mode');
const importPanel = document.querySelector('#import-preview');
const layoutFiles = document.querySelector('#layout-files');
const frame = document.querySelector('iframe');
const stage = frame.parentElement;
new ResizeObserver(([entry]) => {
    frame.style.setProperty('--preview-scale', entry.contentRect.width / frame.offsetWidth);
}).observe(stage);

const workspace = document.querySelector('main');
for (const splitter of workspace.querySelectorAll('[data-split]')) {
    const axis = splitter.dataset.split;
    const columns = axis === 'columns';
    const minimum = Number(splitter.getAttribute('aria-valuemin'));
    const maximum = Number(splitter.getAttribute('aria-valuemax'));
    const read = () => Number(splitter.getAttribute('aria-valuenow'));
    const update = value => {
        const percent = Math.max(minimum, Math.min(maximum, Math.round(value)));
        workspace.style.setProperty('--' + axis, percent + '%');
        splitter.setAttribute('aria-valuenow', percent);
    };
    let drag;
    const coordinate = event => columns ? event.clientX : event.clientY;
    splitter.addEventListener('pointerdown', event => {
        if (event.button !== 0) return;
        const style = getComputedStyle(workspace);
        const size = columns
            ? workspace.clientWidth - parseFloat(style.paddingLeft) - parseFloat(style.paddingRight)
            : workspace.clientHeight - parseFloat(style.paddingTop) - parseFloat(style.paddingBottom);
        drag = { start: coordinate(event), percent: read(), size };
        splitter.setPointerCapture(event.pointerId);
        event.preventDefault();
        splitter.focus();
    });
    splitter.addEventListener('pointermove', event => {
        if (drag) update(drag.percent + 100 * (coordinate(event) - drag.start) / drag.size);
    });
    splitter.addEventListener('lostpointercapture', () => { drag = null; });
    splitter.addEventListener('keydown', event => {
        const previous = columns ? 'ArrowLeft' : 'ArrowUp';
        const next = columns ? 'ArrowRight' : 'ArrowDown';
        const values = { [previous]: read() - 2, [next]: read() + 2, Home: minimum, End: maximum };
        if (!Object.hasOwn(values, event.key)) return;
        event.preventDefault();
        event.stopPropagation();
        update(values[event.key]);
    });
}

const drafts = new Map();
const rows = 6;
const mapVoteLimit = 5;
const extraVoteOptions = new Map([
    ['ggmc-vote-skip', 'No Vote'],
    ['ggmc-vote-extend', 'Extend Map'],
]);
const backgroundUrl = new URL('./preview-background.png', import.meta.url).href;
const mapPreviewUrl = new URL('./default.png', import.meta.url).href;
let templates;
let active;
let selection = 0;
let closed = false;
let loadVersion = 0;
const applyCss = { import: true, mapchooser: true };
const imported = createImportPreview(importPanel, () => render(), mapPreviewUrl);
const importing = () => mode.value === 'import';

const frameReady = new Promise(resolve => {
    frame.addEventListener('load', resolve, { once: true });
    frame.srcdoc = '<!doctype html><html lang="en"><meta charset="utf-8">' +
        '<meta http-equiv="Content-Security-Policy" content="default-src \'none\'; style-src \'unsafe-inline\'; img-src ' +
        location.origin + '">' +
        '<style>* { box-sizing: border-box; } html, body { height: 100%; overflow: hidden; }' +
        'body { margin: 0; font-family: Arial, sans-serif; color: #e7edf5; background: #141c24; isolation: isolate; }' +
        'body::before { content: ""; position: fixed; inset: 0; z-index: -1; transform: scale(2); ' +
        'transform-origin: left center; ' +
        'background: url("' + backgroundUrl + '") left center / cover no-repeat; }' +
        'panel, label, button { --panorama-display: initial; --panorama-flow: initial;' +
        'display: var(--panorama-display, var(--panorama-flow, block)); }' +
        'button { appearance: none; border: 0; background: transparent; color: inherit; font: inherit; text-align: left; }' +
        '[hidden] { display: none !important; }' +
        'body:where(:not(.imported-layout)) > .ggmc-screen { display: grid; min-height: 100%;' +
        'grid-template: minmax(0, 1fr) / minmax(0, 1fr); }' +
        importedLayoutStyles + '</style><style id="layout-styles"></style>' +
        '<style>:where(body:not(.imported-layout)) #ggmc-menu:not(.ggmc-map-vote) { margin-left: 4vw; align-self: center; }' +
        ':where(body:not(.imported-layout)) #ggmc-menu.ggmc-map-vote { justify-self: center; }</style>' +
        '<body></body></html>';
});

function showStatus(message, error = false) {
    status.textContent = message;
    status.classList.toggle('error', error);
}

async function getJson(url) {
    const response = await fetch(url, { cache: 'no-cache' });
    if (!response.ok) throw new Error('Could not load templates (HTTP ' + response.status + ')');
    return response.json();
}

function setEditors(draft) {
    xml.value = draft?.xml ?? '';
    css.value = draft?.css ?? '';
    xml.disabled = css.disabled = saveXml.disabled = saveCss.disabled = refresh.disabled = !draft;
}

async function loadTemplate(name, fromDisk = false) {
    if (importing()) return;
    const version = ++loadVersion;
    template.disabled = refresh.disabled = true;
    try {
        if (fromDisk) {
            const fresh = await getJson('./templates.json');
            if (version !== loadVersion) return;
            templates = fresh;
        }
        if (!Object.hasOwn(templates, name)) throw new Error('This template is no longer available.');
        if (fromDisk || !drafts.has(name)) drafts.set(name, { ...templates[name] });
        active = name;
        setEditors(drafts.get(name));
        if (fromDisk) resetScenario();
        else render();
    } catch (error) {
        if (version === loadVersion) {
            if (active) template.value = active;
            showStatus(error.message, true);
        }
    } finally {
        if (version === loadVersion) {
            template.disabled = false;
            refresh.disabled = !active;
        }
    }
}

function controls() {
    const mode = config.MenuSettings.PanoramaControlMode;
    return { keyboard: mode !== 'mouse', mouse: mode !== 'wasd' };
}

function resetScenario() {
    selection = 0;
    closed = false;
    submenu = null;
    selectedVote = -1;
    const settings = config.VoteSettings;
    const pool = pools.get(poolSelect.value);
    if (preset.value === 'maps') {
        sample = { ...presets.maps, mode: config.MenuSettings.MapChooserAdminMenu };
    } else if (preset.value === 'nominate') {
        sample = { title: 'Choose map:', items: pool, previews: true,
            mode: settings.NominationsMenuMode, enabled: settings.AllowNominate };
    } else {
        const maps = pool.slice(0, Math.max(1, Math.min(mapVoteLimit, settings.MapsInVote)));
        sample = { title: 'Choose map:', items: [
            ...maps,
            ...(settings.IncludeNoVote ? ['No Vote'] : []),
            ...(settings.ExtendMapInVote ? ['Extend Map'] : []),
        ], mapCount: maps.length, previews: true, mode: settings.EndMapVoteMenuMode, enabled: config.RTVSettings.AllowRTV };
    }
    voteDeadline = preset.value === 'rtv' ? Date.now() + settings.VotingTime * 1000 : null;
    render();
}

function secondsRemaining() {
    return voteDeadline === null ? null : Math.max(0, Math.ceil((voteDeadline - Date.now()) / 1000));
}

function locked() {
    return selectedVote !== -1 || secondsRemaining() === 0;
}

function showingMapVote() {
    return preset.value === 'rtv' && active === 'map_votes_template.xml';
}

function samplePanels(current) {
    const mapVote = showingMapVote();
    const pageStart = mapVote ? 0 : Math.floor(selection / rows) * rows;
    const { keyboard, mouse } = controls();
    const keys = config.MenuSettings;
    const timer = secondsRemaining();
    const hint = '[' + keys.Exit + '] Exit';
    const panels = {
        'ggmc-menu': { shown: true, mouse, 'ggmc-map-vote': mapVote },
        'ggmc-title': { text: current.title },
        'ggmc-timer': { text: String(timer ?? ''), shown: timer !== null },
        'ggmc-controls': { text: locked() ? hint :
            '[' + keys.ScrollUp + '/' + keys.ScrollDown + '] Move   [' + keys.Choose + '] Select   ' +
            (submenu ? '[' + keys.Back + '] Back   ' : '') + hint, shown: keyboard },
        'ggmc-close': { shown: mouse },
        'ggmc-back': { shown: mouse && Boolean(submenu) && !locked() },
        'ggmc-prev': { shown: mouse && pageStart > 0 && !locked() },
        'ggmc-next': { shown: !mapVote && mouse && pageStart + rows < current.items.length && !locked() },
        'ggmc-close-label': { text: 'Exit' },
        'ggmc-back-label': { text: 'Back' },
    };
    function itemPanel(id, itemIndex) {
        const name = current.items[itemIndex];
        const showCount = timer !== null && keys.DisplayVotesCount && Boolean(name);
        panels[id] = { shown: Boolean(name), selected: keyboard && itemIndex === selection, disabled: locked() };
        panels[id + '-name'] = { text: name ?? '' };
        panels[id + '-count'] = { text: itemIndex === selectedVote ? '1' : '0', shown: showCount };
        return name;
    }
    for (let index = 0; index < rows; index++) {
        const id = 'ggmc-row-' + index;
        const name = itemPanel(id, mapVote && index >= current.mapCount ? -1 : pageStart + index);
        panels[id + '-preview'] = { shown: Boolean(name && current.previews && keys.ShowMapThumbnails &&
            name !== 'No Vote' && name !== 'Extend Map') };
    }
    if (mapVote) {
        panels['ggmc-vote-extras'] = { shown: current.items.length > current.mapCount };
        for (const [id, label] of extraVoteOptions)
            itemPanel(id, current.items.indexOf(label, current.mapCount));
    }
    return panels;
}

function render(message) {
    const doc = frame.contentDocument;
    if (importing()) {
        try {
            if (imported.draft) {
                showStatus(imported.draw(doc, styled.checked));
            } else {
                doc.getElementById('layout-styles').textContent = '';
                doc.body.classList.remove('imported-layout');
                doc.body.replaceChildren();
                showStatus('Choose an XML and CSS file, then select Load files.');
            }
        } catch (error) {
            showStatus(error.message, true);
        }
        return;
    }
    if (!active || !sample) return;
    let layout;
    try {
        layout = parseLayout(xml.value);
    } catch (error) {
        if (doc.body.classList.contains('imported-layout')) {
            doc.getElementById('layout-styles').textContent = '';
            doc.body.classList.remove('imported-layout');
            doc.body.replaceChildren();
        }
        showStatus(error.message, true);
        return;
    }
    timerText = layout.getElementById('ggmc-timer')?.getAttribute('text') ?? '';
    const panels = samplePanels(submenu ?? sample);
    const { mouse } = controls();
    drawLayout(doc, layout, styled.checked ? css.value : '', node => {
        const id = node.getAttribute('id');
        const state = Object.hasOwn(panels, id) ? panels[id] : {};
        const className = [node.getAttribute('class') ?? '',
            ...['shown', 'selected', 'mouse', 'disabled', 'ggmc-map-vote'].filter(key => state[key])].join(' ');
        return {
            className, focusable: mouse,
            text: node.localName === 'Label' ?
                (node.getAttribute('text') ?? '').replaceAll('{s:value}', state.text ?? '') : undefined,
        };
    }, { mapPreviewUrl });
    doc.getElementById('ggmc-menu')?.toggleAttribute('hidden', closed || sample.mode !== 'panorama' || sample.enabled === false);
    const draft = drafts.get(active);
    const state = sample.enabled === false ? 'This command is disabled in the configuration.' :
        sample.mode !== 'panorama' ? 'The configuration uses ' + sample.mode + '. Select panorama to preview this menu.' :
        closed ? 'Menu closed. Select Refresh to restart the scenario.' :
        secondsRemaining() === 0 ? 'Voting has ended.' : active + ' / ' + draft.cssName;
    showStatus(message ?? state);
}

function download(content, filename) {
    if (!filename) return;
    const url = URL.createObjectURL(new Blob([content], {
        type: filename.endsWith('.json') ? 'application/json' : 'text/plain;charset=utf-8',
    }));
    const link = document.createElement('a');
    link.href = url;
    link.download = filename;
    link.click();
    setTimeout(() => URL.revokeObjectURL(url), 1000);
}

function canInteract() {
    return !importing() && sample?.mode === 'panorama' && sample.enabled !== false && !closed;
}

function runAction(action, row) {
    if (!canInteract()) return;
    if (action === 'close') {
        closed = true;
        render();
        return;
    }
    if (locked()) return;
    const current = submenu ?? sample;
    const mapVote = showingMapVote();
    const pageStart = mapVote ? 0 : Math.floor(selection / rows) * rows;
    if (action === 'up' || action === 'down') {
        selection = (selection + current.items.length + (action === 'up' ? -1 : 1)) % current.items.length;
    } else if (action === 'prev' || action === 'next') {
        if (mapVote) return;
        selection = Math.max(0, Math.min(current.items.length - 1, pageStart + (action === 'prev' ? -rows : rows)));
    } else if (action === 'back' && submenu) {
        submenu = null;
        selection = parentSelection;
    } else if (action === 'select') {
        const index = row === undefined ? selection : pageStart + row;
        const item = current.items[index];
        if (item === undefined) return;
        if (preset.value === 'maps' && !submenu && [0, 3, 4].includes(index)) {
            parentSelection = index;
            submenu = index === 4 ? { title: 'Choose map pool:', items: [...pools.keys()] } :
                { title: 'Choose map:', items: pools.get(poolSelect.value), previews: true };
            selection = 0;
        } else {
            if (preset.value === 'rtv') {
                selectedVote = index;
                closed = !config.VoteSettings.EndMapVoteKeepPanorama;
            } else {
                if (submenu && parentSelection === 4) poolSelect.value = item;
                closed = true;
            }
            render('Selected: ' + item + '.');
            return;
        }
    }
    render();
}

function handleKey(event) {
    if (!canInteract() || !controls().keyboard || event.altKey || event.ctrlKey || event.metaKey ||
        event.target.closest?.('textarea, select, input') ||
        (event.target.ownerDocument === document && event.target.closest?.('button'))) return;
    const field = Object.keys(actions).find(name =>
        keyCodes[config.MenuSettings[name]] === event.code ||
        (config.MenuSettings[name] === 'Shift' && event.code === 'ShiftRight'));
    if (!field) return;
    event.preventDefault();
    runAction(actions[field]);
}

function updateConfig() {
    if (!configForm.reportValidity()) return false;
    config = configuration.read();
    resetScenario();
    return true;
}

function updatePools() {
    poolSelect.replaceChildren(...Array.from(pools.keys(), name => new Option(name, name)));
    if (pools.has('default')) poolSelect.value = 'default';
}

function importFile(id, apply) {
    const input = document.getElementById(id);
    input.addEventListener('change', async () => {
        const file = input.files[0];
        if (!file) return;
        try {
            apply(JSON.parse((await file.text()).replace(/^\uFEFF/, '')));
        } catch (error) {
            showStatus(error.message, true);
        } finally {
            input.value = '';
        }
    });
}

updatePools();
importFile('config-file', data => {
    configuration.import(data);
    updateConfig();
});
importFile('map-file', data => {
    pools = readMapPools(data);
    updatePools();
    resetScenario();
});
configForm.addEventListener('submit', event => event.preventDefault());
configForm.addEventListener('change', event => {
    if (event.target.closest('[data-config-section]')) updateConfig();
});
saveConfig.addEventListener('click', () => {
    if (!configForm.reportValidity()) return;
    const exported = configuration.read();
    const keys = Object.keys(actions).map(name => exported.MenuSettings[name]);
    if (new Set(keys).size !== keys.length) {
        showStatus('Assign a different key to each menu action.', true);
        return;
    }
    download(JSON.stringify(exported, null, 2) + '\n', 'GG1MapChooser.json');
});
poolSelect.addEventListener('change', resetScenario);
template.addEventListener('change', () => loadTemplate(template.value));
refresh.addEventListener('click', () => {
    if (!importing()) {
        loadTemplate(template.value, true);
        return;
    }
    ++loadVersion;
    imported.reset();
    setEditors(imported.draft);
    render();
});
mode.addEventListener('change', () => {
    ++loadVersion;
    const showImport = importing();
    styled.checked = applyCss[mode.value];
    configForm.hidden = saveConfig.hidden = showImport;
    importPanel.hidden = !showImport;
    refresh.title = showImport ? 'Restore the imported XML and CSS and reset the preview' :
        'Reload the current template and discard its draft, then restart the scenario';
    template.disabled = !templates;
    if (showImport) {
        setEditors(imported.draft);
        render();
    } else if (active) {
        setEditors(drafts.get(active));
        resetScenario();
    } else if (templates && template.value) {
        resetScenario();
        loadTemplate(template.value);
    } else {
        setEditors();
        frame.contentDocument.getElementById('layout-styles').textContent = '';
        frame.contentDocument.body.replaceChildren();
        showStatus('No MapChooser templates are available.', true);
    }
});
layoutFiles.addEventListener('submit', async event => {
    event.preventDefault();
    if (!importing()) return;
    const xmlFile = layoutFiles.querySelector('#layout-xml').files[0];
    const cssFile = layoutFiles.querySelector('#layout-css').files[0];
    if (!xmlFile || !cssFile) return;
    const version = ++loadVersion;
    try {
        const [xmlSource, cssSource] = await Promise.all([xmlFile.text(), cssFile.text()]);
        if (version !== loadVersion) return;
        imported.open({ xml: xmlSource, css: cssSource, xmlName: xmlFile.name, cssName: cssFile.name });
        layoutFiles.reset();
        setEditors(imported.draft);
        render();
    } catch (error) {
        if (version === loadVersion) showStatus(error.message, true);
    }
});
preset.addEventListener('change', async () => {
    const suggested = preset.value === 'maps' ? 'admin_template.xml' : 'map_votes_template.xml';
    resetScenario();
    if (Object.hasOwn(templates ?? {}, suggested) && active !== suggested) {
        template.value = suggested;
        await loadTemplate(suggested);
    }
});
styled.addEventListener('change', () => {
    applyCss[mode.value] = styled.checked;
    render();
});
for (const editor of [xml, css]) {
    editor.addEventListener('input', () => {
        const draft = importing() ? imported.draft : drafts.get(active);
        if (!draft) return;
        draft[editor.id] = editor.value;
        render();
    });
}
saveXml.addEventListener('click', () => download(xml.value, importing() ? imported.draft?.xmlName : active));
saveCss.addEventListener('click', () => download(css.value,
    importing() ? imported.draft?.cssName : drafts.get(active)?.cssName));
document.addEventListener('keydown', handleKey);

await frameReady;
setEditors();
mode.disabled = false;
frame.contentDocument.addEventListener('keydown', handleKey);
frame.contentDocument.addEventListener('click', event => {
    if (importing() || !controls().mouse) return;
    const button = event.target.closest('button')?.id;
    const row = button?.match(/^ggmc-row-([0-5])$/);
    const extra = extraVoteOptions.get(button);
    const mapVote = showingMapVote();
    if (row && (!mapVote || Number(row[1]) < sample.mapCount)) runAction('select', Number(row[1]));
    else if (mapVote && extra) runAction('select', sample.items.indexOf(extra, sample.mapCount));
    else if (['ggmc-prev', 'ggmc-next', 'ggmc-back', 'ggmc-close'].includes(button)) runAction(button.slice(5));
    frame.contentWindow.focus();
});
let previousTime;
setInterval(() => {
    if (!canInteract()) return;
    const time = secondsRemaining();
    if (time === previousTime) return;
    previousTime = time;
    if (time === null) return;
    const doc = frame.contentDocument;
    const timer = doc.getElementById('ggmc-timer');
    if (timer) timer.textContent = timerText.replaceAll('{s:value}', String(time));
    if (time === 0) render();
}, 250);

try {
    templates = await getJson('./templates.json');
    const names = Object.keys(templates);
    if (!names.length) throw new Error('No Panorama XML templates were found.');
    template.replaceChildren(...names.map(name => new Option(name, name)));
    if (!importing()) {
        resetScenario();
        await loadTemplate(template.value);
    }
} catch (error) {
    if (!importing()) showStatus(error.message, true);
}
