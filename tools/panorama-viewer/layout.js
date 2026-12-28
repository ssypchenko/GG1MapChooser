const tags = new Map([['Panel', 'panel'], ['Label', 'label'], ['Button', 'button']]);
const excluded = new Set(['styles', 'scripts', 'include']);
const axis = { left: 'start', top: 'start', center: 'center', right: 'end', bottom: 'end' };

export const importedLayoutStyles = `
    .imported-layout { display: grid; grid-template: minmax(0, 1fr) / minmax(0, 1fr); }
    :where(.imported-layout [data-panorama-panel]) {
        --panorama-direction: initial;
        --panorama-horizontal: start;
        --panorama-vertical: start;
    }
    .imported-layout [data-panorama-panel] {
        grid-area: 1 / 1;
        justify-self: var(--panorama-horizontal);
        align-self: var(--panorama-vertical);
        min-width: 0;
        min-height: 0;
    }
    .imported-layout :is(panel, button)[data-panorama-panel] {
        display: var(--panorama-display, var(--panorama-flow, grid));
        grid-template: minmax(0, auto) / minmax(0, auto);
    }
    .imported-layout > [data-panorama-panel] { justify-self: stretch; align-self: stretch; }
    .imported-layout :is([data-flow="down"], [data-flow="up"]) > [data-panorama-panel] {
        align-self: var(--panorama-horizontal);
    }
    .imported-layout [hidden] { display: none !important; }
`;

export function parseLayout(source) {
    const layout = new DOMParser().parseFromString(source, 'application/xml');
    const error = layout.querySelector('parsererror');
    if (error) throw new Error(error.textContent.trim());
    if (layout.documentElement.localName !== 'root') throw new Error('The XML root element must be <root>.');
    if (layout.doctype) throw new Error('Panorama layouts cannot contain a document type declaration.');
    return layout;
}

export function layoutChildren(node) {
    return Array.from(node.children).filter(child => !excluded.has(child.localName.toLowerCase()));
}

function browserCss(source, mapPreviewUrl, imported) {
    const css = source
        .replace(/flow-children\s*:\s*(down|up|right|left)\b/gi, (_, value) => {
            const direction = value.toLowerCase();
            return '--panorama-flow: flex; --panorama-direction: ' + direction + '; flex-direction: ' +
                ({ down: 'column', up: 'column-reverse', right: 'row', left: 'row-reverse' })[direction];
        })
        .replace(/width\s*:\s*fill-parent-flow\(\s*([\d.]+)\s*\)/gi, 'min-width: 0; flex: $1 1 0')
        .replace(/vertical-align\s*:\s*(top|center|bottom)\b/gi, (_, align) =>
            (imported ? '--panorama-vertical: ' : 'align-self: ') + axis[align.toLowerCase()])
        .replace(/visibility\s*:\s*(collapse|visible)\b/gi, (_, visibility) =>
            '--panorama-display: ' + (visibility.toLowerCase() === 'collapse' ? 'none' : 'initial'))
        .replace(/url\(\s*["']?s2r:\/\/panorama\/images\/custom_game\/mappreview\/default\.vtex["']?\s*\)/gi,
            'url("' + mapPreviewUrl + '")');
    if (!imported) return css;

    return css
        .replace(/width\s*:\s*fit-children\b/gi, 'width: fit-content')
        .replace(/horizontal-align\s*:\s*(left|center|right)\b/gi,
            (_, align) => '--panorama-horizontal: ' + axis[align.toLowerCase()])
        .replace(/\bclip\s*:\s*rect\(\s*([\d.]+)%,\s*([\d.]+)%,\s*([\d.]+)%,\s*([\d.]+)%\s*\)/gi,
            (_, top, right, bottom, left) => 'clip-path: inset(' + top + '% ' + (100 - right) + '% ' +
                (100 - bottom) + '% ' + left + '%)')
        .replace(/transition-property\s*:\s*clip\b(?!-)/gi, 'transition-property: clip-path')
        .replace(/overflow\s*:\s*noclip\b/gi, 'overflow: visible')
        .replace(/text-shadow\s*:\s*([-\d.]+px\s+[-\d.]+px\s+[-\d.]+px)\s+[\d.]+\s+/gi,
            'text-shadow: $1 ')
        .replace(/url\(\s*["']?s2r:\/\/panorama\/images\/hud\/armor\.vsvg["']?\s*\)/gi,
            'url("' + new URL('./armour-outline.svg', import.meta.url).href + '")')
        .replace(/url\(\s*["']?s2r:\/\/[^)]+\)/gi, 'none');
}

function convert(node, target, describe, imported) {
    const tag = tags.get(node.localName) ?? (imported ? 'panel' : null);
    if (!tag) {
        for (const child of layoutChildren(node)) convert(child, target, describe, imported);
        return;
    }
    const state = describe(node);
    const element = target.ownerDocument.createElement(tag);
    const id = node.getAttribute('id');
    if (id) element.id = id;
    element.className = state.className ?? node.getAttribute('class') ?? '';
    if (imported) element.setAttribute('data-panorama-panel', '');
    if (state.hidden) element.hidden = true;
    if (state.reveal) element.style.setProperty('--panorama-display', 'initial');
    if (tag === 'button' && state.focusable === false) element.tabIndex = -1;
    if (state.text !== undefined) element.textContent = state.text;
    target.append(element);
    for (const child of layoutChildren(node)) convert(child, element, describe, imported);
}

export function drawLayout(doc, layout, css, describe, { mapPreviewUrl, imported = false } = {}) {
    const fragment = doc.createDocumentFragment();
    for (const node of layoutChildren(layout.documentElement)) convert(node, fragment, describe, imported);
    doc.getElementById('layout-styles').textContent = browserCss(css, mapPreviewUrl, imported);
    doc.body.classList.toggle('imported-layout', imported);
    doc.body.replaceChildren(fragment);
    if (!imported) return;

    // Flex alignment depends on the parent's direction after the stylesheet has been applied.
    const flows = Array.from(doc.querySelectorAll('[data-panorama-panel]'), element =>
        [element, doc.defaultView.getComputedStyle(element).getPropertyValue('--panorama-direction').trim()]);
    for (const [element, flow] of flows) {
        if (flow) element.dataset.flow = flow;
    }
}
