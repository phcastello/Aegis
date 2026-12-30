// Copyright (C) 2026-2027 Pedro Hasson Castello. All rights reserved.

// Real ChatView/CSS in Chromium with simulated HTTP responses: the quiet line shown while the reserve
// provider answers because the main one has no credit. No backend, model calls or physical-device claims.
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
createApp({ render: () => h(Chat, { ref: view }) }).mount('#app');
window.__chatView = view;
`;
const vite = await createServer({ root: join(root, 'apps/aegis-node'), logLevel: 'error', server: { host: '127.0.0.1', port: 0, strictPort: false, fs: { allow: [root] } }, plugins: [{
  name: 'credit-notice-fixture',
  resolveId(id) { if (id === '/__credit-notice-entry') return '\0credit-notice'; },
  load(id) { if (id === '\0credit-notice') return entry; },
  configureServer(server) { server.middlewares.use((req, res, next) => {
    if (req.url !== '/__credit-notice') return next();
    res.setHeader('Content-Type', 'text/html');
    res.end('<!doctype html><html><head><meta name="viewport" content="width=device-width,initial-scale=1"></head><body><div id="app"></div><script type="module" src="/__credit-notice-entry"></script></body></html>');
  }); }
}] });
await vite.listen();
const origin = `http://127.0.0.1:${vite.httpServer.address().port}`;
const browser = await chromium.launch({ executablePath: process.env.PLAYWRIGHT_CHROMIUM_EXECUTABLE, headless: true });
const screenshots = process.env.AEGIS_SCREENSHOT_DIR ?? join(tmpdir(), 'aegis-credit-notice-shots');
mkdirSync(screenshots, { recursive: true });
let assertions = 0;
const equal = (actual, expected, label) => { assert.equal(actual, expected, label); assertions++; };
const ok = (value, label) => { assert.ok(value, label); assertions++; };
const errors = [];
const day = new Date('2026-12-30T12:00:00Z').toISOString();
const uuid = n => `00000000-0000-4000-8000-${String(n).padStart(12, '0')}`;
const CHAT = uuid(1);
const NOTICE = 'Respondendo pela OpenAI. A Anthropic está sem crédito.';
const OUT = { outOfCredit: 'anthropic', answering: 'openai' };

// `creditNotice` undefined is an older server: the field does not exist in its answer.
async function openPage({ width, height, colorScheme = 'dark', creditNotice }) {
  const mobile = width < 600;
  const context = await browser.newContext({ viewport: { width, height }, deviceScaleFactor: 2, isMobile: mobile, hasTouch: mobile, colorScheme });
  const page = await context.newPage();
  page.on('pageerror', error => errors.push(error.message));
  const server = { creditNotice, status: 200, reads: 0, messages: [
    ['user', 'Que dia é a reunião do condomínio?'], ['assistant', 'Quinta-feira, às 19h, no salão de festas.'],
    ['user', 'E o que preciso levar?'], ['assistant', 'A ata da última reunião e o orçamento da pintura.']
  ].map(([role, content], index) => ({ id: `m${index}`, conversationId: CHAT, role, content, createdAt: day })) };
  await page.addInitScript(chat => {
    localStorage.setItem('aegis.voice.autoSpeak', 'false');
    localStorage.setItem('aegis.currentConversationId', chat);
  }, CHAT);
  await page.route('**/api/**', async route => {
    const path = new URL(route.request().url()).pathname;
    const json = (body, status = 200) => route.fulfill({ status, contentType: 'application/json', body: JSON.stringify(body) });
    if (path === '/api/chat/model-settings') {
      server.reads++;
      return json({ model: 'claude-opus-5-6', reasoningEffort: 'high', saved: true, revision: 'r1', models: [{ id: 'claude-opus-5-6', label: 'Opus 5.6' }],
        efforts: [{ id: 'high', label: 'Alto' }], creditNotice: server.creditNotice }, server.status);
    }
    if (path === '/api/health') return json({ status: 'ok' });
    if (path === '/api/chat/conversations') return json({ items: [], hasMore: false });
    if (path === '/api/chat/conversations/primary') return json({ conversationId: CHAT });
    if (path === `/api/chat/conversations/${CHAT}`) return json({ id: CHAT, title: 'Condomínio', createdAt: day, updatedAt: day, titleSource: 'manual', messages: server.messages });
    if (path === '/api/chat/proactive-activity') return json([]);
    if (path === '/api/voice/status') return json({ enabled: false, available: false });
    if (path === '/api/voice/transcription/status') return json({ enabled: false, configured: false });
    if (path === '/api/chat/messages/stream') {
      const body = route.request().postDataJSON();
      const id = `a${server.messages.length}`;
      server.messages.push({ id: `u${id}`, conversationId: CHAT, role: 'user', content: body.content, createdAt: day },
        { id, conversationId: CHAT, role: 'assistant', content: 'Anotado.', createdAt: day });
      return route.fulfill({ status: 200, contentType: 'application/x-ndjson', body: [
        { type: 'conversation', turnId: body.turnId, conversationId: CHAT, userMessageId: `u${id}` },
        { type: 'token', turnId: body.turnId, content: 'Anotado.' },
        { type: 'done', turnId: body.turnId, conversationId: CHAT, assistantMessageId: id, conversationTitle: 'Condomínio' }
      ].map(event => JSON.stringify(event) + '\n').join('') });
    }
    return json({ error: 'Operação não permitida.' }, 400);
  });
  await page.goto(`${origin}/__credit-notice`);
  await page.getByText('A ata da última reunião').waitFor();
  return { page, server, context };
}

