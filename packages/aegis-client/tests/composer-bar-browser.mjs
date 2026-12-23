// SPDX-License-Identifier: AGPL-3.0-only
// Copyright (C) 2026 Pedro Hasson Castello
// See ADDITIONAL_TERMS.md for the attribution term.

// Real ChatView/Vue/CSS in Chromium: the message composer grows one line at a time,
// stacks its controls below the text at two or more lines, caps and scrolls, and resets.
// No backend, model calls or physical-device claims.
import assert from 'node:assert/strict';
import { createRequire } from 'node:module';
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
const vite = await createServer({ root: join(root, 'apps/aegis-node'), logLevel: 'error', server: { host: '127.0.0.1', port: 0, strictPort: false, fs: { allow: [root] } }, plugins: [{
  name: 'composer-bar-fixture',
  resolveId(id) { if (id === '/__composer-bar-entry') return '\0composer-bar'; },
  load(id) { if (id === '\0composer-bar') return entry; },
  configureServer(server) { server.middlewares.use((req, res, next) => {
    if (req.url !== '/__composer-bar') return next();
    res.setHeader('Content-Type', 'text/html');
    res.end('<!doctype html><html><head><meta name="viewport" content="width=device-width,initial-scale=1"></head><body><div id="app"></div><script type="module" src="/__composer-bar-entry"></script></body></html>');
  }); }
}] });
await vite.listen();
const origin = `http://127.0.0.1:${vite.httpServer.address().port}`;
const browser = await chromium.launch({ executablePath: process.env.PLAYWRIGHT_CHROMIUM_EXECUTABLE, headless: true });
let assertions = 0;
const equal = (actual, expected, label) => { assert.equal(actual, expected, label); assertions++; };
const ok = (value, label) => { assert.ok(value, label); assertions++; };
const errors = [];
const lines = n => Array.from({ length: n }, (_, i) => `Linha ${i + 1} do texto de exemplo`).join('\n');

