// Copyright (C) 2026-2027 Pedro Hasson Castello. All rights reserved.

// Real ChatAttachmentPicker/CSS in Chromium inside a composer-like fixture, with touch emulation.
// No backend, model calls or physical-device claims: the Android photo picker is a stub here.
import assert from 'node:assert/strict';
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
import { createApp, h } from 'vue';
import Picker from '${file('packages/aegis-client/src/components/ChatAttachmentPicker.vue')}';
import { clientEnvironment, configureClient } from '${file('packages/aegis-client/src/services/clientEnvironment.ts')}';
import '${file('packages/aegis-client/src/styles.css')}';
if (new URLSearchParams(location.search).has('native')) configureClient({ apiBaseUrl: 'http://127.0.0.1', externalLinks: 'browser',
  pickSharedMedia: () => { window.__nativePick = (window.__nativePick ?? 0) + 1; return Promise.resolve(); },
  takePhoto: () => { window.__nativeCamera = (window.__nativeCamera ?? 0) + 1; return Promise.resolve(); } });
window.__picked = [];
createApp({ render: () => h('div', { class: 'composer', style: 'position:fixed;left:0;right:0;bottom:0' }, [
  h('div', { class: 'composer-field', id: 'field' }, [
    h(Picker, { onFiles: files => window.__picked.push(...files.map(file => file.name)), onGallery: () => { window.__gallery = (window.__gallery ?? 0) + 1; void clientEnvironment().pickSharedMedia?.(); }, onCamera: () => { void clientEnvironment().takePhoto?.(); } }),
    h('textarea', { id: 'text', rows: 1, 'aria-label': 'Mensagem', style: 'flex:1' }),
  ]),
]) }).mount('#app');
`;
const vite = await createServer({ root: join(root, 'apps/aegis-node'), server: { host: '127.0.0.1', port: 0, strictPort: false, fs: { allow: [root] } }, plugins: [{
  name: 'chat-attach-menu-fixture',
  resolveId(id) { if (id === '/__attach-menu-entry') return '\0attach-menu'; },
  load(id) { if (id === '\0attach-menu') return entry; },
  configureServer(server) { server.middlewares.use((req, res, next) => {
    if (req.url?.split('?')[0] !== '/__attach-menu') return next();
    res.setHeader('Content-Type', 'text/html');
    res.end('<!doctype html><html><head><meta name="viewport" content="width=device-width,initial-scale=1"></head><body><div id="app"></div><script type="module" src="/__attach-menu-entry"></script></body></html>');
  }); }
}] });
await vite.listen();
const origin = `http://127.0.0.1:${vite.httpServer.address().port}`;
const browser = await chromium.launch({ executablePath: process.env.PLAYWRIGHT_CHROMIUM_EXECUTABLE, headless: true });
const screenshots = process.env.AEGIS_SCREENSHOT_DIR ?? join(tmpdir(), 'aegis-attach-shots');
mkdirSync(screenshots, { recursive: true });
let assertions = 0;
const equal = (actual, expected, label) => { assert.equal(actual, expected, label); assertions++; };
const ok = (value, label) => { assert.ok(value, label); assertions++; };
const errors = [];

async function openPage(width, query = '') {
  const page = await browser.newPage({ viewport: { width, height: 800 }, isMobile: width < 600, hasTouch: width < 600 });
  page.on('pageerror', error => errors.push(error.message));
  await page.goto(`${origin}/__attach-menu${query}`);
  await page.waitForSelector('.attachment-button', { timeout: 15000 }).catch(error => { throw new Error(`${error.message}\n${errors.join('\n')}`); });
  return page;
}

