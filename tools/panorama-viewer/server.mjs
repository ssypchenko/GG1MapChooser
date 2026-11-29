import { createServer } from 'node:http';
import { copyFile, mkdir, readFile, readdir, writeFile } from 'node:fs/promises';

const panorama = new URL('../../Panorama/panorama/', import.meta.url);
const layouts = new URL('layout/custom_game/', panorama);
const styles = new URL('styles/custom_game/', panorama);
const staticFiles = new Map([
    ['/', [new URL('index.html', import.meta.url), 'text/html; charset=utf-8']],
    ['/armour-outline.svg', [new URL('armour-outline.svg', import.meta.url), 'image/svg+xml']],
    ['/viewer.css', [new URL('viewer.css', import.meta.url), 'text/css']],
    ['/viewer.js', [new URL('viewer.js', import.meta.url), 'text/javascript']],
    ['/config.js', [new URL('config.js', import.meta.url), 'text/javascript']],
    ['/layout.js', [new URL('layout.js', import.meta.url), 'text/javascript']],
    ['/import-preview.js', [new URL('import-preview.js', import.meta.url), 'text/javascript']],
    ['/gungame.js', [new URL('gungame.js', import.meta.url), 'text/javascript']],
    ['/preview-background.png', [new URL('preview-background.png', import.meta.url), 'image/png']],
    ['/default.png', [new URL('images/custom_game/mappreview/default.png', panorama), 'image/png']],
]);
const port = Number(process.argv[2] ?? 4173);

function send(response, status, type, body) {
    response.writeHead(status, {
        'Content-Type': type,
        'Cache-Control': 'no-store',
        'X-Content-Type-Options': 'nosniff',
    });
    response.end(body);
}

async function readTemplates() {
    const files = await readdir(layouts, { withFileTypes: true });
    const names = files.filter(file => file.isFile() && /^[\w.-]+\.xml$/i.test(file.name))
        .map(file => file.name).sort();
    return Object.fromEntries(await Promise.all(names.map(async name => {
        const xml = await readFile(new URL(name, layouts), 'utf8');
        const cssName = xml.match(/<include\s+src=["']file:\/\/\{resources\}\/styles\/custom_game\/([\w.-]+\.css)["']/i)?.[1]
            ?? name.replace(/\.xml$/i, '.css');
        const css = await readFile(new URL(cssName, styles), 'utf8').catch(error => {
            if (error.code !== 'ENOENT') throw error;
            return '';
        });
        return [name, { xml, css, cssName }];
    })));
}

if (process.argv[2] === '--build') {
    const output = new URL('../../dist/panorama-viewer/', import.meta.url);
    await mkdir(output, { recursive: true });
    await Promise.all([
        ...Array.from(staticFiles, ([route, [source]]) =>
            copyFile(source, new URL(route.slice(1) || 'index.html', output))),
        writeFile(new URL('templates.json', output), JSON.stringify(await readTemplates())),
    ]);
    console.log('Panorama Viewer → dist/panorama-viewer');
    process.exit(0);
}

createServer(async (request, response) => {
    if (request.method !== 'GET' || request.headers.host !== '127.0.0.1:' + port) {
        send(response, 403, 'text/plain', 'Forbidden');
        return;
    }
    const { pathname } = new URL(request.url, 'http://127.0.0.1');
    try {
        if (pathname === '/templates.json') {
            send(response, 200, 'application/json', JSON.stringify(await readTemplates()));
            return;
        }
        const file = staticFiles.get(pathname);
        if (file) {
            send(response, 200, file[1], await readFile(file[0]));
            return;
        }
        send(response, 404, 'text/plain', 'Not found');
    } catch (error) {
        console.error(error);
        send(response, 500, 'text/plain', 'Could not read viewer files');
    }
}).listen(port, '127.0.0.1', () => console.log('Panorama Viewer — http://127.0.0.1:' + port));
