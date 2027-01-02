// Copyright (C) 2026-2027 Pedro Hasson Castello. All rights reserved.

// v0.11.0 deliveries 1 and 2 on the real RemindersPanel: Feito, Vi, tasks without a time, sections, undo, and insistence (switch, badges). Isolated IPC fixture, no backend.
import assert from 'node:assert/strict';
import { createRequire } from 'node:module';
import { dirname, join, resolve } from 'node:path';
import { fileURLToPath } from 'node:url';
import { createServer } from 'vite';
import vue from '@vitejs/plugin-vue';

const appRoot = resolve(dirname(fileURLToPath(import.meta.url)), '..');
const repoRoot = resolve(appRoot, '../..');
const { chromium } = createRequire(join(repoRoot, 'packages/aegis-client/package.json'))('playwright-core');
const virtualId = 'virtual:aegis-reminder-tasks-browser';
const fixture = `
import { createApp, h } from 'vue';
import RemindersPanel from '/src/components/RemindersPanel.vue';
import '/@fs/${join(repoRoot, 'packages/aegis-client/src/styles.css')}';
import '/src/styles.css';
window.__calls = []; window.__offline = false;
const base = { revision: 3, generation: 1, timeZoneId: 'UTC', deliveryPolicy: 'allEligible', seriesId: null };
const rows = [
  { ...base, reminderId: 'rang', text: 'Tirar a cerveja do freezer', dueAt: '2027-01-02T12:00:00Z', status: 'Triggered', phase: 'rang', triggeredAt: '2027-01-02T12:00:00Z' },
  { ...base, reminderId: 'loud', text: 'Tomar o remédio', dueAt: '2027-01-02T12:30:00Z', status: 'Triggered', phase: 'rang', triggeredAt: '2027-01-02T12:30:00Z', urgent: true, returns: 3, returnAt: '2027-01-02T12:45:00Z' },
  { ...base, reminderId: 'silent', text: 'Regar a horta', dueAt: '2027-01-02T10:30:00Z', status: 'Triggered', phase: 'rang', triggeredAt: '2027-01-02T10:30:00Z', urgent: false, returns: 1, returnAt: null },
  { ...base, reminderId: 'seen', text: 'Regar as plantas', dueAt: '2027-01-02T11:00:00Z', status: 'Triggered', phase: 'seen', triggeredAt: '2027-01-02T11:00:00Z', acknowledgedAt: '2027-01-02T11:05:00Z', seenAt: '2027-01-02T11:05:00Z' },
  { ...base, reminderId: 'none', text: 'Pagar o boleto', dueAt: null, status: 'Scheduled', phase: 'untimed' },
  { ...base, reminderId: 'next', text: 'Ligar para o dentista', dueAt: '2027-01-05T12:00:00Z', status: 'Scheduled', phase: 'scheduled' },
  { ...base, reminderId: 'done', text: 'Levar o lixo', dueAt: '2027-01-01T12:00:00Z', status: 'Triggered', phase: 'done', triggeredAt: '2027-01-01T12:00:00Z', acknowledgedAt: '2027-01-01T12:01:00Z', doneAt: '2027-01-01T12:01:00Z' },
];
window.__TAURI_INTERNALS__ = { invoke: async (command, args) => {
  args = JSON.parse(JSON.stringify(args ?? {})); window.__calls.push({ command, args });
  if (command === 'node_reminders') {
    if (args.operation === 'list') return structuredClone({ reminders: rows, series: [], hasMore: false, deliveries: [] });
    if (args.operation === 'action' && window.__offline) return { pending: true, applied: false };
    return { applied: true, conflict: false };
  }
  if (command === 'node_notification_settings') return { granted: true, pushConfigured: true, autostart: false, pendingActions: 0, failedActions: 0, actionDiagnostics: [], actionSyncState: 'idle' };
  if (command === 'node_places') return [];
  if (command === 'node_geofences') return [];
  if (command === 'node_location') return { sourceNodeId: null, nodes: [], latest: null };
  if (command === 'node_list') return [];
  if (command === 'node_status') return { state: 'paired', node: null, error: null };
  throw Error('Unexpected fixture IPC: ' + command);
} };
createApp({ render: () => h(RemindersPanel, { platform: 'windows' }) }).mount('#app');
window.__mounted = true;
`;
const server = await createServer({ root: appRoot, configFile: false, cacheDir: join(appRoot, 'node_modules/.vite-reminder-tasks-browser'), resolve: { dedupe: ['vue'] },
  plugins: [vue(), { name: 'reminder-tasks-fixture', resolveId: id => id === virtualId ? '\0' + id : null, load: id => id === '\0' + virtualId ? fixture : null,
    configureServer(vite) { vite.middlewares.use('/__tasks__', async (_req, res, next) => { try {
      const html = await vite.transformIndexHtml('/__tasks__', `<!doctype html><html lang="pt-BR"><head><meta charset="utf-8"><meta name="viewport" content="width=device-width,initial-scale=1"></head><body><div id="app"></div><script type="module">import '${virtualId}';</script></body></html>`);
      res.setHeader('Content-Type', 'text/html'); res.end(html); } catch (error) { next(error); } }); } }],
  server: { host: '127.0.0.1', port: 0, hmr: false, watch: null, fs: { allow: [repoRoot] } } });
