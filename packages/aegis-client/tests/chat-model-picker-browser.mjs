// SPDX-License-Identifier: AGPL-3.0-only
// Copyright (C) 2026 Pedro Hasson Castello
// See ADDITIONAL_TERMS.md for the attribution term.

// Real ChatView/ChatModelPicker/CSS in Chromium with simulated HTTP responses.
// No backend, model calls or physical-device claims.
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
import { createApp, h, ref } from 'vue';
import Chat from '${file('packages/aegis-client/src/views/ChatView.vue')}';
import '${file('packages/aegis-client/src/styles.css')}';
const view = ref();
const app = createApp({render:()=>h(Chat,{ref:view})});
app.mount('#app');
`;
const vite = await createServer({ root: join(root, 'apps/aegis-node'), server: { host: '127.0.0.1', port: 0, strictPort: false, fs: { allow: [root] } }, plugins: [{
  name: 'chat-model-picker-fixture',
  resolveId(id) { if (id === '/__model-picker-entry') return '\0model-picker'; },
  load(id) { if (id === '\0model-picker') return entry; },
  configureServer(server) { server.middlewares.use((req, res, next) => {
    if (req.url !== '/__model-picker') return next();
    res.setHeader('Content-Type', 'text/html');
    res.end('<!doctype html><html><head><meta name="viewport" content="width=device-width,initial-scale=1"></head><body><div id="app"></div><script type="module" src="/__model-picker-entry"></script></body></html>');
  }); }
}] });
await vite.listen();
const origin = `http://127.0.0.1:${vite.httpServer.address().port}`;
const browser = await chromium.launch({ executablePath: process.env.PLAYWRIGHT_CHROMIUM_EXECUTABLE, headless: true });
const screenshots = process.env.AEGIS_SCREENSHOT_DIR ?? join(tmpdir(), 'aegis-model-picker-shots');
mkdirSync(screenshots, { recursive: true });
let assertions = 0;
const equal = (actual, expected, label) => { assert.equal(actual, expected, label); assertions++; };
const ok = (value, label) => { assert.ok(value, label); assertions++; };
const errors = [];

const catalog = {
  models: [{ id: 'claude-opus-5-6', label: 'Opus 5.6' }, { id: 'claude-sonnet-5-6', label: 'Sonnet 5.6' }, { id: 'claude-haiku-5-5', label: 'Haiku 5.5' }],
  efforts: [{ id: 'low', label: 'Baixo' }, { id: 'medium', label: 'Médio' }, { id: 'high', label: 'Alto' }, { id: 'xhigh', label: 'Muito alto' }, { id: 'max', label: 'Máximo' }]
};
const settingsFor = (model, reasoningEffort, revision, saved = true) => ({ model, reasoningEffort, saved, revision, ...catalog });

async function openPage(width, { getStatus = 200, saveMode = 'applied' } = {}) {
  const control = { getStatus };
  const page = await browser.newPage({ viewport: { width, height: width < 600 ? 915 : 800 }, isMobile: width < 600, hasTouch: width < 600 });
  page.on('pageerror', error => errors.push(error.message));
  await page.addInitScript(() => { localStorage.setItem('aegis.voice.autoSpeak', 'false'); });
  const puts = [];
  let revision = 'r1';
  let current = { model: 'claude-opus-5-6', reasoningEffort: 'high' };
  await page.route('**/api/**', async route => {
    const request = route.request();
    const path = new URL(request.url()).pathname;
    const json = (body, status = 200) => route.fulfill({ status, contentType: 'application/json', body: JSON.stringify(body) });
    if (path === '/api/chat/model-settings' && request.method() === 'GET') {
      if (control.getStatus !== 200) return json({ error: 'Falha ao carregar.' }, control.getStatus);
      return json(settingsFor(current.model, current.reasoningEffort, revision, false));
    }
    if (path === '/api/chat/model-settings' && request.method() === 'PUT') {
      const body = request.postDataJSON();
      puts.push(body);
      if (saveMode === 'error') return json({ error: 'Modelo não disponível.' }, 400);
      if (saveMode === 'stale') { revision = 'r2'; return json({ applied: false, settings: settingsFor('claude-opus-5-6', 'high', revision) }); }
      revision = 'r3';
      return json({ applied: true, settings: settingsFor(body.model, body.reasoningEffort, revision) });
    }
    if (path === '/api/health') return json({ status: 'ok' });
    if (path === '/api/chat/conversations') return json({ items: [], hasMore: false });
    if (path === '/api/chat/proactive-activity') return json([]);
    if (path === '/api/voice/status') return json({ enabled: false, available: false });
    if (path === '/api/voice/transcription/status') return json({ enabled: false, configured: false });
    return json({ error: 'Operação não permitida.' }, 400);
  });
  // Another device or the custom-instructions panel moves the revision after the picker has mounted.
  const external = { change() { revision = 'r9'; current = { model: 'claude-sonnet-5-6', reasoningEffort: 'low' }; } };
  await page.goto(`${origin}/__model-picker`);
  return { page, puts, external, control };
}

