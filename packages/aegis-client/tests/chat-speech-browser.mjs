// Copyright (C) 2026-2027 Pedro Hasson Castello. All rights reserved.

// Real ChatView in Chromium with a fake chat API and a fake speech endpoint: the typed answer speaks
// its announcement while the tools still run and the end speaks only the rest; replaying another
// message never touches the answer being written; other audio, hidden app and auto-speak off stay silent.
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
import { createApp, h } from 'vue';
import Chat from '${file('packages/aegis-client/src/views/ChatView.vue')}';
import '${file('packages/aegis-client/src/styles.css')}';
createApp({ render: () => h(Chat) }).mount('#app');
`;
const vite = await createServer({ root: join(root, 'apps/aegis-node'), logLevel: 'error', server: { host: '127.0.0.1', port: 0, strictPort: false, fs: { allow: [root] } }, plugins: [{
  name: 'chat-speech-fixture',
  resolveId(id) { if (id === '/__chat-speech-entry') return '\0chat-speech'; },
  load(id) { if (id === '\0chat-speech') return entry; },
  configureServer(server) { server.middlewares.use((req, res, next) => {
    if (req.url === '/api/chat/messages/stream' && req.method === 'POST') {
      let data = '';
      req.on('data', chunk => { data += chunk; });
      req.on('end', () => globalThis.__chatSpeechLive(JSON.parse(data), res));
      return;
    }
    if (req.url !== '/__chat-speech') return next();
    res.setHeader('Content-Type', 'text/html');
    res.end('<!doctype html><html><head><meta name="viewport" content="width=device-width,initial-scale=1"></head><body><div id="app"></div><script type="module" src="/__chat-speech-entry"></script></body></html>');
  }); }
}] });
await vite.listen();
const origin = `http://127.0.0.1:${vite.httpServer.address().port}`;
const browser = await chromium.launch({ executablePath: process.env.PLAYWRIGHT_CHROMIUM_EXECUTABLE, headless: true,
  args: ['--autoplay-policy=no-user-gesture-required'] });
const line = event => JSON.stringify(event) + '\n';
const day = new Date('2026-12-26T12:00:00Z').toISOString();
const errors = [];
let assertions = 0;
const equal = (actual, expected, label) => { assert.equal(actual, expected, label); assertions++; };
const ok = (value, label) => { assert.ok(value, label); assertions++; };

