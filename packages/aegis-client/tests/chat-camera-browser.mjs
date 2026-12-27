// Copyright (C) 2026-2027 Pedro Hasson Castello. All rights reserved.
// Real ChatView in Chromium with a fake native host: the "Câmera" button calls takePhoto, the photo
// arrives later through the shared-file intake (also when the page is reloaded first), shows its
// thumbnail in the composer and leaves the typed draft alone. No backend, no phone.
import assert from 'node:assert/strict';
import { mkdirSync } from 'node:fs';
import { createRequire } from 'node:module';
import { tmpdir } from 'node:os';
import { dirname, join, resolve } from 'node:path';
import { fileURLToPath } from 'node:url';
import { chromium } from 'playwright-core';

const root = resolve(dirname(fileURLToPath(import.meta.url)), '../../..');
const { createServer } = await import(createRequire(join(root, 'apps/aegis-node/package.json')).resolve('vite'));
const file = path => '/@fs/' + join(root, path);
const entry = `
import { createApp, h } from 'vue';
import Chat from '${file('packages/aegis-client/src/views/ChatView.vue')}';
import { configureClient } from '${file('packages/aegis-client/src/services/clientEnvironment.ts')}';
import '${file('packages/aegis-client/src/styles.css')}';
// The native intake lives in sessionStorage here so that a page reload keeps the pending photo, like the activity does.
const jpeg = () => { const c = document.createElement('canvas'); c.width = 96; c.height = 128; const x = c.getContext('2d'); x.fillStyle = '#3a7bd5'; x.fillRect(0, 0, 96, 128); x.fillStyle = '#f2c14e'; x.fillRect(20, 30, 56, 60); return c.toDataURL('image/jpeg'); };
configureClient({ apiBaseUrl: 'http://127.0.0.1', externalLinks: 'browser',
  takePhoto: () => { window.__camera = (window.__camera ?? 0) + 1; sessionStorage.setItem('pendingPhoto', '1');
    if (!new URLSearchParams(location.search).has('late')) setTimeout(() => window.dispatchEvent(new Event('aegis-shared-attachments')), 200);
    return Promise.resolve(); },
  takeSharedAttachments: async () => { if (!sessionStorage.getItem('pendingPhoto')) return { files: [] }; sessionStorage.removeItem('pendingPhoto');
    return { files: [{ handle: 'h1', fileName: 'foto.jpg', contentType: 'image/jpeg', sizeBytes: 5000, previewUrl: jpeg() }] }; },
  releaseSharedAttachment: async () => {} });
createApp({ render: () => h(Chat) }).mount('#app');
`;
const vite = await createServer({ root: join(root, 'apps/aegis-node'), logLevel: 'error', server: { host: '127.0.0.1', port: 0, strictPort: false, fs: { allow: [root] } }, plugins: [{
  name: 'chat-camera-fixture',
  resolveId(id) { if (id === '/__camera-entry') return '\0camera'; },
  load(id) { if (id === '\0camera') return entry; },
  configureServer(server) { server.middlewares.use((req, res, next) => {
    if (!req.url.startsWith('/__camera')) return next();
    if (req.url.startsWith('/__camera-entry')) return next();
    res.setHeader('Content-Type', 'text/html');
    res.end('<!doctype html><html><head><meta name="viewport" content="width=device-width,initial-scale=1"></head><body><div id="app"></div><script type="module" src="/__camera-entry"></script></body></html>');
  }); }
}] });
await vite.listen();
const origin = `http://127.0.0.1:${vite.httpServer.address().port}`;
const shots = process.env.AEGIS_SCREENSHOT_DIR ?? join(tmpdir(), 'aegis-camera-shots');
mkdirSync(shots, { recursive: true });
const browser = await chromium.launch({ executablePath: process.env.PLAYWRIGHT_CHROMIUM_EXECUTABLE, headless: true });
const errors = [];
try {
  const context = await browser.newContext({ viewport: { width: 412, height: 800 }, deviceScaleFactor: 2, isMobile: true, hasTouch: true });
  const page = await context.newPage();
  page.on('pageerror', error => errors.push(error.message));
  await page.addInitScript(() => { localStorage.setItem('aegis.voice.autoSpeak', 'false'); });
  await page.route('**/api/**', route => {
    const url = new URL(route.request().url());
    const json = body => route.fulfill({ status: 200, contentType: 'application/json', body: JSON.stringify(body) });
    if (url.pathname === '/api/health') return json({ status: 'ok' });
    if (url.pathname === '/api/chat/conversations') return json({ items: [], hasMore: false });
    if (url.pathname === '/api/chat/conversations/primary') return json({ conversationId: 'c1' });
    if (url.pathname === '/api/chat/conversations/c1') return json({ id: 'c1', title: 'Teste', createdAt: '2026-01-01T00:00:00Z', updatedAt: '2026-01-01T00:00:00Z', titleSource: null, messages: [] });
    if (url.pathname === '/api/chat/proactive-activity') return json([]);
    return route.fulfill({ status: 204 });
  });
  for (const mode of ['', '?late=1']) {
    await page.goto(`${origin}/__camera${mode}`);
    await page.waitForSelector('textarea[aria-label="Mensagem"]', { timeout: 15000 });
    await page.fill('textarea[aria-label="Mensagem"]', 'olha isto');
    await page.click('.attachment-button');
    await page.click('.attachment-menu [role="menuitem"]:has-text("Câmera")');
    assert.equal(await page.evaluate(() => window.__camera), 1, 'the camera button calls the native camera');
    if (mode) { await page.reload(); await page.waitForSelector('textarea[aria-label="Mensagem"]', { timeout: 15000 }); }
    await page.waitForSelector('.attachment-preview-image', { timeout: 5000 });
    assert.equal(await page.locator('.attachment-preview').count(), 1, 'one photo is attached');
    assert.equal(await page.locator('.attachment-preview-image').evaluate(img => img.complete && img.naturalWidth > 0), true, 'the thumbnail is drawn');
    if (!mode) assert.equal(await page.inputValue('textarea[aria-label="Mensagem"]'), 'olha isto', 'the typed draft stays');
    if (!mode) await page.screenshot({ path: join(shots, 'camera-photo-in-composer.png') });
    await page.evaluate(() => sessionStorage.clear());
  }
  assert.deepEqual(errors, []);
  console.log('chat-camera-browser: ok');
} finally { await browser.close(); await vite.close(); }
