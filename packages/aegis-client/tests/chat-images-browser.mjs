// Copyright (C) 2026-2027 Pedro Hasson Castello. All rights reserved.
// Real ChatView/Vue/CSS in Chromium with a fake chat API that serves small generated PNGs:
// image layouts, fallback to the file chip, a just-sent image that keeps its box when the
// server copy replaces it, and the full-screen viewer (zoom, next, every way to close).
// Screenshots go to AEGIS_SCREENSHOT_DIR when set. No backend, model calls or device claims.
import assert from 'node:assert/strict';
import { deflateSync, crc32 } from 'node:zlib';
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
createApp({ render: () => h(Chat, { ref: view }) }).mount('#app');
`;
const vite = await createServer({ root: join(root, 'apps/aegis-node'), logLevel: 'error', server: { host: '127.0.0.1', port: 0, strictPort: false, fs: { allow: [root] } }, plugins: [{
  name: 'chat-images-fixture',
  resolveId(id) { if (id === '/__chat-images-entry') return '\0chat-images'; },
  load(id) { if (id === '\0chat-images') return entry; },
  configureServer(server) { server.middlewares.use((req, res, next) => {
    if (req.url !== '/__chat-images') return next();
    res.setHeader('Content-Type', 'text/html');
    res.end('<!doctype html><html><head><meta name="viewport" content="width=device-width,initial-scale=1"></head><body><div id="app"></div><script type="module" src="/__chat-images-entry"></script></body></html>');
  }); }
}] });
await vite.listen();
const origin = `http://127.0.0.1:${vite.httpServer.address().port}`;
const browser = await chromium.launch({ executablePath: process.env.PLAYWRIGHT_CHROMIUM_EXECUTABLE, headless: true });
const screenshots = process.env.AEGIS_SCREENSHOT_DIR ?? join(tmpdir(), 'aegis-images-shots');
mkdirSync(screenshots, { recursive: true });
let assertions = 0;
const equal = (actual, expected, label) => { assert.equal(actual, expected, label); assertions++; };
const ok = (value, label) => { assert.ok(value, label); assertions++; };
const errors = [];
const day = new Date('2026-12-26T12:00:00Z').toISOString();
const line = event => JSON.stringify(event) + '\n';

// A real PNG: a smooth two-way gradient, zlib-compressed, with CRC from node:zlib.
function makePng(width, height, [r, g, b]) {
  const rows = Buffer.alloc((width * 3 + 1) * height);
  for (let y = 0; y < height; y++) {
    rows[y * (width * 3 + 1)] = 0;
    for (let x = 0; x < width; x++) {
      const o = y * (width * 3 + 1) + 1 + x * 3;
      rows[o] = Math.round(r * (0.4 + 0.6 * x / width)); rows[o + 1] = Math.round(g * (0.5 + 0.5 * y / height)); rows[o + 2] = b;
    }
  }
  const chunk = (type, data) => {
    const head = Buffer.alloc(8); head.writeUInt32BE(data.length); head.write(type, 4);
    const tail = Buffer.alloc(4); tail.writeUInt32BE(crc32(Buffer.concat([Buffer.from(type), data])));
    return Buffer.concat([head, data, tail]);
  };
  const ihdr = Buffer.alloc(13);
  ihdr.writeUInt32BE(width, 0); ihdr.writeUInt32BE(height, 4); ihdr[8] = 8; ihdr[9] = 2;
  return Buffer.concat([Buffer.from([137, 80, 78, 71, 13, 10, 26, 10]), chunk('IHDR', ihdr),
    chunk('IDAT', deflateSync(rows)), chunk('IEND', Buffer.alloc(0))]);
}
const pngs = new Map();
const png = (key, width, height, color) => { if (!pngs.has(key)) pngs.set(key, makePng(width, height, color)); return pngs.get(key); };