async function scenario(autoSpeak, run) {
  const state = { messages: [
    { id: 'm1', conversationId: 'c1', role: 'user', content: 'primeira pergunta', createdAt: day, isProactive: false },
    { id: 'a1', conversationId: 'c1', role: 'assistant', content: 'primeira resposta', createdAt: day, isProactive: false }],
    speech: [], cancels: [], bodies: [], holdSpeechFor: null, failSpeechFor: null, release: null, runs: [] };
  globalThis.__chatSpeechLive = (body, res) => {
    state.bodies.push(body);
    const user = { id: 'u1', conversationId: 'c1', role: 'user', content: body.content, createdAt: day, isProactive: false };
    state.messages.push(user);
    res.writeHead(200, { 'Content-Type': 'application/x-ndjson' });
    res.write(line({ type: 'conversation', turnId: body.turnId, conversationId: 'c1', userMessageId: 'u1' }));
    state.runs.push({
      turnId: body.turnId,
      token: text => res.write(line({ type: 'token', turnId: body.turnId, content: text })),
      tool: () => res.write(line({ type: 'tool_status', turnId: body.turnId, category: 'tool', state: 'started', message: 'Consultando' })),
      announcement: text => { state.messages.push({ id: 'ann', conversationId: 'c1', role: 'assistant', content: text, createdAt: day, isProactive: false });
        res.write(line({ type: 'announcement', turnId: body.turnId, conversationId: 'c1', assistantMessageId: 'ann', content: text })); },
      done: (text, id = 'ann') => {
        const found = state.messages.find(message => message.id === id);
        if (found) found.content = text; else state.messages.push({ id, conversationId: 'c1', role: 'assistant', content: text, createdAt: day, isProactive: false });
        res.end(line({ type: 'done', turnId: body.turnId, conversationId: 'c1', assistantMessageId: id, conversationTitle: 'Conversa de teste' }));
      }
    });
  };
  const context = await browser.newContext({ viewport: { width: 1000, height: 800 } });
  const page = await context.newPage();
  page.on('pageerror', error => errors.push(error.message));
  await page.addInitScript(value => {
    localStorage.setItem('aegis.voice.autoSpeak', value);
    localStorage.setItem('aegis.currentConversationId', 'c1');
  }, String(autoSpeak));
  await page.route('**/api/**', async route => {
    const url = new URL(route.request().url());
    const method = route.request().method();
    const json = body => route.fulfill({ status: 200, contentType: 'application/json', body: JSON.stringify(body) });
    if (url.pathname === '/api/health') return json({ status: 'ok' });
    if (url.pathname === '/api/chat/model-settings') return json({ model: 'claude-opus-5-6', reasoningEffort: 'high', saved: false, revision: 'r1', models: [{ id: 'claude-opus-5-6', label: 'Opus 5.6' }], efforts: [{ id: 'high', label: 'Alto' }] });
    if (url.pathname === '/api/chat/conversations') return json({ hasMore: false, items: [{ id: 'c1', title: 'Conversa de teste', createdAt: day, updatedAt: day, messageCount: state.messages.length }] });
    if (url.pathname === '/api/chat/conversations/primary') return json({ conversationId: 'c1' });
    if (url.pathname === '/api/chat/conversations/c1' && method === 'GET') return json({ id: 'c1', title: 'Conversa de teste', createdAt: day, updatedAt: day, titleSource: null, messages: state.messages });
    if (url.pathname === '/api/chat/proactive-activity') return json([]);
    if (url.pathname === '/api/voice/status') return json({ enabled: true, available: true });
    if (url.pathname === '/api/voice/transcription/status') return json({ enabled: false, configured: false });
    if (url.pathname === '/api/chat/research-jobs') return json([]);
    if (url.pathname === '/api/chat/messages/stream' && method === 'POST') return route.continue();
    if (url.pathname === '/api/voice/speech' && method === 'POST') {
      const body = route.request().postDataJSON();
      state.speech.push(body);
      if (state.failSpeechFor === body.assistantMessageId) { state.failSpeechFor = null; return route.fulfill({ status: 500, contentType: 'application/json', body: '{}' }); }
      if (state.holdSpeechFor === body.assistantMessageId) await new Promise(resolve => { state.release = resolve; });
      return route.fulfill({ contentType: 'application/octet-stream', body: Buffer.alloc(4800, 16), headers: {
        'X-Aegis-Audio-Format': 'pcm_s16le', 'X-Aegis-Sample-Rate': '24000', 'X-Aegis-Channels': '1' } });
    }
    if (url.pathname.startsWith('/api/voice/speech/') && method === 'DELETE') return route.fulfill({ status: 204 });
    if (url.pathname === '/api/chat/turns' || url.pathname.startsWith('/api/chat/turns/')) {
      if (!url.pathname.endsWith('/complete')) state.cancels.push(url.pathname);
      return route.fulfill({ status: 204 });
    }
    return route.fulfill({ status: 204 });
  });
  await page.goto(`${origin}/__chat-speech`);
  await page.waitForSelector('textarea[aria-label="Mensagem"]', { timeout: 15000 });
  await page.waitForSelector('.message-row--assistant', { timeout: 15000 });
  try { await run(page, state); } finally { await context.close(); }
}

const send = async (page, text) => { await page.locator('textarea[aria-label="Mensagem"]').fill(text); await page.locator('button.send-button').click(); };
const until = async (page, condition, label) => {
  for (let i = 0; i < 100 && !condition(); i++) await page.waitForTimeout(50);
  ok(condition(), label);
};