const trigger = page => page.locator('.chat-model-picker__trigger');
// On a phone the button exists only while writing.
const write = page => page.locator('.composer textarea').focus();
const panel = page => page.locator('.chat-model-picker__panel');

try {
  for (const width of [412, 1280]) {
    const { page, puts } = await openPage(width);
    await page.locator('.composer textarea').waitFor();
    await write(page);
    await page.waitForSelector('.chat-model-picker__trigger');
    await page.waitForFunction(() => document.querySelector('.chat-model-picker__trigger')?.textContent?.includes('Opus 5.6'));
    ok((await trigger(page).textContent()).startsWith('Opus 5.6'), `${width}: loaded model name`);
    equal(await trigger(page).getAttribute('aria-label'), 'Modelo: Opus 5.6, raciocínio Alto', `${width}: accessible name has model and effort`);
    ok(await page.locator('.composer-field .chat-model-picker').count() === 1, `${width}: picker sits in the composer field`);
    ok(await page.locator('.chat-voice-controls .chat-model-picker').count() === 0, `${width}: picker is not in the header`);
    equal(await trigger(page).getAttribute('aria-expanded'), 'false', `${width}: closed by default`);

    await write(page);
    await trigger(page).click();
    await panel(page).waitFor();
    equal(await trigger(page).getAttribute('aria-expanded'), 'true', `${width}: opens`);
    ok(await page.locator('.chat-model-picker__panel input[value="claude-opus-5-6"]').isChecked(), `${width}: current model checked`);
    ok(await page.locator('.chat-model-picker__panel input[value="high"]').isChecked(), `${width}: current effort checked`);
    await page.waitForFunction(() => document.querySelector('.chat-model-picker__panel')?.getBoundingClientRect().bottom <= document.querySelector('.chat-model-picker__trigger').getBoundingClientRect().top);
    const box = await panel(page).boundingBox();
    ok(box.x >= 0 && box.y >= 0 && box.x + box.width <= width && box.y + box.height <= (width < 600 ? 915 : 800), `${width}: panel fully inside the viewport`);
    await page.screenshot({ path: `${screenshots}/picker-open-${width}.png` });

    await page.getByLabel('Sonnet 5.6').check();
    await page.getByLabel('Máximo').check();
    await page.getByRole('button', { name: 'Salvar' }).click();
    await panel(page).waitFor({ state: 'detached' });
    equal(JSON.stringify(puts), JSON.stringify([{ model: 'claude-sonnet-5-6', reasoningEffort: 'max', revision: 'r1' }]), `${width}: saves choice with revision`);
    ok((await trigger(page).textContent()).startsWith('Sonnet 5.6'), `${width}: label follows saved model`);
    // On a phone the button leaves with the keyboard, so there is nothing to return to.
    if (width >= 600) equal(await page.evaluate(() => document.activeElement?.classList.contains('chat-model-picker__trigger')), true, `${width}: focus returns to trigger`);
    await page.close();
  }

  // Escape closes without saving.
  {
    const { page, puts } = await openPage(1280);
    await write(page);
    await trigger(page).click();
    await panel(page).waitFor();
    await page.getByLabel('Haiku 5.5').check();
    await page.keyboard.press('Escape');
    await panel(page).waitFor({ state: 'detached' });
    equal(puts.length, 0, 'escape does not save');
    await page.close();
  }

  // Revision changed after mount: opening reloads it, so the first save applies.
  {
    const { page, puts, external } = await openPage(412);
    await page.waitForFunction(() => document.querySelector('.chat-model-picker__trigger')?.textContent?.includes('Opus 5.6'));
    external.change();
    await write(page);
    await trigger(page).click();
    await panel(page).waitFor();
    ok(await page.locator('.chat-model-picker__panel input[value="claude-sonnet-5-6"]').isChecked(), 'reopen: server model shown');
    await page.getByLabel('Máximo').check();
    await page.getByRole('button', { name: 'Salvar' }).click();
    await panel(page).waitFor({ state: 'detached' });
    equal(JSON.stringify(puts), JSON.stringify([{ model: 'claude-sonnet-5-6', reasoningEffort: 'max', revision: 'r9' }]), 'reopen: saves with the reloaded revision');
    ok((await trigger(page).textContent()).startsWith('Sonnet 5.6'), 'reopen: label follows saved model');
    await page.close();
  }

  // Stale revision: the panel stays open with a message and shows the server's value, ready to save again.
  {
    const { page, puts } = await openPage(412, { saveMode: 'stale' });
    await write(page);
    await trigger(page).click();
    await panel(page).waitFor();
    await page.getByLabel('Médio').check();
    await page.getByRole('button', { name: 'Salvar' }).click();
    await page.waitForSelector('.chat-model-picker__panel [role="alert"]');
    ok((await page.textContent('.chat-model-picker__panel [role="alert"]')).includes('mudou em outro lugar'), 'stale: message shown');
    equal(await page.locator('.chat-model-picker__panel input[value="high"]').isChecked(), true, 'stale: draft reset to server value');
    equal(await page.locator('.chat-model-picker__panel input[value="medium"]').isChecked(), false, 'stale: rejected draft cleared');
    equal(puts.length, 1, 'stale: one save attempt');
    await page.close();
  }

  // Server error keeps the panel open and shows the server message.
  {
    const { page } = await openPage(412, { saveMode: 'error' });
    await write(page);
    await trigger(page).click();
    await panel(page).waitFor();
    await page.getByRole('button', { name: 'Salvar' }).click();
    await page.waitForSelector('.chat-model-picker__panel [role="alert"]');
    equal((await page.textContent('.chat-model-picker__panel [role="alert"]')).trim(), 'Modelo não disponível.', 'error: server message shown');
    equal(await panel(page).count(), 1, 'error: panel stays open');
    await page.screenshot({ path: `${screenshots}/picker-error-412.png` });
    await page.close();
  }

  // Load failure: the trigger says so and clicking it does not open an empty panel.
  {
    const { page, control } = await openPage(412, { getStatus: 500 });
    await page.locator('.composer textarea').waitFor();
    await write(page);
    await page.waitForSelector('.chat-model-picker__trigger--error');
    equal((await trigger(page).textContent()).trim(), 'Modelo', 'load failure: short label keeps the bar intact');
    ok((await trigger(page).getAttribute('aria-label')).includes('indisponível'), 'load failure: accessible name says unavailable');
    // Tapping the failed trigger retries; once the server answers, the panel opens with the saved choice.
    control.getStatus = 200;
    await write(page);
    await trigger(page).click();
    await panel(page).waitFor();
    ok(await page.locator('.chat-model-picker__panel input[value="claude-opus-5-6"]').isChecked(), 'retry: saved model shown after retry');
    equal(await page.locator('.chat-model-picker__trigger--error').count(), 0, 'retry: error style cleared');
    await page.close();
  }

  equal(errors.length, 0, `no page errors: ${errors.join(' | ')}`);
  console.log(`chat-model-picker-browser: ${assertions} assertions passed`);
} finally {
  await browser.close();
  await vite.close();
}
