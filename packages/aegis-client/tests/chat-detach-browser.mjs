// Copyright (C) 2026-2027 Pedro Hasson Castello. All rights reserved.
// Real ChatView in Chromium with a fake server that keeps a typed turn running after its
// connection drops: the prompt does not return as a failure, the running answer is shown as
// running, and it appears once, saved. An explicit stop still stops the turn at once.
// No backend, model calls or device claims.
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
createApp({ render: () => h(Chat, { ref: view }) }).mount('#app');
window.__chatView = view;
`;
const vite = await createServer({ root: join(root, 'apps/aegis-node'), logLevel: 'error', server: { host: '127.0.0.1', port: 0, strictPort: false, fs: { allow: [root] } }, plugins: [{
  name: 'chat-detach-fixture',
  resolveId(id) { if (id === '/__chat-detach-entry') return '\0chat-detach'; },
  load(id) { if (id === '\0chat-detach') return entry; },
  configureServer(server) { server.middlewares.use((req, res, next) => {
    if (req.url === '/api/chat/messages/stream' && req.method === 'POST') {
      let data = '';
      req.on('data', chunk => { data += chunk; });
      req.on('end', () => globalThis.__chatDetachStream(JSON.parse(data), res));
      return;
    }
    if (req.url !== '/__chat-detach') return next();
    res.setHeader('Content-Type', 'text/html');
    res.end('<!doctype html><html><head><meta name="viewport" content="width=device-width,initial-scale=1"></head><body><div id="app"></div><script type="module" src="/__chat-detach-entry"></script></body></html>');
  }); }
}] });
await vite.listen();
const origin = `http://127.0.0.1:${vite.httpServer.address().port}`;
const browser = await chromium.launch({ executablePath: process.env.PLAYWRIGHT_CHROMIUM_EXECUTABLE, headless: true });
let assertions = 0;
const equal = (actual, expected, label) => { assert.equal(actual, expected, label); assertions++; };
const ok = (value, label) => { assert.ok(value, label); assertions++; };
const errors = [];
const day = new Date('2026-12-27T12:00:00Z').toISOString();
const line = event => JSON.stringify(event) + '\n';
const composer = page => page.locator('textarea[aria-label="Mensagem"]');
const sendButton = page => page.locator('button.send-button');
const userRows = (page, text) => page.locator('.message-row--user').filter({ hasText: text });
const assistantRows = (page, text) => page.locator('.message-row--assistant').filter({ hasText: text });

// Server state: the typed turn writes its stream until the scenario drops it; the turn then
// keeps running (listed in runningTurnIds) until the scenario saves its answer.
function createState() {
  const state = { messages: [], streams: [], runningTurnIds: [], cancelled: [], seq: 0, turnId: null };
  state.stream = (body, res) => {
    state.turnId = body.turnId;
    state.streams.push(res);
    const userId = `u${++state.seq}`;
    state.messages.push({ id: userId, conversationId: 'c1', role: 'user', content: body.content, createdAt: day, isProactive: false });
    state.runningTurnIds = [body.turnId];
    res.writeHead(200, { 'Content-Type': 'application/x-ndjson' });
    res.write(line({ type: 'conversation', turnId: body.turnId, conversationId: 'c1', userMessageId: userId }));
    res.write(line({ type: 'token', turnId: body.turnId, content: 'Começo' }));
  };
  // An explicit stop ends the turn on the server at once.
  state.stop = turnId => {
    state.cancelled.push(turnId);
    state.runningTurnIds = state.runningTurnIds.filter(id => id !== turnId);
    state.streams.at(-1)?.end();
  };
  // The server saves the answer on its own, whether or not a client is listening.
  state.finish = text => {
    state.messages.push({ id: `a${++state.seq}`, conversationId: 'c1', role: 'assistant', content: text, createdAt: day, isProactive: false });
    state.runningTurnIds = [];
  };
  return state;
}