const line = page => page.locator('.composer-credit');
const box = page => page.locator('.composer-box').boundingBox();
async function ask(page, server, text) {
  const reads = server.reads;
  await page.locator('.composer textarea').fill(text);
  await page.locator('.composer textarea').press('Control+Enter');
  if (await page.locator('.composer textarea').inputValue()) await page.locator('.send-button').click();
  await page.waitForFunction(([wanted]) => [...document.querySelectorAll('.message-row--user')].some(row => row.textContent.includes(wanted)), [text]);
  const deadline = Date.now() + 20000;
  while (server.reads === reads && Date.now() < deadline) await page.waitForTimeout(50);
  ok(server.reads > reads, `${text}: the answer reads the state again`);
}

try {
  for (const [width, height] of [[360, 740], [1280, 800]]) {
    for (const colorScheme of ['dark', 'light']) {
      const { page, server, context } = await openPage({ width, height, colorScheme, creditNotice: null });
      const label = `${width} ${colorScheme}`;
      await page.waitForFunction(() => document.querySelector('.chat-model-picker__trigger')?.textContent?.includes('Opus 5.6'));
      equal(await line(page).count(), 0, `${label}: nothing while the main provider answers`);
      const before = await box(page);

      server.creditNotice = OUT;
      await ask(page, server, 'Me lembra na quarta.');
      await line(page).waitFor();
      equal(await line(page).textContent(), NOTICE, `${label}: names who answers and who has no credit`);
      equal(await line(page).getAttribute('role'), 'status', `${label}: polite for a screen reader`);
      if (width < 600) await page.locator('.composer textarea').evaluate(input => input.blur());
      await page.waitForTimeout(600);
      const after = await box(page);
      const notice = await line(page).boundingBox();
      equal(Math.round(after.y + after.height), Math.round(before.y + before.height), `${label}: the message bar stays where it was`);
      equal(Math.round(after.height), Math.round(before.height), `${label}: the message bar keeps its height`);
      ok(notice.y + notice.height <= after.y && notice.x >= 0 && notice.x + notice.width <= width, `${label}: above the bar, inside the screen`);
      ok(notice.height < 20, `${label}: a single line`);
      equal(await page.evaluate(() => document.documentElement.scrollWidth), width, `${label}: no sideways scroll`);
      const last = await page.locator('.message-row').last().boundingBox();
      ok(last.y + last.height <= notice.y, `${label}: the last answer is not covered`);
      ok((await page.locator('.chat-model-picker__trigger').textContent()).startsWith('Opus 5.6'), `${label}: the model button keeps his choice`);
      await page.screenshot({ path: `${screenshots}/credit-notice-${width}x${height}-${colorScheme}.png` });

      // The same state read again must not rebuild the line, or a screen reader would repeat it.
      await line(page).evaluate(node => { window.__creditChanges = 0; window.__creditNode = node;
        new MutationObserver(list => { window.__creditChanges += list.length; }).observe(node, { childList: true, characterData: true, subtree: true }); });
      await ask(page, server, 'E na quinta de manhã.');
      await page.waitForTimeout(300);
      ok(await line(page).evaluate(node => node === window.__creditNode && window.__creditChanges === 0), `${label}: announced only once`);

      // A failed read says nothing about the account.
      server.status = 500;
      await ask(page, server, 'Obrigado.');
      await page.waitForTimeout(300);
      equal(await line(page).count(), 1, `${label}: a failed read keeps the line`);

      server.status = 200;
      server.creditNotice = null;
      await ask(page, server, 'Até mais.');
      await line(page).waitFor({ state: 'detached' });
      assertions++;
      await context.close();
    }
  }

  // Already out of credit on opening; the account is refilled while the app is away.
  const reopened = await openPage({ width: 360, height: 740, creditNotice: OUT });
  await line(reopened.page).waitFor();
  reopened.server.creditNotice = null;
  await reopened.page.evaluate(() => document.dispatchEvent(new Event('visibilitychange')));
  await line(reopened.page).waitFor({ state: 'detached' });
  assertions += 2;

  // A voice answer reads the same state.
  reopened.server.creditNotice = OUT;
  await reopened.page.evaluate(events => { for (const event of events) window.__chatView.value.acceptNativeVoiceStream(event); }, [
    { type: 'conversation' },
    { type: 'final_segment', assistantMessageId: uuid(3), segmentId: uuid(4), sequence: 0, content: 'Resposta falada.' },
    { type: 'done', assistantMessageId: uuid(3) }
  ].map(event => ({ turnId: uuid(2), conversationId: CHAT, ...event })));
  await line(reopened.page).waitFor();
  assertions++;
  await reopened.context.close();

  const old = await openPage({ width: 360, height: 740 });
  await ask(old.page, old.server, 'Me lembra na quarta.');
  await old.page.waitForTimeout(300);
  equal(await line(old.page).count(), 0, 'an older server shows nothing');
  equal(await old.page.locator('.composer-error').count(), 0, 'and no error');
  await old.context.close();

  assert.deepEqual(errors, []);
  console.log(`Credit notice browser regression passed: ${assertions} assertions. Screenshots: ${screenshots}`);
} finally {
  await browser.close();
  await vite.close();
}
