// Copyright (C) 2026-2027 Pedro Hasson Castello. All rights reserved.

// Real ChatView/Vue/CSS in Chromium with a stateful fake chat API: failed sends keep or
// restore the prompt correctly, turn IDs follow the acceptance rules, and an own message
// can be edited or resent with replaceMessageId. No backend, model calls or device claims.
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
  name: 'chat-edit-fixture',
  resolveId(id) { if (id === '/__chat-edit-entry') return '\0chat-edit'; },
  load(id) { if (id === '\0chat-edit') return entry; },
  configureServer(server) { server.middlewares.use((req, res, next) => {
    // A stream the test keeps open: the page's route lets it through and the scenario writes its events.
    if (req.url === '/api/chat/messages/stream' && req.method === 'POST') {
      let data = '';
      req.on('data', chunk => { data += chunk; });
      req.on('end', () => globalThis.__chatEditLive(JSON.parse(data), res));
      return;
    }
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
const TEXT_FAILED = 'Tive um problema para responder agora. Tenta de novo em alguns segundos.';
const PNG = 'iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mP8z8BQDwAEhQGAhKmMIQAAAABJRU5ErkJggg==';
const line = event => JSON.stringify(event) + '\n';
const day = new Date('2026-12-26T12:00:00Z').toISOString();

// Fake server state: accepted user turns are stored, and an edit supersedes the replaced
// message and every later non-proactive one, like the contract in edit-resend-spec.md.
function seedMessages() {
  return [
    { id: 'm1', conversationId: 'c1', role: 'user', content: 'primeira pergunta', createdAt: day, isProactive: false },
    { id: 'a1', conversationId: 'c1', role: 'assistant', content: 'primeira resposta', createdAt: day, isProactive: false },
    { id: 'p1', conversationId: 'c1', role: 'assistant', content: 'Aviso: lembrete de teste', createdAt: day, isProactive: true, proactiveSequence: 1 },
    { id: 'm2', conversationId: 'c1', role: 'user', content: 'segunda pergunta', createdAt: day, isProactive: false },
    { id: 'a2', conversationId: 'c1', role: 'assistant', content: 'segunda resposta', createdAt: day, isProactive: false }
  ];
}

function createState() {
  const state = { messages: seedMessages(), bodies: [], plans: [], held: null, seq: 0 };
  state.accept = body => {
    const id = `u${++state.seq}`;
    // Files of the replaced message move to the new one, as the server does in one transaction.
    const moved = state.messages.find(message => message.id === body.replaceMessageId)?.attachments;
    if (body.replaceMessageId) {
      const index = state.messages.findIndex(message => message.id === body.replaceMessageId);
      state.messages = state.messages.filter((message, i) => i < index || message.isProactive);
    }
    state.messages.push({ id, conversationId: 'c1', role: 'user', content: body.content, createdAt: day, isProactive: false, attachments: moved });
    return id;
  };
  // A live run: the stream stays open until the scenario accepts, writes tokens, finishes or the turn is cancelled.
  state.runs = [];
  state.log = [];
  state.cancelFail = false;
  state.cancelGate = null;
  state.uploadGate = null;
  state.deleted = false;
  state.historyGate = null;
  state.saveInterruptedOnCancel = false;
  state.research = [];
  state.live = (body, res) => {
    const run = { body, res, userMessageId: null, cancelled: false };
    run.accept = () => {
      run.userMessageId = state.accept(body);
      res.writeHead(200, { 'Content-Type': 'application/x-ndjson' });
      res.write(line({ type: 'conversation', turnId: body.turnId, conversationId: 'c1', userMessageId: run.userMessageId }));
    };
    run.token = text => res.write(line({ type: 'token', turnId: body.turnId, content: text }));
    run.finish = () => {
      run.done = true;
      const answerId = `a${++state.seq}`;
      state.messages.push({ id: answerId, conversationId: 'c1', role: 'assistant', content: 'Resposta de teste.', createdAt: day, isProactive: false });
      res.write(line({ type: 'token', turnId: body.turnId, content: 'Resposta de teste.' }));
      res.end(line({ type: 'done', turnId: body.turnId, conversationId: 'c1', assistantMessageId: answerId, conversationTitle: 'Conversa de teste' }));
    };
    state.runs.push(run);
    state.log.push(`stream:${body.replaceMessageId ?? 'new'}`);
  };
  state.cancel = async turnId => {
    state.log.push('cancel');
    const run = state.runs.find(item => item.body.turnId === turnId);
    // The worst case of a cancelled turn: its interrupted answer is saved at once and visible until an edit hides it.
    if (run && state.saveInterruptedOnCancel) state.messages.push({ id: `i${++state.seq}`, conversationId: 'c1', role: 'assistant', content: 'Resposta interrompida salva', createdAt: day, isProactive: false });
    if (state.cancelGate) await state.cancelGate;
    if (state.cancelFail) return false;
    if (run && !run.cancelled && !run.done) {
      run.cancelled = true;
      run.res.end();
    }
    state.log.push('cancelled');
    return true;
  };
  state.answer = (route, body, userMessageId) => {
    const answerId = `a${++state.seq}`;
    state.messages.push({ id: answerId, conversationId: 'c1', role: 'assistant', content: 'Resposta de teste.', createdAt: day, isProactive: false });
    return route.fulfill({ status: 200, contentType: 'application/x-ndjson', body: [
      { type: 'conversation', turnId: body.turnId, conversationId: 'c1', userMessageId },
      { type: 'token', turnId: body.turnId, content: 'Resposta de teste.' },
      { type: 'done', turnId: body.turnId, conversationId: 'c1', assistantMessageId: answerId, conversationTitle: 'Conversa de teste' }
    ].map(line).join('') });
  };
  return state;
}

// Plans describe what the server does with one stream request.
const plans = {
  success: (state, route, body) => state.answer(route, body, state.accept(body)),
  acceptedThenError: (state, route, body) => {
    const userMessageId = state.accept(body);
    return route.fulfill({ status: 200, contentType: 'application/x-ndjson', body: [
      { type: 'conversation', turnId: body.turnId, conversationId: 'c1', userMessageId },
      { type: 'error', turnId: body.turnId, message: TEXT_FAILED }
    ].map(line).join('') });
  },
  http502: (state, route) => route.fulfill({ status: 502, contentType: 'application/json', body: JSON.stringify({ error: TEXT_FAILED }) }),
  // The earlier attempt reached the server: the prompt is saved, then the repeat is refused.
  conflict409Saved: (state, route, body) => {
    state.accept(body);
    return route.fulfill({ status: 409, contentType: 'application/json', body: JSON.stringify({ error: 'Esta mensagem já foi enviada.', code: 'turn_already_used' }) });
  },
  conflict409: (state, route) => route.fulfill({ status: 409, contentType: 'application/json', body: JSON.stringify({ error: 'Esta mensagem já foi enviada.', code: 'turn_already_used' }) }),
  // The commit timed out after the row was saved: the server answers 500 and the prompt is stored anyway.
  http500Saved: (state, route, body) => {
    state.accept(body);
    return route.fulfill({ status: 500, contentType: 'application/json', body: JSON.stringify({ error: TEXT_FAILED, code: 'chat_failed' }) });
  },
  // The edit was committed but its answer was lost; the repeat is refused because the old message is hidden.
  editRefusedSaved: (state, route, body) => {
    state.accept(body);
    return route.fulfill({ status: 400, contentType: 'application/json', body: JSON.stringify({ error: 'Não foi possível editar esta mensagem.', code: 'invalid_message_edit' }) });
  },
  editRefused: (state, route) => route.fulfill({ status: 400, contentType: 'application/json', body: JSON.stringify({ error: 'Não foi possível editar esta mensagem.', code: 'invalid_message_edit' }) }),
  transport: (state, route) => route.abort('failed'),
  hold: (state, route, body) => { state.held = { route, body }; },
  live: (state, route) => route.continue()
};

async function openPage(browser, viewport, mobile, state) {
  const context = await browser.newContext({ viewport, deviceScaleFactor: 2, isMobile: mobile, hasTouch: mobile });
  const page = await context.newPage();
  globalThis.__chatEditLive = (body, res) => state.live(body, res);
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
    if (url.pathname === '/api/chat/conversations') return json({ hasMore: false, items: [{ id: 'c1', title: 'Conversa de teste', createdAt: day, updatedAt: new Date(Date.parse(day) + state.messages.length * 1000).toISOString(), messageCount: state.messages.length }] });
    if (url.pathname === '/api/chat/conversations/primary') return json({ conversationId: 'c1' });
    if (state.deleted && url.pathname === '/api/chat/conversations/c1') return route.fulfill({ status: 404, contentType: 'application/json', body: JSON.stringify({ error: 'not found' }) });
    if (state.historyGate && url.pathname === '/api/chat/conversations/c1') await state.historyGate;
    if (url.pathname === '/api/chat/conversations/c1' && method === 'GET') return json({ id: 'c1', title: 'Conversa de teste', createdAt: day, updatedAt: day, titleSource: null, messages: state.messages });
    if (url.pathname === '/api/chat/proactive-activity') return json([]);
    if (url.pathname === '/api/voice/status') return json({ enabled: false, available: false });
    if (url.pathname === '/api/voice/transcription/status') return json({ enabled: false, configured: false });
    if (url.pathname === '/api/chat/messages/stream' && method === 'POST') {
      const body = JSON.parse(route.request().postData());
      state.bodies.push(body);
      const plan = state.plans.shift() ?? 'success';
      return plans[plan](state, route, body);
    }
    if (url.pathname === '/api/chat/conversations/c2' && method === 'GET') return json({ id: 'c2', title: 'Outra conversa', createdAt: day, updatedAt: day, titleSource: null, messages: [{ id: 'o1', conversationId: 'c2', role: 'user', content: 'mensagem da outra', createdAt: day, isProactive: false }] });
    if (url.pathname === '/api/chat/uploads' && method === 'POST') {
      const upload = JSON.parse(route.request().postData());
      return json({ id: `up-${upload.fileName}`, chunkSize: 1024, sizeBytes: upload.sizeBytes });
    }
    if (url.pathname.startsWith('/api/chat/uploads/') && method === 'PUT' && state.uploadGate) await state.uploadGate;
    if (url.pathname.includes('/attachments/')) return route.fulfill({ status: 200, contentType: 'image/png', body: Buffer.from(PNG, 'base64') });
    if (url.pathname.startsWith('/api/chat/turns/')) {
      if (!await state.cancel(decodeURIComponent(url.pathname.split('/').pop()))) return route.fulfill({ status: 500, contentType: 'application/json', body: JSON.stringify({ error: 'falhou' }) });
      return route.fulfill({ status: 204 });
    }
    if (url.pathname === '/api/chat/research-jobs' && method === 'GET') return json(state.research);
    return route.fulfill({ status: 204 });
  });
  await page.goto(`${origin}/__chat-edit`);
  await page.waitForSelector('textarea[aria-label="Mensagem"]', { timeout: 15000 });
  await page.waitForSelector('.message-row--user', { timeout: 15000 });
  return { context, page };
}

const composer = page => page.locator('textarea[aria-label="Mensagem"]');
const sendButton = page => page.locator('button.send-button');
const userRow = (page, text) => page.locator('.message-row--user').filter({ hasText: text });
const editButtons = page => page.locator('button[aria-label="Editar mensagem"]');
const resendButton = page => page.locator('button[aria-label="Reenviar mensagem"]');
const shot = (page, name) => page.screenshot({ path: join(screenshots, `${name}.png`) });

async function send(page, text) {
  await composer(page).fill(text);
  await sendButton(page).click();
}

async function waitAnswer(page) {
  await page.waitForSelector('.message-row--assistant:has-text("Resposta de teste.")', { timeout: 15000 });
}

async function waitRuns(page, state, count) {
  for (let i = 0; i < 100 && state.runs.length < count; i++) await page.waitForTimeout(50);
  equal(state.runs.length, count, `${count} requests reached the server`);
}

const attach = (page, name) => page.locator('input[type=file]').first().setInputFiles({ name, mimeType: 'text/plain', buffer: Buffer.from(name) });
const openConversation = (page, id) => page.evaluate(id => window.__chatView.value.openConversation(id), id);
const pencil = (page, text) => userRow(page, text).locator('button[aria-label="Editar mensagem"]');

// An answer is running, an older message was edited and sent, and the server holds the stop until release().
async function sendEditWithHeldStop(page, state, target, text, prepare) {
  state.plans = ['live', 'live'];
  await send(page, 'Pergunta em curso');
  await waitRuns(page, state, 1);
  state.runs[0].accept();
  await pencil(page, 'Pergunta em curso').waitFor({ timeout: 15000 });
  await composer(page).fill('rascunho');
  await pencil(page, target).click();
  await composer(page).fill(text);
  await prepare?.();
  let release;
  state.cancelGate = new Promise(resolve => { release = resolve; });
  await sendButton(page).click();
  await page.waitForTimeout(200);
  equal(state.log.at(-1), 'cancel', 'the stop is waiting for the server');
  return release;
}

async function waitError(page) {
  await page.waitForSelector('.composer-error', { timeout: 15000 });
}

// Each scenario gets a fresh page; the plans queue decides what the fake server does per request.
const scenarios = {
  async 'what he was typing survives leaving the app, and is gone once sent'(page, state) {
    await composer(page).fill('Ainda vou terminar este texto');
    await page.waitForTimeout(500);
    await page.reload();
    await composer(page).waitFor();
    equal(await composer(page).inputValue(), 'Ainda vou terminar este texto', 'the draft is back after a restart');
    // An edit shows another text in the bar; the draft kept is still his own.
    await editButtons(page).first().click();
    await page.waitForTimeout(500);
    await page.reload();
    await composer(page).waitFor();
    equal(await composer(page).inputValue(), 'Ainda vou terminar este texto', 'an edit does not replace the draft');
    state.plans = ['success'];
    await send(page, 'Ainda vou terminar este texto');
    await waitAnswer(page);
    await page.reload();
    await composer(page).waitFor();
    equal(await composer(page).inputValue(), '', 'a sent text does not come back');
  },
  async 'failure after acceptance keeps the bubble and offers resend'(page, state, shotName) {
    state.plans = ['acceptedThenError', 'success'];
    await send(page, 'Quero ajuda com a agenda');
    await waitError(page);
    equal(await userRow(page, 'Quero ajuda com a agenda').count(), 1, 'the accepted prompt is not duplicated');
    equal(await composer(page).inputValue(), '', 'the composer is free after the failure');
    ok(await resendButton(page).first().isVisible(), 'the failed bubble offers Reenviar');
    if (shotName) await shot(page, `failed-${shotName}`);
    await resendButton(page).first().click();
    await waitAnswer(page);
    equal(state.bodies[1].replaceMessageId, 'u1', 'resend replaces the accepted message');
    ok(state.bodies[1].turnId !== state.bodies[0].turnId, 'resend after acceptance uses a new turn');
    equal(await userRow(page, 'Quero ajuda com a agenda').count(), 1, 'resend leaves one prompt in the list');
  },

  async 'failure before acceptance returns the prompt and uses a new turn'(page, state) {
    state.plans = ['http502', 'success'];
    await send(page, 'Pergunta recusada');
    await waitError(page);
    equal(await userRow(page, 'Pergunta recusada').count(), 0, 'a refused prompt is not kept in the list');
    equal(await composer(page).inputValue(), 'Pergunta recusada', 'the prompt goes back to the composer');
    await sendButton(page).click();
    await waitAnswer(page);
    ok(state.bodies[1].turnId !== state.bodies[0].turnId, 'a server answer ends the old turn ID');
    equal(await userRow(page, 'Pergunta recusada').count(), 1, 'the retry adds one prompt');
  },

  async 'transport failure reuses the same turn ID'(page, state) {
    state.plans = ['transport', 'success'];
    await send(page, 'Sem rede');
    await waitError(page);
    equal(await composer(page).inputValue(), 'Sem rede', 'the prompt goes back to the composer');
    await sendButton(page).click();
    await waitAnswer(page);
    equal(state.bodies[1].turnId, state.bodies[0].turnId, 'an unknown outcome keeps the turn ID');
  },

  async 'a 409 ends the turn ID and restores the prompt'(page, state) {
    state.plans = ['conflict409', 'success'];
    await send(page, 'Turno repetido');
    await waitError(page);
    equal(await composer(page).inputValue(), 'Turno repetido', 'the prompt goes back to the composer');
    await sendButton(page).click();
    await waitAnswer(page);
    ok(state.bodies[1].turnId !== state.bodies[0].turnId, 'a 409 forces a new turn ID');
  },

  async 'a 409 for a saved prompt shows it once instead of sending it again'(page, state) {
    state.plans = ['conflict409Saved'];
    await send(page, 'Turno salvo');
    await page.waitForSelector('.message-row--user:has-text("Turno salvo")', { timeout: 15000 });
    await page.waitForTimeout(4000);
    equal(await userRow(page, 'Turno salvo').count(), 1, 'the saved prompt appears once after the reload');
    equal(await page.locator('.composer-error').count(), 0, 'no error is shown for a prompt the server already has');
    equal(await composer(page).inputValue(), '', 'the composer stays free');
    equal(state.bodies.length, 1, 'the prompt is not sent twice');
  },

  async 'a 500 for a prompt the server saved shows it once and sends nothing again'(page, state) {
    state.plans = ['http500Saved'];
    await send(page, 'Salvo apesar do erro');
    await page.waitForSelector('.message-row--user:has-text("Salvo apesar do erro")', { timeout: 15000 });
    await page.waitForTimeout(3000);
    equal(await userRow(page, 'Salvo apesar do erro').count(), 1, 'the saved prompt appears once');
    equal(await composer(page).inputValue(), '', 'the composer does not get the text back');
    equal(await page.locator('.composer-error').count(), 0, 'no error for a prompt the server has');
    equal(state.bodies.length, 1, 'nothing is sent twice');
  },

  async 'an edit the server committed leaves no stuck edit when the repeat is refused'(page, state) {
    state.plans = ['editRefusedSaved'];
    await userRow(page, 'segunda pergunta').locator('button[aria-label="Editar mensagem"]').click();
    await composer(page).fill('segunda corrigida');
    await sendButton(page).click();
    await page.waitForSelector('.message-row--user:has-text("segunda corrigida")', { timeout: 15000 });
    await page.waitForTimeout(3000);
    equal(await userRow(page, 'segunda corrigida').count(), 1, 'the edited prompt is shown once');
    equal(await page.locator('.composer-edit').count(), 0, 'the edit is closed');
    equal(await composer(page).inputValue(), '', 'the typed text is not left behind');
    await send(page, 'seguinte');
    await waitAnswer(page);
    equal(state.bodies[1].replaceMessageId, undefined, 'the next message is a normal one, not another edit');
  },

  async 'an edit of a message that no longer exists closes the edit and keeps the text as a draft'(page, state) {
    state.plans = ['editRefused'];
    await userRow(page, 'segunda pergunta').locator('button[aria-label="Editar mensagem"]').click();
    await composer(page).fill('texto digitado com cuidado');
    state.messages = state.messages.filter(message => message.id !== 'm2' && message.id !== 'a2');
    await sendButton(page).click();
    await waitError(page);
    await page.waitForTimeout(2500);
    equal(await page.locator('.composer-edit').count(), 0, 'the edit is closed');
    equal(await composer(page).inputValue(), 'texto digitado com cuidado', 'the typed text stays as a normal draft');
    equal(await userRow(page, 'segunda pergunta').count(), 0, 'the vanished message is gone from the list');
    await sendButton(page).click();
    await waitAnswer(page);
    equal(state.bodies[1].replaceMessageId, undefined, 'the draft goes out as a new message');
  },

  async 'resend sends only what belongs to the failed message'(page, state) {
    state.plans = ['acceptedThenError', 'success'];
    await send(page, 'Mensagem que falhou');
    await waitError(page);
    await page.locator('input[type=file]').first().setInputFiles({ name: 'proxima.png', mimeType: 'image/png', buffer: Buffer.from(PNG, 'base64') });
    await page.waitForSelector('.attachment-preview', { timeout: 15000 });
    await composer(page).fill('rascunho da próxima');
    await resendButton(page).first().click();
    await waitAnswer(page);
    equal(state.bodies[1].content, 'Mensagem que falhou', 'the resend carries the failed text');
    equal(state.bodies[1].attachmentUploadIds, undefined, 'the file waiting in the composer does not go with it');
    equal(state.bodies[1].replyToMessageId, undefined, 'no reply target goes with it');
    equal(await composer(page).inputValue(), 'rascunho da próxima', 'the typed text is still in the composer');
    equal(await page.locator('.attachment-preview').count(), 1, 'the composer file is still attached');
  },

  async 'a refused resend keeps replacing instead of duplicating'(page, state) {
    state.plans = ['acceptedThenError', 'http502', 'success'];
    await send(page, 'Reenvio recusado');
    await waitError(page);
    await resendButton(page).first().click();
    await page.waitForFunction(() => document.querySelector('.composer-edit'), null, { timeout: 15000 });
    equal(await userRow(page, 'Reenvio recusado').count(), 1, 'the original bubble stays');
    equal(await composer(page).inputValue(), 'Reenvio recusado', 'the text waits in the composer as an edit');
    await sendButton(page).click();
    await waitAnswer(page);
    equal(state.bodies[2].replaceMessageId, 'u1', 'the next try still replaces the same message');
    equal(await userRow(page, 'Reenvio recusado').count(), 1, 'the list has one copy');
  },

  async 'an edited message keeps its image and document before and after the answer'(page, state, shotName) {
    state.messages[0].attachments = [
      { id: 'f1', fileName: 'foto.png', contentType: 'image/png', sizeBytes: 70, isImage: true },
      { id: 'f2', fileName: 'nota.pdf', contentType: 'application/pdf', sizeBytes: 900, isImage: false }
    ];
    await page.reload();
    await page.waitForSelector('.message-row--user', { timeout: 15000 });
    state.plans = ['hold'];
    await userRow(page, 'primeira pergunta').locator('button[aria-label="Editar mensagem"]').click();
    ok((await page.locator('.composer-edit').innerText()).includes('Os anexos continuam nesta mensagem.'), 'the edit line says the files stay');
    await composer(page).fill('primeira pergunta corrigida');
    await sendButton(page).click();
    const row = userRow(page, 'primeira pergunta corrigida');
    await row.waitFor({ timeout: 15000 });
    equal(await row.locator('.image-gallery-tile').count(), 1, 'the image stays in the bubble while the turn runs');
    equal(await row.locator('.attachment-chip').count(), 1, 'the document chip stays in the bubble while the turn runs');
    await page.waitForFunction(() => [...document.querySelectorAll('.message-row--user img.attachment-image')].some(img => img.complete && img.naturalWidth > 0), null, { timeout: 5000 });
    equal(await row.locator('img.attachment-image').count(), 1, 'the kept image shows its known preview, not an empty tile, before the server answers');
    if (shotName) await shot(page, `edit-files-${shotName}`);
    const { route, body } = state.held;
    equal(body.replaceMessageId, 'm1', 'the edit names the replaced message');
    await state.answer(route, body, state.accept(body));
    await waitAnswer(page);
    await page.waitForTimeout(500);
    equal(await row.locator('.image-gallery-tile').count(), 1, 'the image is still there after the server copy arrives');
    equal(await row.locator('.attachment-chip').count(), 1, 'the document is still there after the server copy arrives');
  },

  async 'edit in the middle keeps the notice and supersedes later prompts'(page, state, shotName) {
    state.plans = ['success'];
    await composer(page).fill('rascunho');
    await userRow(page, 'primeira pergunta').locator('button[aria-label="Editar mensagem"]').click();
    equal(await composer(page).inputValue(), 'primeira pergunta', 'pencil puts the text in the composer');
    const notice = page.locator('.composer-edit');
    ok(await notice.isVisible(), 'the edit line is shown');
    ok((await notice.innerText()).includes('As mensagens seguintes saem da conversa.'), 'the edit line warns about the later messages');
    if (shotName) await shot(page, `edit-${shotName}`);
    equal(await userRow(page, 'segunda pergunta').locator('button[aria-label="Reenviar mensagem"]').count(), 0, 'no resend while an answer follows');
    await page.locator('button[aria-label="Cancelar edição"]').click();
    equal(await composer(page).inputValue(), 'rascunho', 'cancel restores the draft');
    equal(await notice.count(), 0, 'cancel closes the edit line');
    await userRow(page, 'primeira pergunta').locator('button[aria-label="Editar mensagem"]').click();
    await composer(page).fill('primeira pergunta corrigida');
    await sendButton(page).click();
    await waitAnswer(page);
    equal(state.bodies[0].replaceMessageId, 'm1', 'the edit names the replaced message');
    equal(state.bodies[0].content, 'primeira pergunta corrigida', 'the edited text is sent');
    equal(await userRow(page, 'segunda pergunta').count(), 0, 'later prompts leave the conversation');
    ok(await page.locator('.message-row').filter({ hasText: 'Aviso: lembrete de teste' }).count() === 1, 'the proactive notice stays');
    equal(await composer(page).inputValue(), 'rascunho', 'the draft from before the edit comes back');
  },

  async 'the same message can be edited three times in a row'(page, state) {
    state.plans = ['success', 'success', 'success'];
    let text = 'primeira pergunta';
    for (let round = 1; round <= 3; round++) {
      await userRow(page, text).locator('button[aria-label="Editar mensagem"]').click();
      text = `primeira pergunta v${round}`;
      await composer(page).fill(text);
      await sendButton(page).click();
      await waitAnswer(page);
      equal(await userRow(page, text).count(), 1, `edit ${round} shows the new text`);
    }
    equal(state.bodies.length, 3, 'three edits were sent');
    ok(state.bodies.every(body => body.replaceMessageId), 'every edit names the message it replaces');
  },
  async 'a refused edit restores the list and keeps the edit open without the old draft'(page, state) {
    state.plans = ['http502', 'success'];
    await composer(page).fill('rascunho');
    await userRow(page, 'primeira pergunta').locator('button[aria-label="Editar mensagem"]').click();
    await composer(page).fill('primeira pergunta corrigida');
    await sendButton(page).click();
    await waitError(page);
    equal(await userRow(page, 'segunda pergunta').count(), 1, 'the previous list comes back');
    equal(await composer(page).inputValue(), 'primeira pergunta corrigida', 'the edited text is kept alone in the composer');
    ok(await page.locator('.composer-edit').isVisible(), 'the edit stays open');
    await sendButton(page).click();
    await waitAnswer(page);
    equal(state.bodies[1].content, 'primeira pergunta corrigida', 'the retry sends only the edited text');
    equal(state.bodies[1].replaceMessageId, 'm1', 'the retry still replaces the same message');
  },

  async 'Escape cancels the edit'(page) {
    await composer(page).fill('rascunho');
    await userRow(page, 'segunda pergunta').locator('button[aria-label="Editar mensagem"]').click();
    await composer(page).press('Escape');
    equal(await composer(page).inputValue(), 'rascunho', 'Escape restores the draft');
    equal(await page.locator('.composer-edit').count(), 0, 'Escape closes the edit line');
  },

  async 'keyboard activates the pencil'(page) {
    await composer(page).fill('');
    await editButtons(page).nth(1).focus();
    await page.keyboard.press('Enter');
    equal(await composer(page).inputValue(), 'segunda pergunta', 'Enter on the focused pencil starts the edit');
  },

  async 'the pencil stays while she thinks and answers, from the moment the server knows the message'(page, state, shotName) {
    state.plans = ['live'];
    await send(page, 'Pergunta em curso');
    await page.waitForSelector('.message-row--user:has-text("Pergunta em curso")', { timeout: 15000 });
    await page.waitForFunction(() => globalThis.document, null);
    while (!state.runs.length) await page.waitForTimeout(50);
    const run = state.runs[0];
    equal(await editButtons(page).count(), 2, 'the older messages have the pencil while she thinks');
    equal(await userRow(page, 'Pergunta em curso').locator('button[aria-label="Editar mensagem"]').count(), 0, 'no pencil on a message the server does not know yet');
    run.accept();
    await userRow(page, 'Pergunta em curso').locator('button[aria-label="Editar mensagem"]').waitFor({ timeout: 15000 });
    equal(await resendButton(page).count(), 0, 'no resend while the answer runs');
    equal(await sendButton(page).getAttribute('aria-label'), 'Interromper geração', 'the round button stops');
    if (shotName) await shot(page, `pencil-thinking-${shotName}`);
    run.token('Começo da resposta');
    await page.waitForSelector('.message-row--assistant:has-text("Começo da resposta")', { timeout: 15000 });
    equal(await editButtons(page).count(), 3, 'the pencils stay while she answers');
    run.finish();
    await waitAnswer(page);
    equal(await editButtons(page).count(), 3, 'and after she finishes');
  },

  async 'editing while she answers stops that answer, then sends the edit once and replaces'(page, state, shotName) {
    state.plans = ['live', 'live'];
    state.saveInterruptedOnCancel = true;
    await send(page, 'Pergunta em curso');
    while (!state.runs.length) await page.waitForTimeout(50);
    state.runs[0].accept();
    state.runs[0].token('Parte da resposta');
    await page.waitForSelector('.message-row--assistant:has-text("Parte da resposta")', { timeout: 15000 });
    await userRow(page, 'primeira pergunta').locator('button[aria-label="Editar mensagem"]').click();
    equal(await composer(page).inputValue(), 'primeira pergunta', 'the pencil puts the text in the composer');
    const notice = await page.locator('.composer-edit').innerText();
    ok(notice.includes('Enviar interrompe a resposta.'), 'the notice says that sending stops the answer');
    equal(await sendButton(page).getAttribute('aria-label'), 'Enviar mensagem', 'the round button is send, not stop');
    equal(state.log.includes('cancel'), false, 'nothing is stopped by opening the edit');
    await composer(page).fill('primeira pergunta corrigida');
    if (shotName) await shot(page, `editing-answering-${shotName}`);
    let release;
    state.cancelGate = new Promise(resolve => { release = resolve; });
    await sendButton(page).click();
    await sendButton(page).click({ timeout: 1000 }).catch(() => undefined);
    await page.waitForTimeout(400);
    equal(state.runs.length, 1, 'the edit waits for the cancel to finish');
    release();
    while (state.runs.length < 2) await page.waitForTimeout(50);
    await page.waitForTimeout(300);
    equal(state.runs.length, 2, 'a double tap sends once');
    equal(state.log.filter(entry => entry === 'cancel').length, 1, 'the old turn is cancelled once');
    equal(state.log.join(','), 'stream:new,cancel,cancelled,stream:m1', 'the stop finished before the edit went out');
    equal(state.runs[1].body.replaceMessageId, 'm1', 'the edit replaces the chosen message');
    equal(state.runs[1].body.content, 'primeira pergunta corrigida', 'the edit text is sent');
    ok(state.runs[1].body.turnId !== state.runs[0].body.turnId, 'the edit is a new turn');
    equal(await page.locator('.message-row').filter({ hasText: 'Parte da resposta' }).count(), 0, 'the interrupted answer is gone');
    equal(await userRow(page, 'Pergunta em curso').count(), 0, 'the old turn message left the screen');
    equal(await userRow(page, 'segunda pergunta').count(), 0, 'everything after the edited message left');
    state.runs[1].accept();
    state.runs[1].finish();
    await waitAnswer(page);
    if (shotName) await shot(page, `after-sending-${shotName}`);
    await page.reload();
    await page.waitForSelector('.message-row--user', { timeout: 15000 });
    equal(await userRow(page, 'primeira pergunta corrigida').count(), 1, 'one own message after the reload');
    equal(await page.locator('.message-row--assistant:has-text("Resposta de teste.")').count(), 1, 'one answer after the reload');
    equal(await page.locator('.message-row--assistant:has-text("interrompida")').count(), 0, 'no orphan answer after the reload');
  },

  async 'the answer ending while editing makes it a normal edit'(page, state) {
    state.plans = ['live'];
    await send(page, 'Pergunta em curso');
    while (!state.runs.length) await page.waitForTimeout(50);
    state.runs[0].accept();
    state.runs[0].token('Parte');
    await userRow(page, 'Pergunta em curso').locator('button[aria-label="Editar mensagem"]').waitFor({ timeout: 15000 });
    await userRow(page, 'primeira pergunta').locator('button[aria-label="Editar mensagem"]').click();
    state.runs[0].finish();
    await waitAnswer(page);
    ok(!(await page.locator('.composer-edit').innerText()).includes('interrompe'), 'the notice no longer mentions stopping');
    equal(await composer(page).inputValue(), 'primeira pergunta', 'the text stays');
    state.plans = ['success'];
    await sendButton(page).click();
    await page.waitForFunction(() => document.querySelectorAll('.message-row--assistant').length > 0 && !document.querySelector('.message-row--user')?.textContent.includes('segunda'), null, { timeout: 15000 });
    equal(state.runs[0].cancelled, false, 'nothing was cancelled');
    equal(state.bodies.at(-1).replaceMessageId, 'm1', 'a plain edit went out');
  },

  async 'cancelling the edit while she answers changes nothing and brings the draft back'(page, state) {
    state.plans = ['live'];
    await send(page, 'Pergunta em curso');
    while (!state.runs.length) await page.waitForTimeout(50);
    state.runs[0].accept();
    await userRow(page, 'Pergunta em curso').locator('button[aria-label="Editar mensagem"]').waitFor({ timeout: 15000 });
    await composer(page).fill('rascunho');
    await userRow(page, 'primeira pergunta').locator('button[aria-label="Editar mensagem"]').click();
    await page.locator('button[aria-label="Cancelar edição"]').click();
    equal(await composer(page).inputValue(), 'rascunho', 'the draft is back');
    equal(await sendButton(page).getAttribute('aria-label'), 'Interromper geração', 'the answer still runs');
    equal(state.log.includes('cancel'), false, 'nothing was cancelled');
    state.runs[0].finish();
    await waitAnswer(page);
    equal(await userRow(page, 'segunda pergunta').count(), 1, 'nothing left the screen');
  },

  async 'the round button turns from stop to send and back while editing'(page, state) {
    state.plans = ['live'];
    await send(page, 'Pergunta em curso');
    while (!state.runs.length) await page.waitForTimeout(50);
    state.runs[0].accept();
    await userRow(page, 'Pergunta em curso').locator('button[aria-label="Editar mensagem"]').waitFor({ timeout: 15000 });
    equal(await sendButton(page).getAttribute('aria-label'), 'Interromper geração', 'stop before editing');
    await userRow(page, 'primeira pergunta').locator('button[aria-label="Editar mensagem"]').click();
    equal(await sendButton(page).getAttribute('aria-label'), 'Enviar mensagem', 'send while editing');
    await composer(page).fill('');
    equal(await sendButton(page).getAttribute('aria-label'), 'Interromper geração', 'stop again with nothing to send');
    await composer(page).fill('texto novo');
    equal(await sendButton(page).getAttribute('aria-label'), 'Enviar mensagem', 'send again');
    if (page.viewportSize().width >= 1000) {
      state.plans = ['live'];
      await composer(page).press('Enter');
      while (state.runs.length < 2) await page.waitForTimeout(50);
      equal(state.runs[1].body.replaceMessageId, 'm1', 'Enter on the desktop sends the edit');
      equal(state.log.slice(0, 3).join(','), 'stream:new,cancel,cancelled', 'and stops the answer first');
    } else {
      await page.locator('button[aria-label="Cancelar edição"]').click();
      equal(await sendButton(page).getAttribute('aria-label'), 'Interromper geração', 'stop after cancelling the edit');
    }
  },

  async 'a cancel that fails keeps the text as an edit and nothing is lost'(page, state) {
    state.plans = ['live', 'live'];
    await send(page, 'Pergunta em curso');
    while (!state.runs.length) await page.waitForTimeout(50);
    state.runs[0].accept();
    await userRow(page, 'Pergunta em curso').locator('button[aria-label="Editar mensagem"]').waitFor({ timeout: 15000 });
    await userRow(page, 'primeira pergunta').locator('button[aria-label="Editar mensagem"]').click();
    await composer(page).fill('primeira pergunta corrigida');
    state.cancelFail = true;
    await sendButton(page).click();
    await waitError(page);
    equal(state.runs.length, 1, 'no edit went out');
    equal(await composer(page).inputValue(), 'primeira pergunta corrigida', 'the text is back in the composer');
    ok(await page.locator('.composer-edit').isVisible(), 'as an edit');
    state.cancelFail = false;
    await sendButton(page).click();
    while (state.runs.length < 2) await page.waitForTimeout(50);
    equal(state.runs[1].body.replaceMessageId, 'm1', 'the next try replaces the same message');
  },

  async 'X and Escape do nothing while the stop runs, and the draft comes back'(page, state) {
    const release = await sendEditWithHeldStop(page, state, 'segunda pergunta', 'segunda corrigida');
    await page.locator('button[aria-label="Cancelar edição"]').click({ force: true });
    await composer(page).press('Escape');
    release();
    await waitRuns(page, state, 2);
    equal(state.runs[1].body.replaceMessageId, 'm2', 'the edit still replaces its message');
    equal(state.runs[1].body.content, 'segunda corrigida', 'with the text that was sent');
    await page.waitForTimeout(300);
    equal(await composer(page).inputValue(), 'rascunho', 'the draft is back');
    equal(await page.locator('.composer-edit').count(), 0, 'the edit is closed');
    equal(await userRow(page, 'segunda').count(), 1, 'only the corrected message is on screen');
  },

  async 'the other pencils do nothing while the stop runs'(page, state) {
    const release = await sendEditWithHeldStop(page, state, 'segunda pergunta', 'segunda corrigida');
    await pencil(page, 'primeira pergunta').click({ force: true });
    release();
    await waitRuns(page, state, 2);
    equal(state.runs[1].body.replaceMessageId, 'm2', 'the edit replaces the message it was opened on');
    equal(state.runs[1].body.content, 'segunda corrigida', 'with its own text');
    equal(await userRow(page, 'primeira pergunta').count(), 1, 'the other message stays');
  },

  async 'the text stays visible during the stop, and a stop that hangs ends in 8 seconds as an edit'(page, state) {
    const release = await sendEditWithHeldStop(page, state, 'primeira pergunta', 'primeira corrigida', () => attach(page, 'nota.txt'));
    const started = Date.now();
    equal(await composer(page).inputValue(), 'primeira corrigida', 'the text is visible while stopping');
    equal(await page.locator('.attachment-preview').count(), 1, 'and so is its file');
    equal(await composer(page).evaluate(field => field.readOnly), true, 'the text is locked');
    await waitError(page);
    const waited = Date.now() - started;
    ok(waited > 6000 && waited < 10000, `the error came after about 8 seconds (${waited} ms)`);
    equal(state.runs.length, 1, 'no edit went out');
    equal(await composer(page).inputValue(), 'primeira corrigida', 'the text is still in the bar');
    equal(await composer(page).evaluate(field => field.readOnly), false, 'and can be changed');
    ok(await page.locator('.composer-edit').isVisible(), 'as an edit');
    release();
    await sendButton(page).click();
    await waitRuns(page, state, 2);
    equal(state.runs[1].body.replaceMessageId, 'm1', 'the next try replaces the same message');
    equal(state.runs[1].body.attachmentUploadIds?.join(), 'up-nota.txt', 'with its file');
    equal(await composer(page).inputValue(), 'rascunho', 'and the draft comes back');
  },

  async 'switching conversations during the stop sends the edit and mixes no files'(page, state) {
    const release = await sendEditWithHeldStop(page, state, 'primeira pergunta', 'primeira corrigida', () => attach(page, 'da-edicao.txt'));
    await attach(page, 'para-depois.txt');
    await openConversation(page, 'c2');
    await userRow(page, 'mensagem da outra').waitFor({ timeout: 15000 });
    await composer(page).fill('texto da outra');
    await attach(page, 'da-outra.txt');
    release();
    await waitRuns(page, state, 2);
    const { body } = state.runs[1];
    equal(body.conversationId, 'c1', 'the edit goes to its own conversation');
    equal(body.replaceMessageId, 'm1', 'and replaces its message');
    equal(body.attachmentUploadIds?.join(), 'up-da-edicao.txt', 'with only its own file');
    equal(await composer(page).inputValue(), 'texto da outra', 'the other conversation keeps its text');
    equal(await page.locator('.attachment-preview').count(), 1, 'and only its file');
    ok((await page.locator('.attachment-preview').innerText()).includes('da-outra'), 'which is the right one');
    equal(await page.locator('.message-row--user').count(), 1, 'no message of the first conversation shows up here');
    await openConversation(page, 'c1');
    await userRow(page, 'primeira corrigida').waitFor({ timeout: 15000 });
    equal(await composer(page).inputValue(), 'rascunho', 'the first conversation has its draft back');
    equal(await page.locator('.attachment-preview').count(), 1, 'and the file that arrived during the stop');
    ok((await page.locator('.attachment-preview').innerText()).includes('para-depois'), 'waiting for the next message');
  },

  async 'a file that arrives during a stop that fails stays out of the edit'(page, state) {
    const release = await sendEditWithHeldStop(page, state, 'primeira pergunta', 'primeira corrigida', () => attach(page, 'da-edicao.txt'));
    await attach(page, 'para-depois.txt');
    state.cancelFail = true;
    release();
    await waitError(page);
    equal(await page.locator('.attachment-preview').count(), 1, 'the edit keeps only its own file');
    ok((await page.locator('.attachment-preview').innerText()).includes('da-edicao'), 'which is the right one');
    state.plans = ['http502', 'live'];
    await sendButton(page).click();
    await waitError(page);
    await page.waitForFunction(() => document.querySelector('.composer-edit'), null, { timeout: 15000 });
    equal(await page.locator('.attachment-preview').count(), 1, 'a refused edit does not take the other file either');
    await sendButton(page).click();
    await waitRuns(page, state, 2);
    equal(state.runs[1].body.attachmentUploadIds?.join(), 'up-da-edicao.txt', 'the edit goes with its own file');
    ok((await page.locator('.attachment-preview').innerText()).includes('para-depois'), 'and the other file waits in the bar');
    equal(await composer(page).inputValue(), 'rascunho', 'with the draft');
  },

  async 'a conversation deleted elsewhere during the stop keeps the edit text and files'(page, state) {
    const release = await sendEditWithHeldStop(page, state, 'primeira pergunta', 'primeira corrigida', () => attach(page, 'da-edicao.txt'));
    state.deleted = true;
    await page.evaluate(() => window.__chatView.value.conversationChanged('c1'));
    await page.waitForFunction(() => !document.querySelector('.message-row'), null, { timeout: 15000 });
    release();
    await page.waitForTimeout(500);
    equal(await composer(page).inputValue(), 'primeira corrigida\nrascunho', 'the edit text and the draft are recovered');
    equal(await page.locator('.attachment-preview').count(), 1, 'with its file');
    equal(state.runs.length, 1, 'nothing goes to the deleted conversation');
  },

  async 'a send that fails while another edit is open waits with the draft'(page, state) {
    state.plans = ['hold', 'live'];
    await attach(page, 'novo.txt');
    await send(page, 'Mensagem nova');
    for (let i = 0; i < 100 && !state.held; i++) await page.waitForTimeout(50);
    await pencil(page, 'primeira pergunta').click();
    await composer(page).fill('primeira corrigida');
    await plans.http502(state, state.held.route);
    await waitError(page);
    equal(await composer(page).inputValue(), 'primeira corrigida', 'the open edit keeps its own text');
    equal(await page.locator('.attachment-preview').count(), 0, 'and takes no file');
    await page.locator('button[aria-label="Cancelar edição"]').click();
    equal(await composer(page).inputValue(), 'Mensagem nova', 'the failed message is back after closing the edit');
    equal(await page.locator('.attachment-preview').count(), 1, 'with its file');
    await pencil(page, 'primeira pergunta').click();
    await page.locator('button[aria-label="Cancelar edição"]').click();
    await sendButton(page).click();
    await waitRuns(page, state, 1);
    equal(state.runs[0].body.content, 'Mensagem nova', 'and can be sent again');
    equal(state.runs[0].body.replaceMessageId, undefined, 'as a new message');
  },

  async 'an edit that fails while another edit is open does not swap them'(page, state) {
    state.plans = ['hold', 'live'];
    await pencil(page, 'segunda pergunta').click();
    await composer(page).fill('segunda corrigida');
    await sendButton(page).click();
    for (let i = 0; i < 100 && !state.held; i++) await page.waitForTimeout(50);
    await pencil(page, 'primeira pergunta').click();
    await composer(page).fill('primeira corrigida');
    await plans.http502(state, state.held.route);
    await waitError(page);
    equal(await composer(page).inputValue(), 'primeira corrigida', 'the open edit keeps its text');
    equal(await userRow(page, 'segunda pergunta').count(), 1, 'the message whose edit failed is back');
    await sendButton(page).click();
    await waitRuns(page, state, 1);
    equal(state.runs[0].body.replaceMessageId, 'm1', 'the open edit replaces its own message');
    equal(state.runs[0].body.content, 'primeira corrigida', 'with its own text');
    equal(await composer(page).inputValue(), 'segunda corrigida', 'the text that failed waits in the bar');
  },

  async 'an edit that failed does not come back over a newer one'(page, state) {
    state.plans = ['http502', 'live'];
    let release;
    await pencil(page, 'segunda pergunta').click();
    await composer(page).fill('segunda corrigida');
    state.historyGate = new Promise(resolve => { release = resolve; });
    await sendButton(page).click();
    await page.waitForTimeout(300);
    await pencil(page, 'primeira pergunta').click();
    await composer(page).fill('primeira corrigida');
    await sendButton(page).click();
    await waitRuns(page, state, 1);
    release();
    await page.waitForTimeout(500);
    state.runs[0].accept();
    await page.waitForTimeout(300);
    equal(await userRow(page, 'primeira corrigida').count(), 1, 'the newer edit stays on screen');
    equal(await page.locator('.message-row--user').count(), 1, 'and no replaced message returns');
    equal(await page.locator('.composer-edit').count(), 0, 'the failed edit does not reopen');
    equal(await composer(page).inputValue(), 'segunda corrigida', 'its text waits in the bar');
  },

  async 'stopping an edit whose file is still uploading keeps it as an edit'(page, state) {
    state.plans = ['live'];
    let release;
    state.uploadGate = new Promise(resolve => { release = resolve; });
    await composer(page).fill('rascunho');
    await pencil(page, 'primeira pergunta').click();
    await composer(page).fill('primeira corrigida');
    await attach(page, 'da-edicao.txt');
    await sendButton(page).click();
    await userRow(page, 'primeira corrigida').waitFor({ timeout: 15000 });
    await page.waitForTimeout(800);
    await sendButton(page).click();
    await page.locator('.composer-edit').waitFor({ timeout: 15000 });
    equal(await userRow(page, 'primeira pergunta').count(), 1, 'the original message is back');
    equal(await userRow(page, 'segunda pergunta').count(), 1, 'and so is what follows it');
    equal(await composer(page).inputValue(), 'primeira corrigida', 'the text is back as an edit');
    release();
    await sendButton(page).click();
    await waitRuns(page, state, 1);
    equal(state.runs[0].body.replaceMessageId, 'm1', 'sending again replaces instead of duplicating');
    equal(state.runs[0].body.attachmentUploadIds?.join(), 'up-da-edicao.txt', 'with its file');
    equal(await composer(page).inputValue(), 'rascunho', 'and the draft comes back');
  },

  async 'files already in the bar wait with the draft while an edit is open'(page, state) {
    state.plans = ['live'];
    await composer(page).fill('rascunho');
    await attach(page, 'do-rascunho.txt');
    await page.locator('.attachment-preview').waitFor({ timeout: 15000 });
    await pencil(page, 'segunda pergunta').click();
    equal(await page.locator('.attachment-preview').count(), 0, 'the edit starts without the draft file');
    await pencil(page, 'primeira pergunta').click();
    equal(await composer(page).inputValue(), 'primeira pergunta', 'another pencil opens its own message');
    await page.locator('button[aria-label="Cancelar edição"]').click();
    equal(await composer(page).inputValue(), 'rascunho', 'cancelling brings the draft back');
    equal(await page.locator('.attachment-preview').count(), 1, 'with its file, once');
    await pencil(page, 'primeira pergunta').click();
    await composer(page).fill('primeira corrigida');
    await sendButton(page).click();
    await waitRuns(page, state, 1);
    equal(state.runs[0].body.attachmentUploadIds, undefined, 'the edit does not take the draft file');
    equal(await page.locator('.attachment-preview').count(), 1, 'which still waits in the bar');
  },

  async 'the reply target of the draft does not go with an edit'(page, state) {
    state.plans = ['success', 'success'];
    await page.evaluate(() => window.__chatView.value.openConversation('c1', 'p1'));
    await page.waitForTimeout(500);
    await composer(page).fill('sim');
    await pencil(page, 'segunda pergunta').click();
    await composer(page).fill('segunda corrigida');
    await sendButton(page).click();
    await waitAnswer(page);
    equal(state.bodies[0].replyToMessageId, undefined, 'the edit is not a reply to the notice');
    equal(await composer(page).inputValue(), 'sim', 'the draft is back');
    await sendButton(page).click();
    for (let i = 0; i < 100 && state.bodies.length < 2; i++) await page.waitForTimeout(50);
    equal(state.bodies[1].replyToMessageId, 'p1', 'and still answers the notice');
  },

  async 'stopping an upload while an edit is open keeps the stopped text out of the edit'(page, state) {
    let release;
    state.uploadGate = new Promise(resolve => { release = resolve; });
    await attach(page, 'do-turno.txt');
    await send(page, 'Pergunta com arquivo');
    await userRow(page, 'Pergunta com arquivo').waitFor({ timeout: 15000 });
    await pencil(page, 'primeira pergunta').click();
    await composer(page).fill('');
    await sendButton(page).click();
    await userRow(page, 'Pergunta com arquivo').waitFor({ state: 'detached', timeout: 15000 });
    release();
    equal(await composer(page).inputValue(), '', 'the edit stays as it was');
    equal(await page.locator('.attachment-preview').count(), 0, 'without the stopped file');
    await page.locator('button[aria-label="Cancelar edição"]').click();
    equal(await composer(page).inputValue(), 'Pergunta com arquivo', 'the stopped text is back after closing the edit');
    equal(await page.locator('.attachment-preview').count(), 1, 'with its file');
  },

  async 'a turn still uploading gives its text and files back without mixing them with the edit'(page, state) {
    state.plans = ['live'];
    let release;
    state.uploadGate = new Promise(resolve => { release = resolve; });
    await attach(page, 'do-turno.txt');
    await send(page, 'Pergunta com arquivo');
    await userRow(page, 'Pergunta com arquivo').waitFor({ timeout: 15000 });
    await pencil(page, 'primeira pergunta').click();
    await composer(page).fill('primeira corrigida');
    await sendButton(page).click();
    await waitRuns(page, state, 1);
    release();
    equal(state.runs[0].body.replaceMessageId, 'm1', 'the edit goes out');
    equal(state.runs[0].body.attachmentUploadIds, undefined, 'without the file of the stopped turn');
    equal(await composer(page).inputValue(), 'Pergunta com arquivo', 'the stopped text is back in the bar');
    equal(await page.locator('.attachment-preview').count(), 1, 'with its file');
  },

  async 'a push between the stop and the edit brings no row back'(page, state) {
    state.plans = ['live', 'live'];
    state.saveInterruptedOnCancel = true;
    await send(page, 'Pergunta em curso');
    while (!state.runs.length) await page.waitForTimeout(50);
    state.runs[0].accept();
    state.runs[0].token('Parte');
    await userRow(page, 'Pergunta em curso').locator('button[aria-label="Editar mensagem"]').waitFor({ timeout: 15000 });
    await userRow(page, 'primeira pergunta').locator('button[aria-label="Editar mensagem"]').click();
    await composer(page).fill('primeira pergunta corrigida');
    let release;
    state.cancelGate = new Promise(resolve => { release = resolve; });
    await sendButton(page).click();
    await page.waitForTimeout(200);
    await page.evaluate(() => window.dispatchEvent(new Event('focus')));
    await page.waitForTimeout(500);
    release();
    while (state.runs.length < 2) await page.waitForTimeout(50);
    await page.waitForTimeout(600);
    equal(await page.locator('.message-row').filter({ hasText: 'interrompida' }).count(), 0, 'the interrupted answer does not reappear');
    equal(await userRow(page, 'segunda pergunta').count(), 0, 'the old rows do not reappear');
    equal(await userRow(page, 'Pergunta em curso').count(), 0, 'nor the old turn message');
    state.runs[1].accept();
    state.runs[1].finish();
    await waitAnswer(page);
    await page.waitForTimeout(500);
    equal(await userRow(page, 'primeira pergunta corrigida').count(), 1, 'one edited message');
    equal(await page.locator('.message-row--assistant').filter({ hasText: 'interrompida' }).count(), 0, 'still no orphan answer');
  },

  async 'a research running for the old turn goes away with the edit and a second edit works'(page, state) {
    state.plans = ['live', 'live', 'live'];
    await send(page, 'Pergunta em curso');
    while (!state.runs.length) await page.waitForTimeout(50);
    state.runs[0].accept();
    state.research = [{ id: 'r1', conversationId: 'c1', userMessageId: state.runs[0].userMessageId, state: 'running', phase: 'searching', createdAt: day, updatedAt: day, sources: [] }];
    state.runs[0].token('Vou pesquisar');
    await userRow(page, 'Pergunta em curso').locator('button[aria-label="Editar mensagem"]').waitFor({ timeout: 15000 });
    await userRow(page, 'primeira pergunta').locator('button[aria-label="Editar mensagem"]').click();
    await composer(page).fill('primeira pergunta corrigida');
    await sendButton(page).click();
    while (state.runs.length < 2) await page.waitForTimeout(50);
    state.research = [];
    state.runs[1].accept();
    state.runs[1].token('Outra parte');
    await userRow(page, 'primeira pergunta corrigida').locator('button[aria-label="Editar mensagem"]').waitFor({ timeout: 15000 });
    equal(await page.locator('button[aria-label="Cancelar pesquisa em segundo plano"]').count(), 0, 'the old research is not shown');
    await userRow(page, 'primeira pergunta corrigida').locator('button[aria-label="Editar mensagem"]').click();
    await composer(page).fill('primeira pergunta de novo');
    await sendButton(page).click();
    while (state.runs.length < 3) await page.waitForTimeout(50);
    equal(state.runs[2].body.replaceMessageId, state.runs[1].userMessageId, 'the second edit replaces the first edit');
    equal(state.log.filter(entry => entry === 'cancel').length, 2, 'each turn was stopped once');
    state.runs[2].accept();
    state.runs[2].finish();
    await waitAnswer(page);
    equal(await page.locator('.message-row--user').filter({ hasText: 'primeira pergunta' }).count(), 1, 'one own message');
  },

  async 'long edited text does not overflow the page'(page) {
    const long = 'palavra longa sem quebra '.repeat(60);
    await userRow(page, 'primeira pergunta').locator('button[aria-label="Editar mensagem"]').click();
    await composer(page).fill(long);
    const overflow = await page.evaluate(() => document.documentElement.scrollWidth > window.innerWidth);
    equal(overflow, false, 'the edit line and composer stay inside the viewport');
  }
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
      const shotName = name === 'phone320' ? undefined : `${name}`;
      try {
        await run(page, state, shotName);
      } catch (error) {
        failures.push(`${name}: ${title}\n  ${error.message.split('\n')[0]}`);
      } finally {
        await context.close();
      }
    }
  }
  assert.deepEqual(errors, [], 'no page errors');
  assert.deepEqual(failures, [], `scenarios failed:\n${failures.join('\n')}`);
  console.log(`chat-edit-browser: ${assertions} assertions passed`);
} finally {
  await browser.close();
  await vite.close();
}