async function openPage(state, { runningTurnIds = [], messages = null } = {}) {
  if (messages) state.messages = messages;
  state.runningTurnIds = runningTurnIds;
  const context = await browser.newContext({ viewport: { width: 1100, height: 800 } });
  const page = await context.newPage();
  globalThis.__chatDetachStream = (body, res) => state.stream(body, res);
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
    if (url.pathname === '/api/chat/model-settings') return json({ model: 'claude-opus-5-6', reasoningEffort: 'high', saved: false, revision: 'r1', models: [{ id: 'claude-opus-5-6', label: 'Opus 5.6' }], efforts: [{ id: 'high', label: 'Alta' }] });
    if (url.pathname === '/api/chat/conversations') return json({ hasMore: false, items: [{ id: 'c1', title: 'Conversa de teste', createdAt: day, updatedAt: day, titleSource: null, messageCount: state.messages.length, lastMessagePreview: null }] });
    if (url.pathname === '/api/chat/conversations/primary') return json({ conversationId: 'c1' });
    if (url.pathname === '/api/chat/conversations/c1' && method === 'GET') {
      return json({ id: 'c1', title: 'Conversa de teste', createdAt: day, updatedAt: day, titleSource: null, messages: state.messages, runningTurnIds: state.runningTurnIds });
    }
    if (url.pathname === '/api/chat/proactive-activity') return json([]);
    if (url.pathname === '/api/voice/status') return json({ enabled: false, available: false });
    if (url.pathname === '/api/voice/transcription/status') return json({ enabled: false, configured: false });
    if (url.pathname === '/api/chat/research-jobs' && method === 'GET') return json([]);
    if (url.pathname.startsWith('/api/chat/turns/') && method === 'DELETE') {
      state.stop(decodeURIComponent(url.pathname.split('/').pop()));
      return route.fulfill({ status: 204 });
    }
    if (url.pathname === '/api/chat/messages/stream' && method === 'POST') return route.continue(); // served by the dev middleware
    return route.fulfill({ status: 204 });
  });
  await page.goto(`${origin}/__chat-detach`);
  await page.waitForSelector('textarea[aria-label="Mensagem"]', { timeout: 15000 });
  return { context, page };
}

async function send(page, text) {
  await composer(page).fill(text);
  await sendButton(page).click();
}

async function waitStreams(state, count) {
  for (let i = 0; i < 200 && state.streams.length < count; i++) await new Promise(resolve => setTimeout(resolve, 25));
  equal(state.streams.length, count, `${count} stream request(s) reached the server`);
}

// 1. The connection drops mid-answer: no failure is shown, the prompt stays in the conversation,
// the answer keeps running on the server, and it appears once when the owner comes back.
{
  const state = createState();
  const { context, page } = await openPage(state);
  await send(page, 'Pergunta longa');
  await waitStreams(state, 1);
  await assistantRows(page, 'Começo').waitFor({ timeout: 15000 });

  state.streams.at(-1).destroy(); // the phone leaves the app: the network stream is cut
  await page.waitForFunction(() => document.querySelectorAll('.message-row--assistant').length === 0, null, { timeout: 15000 });
  await page.waitForSelector('.composer-hint:has-text("A Aegis está respondendo.")', { state: 'attached', timeout: 15000 });
  equal(await page.locator('.composer-error').count(), 0, 'a dropped connection after acceptance shows no error');
  equal(await composer(page).inputValue(), '', 'the prompt does not return to the composer');
  equal(await userRows(page, 'Pergunta longa').count(), 1, 'the prompt stays once in the conversation');

  state.finish('Resposta completa.');
  await assistantRows(page, 'Resposta completa.').waitFor({ timeout: 15000 });
  equal(await assistantRows(page, 'Resposta completa.').count(), 1, 'the saved answer appears once');
  equal(await userRows(page, 'Pergunta longa').count(), 1, 'the prompt is not duplicated');
  equal(await page.locator('.composer-error').count(), 0, 'no error after the answer appears');
  await context.close();
}

// 2. The app is reopened while the answer runs: it shows as running, then the saved answer appears.
{
  const state = createState();
  state.messages = [{ id: 'u1', conversationId: 'c1', role: 'user', content: 'Pergunta reaberta', createdAt: day, isProactive: false }];
  const { context, page } = await openPage(state, { runningTurnIds: ['t-run'] });
  await page.waitForSelector('.composer-hint:has-text("A Aegis está respondendo.")', { state: 'attached', timeout: 15000 });
  state.finish('Resposta depois de reabrir.');
  await assistantRows(page, 'Resposta depois de reabrir.').waitFor({ timeout: 15000 });
  equal(await assistantRows(page, 'Resposta depois de reabrir.').count(), 1, 'the answer of a reopened app appears once');
  await context.close();
}

// 3. An explicit stop still stops the turn at once, and no answer appears.
{
  const state = createState();
  const { context, page } = await openPage(state);
  await send(page, 'Pergunta parada');
  await waitStreams(state, 1);
  await assistantRows(page, 'Começo').waitFor({ timeout: 15000 });
  await sendButton(page).click(); // stop mode: the round button stops the answer
  for (let i = 0; i < 200 && state.cancelled.length === 0; i++) await new Promise(resolve => setTimeout(resolve, 25));
  equal(state.cancelled.length, 1, 'the explicit stop reached the server as a cancel');
  equal(state.cancelled[0], state.turnId, 'the cancel names the running turn');
  await page.waitForTimeout(500);
  equal(await assistantRows(page, 'Começo').count(), 1, 'the stopped answer keeps only the text already shown, once');
  equal(await assistantRows(page).count(), 1, 'no other answer appears after the stop');
  equal(await page.locator('.composer-error').count(), 0, 'a deliberate stop shows no error');
  await context.close();
}

equal(errors.length, 0, `no page errors: ${errors.join(' | ')}`);
await browser.close();
await vite.close();
console.log(`chat detach browser: ${assertions} assertions passed`);