let browser; const pageErrors = [];
try {
  await server.listen(); const address = server.httpServer.address();
  browser = await chromium.launch({ executablePath: process.env.PLAYWRIGHT_CHROMIUM_EXECUTABLE, headless: true });
  const context = await browser.newContext({ viewport: { width: 390, height: 1400 } });
  await context.route('**/*', route => new URL(route.request().url()).hostname === '127.0.0.1' ? route.continue() : route.abort());
  const page = await context.newPage(); page.setDefaultTimeout(10000); page.on('pageerror', error => pageErrors.push(error.message));
  await page.goto(`http://127.0.0.1:${address.port}/__tasks__`); await page.waitForFunction(() => window.__mounted);
  await page.getByText('Tirar a cerveja do freezer', { exact: true }).waitFor();
  const calls = () => page.evaluate(() => window.__calls.filter(call => call.command === 'node_reminders'));
  const lists = (await calls()).filter(call => call.args.operation === 'list');
  assert.ok(lists.length > 0 && lists.every(call => call.args.payload.v === 2), 'the screen asks for the task view (v=2)');

  // Sections: what needs attention is open, the future is scheduled, the finished is hidden until asked.
  const titles = await page.locator('h3.settings-group-title').allTextContents();
  assert.deepEqual(titles.filter(title => ['Em aberto', 'Agendados', 'Histórico'].includes(title)), ['Em aberto', 'Agendados']);
  const open = page.locator('[data-section="open"]');
  assert.deepEqual(await open.locator('article h3').allTextContents(), ['Tirar a cerveja do freezer', 'Tomar o remédio', 'Regar a horta', 'Regar as plantas', 'Pagar o boleto']);
  assert.equal(await page.locator('[data-section="scheduled"] article').count(), 1);
  assert.equal(await page.getByText('Levar o lixo').count(), 0, 'done tasks are in the history only');
  const badge = id => page.locator('#reminder-' + id + ' .settings-badge').first().innerText();
  assert.equal((await badge('rang')).trim(), 'Tocou'); assert.equal((await badge('seen')).trim(), 'Vista'); assert.equal((await badge('none')).trim(), 'Sem horário');
  // Insistence: urgent tasks say so; a task that ran out of returns says it got no answer but stays open.
  assert.match(await page.locator('#reminder-loud .settings-badge').last().innerText(), /Insiste/); assert.equal(await page.locator('#reminder-rang .settings-badge', { hasText: 'Insiste' }).count(), 0);
  assert.equal((await badge('silent')).trim(), 'Sem resposta'); assert.equal((await badge('loud')).trim(), 'Tocou');
  assert.match(await page.locator('#reminder-none .settings-row-subtitle').first().innerText(), /Sem horário/);

  // Buttons: Feito on every open task, Vi only while it rings, Adiar on rang and seen, never Vi on a seen one.
  const has = async (id, name) => await page.locator('#reminder-' + id).getByRole('button', { name, exact: true }).count();
  assert.deepEqual([await has('rang', 'Feito'), await has('rang', 'Vi'), await has('rang', 'Adiar 10 min')], [1, 1, 1]);
  assert.deepEqual([await has('seen', 'Feito'), await has('seen', 'Vi'), await has('seen', 'Adiar 10 min')], [1, 0, 1]);
  assert.deepEqual([await has('none', 'Feito'), await has('none', 'Vi'), await has('none', 'Adiar 10 min')], [1, 0, 0]);
  assert.equal(await has('next', 'Feito'), 1);

  const lastAction = async () => (await calls()).filter(call => call.args.operation === 'action').at(-1).args;
  await page.locator('#reminder-rang').getByRole('button', { name: 'Feito', exact: true }).click();
  await page.locator('.settings-status').filter({ hasText: 'Feito. A tarefa foi fechada' }).waitFor();
  let action = await lastAction();
  assert.deepEqual([action.id, action.payload.action, action.payload.expectedRevision, action.payload.generation], ['rang', 'done', 3, 1]);
  await page.locator('#reminder-rang').getByRole('button', { name: 'Vi', exact: true }).click();
  await page.locator('.settings-status').filter({ hasText: 'Vista. O aviso ficou quieto' }).waitFor();
  action = await lastAction(); assert.equal(action.payload.action, 'acknowledge');
  await page.locator('#reminder-seen').getByRole('button', { name: 'Adiar 10 min', exact: true }).click();
  await page.locator('.settings-status').filter({ hasText: 'foi adiada' }).waitFor();
  action = await lastAction(); assert.deepEqual([action.payload.action, action.payload.snoozeMinutes], ['snooze', 10]);
  await page.evaluate(() => { window.__offline = true; });
  await page.locator('#reminder-none').getByRole('button', { name: 'Feito', exact: true }).click();
  await page.locator('.settings-status').filter({ hasText: 'Resposta salva neste dispositivo' }).waitFor();
  await page.evaluate(() => { window.__offline = false; });

  // Every open task can be cancelled from its options, even after it rang.
  await page.locator('#reminder-rang button.reminder-toggle').click();
  assert.equal(await page.locator('#reminder-rang').getByRole('button', { name: 'Cancelar ocorrência', exact: true }).isVisible(), true);

  // History: finished tasks appear when asked and can be undone.
  await page.locator('label[for="reminder-history"]').click();
  await page.locator('#reminder-done').waitFor();
  assert.equal((await badge('done')).trim(), 'Feita');
  await page.locator('#reminder-done').getByRole('button', { name: 'Desfazer', exact: true }).click();
  await page.locator('.settings-status').filter({ hasText: 'voltou como vista' }).waitFor();
  action = await lastAction(); assert.deepEqual([action.id, action.payload.action], ['done', 'reopen']);

  // A new task may have no time; the payload then carries no dueAt.
  await page.getByRole('button', { name: 'Novo lembrete', exact: true }).click();
  await page.locator('.reminder-editor').getByLabel('O que lembrar').fill('Comprar pilhas');
  assert.equal(await page.locator('.reminder-editor').getByText('Deixe vazio para guardar sem horário.').count(), 1);
  await page.locator('.reminder-editor').getByRole('button', { name: 'Salvar', exact: true }).click();
  await page.locator('.reminder-editor').waitFor({ state: 'hidden' });
  const created = (await calls()).filter(call => call.args.operation === 'create').at(-1).args.payload;
  assert.equal(created.text, 'Comprar pilhas'); assert.equal('dueAt' in created, false); assert.equal(created.deliveryPolicy, 'allEligible'); assert.equal(created.urgent, false);
  await page.getByRole('button', { name: 'Novo lembrete', exact: true }).click();
  await page.locator('.reminder-editor').getByLabel('O que lembrar').fill('Tirar a cerveja do freezer em 20 minutos');
  await page.locator('.reminder-editor').getByLabel('Insistir até eu responder').check();
  await page.locator('.reminder-editor').getByRole('button', { name: 'Salvar', exact: true }).click();
  await page.locator('.reminder-editor').waitFor({ state: 'hidden' });
  assert.equal((await calls()).filter(call => call.args.operation === 'create').at(-1).args.payload.urgent, true);
  assert.deepEqual(pageErrors, []);
  console.log(JSON.stringify({ passed: 1, pageErrors }));
} finally { await browser?.close(); await server.close(); }