for (const width of [412, 320]) {
  const page = await openPage(width);
  ok(await page.evaluate(() => matchMedia('(pointer: coarse)').matches), `touch emulation at ${width}`);
  const before = await page.locator('#field').boundingBox();
  const textBefore = await page.locator('#text').boundingBox();
  await page.click('.attachment-button');
  await page.waitForSelector('.attachment-menu');
  const labels = await page.locator('.attachment-menu [role="menuitem"]').allInnerTexts();
  equal(labels.map(text => text.trim()).join('|'), 'Câmera|Fotos|Arquivos', `menu items at ${width}`);
  const menu = await page.locator('.attachment-menu').boundingBox();
  const button = await page.locator('.attachment-button').boundingBox();
  const viewport = page.viewportSize();
  ok(menu.y + menu.height <= button.y, `menu sits above the button at ${width}`);
  ok(menu.x >= 0 && menu.x + menu.width <= viewport.width, `menu inside the width at ${width}`);
  ok(menu.y >= 0, `menu not cut off at the top at ${width}`);
  const after = await page.locator('#field').boundingBox();
  const textAfter = await page.locator('#text').boundingBox();
  equal(JSON.stringify([after.x, after.y, after.width, after.height]), JSON.stringify([before.x, before.y, before.width, before.height]), `bar still at ${width}`);
  equal(JSON.stringify([textAfter.x, textAfter.y]), JSON.stringify([textBefore.x, textBefore.y]), `text still at ${width}`);
  await page.screenshot({ path: `${screenshots}/attach-menu-${width}.png` });

  // Back gesture closes the menu and nothing else; a second press does nothing.
  await page.evaluate(() => window.dispatchEvent(new CustomEvent('aegis-back')));
  await page.waitForSelector('.attachment-menu', { state: 'detached' });
  await page.click('.attachment-button');
  await page.waitForSelector('.attachment-menu');
  // The keyboard hiding resizes the page: the menu stays open and follows the button.
  await page.setViewportSize({ width, height: viewport.height - 120 });
  // The page handles the resize a moment after the browser reports the new size.
  const follows = await page.waitForFunction(() => document.querySelector('.attachment-menu').getBoundingClientRect().bottom <=
    document.querySelector('.attachment-button').getBoundingClientRect().top, null, { timeout: 3000 }).catch(() => null);
  ok(follows, `menu follows the button after a resize at ${width}`);
  await page.setViewportSize(viewport);
  await page.keyboard.press('Escape');
  await page.waitForSelector('.attachment-menu', { state: 'detached' });
  await page.click('.attachment-button');
  await page.waitForSelector('.attachment-menu');
  await page.mouse.click(width - 10, 120);
  await page.waitForSelector('.attachment-menu', { state: 'detached' });
  assertions += 3;
  await page.close();
}

{
  const page = await openPage(412);
  const choose = async (label) => {
    await page.click('.attachment-button');
    await page.waitForSelector('.attachment-menu');
    const [chooser] = await Promise.all([
      page.waitForEvent('filechooser', { timeout: 3000 }),
      page.click(`.attachment-menu [role="menuitem"]:has-text("${label}")`),
    ]);
    await page.waitForSelector('.attachment-menu', { state: 'detached' });
    return chooser;
  };
  const camera = await choose('Câmera');
  equal(camera.isMultiple(), false, 'camera opens one photo');
  const cameraCapture = await page.evaluate(() => document.querySelector('input[capture]')?.getAttribute('accept'));
  equal(cameraCapture, 'image/*', 'camera input accepts photos only');
  const files = await choose('Arquivos');
  equal(files.isMultiple(), true, 'files keep several choices');
  const fileAccept = await page.evaluate(() => document.querySelector('input[aria-label="Selecionar arquivos"]')?.getAttribute('accept'));
  equal(fileAccept, null, 'files keep no type filter');
  const gallery = await choose('Fotos');
  equal(gallery.isMultiple(), true, 'gallery takes several photos and videos');
  const gallerySelected = await page.evaluate(() => window.__gallery ?? 0);
  equal(gallerySelected, 0, 'gallery without a native host uses its input');
  await gallery.setFiles([]);
  await page.close();
}

{
  const page = await openPage(412, '?native=1');
  await page.click('.attachment-button');
  await page.waitForSelector('.attachment-menu');
  await page.click('.attachment-menu [role="menuitem"]:has-text("Fotos")');
  await page.waitForSelector('.attachment-menu', { state: 'detached' });
  equal(await page.evaluate(() => window.__nativePick ?? 0), 1, 'native host gets the photo picker call');
  equal(await page.evaluate(() => window.__gallery ?? 0), 1, 'native host emits the gallery event, not the input');
  await page.close();
}

{
  const page = await openPage(412, '?native=1');
  let chooserOpened = false;
  page.on('filechooser', () => { chooserOpened = true; });
  await page.click('.attachment-button');
  await page.waitForSelector('.attachment-menu');
  await page.click('.attachment-menu [role="menuitem"]:has-text("Câmera")');
  await page.waitForSelector('.attachment-menu', { state: 'detached' });
  equal(await page.evaluate(() => window.__nativeCamera ?? 0), 1, 'native host gets the camera call');
  await page.waitForTimeout(300);
  equal(chooserOpened, false, 'native camera does not open the web file chooser');
  assertions += 2;
  await page.close();
}

{
  const page = await browser.newPage({ viewport: { width: 1280, height: 800 } });
  page.on('pageerror', error => errors.push(error.message));
  await page.goto(`${origin}/__attach-menu`);
  await page.waitForSelector('.attachment-button');
  const [chooser] = await Promise.all([page.waitForEvent('filechooser', { timeout: 3000 }), page.click('.attachment-button')]);
  equal(chooser.isMultiple(), true, 'computer click opens the files chooser directly');
  equal(await page.locator('.attachment-menu').count(), 0, 'computer has no menu');
  await page.close();
}

equal(errors.length, 0, `no page errors: ${errors.join(' | ')}`);
await browser.close();
await vite.close();
console.log(`chat attach menu browser checks passed (${assertions} assertions)`);
