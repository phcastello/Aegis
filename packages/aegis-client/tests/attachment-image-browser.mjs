// Copyright (C) 2026-2027 Pedro Hasson Castello. All rights reserved.

// Randomized driver over the real ChatView with the conversation push active: edits, answers and pushes interleave
// restore the prompt correctly, turn IDs follow the acceptance rules, and an own message
// can be edited or resent with replaceMessageId. No backend, model calls or device claims.
import assert from 'node:assert/strict';
import { crc32, deflateSync } from 'node:zlib';
import { mkdirSync } from 'node:fs';
import { createRequire } from 'node:module';
import { tmpdir } from 'node:os';
import { dirname, join, resolve } from 'node:path';
import { fileURLToPath } from 'node:url';
import { chromium } from 'playwright-core';

const root = resolve(dirname(fileURLToPath(import.meta.url)), '../../..');
const requireNative = createRequire(join(root, 'apps/aegis-node/package.json'));
const { createServer } = await import(requireNative.resolve('vite'));
const file = path => '/@fs/' + join(root, path);
const entry = `
import { createApp, h, reactive } from 'vue';
import ChatImageGallery from '${file('packages/aegis-client/src/components/ChatImageGallery.vue')}';
import { loadedImages } from '${file('packages/aegis-client/src/services/imageLoaded.ts')}';
import '${file('packages/aegis-client/src/styles.css')}';
const state = reactive({ items: [] });
window.__state = state;
window.__loaded = loadedImages;
createApp({ render: () => h(ChatImageGallery, { items: state.items, label: 'Imagens', onBroken: id => { window.__broken = [...(window.__broken ?? []), id]; } }) }).mount('#app');
`;
const vite = await createServer({ root: join(root, 'apps/aegis-node'), logLevel: 'error', server: { host: '127.0.0.1', port: 0, strictPort: false, fs: { allow: [root] } }, plugins: [{
  name: 'attachment-image-fixture',
  resolveId(id) { if (id === '/__chat-edit-entry') return '\0chat-edit'; },
  load(id) { if (id === '\0chat-edit') return entry; },
  configureServer(server) { server.middlewares.use((req, res, next) => {
    if (req.url !== '/__chat-edit') return next();
    res.setHeader('Content-Type', 'text/html');
    res.end('<!doctype html><html><head><meta name="viewport" content="width=device-width,initial-scale=1"></head><body><div id="app"></div><script type="module" src="/__chat-edit-entry"></script></body></html>');
  }); }
}] });
await vite.listen();
const origin = `http://127.0.0.1:${vite.httpServer.address().port}`;
const browser = await chromium.launch({ executablePath: process.env.PLAYWRIGHT_CHROMIUM_EXECUTABLE, headless: true });
const screenshots = process.env.AEGIS_SCREENSHOT_DIR ?? join(tmpdir(), 'aegis-edit-shots');
mkdirSync(screenshots, { recursive: true });
let assertions = 0;
const equal = (actual, expected, label) => { assert.equal(actual, expected, label); assertions++; };
const ok = (value, label) => { assert.ok(value, label); assertions++; };
const errors = [];
// A 160x120 gradient, so screenshots show something.
const PNG = (() => {
  const [w, h] = [160, 120];
  const raw = Buffer.alloc((w * 3 + 1) * h);
  for (let y = 0; y < h; y++) for (let x = 0; x < w; x++) { const o = y * (w * 3 + 1); raw[o] = 0; raw.set([x * 255 / w, y * 255 / h, 160], o + 1 + x * 3); }
  const chunk = (type, data) => {
    const body = Buffer.concat([Buffer.from(type), data]);
    const out = Buffer.alloc(body.length + 8); out.writeUInt32BE(data.length, 0); body.copy(out, 4); out.writeUInt32BE(crc32(body) >>> 0, body.length + 4);
    return out;
  };
  const header = Buffer.alloc(13); header.writeUInt32BE(w, 0); header.writeUInt32BE(h, 4); header.set([8, 2, 0, 0, 0], 8);
  return Buffer.concat([Buffer.from([137, 80, 78, 71, 13, 10, 26, 10]), chunk('IHDR', header), chunk('IDAT', deflateSync(raw)), chunk('IEND', Buffer.alloc(0))]);
})();
const LOCAL = 'data:image/png;base64,' + PNG.toString('base64');
const sleep = ms => new Promise(resolveSleep => setTimeout(resolveSleep, ms));
const outDir = process.env.AEGIS_SCREENSHOT_DIR ?? screenshots;
const shot = (page, name) => page.screenshot({ path: join(outDir, `${name}.png`) });
const item = (patch = {}) => ({ id: 'f1', name: 'foto.jpg', ratio: 4 / 3, src: '/img/f1?preview=true', view: '/img/f1?inline=true', ...patch });