// Colours of the fixture pictures, by attachment id, so the server can answer with the same bytes.
const colors = new Map();
const att = (id, fileName, width, height, color, sourceUrl) => {
  colors.set(id, color);
  return { id, fileName, contentType: 'image/png', sizeBytes: 4096, isImage: true, width, height, ...(sourceUrl ? { sourceUrl } : {}) };
};
const pdf = (id, fileName) => ({ id, fileName, contentType: 'application/pdf', sizeBytes: 2048, isImage: false, width: null, height: null });
// Fixture: every attachment shape the layout has to handle, plus an assistant image.
function seedMessages() {
  const many = Array.from({ length: 6 }, (_, i) => att(`mx${i}`, `foto${i + 1}.png`, 640, 480, [40 + i * 30, 90, 160]));
  return [
    { id: 'i1', conversationId: 'c1', role: 'user', content: 'paisagem', createdAt: day, attachments: [att('p1', 'paisagem.png', 1200, 800, [30, 120, 90])] },
    { id: 'i2', conversationId: 'c1', role: 'user', content: 'duas fotos', createdAt: day, attachments: [att('g1', 'a.png', 800, 600, [200, 80, 60]), att('g2', 'b.png', 600, 800, [60, 80, 200])] },
    { id: 'i3', conversationId: 'c1', role: 'user', content: 'seis fotos', createdAt: day, attachments: many },
    { id: 'i4', conversationId: 'c1', role: 'user', content: 'retrato', createdAt: day, attachments: [att('r1', 'retrato.png', 800, 1200, [120, 60, 150])] },
    { id: 'i5', conversationId: 'c1', role: 'user', content: 'arquivo', createdAt: day, attachments: [att('q1', 'quebrada.png', 640, 480, [0, 0, 0]), pdf('f1', 'relatorio.pdf')] },
    { id: 'i6', conversationId: 'c1', role: 'assistant', content: 'Aqui está o gráfico.', createdAt: day, attachments: [att('s1', 'grafico.png', 1000, 600, [50, 110, 140], 'https://www.example.org/artigo')] }
  ];
}
const brokenIds = new Set(['q1']);
function createState() {
  const state = { messages: seedMessages(), bodies: [], plans: [], held: null, seq: 0, uploads: new Map(), queries: [], previewRequests: [], previewDelay: 0 };
  state.accept = body => {
    const id = `u${++state.seq}`;
    const attachments = (body.attachmentUploadIds ?? []).map((uploadId, i) => {
      const info = state.uploads.get(uploadId);
      const attachmentId = `up-att-${id}-${i}`;
      colors.set(attachmentId, [90, 160, 110]);
      return { id: attachmentId, fileName: info.fileName, contentType: info.contentType, sizeBytes: info.sizeBytes,
        isImage: true, width: null, height: null };
    });
    state.messages.push({ id, conversationId: 'c1', role: 'user', content: body.content, createdAt: day, attachments });
    return id;
  };
  state.answer = (route, body, userMessageId) => {
    const answerId = `a${++state.seq}`;
    state.messages.push({ id: answerId, conversationId: 'c1', role: 'assistant', content: 'Resposta de teste.', createdAt: day });
    return route.fulfill({ status: 200, contentType: 'application/x-ndjson', body: [
      { type: 'conversation', turnId: body.turnId, conversationId: 'c1', userMessageId },
      { type: 'token', turnId: body.turnId, content: 'Resposta de teste.' },
      { type: 'done', turnId: body.turnId, conversationId: 'c1', assistantMessageId: answerId, conversationTitle: 'Conversa de teste' }
    ].map(line).join('') });
  };
  return state;
}
const plans = {
  success: (state, route, body) => state.answer(route, body, state.accept(body)),
  hold: (state, route, body) => { state.held = { route, body }; }
};
const attachmentFor = (state, messageId, attachmentId) => {
  const message = state.messages.find(item => item.id === messageId);
  return message?.attachments?.find(item => item.id === attachmentId);
};
async function openPage(browser, viewport, mobile, state) {
  const context = await browser.newContext({ viewport, deviceScaleFactor: 2, isMobile: mobile, hasTouch: mobile });
  const page = await context.newPage();
  page.on('pageerror', error => errors.push(error.message));
  await page.addInitScript(() => {
    localStorage.setItem('aegis.voice.autoSpeak', 'false');
    localStorage.setItem('aegis.currentConversationId', 'c1');
  });
  await page.route('**/api/**', async route => {
    const url = new URL(route.request().url());
    const method = route.request().method();
    const json = body => route.fulfill({ status: 200, contentType: 'application/json', body: JSON.stringify(body) });
    if (url.pathname === '/api/health') return json({ status: 'ok' });
    if (url.pathname === '/api/chat/model-settings') return json({ model: 'claude-opus-5-6', reasoningEffort: 'high', saved: false, revision: 'r1', models: [{ id: 'claude-opus-5-6', label: 'Opus 5.6' }], efforts: [{ id: 'high', label: 'Alto' }] });
    if (url.pathname === '/api/chat/conversations') return json({ items: [], hasMore: false });
    if (url.pathname === '/api/chat/conversations/primary') return json({ conversationId: 'c1' });
    if (url.pathname === '/api/chat/conversations/c1' && method === 'GET') return json({ id: 'c1', title: 'Conversa de teste', createdAt: day, updatedAt: day, titleSource: null, messages: state.messages });
    if (url.pathname === '/api/chat/proactive-activity') return json([]);
    if (url.pathname === '/api/voice/status') return json({ enabled: false, available: false });
    if (url.pathname === '/api/voice/transcription/status') return json({ enabled: false, configured: false });
    if (url.pathname === '/api/chat/uploads' && method === 'POST') {
      const body = JSON.parse(route.request().postData());
      const id = `up${state.uploads.size + 1}`;
      state.uploads.set(id, body);
      return json({ id, chunkSize: 4 * 1024 * 1024, sizeBytes: body.sizeBytes });
    }
    if (/^\/api\/chat\/uploads\/[^/]+\/chunks\//.test(url.pathname)) return route.fulfill({ status: 204 });
    const attachment = /^\/api\/chat\/messages\/([^/]+)\/attachments\/([^/]+)$/.exec(url.pathname);
    if (attachment && method === 'GET') {
      state.queries.push(url.search);
      state.previewRequests.push(url.pathname);
      if (state.previewDelay) await new Promise(resolve => setTimeout(resolve, state.previewDelay));
      const found = attachmentFor(state, decodeURIComponent(attachment[1]), decodeURIComponent(attachment[2]));
      if (!found || !found.isImage || brokenIds.has(found.id)) return route.fulfill({ status: 404 });
      // The contract sends no size yet: the bytes are a 3:2 picture either way.
      const [width, height] = [found.width ?? 1200, found.height ?? 800];
      const color = colors.get(found.id);
      return route.fulfill({ status: 200, contentType: 'image/png', body: png(`${width}x${height}-${color}`, width, height, color) });
    }
    if (url.pathname === '/api/chat/messages/stream' && method === 'POST') {
      const body = JSON.parse(route.request().postData());
      state.bodies.push(body);
      return plans[state.plans.shift() ?? 'success'](state, route, body);
    }
    return route.fulfill({ status: 204 });
  });
  await page.goto(`${origin}/__chat-images`);
  await page.waitForSelector('textarea[aria-label="Mensagem"]', { timeout: 15000 });
  await page.waitForSelector('.message-row', { timeout: 15000 });
  return { context, page };
}
const row = (page, text) => page.locator('.message-row').filter({ hasText: text }).first();
const tiles = (page, text) => row(page, text).locator('.image-gallery-open');
const box = locator => locator.boundingBox();
const shot = (page, name) => page.screenshot({ path: join(screenshots, `${name}.png`) });
const viewer = page => page.locator('dialog.image-viewer[open]');

const scenarios = {
  async 'one landscape image keeps its proportion and the width limit'(page, state, name) {
    const b = await box(tiles(page, 'paisagem'));
    ok(Math.abs(b.width / b.height - 1.5) < 0.03, `landscape keeps 3:2 (got ${(b.width / b.height).toFixed(3)})`);
    ok(b.height <= 320.5, 'a single image stays within 320 px high');
    if (name) await shot(page, `single-landscape-${name}`);
  },
  async 'a portrait image is shown tall, within 320 px'(page) {
    const b = await box(tiles(page, 'retrato'));
    ok(Math.abs(b.width / b.height - 2 / 3) < 0.03, `portrait keeps 2:3 (got ${(b.width / b.height).toFixed(3)})`);
    ok(b.height <= 320.5, 'a portrait image stays within 320 px tall');
  },
  async 'the bubble hugs a portrait image and the text wraps to it'(page, state, name) {
    const bubble = await box(row(page, 'retrato').locator('.message-bubble'));
    const tile = await box(tiles(page, 'retrato'));
    ok(bubble.x + bubble.width - (tile.x + tile.width) < 24, `no empty strip at the right (bubble ${JSON.stringify(bubble)}, tile ${JSON.stringify(tile)})`);
    ok(tile.x - bubble.x < 24, 'the picture sits at the left padding');
    const text = await box(row(page, 'retrato').locator('.message-bubble > p'));
    ok(text.width <= tile.width + 0.5, 'the text is no wider than the picture');
    if (name) { await row(page, 'retrato').scrollIntoViewIfNeeded(); await shot(page, `portrait-${name}`); }
  },
  async 'text and the image of an assistant message keep the normal gap'(page, state, name) {
    const text = await box(row(page, 'Aqui está o gráfico').locator('.markdown-message'));
    const tile = await box(tiles(page, 'Aqui está o gráfico'));
    ok(tile.y - (text.y + text.height) >= 8, `a gap of at least 8 px (got ${(tile.y - (text.y + text.height)).toFixed(1)})`);
    const link = row(page, 'Aqui está o gráfico').locator('.image-source a');
    equal((await link.innerText()).trim(), 'example.org', 'the source link names the site');
    equal(await link.getAttribute('href'), 'https://www.example.org/artigo', 'the source link points to the page');
    equal(await row(page, 'paisagem').locator('.image-source').count(), 0, 'no source line when there is no source');
    if (name) { await link.scrollIntoViewIfNeeded(); await shot(page, `assistant-source-${name}`); }
  },
  async 'two images make a grid of square tiles'(page) {
    const boxes = await Promise.all([0, 1].map(i => box(tiles(page, 'duas fotos').nth(i))));
    for (const b of boxes) ok(Math.abs(b.width - b.height) < 1, 'each grid tile is square');
    ok(Math.abs(boxes[0].y - boxes[1].y) < 1 && boxes[1].x > boxes[0].x, `the two tiles sit side by side (${JSON.stringify(boxes)})`);
  },
  async 'more than four images show four tiles and +N on the last'(page, state, name) {
    equal(await tiles(page, 'seis fotos').count(), 4, 'four tiles are rendered');
    equal((await tiles(page, 'seis fotos').nth(3).innerText()).trim(), '+2', 'the fourth tile says +2');
    // The shot must show the grid, so bring it into view first.
    await tiles(page, 'seis fotos').nth(3).scrollIntoViewIfNeeded();
    await page.waitForTimeout(300);
    ok(await tiles(page, 'seis fotos').nth(3).isVisible(), 'the +N tile is on screen');
    if (name) await shot(page, `grid-more-${name}`);
  },
  async 'the list loads only previews, never originals'(page, state) {
    await page.waitForTimeout(500);
    ok(state.queries.length > 0, 'images were requested');
    ok(state.queries.every(query => query === '?preview=true'), `every list request asks for the preview: ${[...new Set(state.queries)]}`);
  },
  async 'a broken preview falls back to the file chip'(page) {
    await row(page, 'arquivo').locator('.attachment-chip', { hasText: 'quebrada.png' }).waitFor({ timeout: 20000 }); // after the retries
    equal(await row(page, 'arquivo').locator('.image-gallery-open').count(), 0, 'no image tile for the broken preview');
    ok(await row(page, 'arquivo').locator('.attachment-chip', { hasText: 'quebrada.png' }).isVisible(), 'the chip keeps the file name');
    ok(await row(page, 'arquivo').locator('.attachment-chip', { hasText: 'relatorio.pdf' }).isVisible(), 'other files keep their chip');
  },
  async 'an assistant image is shown in its own message'(page) {
    ok(await row(page, 'Aqui está o gráfico').locator('.image-gallery[aria-label="Imagens geradas"]').isVisible(), 'assistant image has its gallery');
  },
  async 'the viewer opens, moves, zooms and closes by every way, returning focus'(page) {
    const opener = tiles(page, 'duas fotos').first();
    await opener.click();
    ok(await viewer(page).isVisible(), 'the tile opens the viewer');
    equal(await page.evaluate(() => document.activeElement?.getAttribute('aria-label')), 'Fechar imagem', 'focus lands on the close button');
    await page.keyboard.press('ArrowRight');
    equal((await page.locator('.image-viewer-count').innerText()).trim(), '2 de 2', 'arrow right moves to the next image');
    await page.keyboard.press('ArrowLeft');
    equal((await page.locator('.image-viewer-count').innerText()).trim(), '1 de 2', 'arrow left moves back');
    await page.locator('button[aria-label="Ampliar"]').click();
    ok((await page.locator('.image-viewer-stage img').getAttribute('style')).includes('scale(1.5)'), 'the zoom button enlarges the picture');
    await page.locator('button[aria-label="Reduzir"]').click();
    await page.locator('button[aria-label="Fechar imagem"]').click();
    equal(await viewer(page).count(), 0, 'the close button closes the viewer');
    equal(await page.evaluate(() => document.activeElement?.getAttribute('aria-label')), await opener.getAttribute('aria-label'), 'focus returns to the tile');

    await opener.click();
    await page.keyboard.press('Escape');
    equal(await viewer(page).count(), 0, 'Escape closes the viewer');
    equal(await page.evaluate(() => document.activeElement?.getAttribute('aria-label')), await opener.getAttribute('aria-label'), 'focus returns after Escape');

    await opener.click();
    const { height } = page.viewportSize();
    await page.mouse.click(10, height - 10);
    equal(await viewer(page).count(), 0, 'a tap outside the picture closes the viewer');

    await opener.click();
    await page.evaluate(() => window.dispatchEvent(new Event('aegis-back', { cancelable: true })));
    equal(await viewer(page).count(), 0, 'the Android back gesture closes the viewer');
  },
  async 'a swipe with several moves goes to the neighbouring image'(page) {
    await tiles(page, 'duas fotos').first().click();
    const swipe = async (from, to) => {
      const stage = await page.locator('.image-viewer-stage img').boundingBox();
      const y = stage.y + stage.height / 2;
      await page.mouse.move(stage.x + stage.width * from, y);
      await page.mouse.down();
      for (const step of [0.2, 0.4, 0.6, 0.8, 1]) await page.mouse.move(stage.x + stage.width * (from + (to - from) * step), y);
      await page.mouse.up();
    };
    await swipe(0.8, 0.2);
    equal((await page.locator('.image-viewer-count').innerText()).trim(), '2 de 2', 'swiping left moves to the next image');
    await swipe(0.2, 0.8);
    equal((await page.locator('.image-viewer-count').innerText()).trim(), '1 de 2', 'swiping right moves back');
    await page.keyboard.press('Escape');
  },
  async 'the viewer shows no counter for a single image'(page) {
    await tiles(page, 'paisagem').first().click();
    ok(await viewer(page).isVisible(), 'the viewer is open');
    equal(await page.locator('.image-viewer-count').count(), 0, 'no "1 de 1"');
    await page.keyboard.press('Escape');
  },
  async 'a double tap zooms in and back out'(page, state, name) {
    await tiles(page, 'paisagem').first().click();
    await page.waitForFunction(() => document.querySelector('.image-viewer-stage img')?.naturalWidth > 0);
    const stage = await box(page.locator('.image-viewer-stage'));
    const x = stage.x + stage.width / 2, y = stage.y + stage.height / 2;
    await page.mouse.click(x, y);
    await page.mouse.click(x, y);
    ok((await page.locator('.image-viewer-stage img').getAttribute('style')).includes('scale(2.5)'), 'two taps zoom in');
    await page.mouse.click(x, y);
    await page.mouse.click(x, y);
    ok((await page.locator('.image-viewer-stage img').getAttribute('style')).includes('scale(1)'), 'two taps zoom back out');
    if (name) await shot(page, `viewer-${name}`);
    await page.keyboard.press('Escape');
  },
  async 'a just-sent image keeps its box when the server copy replaces it'(page, state, name) {
    state.plans = ['hold', 'success'];
    state.previewDelay = 700;
    const picker = page.locator('input[type=file]').first();
    await picker.setInputFiles({ name: 'enviada.png', mimeType: 'image/png', buffer: png('sent', 1200, 800, [200, 150, 60]) });
    await page.waitForSelector('.attachment-preview', { timeout: 15000 });
    await page.locator('textarea[aria-label="Mensagem"]').fill('veja esta');
    await page.locator('button.send-button').click();
    await page.waitForSelector('.message-row--user:has-text("veja esta") .image-gallery-open', { timeout: 15000 });
    const rowBox = async () => box(row(page, 'veja esta'));
    const inRow = async () => {
      const [tile, rowAt] = await Promise.all([box(row(page, 'veja esta').locator('.image-gallery-open')), rowBox()]);
      return { x: tile.x - rowAt.x, y: tile.y - rowAt.y, width: tile.width, height: tile.height };
    };
    await page.waitForFunction(() => [...document.querySelectorAll('img.attachment-image')].some(img => img.complete && img.naturalWidth > 0 && img.src.startsWith('blob:')));
    await page.waitForTimeout(500); // the bubble's entry animation must end before the box is measured
    const pending = await inRow();
    ok(await row(page, 'veja esta').locator('img.attachment-image').evaluate(img => img.complete && img.naturalWidth > 0), 'the sent image shows at once from the device');
    ok(Math.abs(pending.width / pending.height - 1.5) < 0.03, 'the sent image has its true 3:2 proportion at once, not a default box');
    // From now on the tile must never be empty: the local picture stays until the server one has loaded.
    await page.evaluate(() => {
      window.__blank = false;
      setInterval(() => {
        const img = document.querySelector('.message-row--user img.attachment-image');
        if (!img || !(img.complete && img.naturalWidth > 0)) window.__blank = true;
      }, 10);
    });
    const { route, body } = state.held;
    await state.answer(route, body, state.accept(body));
    await page.waitForSelector('.message-row--assistant:has-text("Resposta de teste.")', { timeout: 15000 });
    await page.waitForTimeout(1500);
    const after = await inRow();
    ok(Math.abs(after.x - pending.x) < 0.5 && Math.abs(after.y - pending.y) < 0.5, 'the box does not move when the server copy arrives');
    ok(Math.abs(after.width - pending.width) < 0.5 && Math.abs(after.height - pending.height) < 0.5, 'the box does not change size');
    ok(await row(page, 'veja esta').locator('img.attachment-image').evaluate(img => img.complete && img.naturalWidth > 0), 'the server copy is on screen after the swap');
    ok(!await page.evaluate(() => window.__blank), 'the tile was never blank while the server copy loaded');
    ok(await row(page, 'veja esta').locator('img.attachment-image').evaluate(img => img.src.includes('/attachments/')), 'the server copy replaced the local one in the end');
    if (name) await shot(page, `just-sent-${name}`);
  }
};

const lazyScenario = async (browser, viewport, mobile) => {
  const state = createState();
  const bulk = Array.from({ length: 30 }, (_, i) => ({ id: `b${i}`, conversationId: 'c1', role: 'user', content: `muitas ${i}`, createdAt: day,
    attachments: [att(`bulk${i}`, `b${i}.png`, 800, 600, [10 + i * 5, 100, 100])] }));
  state.messages = [...bulk, ...state.messages];
  const { context, page } = await openPage(browser, viewport, mobile, state);
  try {
    await page.waitForTimeout(1500);
    const first = new Set(state.previewRequests).size;
    ok(first < 20, `only the pictures near the screen are requested at first (${first} of 36)`);
    await page.locator('.message-row').first().scrollIntoViewIfNeeded();
    await page.waitForTimeout(1500);
    ok(new Set(state.previewRequests).size > first, 'scrolling asks for more pictures');
  } finally { await context.close(); }
};

const viewports = [
  ['phone', { width: 412, height: 915 }, true],
  ['phone320', { width: 320, height: 640 }, true],
  ['desktop', { width: 1280, height: 800 }, false]
];
const failures = [];
try {
  for (const [name, viewport, mobile] of viewports) {
    for (const [title, run] of Object.entries(scenarios)) {
      const state = createState();
      const { context, page } = await openPage(browser, viewport, mobile, state);
      try {
        await run(page, state, name === 'phone320' ? undefined : name);
      } catch (error) {
        failures.push(`${name}: ${title}\n  ${error.message.split('\n')[0]}`);
      } finally {
        await context.close();
      }
    }
  }
  try { await lazyScenario(browser, viewports[0][1], viewports[0][2]); }
  catch (error) { failures.push(`lazy loading\n  ${error.message.split('\n')[0]}`); }
  assert.deepEqual(errors, [], 'no page errors');
  assert.deepEqual(failures, [], `scenarios failed:\n${failures.join('\n')}`);
  console.log(`chat-images-browser: ${assertions} assertions passed`);
} finally {
  await browser.close();
  await vite.close();
}
