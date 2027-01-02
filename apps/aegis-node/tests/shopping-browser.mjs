// Copyright (C) 2026-2027 Pedro Hasson Castello. All rights reserved.

// The shopping list on the real RemindersPanel: it opens from the copy kept on the phone without a connection, a refused tick leaves the
// queue while a missing connection keeps it. Isolated IPC fixture, no backend.
import assert from 'node:assert/strict';
import { createRequire } from 'node:module';
import { dirname, join, resolve } from 'node:path';
import { fileURLToPath } from 'node:url';
import { createServer } from 'vite';
import vue from '@vitejs/plugin-vue';

const appRoot = resolve(dirname(fileURLToPath(import.meta.url)), '..');
const repoRoot = resolve(appRoot, '../..');
const { chromium } = createRequire(join(repoRoot, 'packages/aegis-client/package.json'))('playwright-core');
const virtualId = 'virtual:aegis-shopping-browser';
const fixture = `
import { createApp, h } from 'vue';
import RemindersPanel from '/src/components/RemindersPanel.vue';
import SettingsShell from '/@fs/${join(repoRoot, 'packages/aegis-client/src/components/SettingsShell.vue')}';
import '/@fs/${join(repoRoot, 'packages/aegis-client/src/styles.css')}';
import '/src/styles.css';
window.__calls = []; window.__offline = new URLSearchParams(location.search).has('offline'); window.__shopping = 'ok';
const list = { shopping: true, reminderId: 'shop', text: 'Lista de compras', dueAt: null, status: 'Scheduled', phase: 'untimed', revision: 1, generation: 1, timeZoneId: 'UTC', deliveryPolicy: 'allEligible', seriesId: null,
  items: [{ number: 1, text: 'Leite', done: false }, { number: 2, text: 'Café', done: false }, { number: 3, text: 'Pão', done: true }] };
window.__TAURI_INTERNALS__ = { invoke: async (command, args) => {
  args = JSON.parse(JSON.stringify(args ?? {})); window.__calls.push({ command, args });
  if (command === 'node_reminders') {
    if (args.operation === 'shopping') { if (window.__shopping === 'offline') throw 'Não foi possível consultar o registro de Nodes.'; return window.__shopping === 'refused' ? { refused: true } : { say: 'ok' }; }
    if (window.__offline) throw 'Não foi possível consultar o registro de Nodes.';
    if (args.operation === 'list') return structuredClone({ reminders: [list], series: [], hasMore: false, deliveries: [] });
    return {};
  }
  if (command === 'node_notification_settings') return { granted: true, pushConfigured: true, autostart: false, pendingActions: 0, failedActions: 0, actionDiagnostics: [], actionSyncState: 'idle' };
  if (command === 'node_places') return [];
  if (command === 'node_geofences') return [];
  if (command === 'node_location') return { sourceNodeId: null, nodes: [], latest: null };
  if (command === 'node_list') return [];
  if (command === 'node_status') return { state: 'paired', node: null, error: null };
  throw Error('Unexpected fixture IPC: ' + command);
} };
createApp({ setup: () => () => h(SettingsShell, { section: 'reminders', dirty: false, onClose() {}, onNavigate() {}, onDiscard() {} }, { default: () => h(RemindersPanel, { platform: 'windows' }) }) }).mount('#app');
window.__mounted = true;
`;
const server = await createServer({ root: appRoot, configFile: false, cacheDir: join(appRoot, 'node_modules/.vite-shopping-browser'), resolve: { dedupe: ['vue'] },
  plugins: [vue(), { name: 'shopping-fixture', resolveId: id => id === virtualId ? '\0' + id : null, load: id => id === '\0' + virtualId ? fixture : null,
    configureServer(vite) { vite.middlewares.use('/__shopping__', async (_req, res, next) => { try {
      const html = await vite.transformIndexHtml('/__shopping__', `<!doctype html><html lang="pt-BR"><head><meta charset="utf-8"><meta name="viewport" content="width=device-width,initial-scale=1"></head><body><div id="app"></div><script type="module">import '${virtualId}';</script></body></html>`);
      res.setHeader('Content-Type', 'text/html'); res.end(html); } catch (error) { next(error); } }); } }],
  server: { host: '127.0.0.1', port: 0, hmr: false, watch: null, fs: { allow: [repoRoot] } } });