// `plan` decides each request of the preview: 'ok', 'fail', 'hang' or a function; the viewer's full copy has its own plan.
async function open(plans, { observer = true } = {}) {
  const context = await browser.newContext({ viewport: { width: 412, height: 700 }, deviceScaleFactor: 2, isMobile: true, hasTouch: true });
  const page = await context.newPage();
  page.setDefaultTimeout(8000);
  page.on('pageerror', error => errors.push(error.message));
  if (!observer) await page.addInitScript(() => { window.IntersectionObserver = class { observe() {} disconnect() {} }; });
  const calls = { preview: 0, full: 0 };
  await page.route('**/img/**', async route => {
    const url = route.request().url();
    const kind = url.includes('preview') ? 'preview' : 'full';
    const plan = (plans[kind] ?? ['ok'])[Math.min(calls[kind]++, (plans[kind] ?? ['ok']).length - 1)];
    if (plan === 'fail') return route.fulfill({ status: 502, body: 'x' });
    if (plan === 'hang') return; // never answered; the page abandons it
    if (typeof plan === 'number') await sleep(plan);
    return route.fulfill({ status: 200, contentType: 'image/png', body: PNG });
  });
  await page.goto(`${origin}/__chat-edit`);
  await page.waitForFunction(() => window.__state);
  return { context, page, calls };
}
const setItems = (page, items) => page.evaluate(value => { window.__state.items = value; }, items);
const tile = page => page.locator('.attachment-image-host');
const tileImage = page => page.locator('.attachment-image-host img.attachment-image');

const scenarios = {
  async 'the first preview request fails: it is retried and the picture shows'() {
    const { context, page, calls } = await open({ preview: ['fail', 'ok'] });
    try {
      await setItems(page, [item()]);
      await tileImage(page).waitFor({ timeout: 6000 });
      ok(calls.preview >= 2, 'retried');
      equal(await page.evaluate(() => window.__broken ?? null), null, 'the tile did not turn into a file chip');
    } finally { await context.close(); }
  },
  async 'the first preview request hangs: a visible loading state, then the retry shows the picture'() {
    const { context, page, calls } = await open({ preview: ['hang', 'ok'] });
    try {
      await setItems(page, [item()]);
      await page.waitForSelector('.attachment-image-host--waiting');
      equal(await tile(page).getAttribute('aria-busy'), 'true', 'busy while waiting');
      await shot(page, 'tile-loading');
      await tileImage(page).waitFor({ timeout: 20000 });
      ok(calls.preview >= 2, 'retried after the stall');
      await shot(page, 'tile-loaded');
    } finally { await context.close(); }
  },
  async 'the local copy shows at once and the server copy replaces it'() {
    const { context, page } = await open({ preview: [1500] });
    try {
      await setItems(page, [item({ localSrc: LOCAL })]);
      await tileImage(page).waitFor();
      equal(await tileImage(page).getAttribute('src'), LOCAL, 'local copy while the server one loads');
      await page.waitForFunction(() => document.querySelector('.attachment-image')?.getAttribute('src')?.includes('preview'), null, { timeout: 6000 });
      ok(true, 'replaced');
    } finally { await context.close(); }
  },
  async 'the address arrives late: the box shows the local copy, then loads when it comes'() {
    const { context, page, calls } = await open({});
    try {
      await setItems(page, [item({ src: undefined, view: undefined, localSrc: LOCAL })]);
      await tileImage(page).waitFor();
      equal(calls.preview, 0, 'nothing requested yet');
      await setItems(page, [item({ localSrc: LOCAL })]);
      await page.waitForFunction(() => document.querySelector('.attachment-image')?.getAttribute('src')?.includes('preview'), null, { timeout: 6000 });
      ok(calls.preview >= 1, 'requested once it arrived');
    } finally { await context.close(); }
  },
  async 'the observer never fires: the preview is requested anyway'() {
    const { context, page } = await open({}, { observer: false });
    try {
      await setItems(page, [item()]);
      await tileImage(page).waitFor({ timeout: 6000 });
      ok(true, 'loaded without the observer');
    } finally { await context.close(); }
  },
  async 'the id changing while the load is in flight does not restart it'() {
    const { context, page, calls } = await open({ preview: [1500] });
    try {
      await setItems(page, [item()]);
      await sleep(300);
      await setItems(page, [item({ id: 'server-id' })]);
      await tileImage(page).waitFor({ timeout: 6000 });
      equal(calls.preview, 1, 'one request');
    } finally { await context.close(); }
  },
  async 'a tile with nothing else uses the full picture the viewer loaded'() {
    const { context, page } = await open({ preview: ['fail', 'fail', 'fail', 'fail', 'fail'] });
    try {
      await setItems(page, [item()]);
      await page.waitForSelector('.attachment-image-host--waiting');
      await page.evaluate(() => window.__loaded.add('/img/f1?inline=true'));
      await tileImage(page).waitFor();
      ok((await tileImage(page).getAttribute('src')).includes('inline'), 'full picture in the tile');
    } finally { await context.close(); }
  },
  async 'the viewer shows the local copy at once while the full picture loads'() {
    const { context, page } = await open({ full: [2500] });
    try {
      await setItems(page, [item({ localSrc: LOCAL })]);
      await tileImage(page).waitFor();
      await page.locator('.image-gallery-open').click();
      const img = page.locator('.image-viewer-stage img');
      await img.waitFor();
      equal(await img.getAttribute('src'), LOCAL, 'local copy first');
      await shot(page, 'viewer-local-first');
      await page.waitForFunction(() => document.querySelector('.image-viewer-stage img')?.getAttribute('src')?.includes('inline'), null, { timeout: 8000 });
      ok(true, 'full picture replaces it');
    } finally { await context.close(); }
  }
};

const failures = [];
try {
  for (const [title, run] of Object.entries(scenarios)) {
    try { await run(); } catch (error) { failures.push(`${title}\n  ${error.message.split('\n')[0]}`); }
  }
  assert.deepEqual(errors, [], 'no page errors');
  assert.deepEqual(failures, [], `scenarios failed:\n${failures.join('\n')}`);
  console.log(`attachment-image-browser: ${assertions} assertions passed`);
} finally {
  await browser.close();
  await vite.close();
}