try {
  for (const [name, viewport, mobile] of [['phone', { width: 412, height: 915 }, true], ['desktop', { width: 1280, height: 800 }, false]]) {
    const context = await browser.newContext({ viewport, deviceScaleFactor: 1, isMobile: mobile, hasTouch: mobile });
    const page = await context.newPage();
    page.on('pageerror', error => errors.push(error.message));
    await page.addInitScript(() => localStorage.setItem('aegis.voice.autoSpeak', 'false'));
    await page.route('**/api/**', route => {
      const path = new URL(route.request().url()).pathname;
      const json = body => route.fulfill({ status: 200, contentType: 'application/json', body: JSON.stringify(body) });
      if (path === '/api/health') return json({ status: 'ok' });
      if (path === '/api/chat/model-settings') return json({ model: 'claude-opus-5-6', reasoningEffort: 'high', saved: false, revision: 'r1', models: [{ id: 'claude-opus-5-6', label: 'Opus 5.6' }], efforts: [{ id: 'high', label: 'Alto' }] });
      if (path === '/api/chat/conversations') return json({ items: [], hasMore: false });
      if (path === '/api/chat/proactive-activity') return json([]);
      if (path === '/api/voice/status') return json({ enabled: false, available: false });
      if (path === '/api/voice/transcription/status') return json({ enabled: false, configured: false });
      return route.fulfill({ status: 204 });
    });
    await page.goto(origin + '/__composer-bar');
    const input = page.locator('.composer textarea');
    await input.waitFor();
    await page.waitForTimeout(150);
    const measure = () => input.evaluate(el => ({
      height: el.getBoundingClientRect().height,
      width: el.getBoundingClientRect().width,
      stacked: el.parentElement.classList.contains('composer-field--stacked'),
      scrollable: el.classList.contains('composer-input--scrollable'),
      overflows: el.scrollHeight > el.clientHeight + 1,
    }));
    const single = await measure();
    ok(single.height <= 46, `${name}: empty composer is one line high (${single.height}px)`);
    equal(single.stacked, false, `${name}: empty composer uses the single row`);
    equal(await input.evaluate(el => el.scrollHeight <= el.clientHeight + 1), true, `${name}: empty placeholder does not wrap`);
    // One row: "+", model picker, text, mic and send are all visible, in order, and do not overlap.
    const parts = ['.attachment-picker', '.chat-model-picker__trigger', 'textarea', '.record-button', '.send-button'];
    const geometry = () => page.locator('.composer-field').evaluate((el, selectors) => selectors.map(selector => {
      const r = el.querySelector(selector).getBoundingClientRect();
      return { left: r.left, right: r.right, top: r.top, width: r.width };
    }), parts);
    await page.waitForFunction(() => document.querySelector('.chat-model-picker__trigger')?.textContent?.includes('Opus 5.6'));
    const row = await geometry();
    ok(row.every(r => r.width > 0), `${name}: +, model, text, mic and send are visible`);
    ok(Math.max(...row.map(r => r.top)) - Math.min(...row.map(r => r.top)) < 3, `${name}: one-line layout keeps one row`);
    ok(row.slice(1).every((r, i) => r.left >= row[i].right - 0.5), `${name}: one-line controls do not overlap`);
    ok(row[2].width >= 80, `${name}: text keeps usable width beside the model (${Math.round(row[2].width)}px)`);

    await input.fill('Oi, tudo bem?');
    await page.waitForTimeout(50);
    const short = await measure();
    equal(short.stacked, false, `${name}: one typed line keeps the single row`);
    equal(Math.round(short.height), Math.round(single.height), `${name}: one typed line keeps the one-line height`);

    // Growth one line at a time up to the cap, then scrolling inside the field.
    let previous = 0;
    for (let n = 1; n <= 12; n++) {
      await input.fill(lines(n));
      await page.waitForTimeout(30);
      const state = await measure();
      ok(state.height >= previous, `${name}: field never shrinks while lines are added (${n} lines)`);
      if (n <= 6) ok(state.height > previous || n === 1, `${name}: field grows at line ${n}`);
      previous = state.height;
    }
    const capped = await measure();
    ok(capped.height <= 170, `${name}: field is capped at ${capped.height}px`);
    equal(capped.scrollable, true, `${name}: capped field scrolls inside`);
    ok(capped.overflows, `${name}: 12 lines overflow the capped field`);
    equal(capped.stacked, true, `${name}: 12 lines use the stacked layout`);
    const layout = await page.locator('.composer-field').evaluate(el => {
      const box = selector => el.querySelector(selector).getBoundingClientRect();
      const field = el.getBoundingClientRect();
      return {
        text: box('textarea').width, row: [box('.attachment-picker'), box('.record-button'), box('.send-button')].map(r => r.top),
        textTop: box('textarea').top, fieldLeft: field.left, fieldRight: field.right,
        sendRight: box('.send-button').right,
      };
    });
    ok(layout.text > (layout.fieldRight - layout.fieldLeft) * 0.85, `${name}: stacked text uses the full width`);
    ok(layout.row.every(top => top > layout.textTop + 5), `${name}: stacked controls sit below the text`);
    ok(layout.row[0] === layout.row[1] && layout.row[1] === layout.row[2], `${name}: stacked controls share one row`);
    ok(layout.sendRight <= layout.fieldRight, `${name}: send button stays inside the field`);
    // Stacked: "+" and the model share the bottom row on the left, mic and send follow them.
    const bottom = await geometry();
    ok(Math.abs(bottom[0].top - bottom[1].top) < 3 && bottom[1].top > bottom[2].top + 5, `${name}: stacked "+" and model sit on the bottom row under the text`);
    ok(bottom[0].right <= bottom[1].left + 0.5 && bottom[1].right <= bottom[3].left + 0.5, `${name}: stacked "+", model, then mic on the left-to-right row`);
    ok(Math.abs(bottom[3].top - bottom[1].top) < 3 && Math.abs(bottom[4].top - bottom[1].top) < 3, `${name}: stacked mic and send share the model row`);

    // Two lines then back to one line: the layout returns without oscillating.
    await input.fill('ab\ncd');
    await page.waitForTimeout(30);
    equal((await measure()).stacked, true, `${name}: a newline stacks the layout`);
    await input.fill('ab');
    await page.waitForTimeout(30);
    const back = await measure();
    equal(back.stacked, false, `${name}: short text returns to the single row`);
    equal(back.height <= 46, true, `${name}: returning to one line restores its height`);

    // Clear after a long draft: height and layout reset.
    await input.fill(lines(12));
    await page.waitForTimeout(30);
    await input.fill('');
    await page.waitForTimeout(30);
    const cleared = await measure();
    equal(cleared.stacked, false, `${name}: cleared draft returns to the single row`);
    equal(cleared.scrollable, false, `${name}: cleared draft drops the scroll state`);
    equal(Math.round(cleared.height), Math.round(single.height), `${name}: cleared draft restores the empty height`);
    await context.close();
  }
  equal(errors.length, 0, 'composer renders without page errors');
} finally {
  await browser.close();
  await vite.close();
}
console.log(`composer bar browser assertions: ${assertions}`);