let browser; const pageErrors = [];
try {
  await server.listen(); const address = server.httpServer.address(); const url = query => `http://127.0.0.1:${address.port}/__shopping__${query}`;
  browser = await chromium.launch({ executablePath: process.env.PLAYWRIGHT_CHROMIUM_EXECUTABLE, headless: true });
  const context = await browser.newContext({ viewport: { width: 390, height: 844 }, locale: 'pt-BR', timezoneId: 'America/Sao_Paulo' });
  await context.route('**/*', route => new URL(route.request().url()).hostname === '127.0.0.1' ? route.continue() : route.abort());
  const page = await context.newPage(); page.setDefaultTimeout(10000); page.on('pageerror', error => pageErrors.push(error.message));
  const open = async query => { await page.goto(url(query)); await page.waitForFunction(() => window.__mounted); };
  const items = () => page.locator('.shopping-item .settings-row-text').allTextContents();
  const shoppingCalls = () => page.evaluate(() => window.__calls.filter(call => call.command === 'node_reminders' && call.args.operation === 'shopping').length);
  const listCalls = () => page.evaluate(() => window.__calls.filter(call => call.command === 'node_reminders' && call.args.operation === 'list').length);
  const stored = key => page.evaluate(key => localStorage.getItem(key), key);

  // Online: the server's list is shown and kept on the phone, with no offline note.
  await open(''); await page.getByText('Leite', { exact: true }).waitFor();
  assert.deepEqual(await items(), ['Leite', 'Café', 'Pão']);
  assert.equal(await page.getByText('Sem conexão', { exact: false }).count(), 0);
  assert.deepEqual(JSON.parse(await stored('aegis.shopping.list')).map(i => i.text), ['Leite', 'Café', 'Pão']);

  // No connection for the whole screen: the kept list opens, the tick waiting to be sent is applied, and the note says so.
  await page.evaluate(() => localStorage.setItem('aegis.shopping.pending', JSON.stringify([{ action: 'tick', item: 'leite' }])));
  await open('?offline=1'); await page.getByText('Leite', { exact: true }).waitFor();
  await page.getByText('Esta é a última lista guardada no aparelho.').waitFor();
  assert.deepEqual(await items(), ['Café', 'Leite', 'Pão']); // Leite ticked, so it goes after the missing ones
  assert.equal(await page.getByLabel('Leite', { exact: true }).isChecked(), true);

  // A refusal by the server (answered, not a lost connection) leaves the queue and the list is loaded again.
  await open(''); await page.getByText('Leite', { exact: true }).waitFor(); await page.evaluate(() => { window.__shopping = 'refused'; localStorage.removeItem('aegis.shopping.pending'); });
  const refusedAt = await listCalls(); await page.getByLabel('Café', { exact: true }).click();
  await page.waitForFunction(() => localStorage.getItem('aegis.shopping.pending') === null);
  await page.waitForFunction(count => window.__calls.filter(call => call.args?.operation === 'list').length > count, refusedAt);
  assert.equal(await page.getByLabel('Café', { exact: true }).isChecked(), false, 'the server list wins after a refusal');

  // A lost connection keeps the op for later and says so.
  await page.evaluate(() => { window.__shopping = 'offline'; });
  await page.getByLabel('Pão', { exact: true }).click();
  await page.getByText('Sem conexão. Os itens ficam no aparelho').waitFor();
  assert.deepEqual(JSON.parse(await stored('aegis.shopping.pending')), [{ action: 'untick', item: 'Pão' }]);
  assert.ok(await shoppingCalls() >= 2);
  assert.deepEqual(pageErrors, []);
  console.log(JSON.stringify({ passed: 1, pageErrors }));
} finally { await browser?.close(); await server.close(); }