try {
  await scenario(true, async (page, state) => {
    await send(page, 'Confira isso');
    await until(page, () => state.runs.length === 1, 'the request reached the server');
    equal(state.bodies[0].speakAnnouncement, true, 'the client asks for the announcement with auto-speak on');
    const run = state.runs[0];
    run.token('Vou conferir isso agora.');
    run.tool();
    run.announcement('Vou conferir isso agora.');
    await until(page, () => state.speech.length === 1, 'the announcement is spoken while the answer is still running');
    equal(state.speech[0].assistantMessageId, 'ann', 'the saved announcement is what is spoken');
    ok(state.speech[0].turnId !== run.turnId, 'it is spoken as a playback, not as the answer turn');
    run.token('\n\nResultado final.');
    run.done('Vou conferir isso agora.\n\nResultado final.');
    await until(page, () => state.speech.length === 2, 'the end speaks the rest');
    equal(state.speech[1].turnId, run.turnId, 'the end is spoken on the answer turn');
    await page.waitForTimeout(300);
    equal(state.speech.length, 2, 'nothing is spoken twice');
  });

  await scenario(true, async (page, state) => {
    await send(page, 'Pergunta sem ferramenta');
    await until(page, () => state.runs.length === 1, 'the request reached the server');
    const run = state.runs[0];
    run.token('Resposta direta.');
    run.done('Resposta direta.', 'a2');
    await until(page, () => state.speech.length === 1, 'an answer without tools is spoken once at the end');
    equal(state.speech[0].turnId, run.turnId, 'as before, on the answer turn');
  });

  await scenario(true, async (page, state) => {
    await send(page, 'Confira isso');
    await until(page, () => state.runs.length === 1, 'the request reached the server');
    const run = state.runs[0];
    run.token('Vou conferir.');
    // The owner plays another message while the answer is being written.
    state.holdSpeechFor = 'a1';
    await page.locator('.message-row--assistant:has-text("primeira resposta") button[aria-label="Ouvir resposta"]').click({ force: true });
    await until(page, () => state.speech.length === 1 && state.speech[0].assistantMessageId === 'a1', 'the other message starts playing');
    equal(state.cancels.length, 0, 'replaying another message does not cancel the answer');
    run.tool();
    run.announcement('Vou conferir.');
    await page.waitForTimeout(300);
    equal(state.speech.length, 1, 'the announcement does not talk over the other audio');
    run.token('\n\nPronto.');
    run.done('Vou conferir.\n\nPronto.');
    await page.waitForSelector('.message-row--assistant:has-text("Pronto.")');
    state.release?.();
    await page.waitForTimeout(300);
    equal(state.speech.length, 1, 'the end does not talk over it either');
    equal(state.cancels.length, 0, 'the answer was never cancelled');
  });

  // The announcement could not be played: the whole answer is read at the end, nothing is skipped unheard.
  await scenario(true, async (page, state) => {
    await send(page, 'Confira isso');
    await until(page, () => state.runs.length === 1, 'the request reached the server');
    const run = state.runs[0];
    state.failSpeechFor = 'ann';
    run.token('Vou conferir.');
    run.tool();
    run.announcement('Vou conferir.');
    await until(page, () => state.speech.length === 1, 'the announcement was tried');
    await page.waitForTimeout(300);
    run.token('\n\nPronto.');
    run.done('Vou conferir.\n\nPronto.');
    await until(page, () => state.speech.length === 2, 'the answer is spoken after the failed announcement');
    equal(state.speech[1].assistantMessageId, 'ann', 'the whole answer message is read');
    ok(state.speech[1].turnId !== run.turnId, 'as a full playback, so the announcement is repeated rather than lost');
  });

  // Another audio took over the announcement and has ended by the time the answer is complete.
  await scenario(true, async (page, state) => {
    await send(page, 'Confira isso');
    await until(page, () => state.runs.length === 1, 'the request reached the server');
    const run = state.runs[0];
    run.token('Vou conferir.');
    run.tool();
    state.holdSpeechFor = 'ann';
    run.announcement('Vou conferir.');
    await until(page, () => state.speech.length === 1 && !!state.release, 'the announcement is playing');
    state.holdSpeechFor = null;
    await page.locator('.message-row--assistant:has-text("primeira resposta") button[aria-label="Ouvir resposta"]').click({ force: true });
    await until(page, () => state.speech.length === 2 && state.speech[1].assistantMessageId === 'a1', 'the owner plays another message over it');
    await page.waitForTimeout(400);
    state.release();
    run.token('\n\nPronto.');
    run.done('Vou conferir.\n\nPronto.');
    await until(page, () => state.speech.length === 3, 'the answer is spoken once the other audio has ended');
    equal(state.speech[2].assistantMessageId, 'ann', 'the whole answer is read, the announcement included');
  });

  // An explicit stop of the announcement keeps the rest silent.
  await scenario(true, async (page, state) => {
    await send(page, 'Confira isso');
    await until(page, () => state.runs.length === 1, 'the request reached the server');
    const run = state.runs[0];
    run.token('Vou conferir.');
    run.tool();
    state.holdSpeechFor = 'ann';
    run.announcement('Vou conferir.');
    await until(page, () => state.speech.length === 1 && !!state.release, 'the announcement is playing');
    run.token('\n\nPronto.');
    run.done('Vou conferir.\n\nPronto.');
    await page.waitForSelector('.message-row--assistant:has-text("Pronto.")');
    await page.locator('.message-row--assistant:has-text("Pronto.") button[aria-label="Interromper reprodução"]').click({ force: true });
    state.release();
    await page.waitForTimeout(400);
    equal(state.speech.length, 1, 'after an explicit stop nothing more is spoken');
  });

  await scenario(false, async (page, state) => {
    await send(page, 'Confira isso');
    await until(page, () => state.runs.length === 1, 'the request reached the server');
    ok(!state.bodies[0].speakAnnouncement, 'auto-speak off: the announcement is not asked for');
    const run = state.runs[0];
    run.token('Vou conferir.');
    run.tool();
    run.announcement('Vou conferir.');
    run.token('\n\nPronto.');
    run.done('Vou conferir.\n\nPronto.');
    await page.waitForSelector('.message-row--assistant:has-text("Pronto.")');
    await page.waitForTimeout(300);
    equal(state.speech.length, 0, 'auto-speak off: silence');
  });

  assert.deepEqual(errors, [], 'no page errors');
  console.log(`chat-speech-browser: ${assertions} assertions passed`);
} finally {
  await browser.close();
  await vite.close();
}
