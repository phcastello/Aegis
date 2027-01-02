// Copyright (C) 2026-2027 Pedro Hasson Castello. All rights reserved.

// v0.11.0 deliveries 1 and 2 on the real RemindersPanel: Feito, Vi, tasks without a time, sections, undo, and insistence (switch, badges). Isolated IPC fixture, no backend.
import assert from 'node:assert/strict';
import { mkdirSync } from 'node:fs';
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
import SettingsShell from '/@fs/${join(repoRoot, 'packages/aegis-client/src/components/SettingsShell.vue')}';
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
  { ...base, reminderId: 'wait', text: 'Tirar a roupa da máquina', dueAt: null, status: 'Scheduled', phase: 'waiting', waitLabel: 'chegar em Casa', wakeAt: null },
  { ...base, reminderId: 'next', text: 'Ligar para o dentista', dueAt: '2027-01-05T12:00:00Z', status: 'Scheduled', phase: 'scheduled',
    items: [{ number: 1, text: 'Pegar o número', done: true }, { number: 2, text: 'Confirmar o horário', done: false }] },
  { ...base, reminderId: 'done', text: 'Levar o lixo', dueAt: '2027-01-01T12:00:00Z', status: 'Triggered', phase: 'done', triggeredAt: '2027-01-01T12:00:00Z', acknowledgedAt: '2027-01-01T12:01:00Z', doneAt: '2027-01-01T12:01:00Z' },
];
window.__TAURI_INTERNALS__ = { invoke: async (command, args) => {
  args = JSON.parse(JSON.stringify(args ?? {})); window.__calls.push({ command, args });
  if (command === 'node_reminders') {
    if (args.operation === 'list') return structuredClone({ reminders: rows, series: [{ seriesId: 'daily', text: 'Tomar vitamina', status: 'active', revision: 1, timeZoneId: 'UTC', deliveryPolicy: 'allEligible', rule: { frequency: 'daily', interval: 1, localTime: '08:00', startDate: '2026-12-01' }, nextDueAt: '2027-01-03T08:00:00Z' },
    { seriesId: 'pills', text: 'Tomar o remédio', habitAskedAt: '2027-01-02T10:00:00Z', status: 'active', revision: 1, timeZoneId: 'UTC', deliveryPolicy: 'allEligible', rule: { frequency: 'yearly', interval: 1, localTime: '08:00', moreTimes: ['14:00', '20:00'], month: 3, monthDay: 12, startDate: '2026-12-01' }, nextDueAt: '2027-03-12T08:00:00Z' }], hasMore: false, deliveries: [] });
    if (args.operation === 'action' && window.__offline) return { pending: true, applied: false };
    if (args.operation === 'action' && args.id === 'silent') return { applied: false, conflict: true };
    return { applied: true, conflict: false };
  }
  if (command === 'node_notification_settings') return { granted: true, pushConfigured: true, autostart: false, pendingActions: 0, failedActions: 0, actionDiagnostics: [], actionSyncState: 'idle' };
  if (command === 'node_places') return [{ id: 'home', name: 'Casa', type: 'property', parentId: null, revision: 1, aliases: [], circles: [{ id: 'c', latitude: 0, longitude: 0, radiusMeters: 65 }] }];
  if (command === 'node_geofences') return [{ id: 'g1', text: 'Comprar pão', placeIds: ['home'], observerNodeId: 'phone', transition: 'enter', repeat: false, status: 'active', syncStatus: 'installed', revision: 1 }, { id: 'g2', text: 'Tirar a roupa da máquina', placeIds: ['home'], observerNodeId: 'phone', transition: 'enter', repeat: false, status: 'active', syncStatus: 'installed', revision: 1, delayMinutes: 15, notBefore: '2027-01-02T21:00:00Z', urgent: true, items: ['Roupas', 'Sachê'] }];
  if (command === 'node_location') return { sourceNodeId: null, nodes: [], latest: null };
  if (command === 'node_list') return [{ id: 'phone', name: 'Celular', platform: 'android', enabled: true, revokedAt: null }];
  if (command === 'node_status') return { state: 'paired', node: null, error: null };
  throw Error('Unexpected fixture IPC: ' + command);
} };
createApp({ setup: () => () => h(SettingsShell, { section: 'reminders', dirty: false, onClose() {}, onNavigate() {}, onDiscard() {} }, { default: () => h(RemindersPanel, { platform: 'windows' }) }) }).mount('#app');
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
  const shots = process.env.AEGIS_SHOTS; if (shots) mkdirSync(shots, { recursive: true });
  const context = await browser.newContext({ viewport: { width: 390, height: 844 }, deviceScaleFactor: 2, locale: 'pt-BR', timezoneId: 'America/Sao_Paulo' });
  await context.route('**/*', route => new URL(route.request().url()).hostname === '127.0.0.1' ? route.continue() : route.abort());
  const page = await context.newPage(); await page.clock.setFixedTime(new Date('2027-01-02T22:59:00Z')); // 19:59 in Sao Paulo
   page.setDefaultTimeout(10000); page.on('pageerror', error => pageErrors.push(error.message));
  await page.goto(`http://127.0.0.1:${address.port}/__tasks__`); await page.waitForFunction(() => window.__mounted);
  await page.getByText('Tirar a cerveja do freezer', { exact: true }).waitFor();
  const calls = () => page.evaluate(() => window.__calls.filter(call => call.command === 'node_reminders'));
  const lists = (await calls()).filter(call => call.args.operation === 'list');
  assert.ok(lists.length > 0 && lists.every(call => call.args.payload.v === 2), 'the screen asks for the task view (v=2)');

  // Sections: what needs attention is open, the future is scheduled, the finished is hidden until asked.
  const titles = await page.locator('h3.settings-group-title').allTextContents();
  assert.deepEqual(titles.filter(title => ['Em aberto', 'Agendados', 'Recorrentes', 'Por lugar', 'Histórico'].includes(title)), ['Em aberto', 'Agendados', 'Recorrentes', 'Por lugar']);
  const open = page.locator('[data-section="open"]');
  assert.deepEqual(await open.locator('article h3').allTextContents(), ['Tirar a cerveja do freezer', 'Tomar o remédio', 'Regar a horta', 'Regar as plantas', 'Pagar o boleto', 'Tirar a roupa da máquina']);
  assert.equal(await page.locator('[data-section="scheduled"] article').count(), 1);
  // Abandoned habit: the question sits on the series card beside Pausar, and only there.
  const habit = page.locator('#series-pills .habit-ask');
  assert.equal(await habit.locator('small').innerText(), '"Tomar o remédio" está há dias sem Feito. Pauso?');
  assert.equal(await habit.getByRole('button', { name: 'Pausar' }).count(), 1);
  assert.equal(await page.locator('#series-daily .habit-ask').count(), 0);
  assert.equal(await page.getByText('Levar o lixo').count(), 0, 'done tasks are in the history only');
  const badge = id => page.locator('#reminder-' + id + ' .settings-badge').first().innerText();
  assert.equal((await badge('rang')).trim(), 'Tocou'); assert.equal((await badge('seen')).trim(), 'Vista'); assert.equal((await badge('none')).trim(), 'Sem horário'); assert.equal((await badge('wait')).trim(), 'Esperando: chegar em Casa');
  // Insistence: urgent tasks say so; a task that ran out of returns says it got no answer but stays open.
  assert.match(await page.locator('#reminder-loud .settings-badge').last().innerText(), /Insiste/); assert.equal(await page.locator('#reminder-rang .settings-badge', { hasText: 'Insiste' }).count(), 0);
  assert.equal((await badge('silent')).trim(), 'Sem resposta'); assert.equal((await badge('loud')).trim(), 'Tocou');
  assert.match(await page.locator('#reminder-none .settings-row-subtitle').first().innerText(), /Sem horário/);

  // No internal sentence on a row that rang; it says when it returns.
  assert.equal(await page.getByText(/Aceite técnico|comprova leitura|Uma ocorrência da série/).count(), 0);
  assert.equal((await page.locator('#reminder-loud small').allInnerTexts()).some(text => /^volta às \d\d:\d\d$/.test(text)), true);
  assert.equal(await page.locator('#reminder-rang small').count(), 0, 'a row that rang without a return shows only its badge');

  // Buttons: Feito on every open task, Vi only while it rings, Adiar on rang and seen, never Vi on a seen one.
  const has = async (id, name) => await page.locator('#reminder-' + id).getByRole('button', { name, exact: true }).count();
  assert.deepEqual([await has('rang', 'Feito'), await has('rang', 'Vi'), await has('rang', 'Adiar')], [1, 1, 1]);
  assert.deepEqual([await has('seen', 'Feito'), await has('seen', 'Vi'), await has('seen', 'Adiar')], [1, 0, 1]);
  assert.deepEqual([await has('none', 'Feito'), await has('none', 'Vi'), await has('none', 'Adiar')], [1, 0, 0]);
  assert.equal(await has('next', 'Feito'), 1);

  // Feito is a visible word and every control on the row is at least 44 px; Vi, Adiar and Editar stay icons with name and title.
  for (const id of ['rang', 'seen', 'none', 'next']) { const feito = page.locator('#reminder-' + id).getByRole('button', { name: 'Feito', exact: true }); assert.equal((await feito.innerText()).trim(), 'Feito'); assert.ok((await feito.boundingBox()).height >= 44); }
  const icons = page.locator('#reminder-rang .reminder-actions .settings-icon-button');
  assert.deepEqual(await icons.evaluateAll(nodes => nodes.map(node => [node.getAttribute('aria-label'), node.getAttribute('title'), Math.round(node.getBoundingClientRect().width), Math.round(node.getBoundingClientRect().height)])), [['Vi', 'Vi', 44, 44], ['Adiar', 'Adiar', 44, 44], ['Editar ocorrência', 'Editar ocorrência', 44, 44]]);
  const svg = selector => page.locator(selector).first().evaluate(node => node.outerHTML);
  assert.notEqual(await svg('#reminder-seen .reminder-head svg'), await svg('#reminder-seen .reminder-done svg'), 'a seen row does not wear the check of done');
  assert.equal(await svg('#reminder-seen .reminder-head svg'), await svg('#reminder-rang [aria-label="Vi"] svg'), 'a seen row wears the eye of Vi');

  const lastAction = async () => (await calls()).filter(call => call.args.operation === 'action').at(-1).args;
  await page.locator('#reminder-rang').getByRole('button', { name: 'Feito', exact: true }).click();
  await page.locator('.settings-status').filter({ hasText: 'Feito. A tarefa foi fechada' }).waitFor();
  let action = await lastAction();
  assert.deepEqual([action.id, action.payload.action, action.payload.expectedRevision, action.payload.generation], ['rang', 'done', 3, 1]);
  await page.locator('#reminder-rang').getByRole('button', { name: 'Vi', exact: true }).click();
  await page.locator('.settings-status').filter({ hasText: 'Vista. O aviso ficou quieto' }).waitFor();
  action = await lastAction(); assert.equal(action.payload.action, 'acknowledge');
  // Items are boxes on the row: a tick sends the number of the item, unticking sends untick.
  assert.deepEqual(await page.locator('#reminder-next .reminder-items label').allInnerTexts(), ['Pegar o número', 'Confirmar o horário']);
  await page.locator('#reminder-next .reminder-items input').nth(1).click();
  await page.locator('.settings-status').filter({ hasText: 'Item marcado.' }).waitFor();
  action = await lastAction(); assert.deepEqual([action.id, action.payload.action, action.payload.items, action.payload.expectedRevision], ['next', 'tick', [2], 3]);
  await page.locator('#reminder-next .reminder-items input').nth(0).click();
  await page.locator('.settings-status').filter({ hasText: 'Item desmarcado.' }).waitFor();
  action = await lastAction(); assert.deepEqual([action.payload.action, action.payload.items], ['untick', [1]]);
  // Adiar opens a menu with the day and hour of each option. At 19:59 "Hoje à noite" (20:00) is offered; at 20:01 it is gone.
  const menu = id => page.locator('#reminder-' + id + ' .reminder-snooze');
  await page.locator('#reminder-seen').getByRole('button', { name: 'Adiar', exact: true }).click();
  assert.deepEqual(await menu('seen').locator('button > span').allInnerTexts(), ['10 min', '1 hora', 'Hoje à noite', 'Amanhã', 'Escolher hora', 'Quando eu chegar']);
  assert.deepEqual(await menu('seen').locator('small').allInnerTexts(), ['hoje, 20:09', 'hoje, 20:59', 'hoje, 20:00', 'amanhã, 09:00']);
  await menu('seen').getByRole('button', { name: /^10 min/ }).click();
  await page.locator('.settings-status').filter({ hasText: 'Adiada.' }).waitFor();
  action = await lastAction(); assert.deepEqual([action.payload.action, action.payload.snoozeMinutes, 'until' in action.payload], ['snooze', 10, false]);
  await page.locator('#reminder-seen').getByRole('button', { name: 'Adiar', exact: true }).click();
  await menu('seen').getByRole('button', { name: /^Hoje à noite/ }).click();
  await page.locator('.settings-status').filter({ hasText: 'Adiada.' }).waitFor();
  action = await lastAction(); assert.deepEqual([action.id, action.payload.action, action.payload.until, 'snoozeMinutes' in action.payload], ['seen', 'snooze', '2027-01-02T23:00:00.000Z', false]);
  await page.locator('#reminder-rang').getByRole('button', { name: 'Adiar', exact: true }).click();
  await menu('rang').getByRole('button', { name: /^Amanhã/ }).click();
  await page.locator('.settings-status').filter({ hasText: 'Adiada.' }).waitFor();
  action = await lastAction(); assert.deepEqual([action.id, action.payload.until], ['rang', '2027-01-03T12:00:00.000Z']);
  // "Quando eu chegar" lists the places; the choice goes as `place`, never as minutes or a moment.
  await page.locator('#reminder-rang').getByRole('button', { name: 'Adiar', exact: true }).click();
  await menu('rang').getByRole('button', { name: 'Quando eu chegar' }).click();
  await menu('rang').getByRole('button', { name: 'Casa', exact: true }).click();
  await page.locator('.settings-status').filter({ hasText: 'Vale a próxima chegada' }).waitFor();
  action = await lastAction(); assert.deepEqual([action.id, action.payload.action, action.payload.place, 'snoozeMinutes' in action.payload, 'until' in action.payload], ['rang', 'snooze', 'Casa', false, false]);
  await page.locator('#reminder-rang').getByRole('button', { name: 'Adiar', exact: true }).click();
  await menu('rang').getByRole('button', { name: 'Escolher hora' }).click();
  await menu('rang').getByLabel('Adiar até').fill('2027-01-05T10:30');
  await menu('rang').locator('form').getByRole('button', { name: 'Adiar', exact: true }).click();
  await page.locator('.settings-status').filter({ hasText: 'Adiada.' }).waitFor();
  action = await lastAction(); assert.equal(action.payload.until, '2027-01-05T13:30:00.000Z');
  await page.clock.setFixedTime(new Date('2027-01-02T23:01:00Z'));
  await page.locator('#reminder-seen').getByRole('button', { name: 'Adiar', exact: true }).click();
  assert.deepEqual(await menu('seen').locator('button > span').allInnerTexts(), ['10 min', '1 hora', 'Amanhã', 'Escolher hora', 'Quando eu chegar']);
  await page.locator('#reminder-seen').getByRole('button', { name: 'Adiar', exact: true }).click();
  await page.clock.setFixedTime(new Date('2027-01-02T22:59:00Z'));

  // Selecionar: one request per task, a failure is counted and does not undo the others.
  await page.getByRole('button', { name: 'Selecionar', exact: true }).click();
  assert.equal(await page.locator('#reminder-rang').getByRole('button', { name: 'Feito', exact: true }).count(), 0, 'row buttons give way to the checkbox');
  for (const id of ['rang', 'loud', 'silent', 'none']) await page.locator('#reminder-' + id).getByLabel(/^Selecionar /).check();
  assert.match(await page.locator('.reminder-selection strong').innerText(), /^4 selecionadas$/);
  const before = (await calls()).filter(call => call.args.operation === 'action').length;
  await page.locator('.reminder-selection').getByRole('button', { name: 'Feito', exact: true }).click();
  await page.locator('.settings-status').filter({ hasText: '3 mudaram. 1 não mudou.' }).waitFor();
  const batch = (await calls()).filter(call => call.args.operation === 'action').slice(before);
  assert.deepEqual(batch.map(call => [call.args.id, call.args.payload.action]), [['rang', 'done'], ['loud', 'done'], ['silent', 'done'], ['none', 'done']]);
  assert.equal(await page.locator('.reminder-selection').count(), 0, 'Selecionar closes after the batch');
  await page.getByRole('button', { name: 'Selecionar', exact: true }).click();
  await page.locator('#reminder-rang').getByLabel(/^Selecionar /).check(); await page.locator('#reminder-loud').getByLabel(/^Selecionar /).check();
  await page.locator('.reminder-selection').getByRole('button', { name: 'Adiar', exact: true }).click();
  await page.locator('.reminder-selection .reminder-snooze').getByRole('button', { name: /^Amanhã/ }).click();
  await page.locator('.settings-status').filter({ hasText: '2 mudaram.' }).waitFor();
  assert.deepEqual((await calls()).filter(call => call.args.operation === 'action').slice(-2).map(call => call.args.payload.until), ['2027-01-03T12:00:00.000Z', '2027-01-03T12:00:00.000Z']);
  await page.getByRole('button', { name: 'Selecionar', exact: true }).click();
  await page.locator('#reminder-rang').getByLabel(/^Selecionar /).check();
  await page.locator('.reminder-selection').getByRole('button', { name: 'Cancelar', exact: true }).click();
  assert.equal(await page.getByRole('alertdialog').innerText().then(text => text.includes('Cancelar 1 tarefa?')), true);
  await page.getByRole('alertdialog').getByRole('button', { name: 'Cancelar tarefas' }).click();
  await page.locator('.settings-status').filter({ hasText: '1 mudou.' }).waitFor();
  assert.equal((await calls()).filter(call => call.args.operation === 'cancel').at(-1).args.id, 'rang');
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
  assert.deepEqual((await calls()).filter(call => call.args.operation === 'create').at(-1).args.payload.items, []);
  await page.getByRole('button', { name: 'Novo lembrete', exact: true }).click();
  await page.locator('.reminder-editor').getByLabel('O que lembrar').fill('Tarefas de casa');
  await page.locator('.reminder-editor').getByLabel('Itens').fill('Dar sachê pras gatas\n\nEstender as roupas\nDar uma geral');
  await page.locator('.reminder-editor').getByRole('button', { name: 'Salvar', exact: true }).click();
  await page.locator('.reminder-editor').waitFor({ state: 'hidden' });
  assert.deepEqual((await calls()).filter(call => call.args.operation === 'create').at(-1).args.payload.items, ['Dar sachê pras gatas', 'Estender as roupas', 'Dar uma geral']);
  await page.getByRole('button', { name: 'Novo lembrete', exact: true }).click();
  await page.locator('.reminder-editor').getByLabel('O que lembrar').fill('Lista grande');
  await page.locator('.reminder-editor').getByLabel('Itens').fill(Array.from({ length: 21 }, (_, i) => 'item ' + i).join('\n'));
  await page.locator('.reminder-editor').getByRole('button', { name: 'Salvar', exact: true }).click();
  await page.getByText('Use até 20 itens, de até 80 caracteres cada.').waitFor();
  await page.locator('.reminder-editor').getByRole('button', { name: 'Cancelar', exact: true }).click();
  await page.getByRole('button', { name: /Descartar/ }).click();
  // Yearly repetition and several times of the day in the series editor (delivery 5).
  const series = () => page.locator('.reminder-editor'); const field = label => series().locator('label').filter({ hasText: new RegExp('^' + label) }).locator('select, input').first();
  await page.getByRole('button', { name: 'Nova recorrência', exact: true }).click();
  await series().getByLabel('O que lembrar').fill('Aniversário da vó');
  await field('Repetição').selectOption('yearly');
  await field('Mês').selectOption('3'); await field('Dia').fill('12');
  await series().getByRole('button', { name: 'Adicionar horário' }).click(); await series().getByRole('button', { name: 'Adicionar horário' }).click();
  await field('Horário 2').fill('14:00'); await field('Horário 3').fill('20:00');
  if (shots) for (const [name, width, height] of [['celular-360', 360, 800], ['celular-390', 390, 844], ['desktop-1280', 1280, 900]]) {
    await page.setViewportSize({ width, height }); await field('Horário 3').scrollIntoViewIfNeeded();
    await page.screenshot({ path: join(shots, name + '-anual-horarios.png') });
    await field('Dia').scrollIntoViewIfNeeded(); await page.screenshot({ path: join(shots, name + '-anual-repeticao.png') });
  }
  await page.setViewportSize({ width: 390, height: 844 });
  await series().getByRole('button', { name: 'Remover horário' }).last().click();
  await series().getByRole('button', { name: 'Salvar', exact: true }).click(); await series().waitFor({ state: 'hidden' });
  assert.deepEqual((await calls()).filter(call => call.args.operation === 'seriesCreate').at(-1).args.payload.rule,
    { frequency: 'yearly', interval: 1, localTime: '08:00', startDate: (await calls()).filter(call => call.args.operation === 'seriesCreate').at(-1).args.payload.rule.startDate, moreTimes: ['14:00'], month: 3, monthDay: 12 });
  // A series saved before this delivery has no month: switching it to yearly still offers a month and a day.
  await page.locator('#series-daily').getByRole('button', { name: /^Editar série/ }).click();
  await field('Repetição').selectOption('yearly');
  assert.equal(await field('Mês').inputValue(), '1'); assert.equal(await field('Dia').inputValue(), '1');
  await series().getByRole('button', { name: 'Cancelar', exact: true }).click(); await page.getByRole('button', { name: /Descartar/ }).click();
  // Screenshots (AEGIS_SHOTS=<folder>) inside the real settings dialog, dark theme, at the widths the owner uses.
  if (shots) { await page.reload(); await page.getByText('Tirar a cerveja do freezer', { exact: true }).waitFor(); }
  if (shots) for (const [name, width, height] of [['celular-360', 360, 800], ['celular-390', 390, 844], ['desktop-1280', 1280, 900]]) {
    await page.setViewportSize({ width, height });
    await page.locator('.settings-content').evaluate(node => { node.scrollTop = 0; }); await page.screenshot({ path: join(shots, name + '-lista.png') });
    await page.locator('.settings-content').evaluate(node => { node.scrollTop = node.scrollHeight; }); await page.screenshot({ path: join(shots, name + '-lista-fim.png') });
    await page.locator('.settings-content').evaluate(node => { node.scrollTop = 0; });
    const adiar = page.locator('#reminder-rang').getByRole('button', { name: 'Adiar', exact: true }); await adiar.click(); await page.screenshot({ path: join(shots, name + '-adiar.png') }); await adiar.click();
    // The abandoned-habit question on its series card: as stored, then with the longest title the server lets through (80 characters plus the ellipsis).
    const ask = page.locator('#series-pills .habit-ask'); await ask.scrollIntoViewIfNeeded(); await page.screenshot({ path: join(shots, name + '-habito.png') });
    assert.equal(await ask.evaluate(node => node.scrollWidth <= node.clientWidth + 1), true);
    await ask.locator('small').evaluate(node => { node.textContent = '"' + 'Tomar o remédio da manhã com água e depois anotar a pressão no caderno azul da mesa…'.slice(0, 80) + '" está há dias sem Feito. Pauso?'; });
    await page.screenshot({ path: join(shots, name + '-habito-longo.png') }); assert.equal(await ask.evaluate(node => node.scrollWidth <= node.clientWidth + 1), true);
    await page.locator('.settings-content').evaluate(node => { node.scrollTop = 0; });
    await page.getByRole('button', { name: 'Selecionar', exact: true }).click();
    for (const id of ['rang', 'loud']) await page.locator('#reminder-' + id).getByLabel(/^Selecionar /).check();
    await page.screenshot({ path: join(shots, name + '-selecionar.png') }); await page.getByRole('button', { name: 'Sair de Selecionar' }).click();
    // The place editor with the wait and the hour (delivery 6), and the place rule it makes.
    await page.getByRole('button', { name: 'Por lugar', exact: true }).first().click();
    await page.locator('.reminder-editor').getByLabel('O que lembrar').fill('Tirar a roupa da máquina');
    await page.locator('.reminder-editor').locator('select').first().selectOption('enter'); await page.locator('.reminder-editor').getByLabel('Casa', { exact: true }).check();
    await page.locator('.reminder-editor').getByLabel(/^Esperar/).fill('15');
    await page.locator('.reminder-editor').getByLabel(/^Esperar/).scrollIntoViewIfNeeded(); await page.screenshot({ path: join(shots, name + '-lugar-editor.png') });
    await page.locator('.reminder-editor').getByLabel('Insistir até eu responder').scrollIntoViewIfNeeded(); await page.screenshot({ path: join(shots, name + '-lugar-editor-fim.png') });
    await page.locator('.reminder-editor').getByRole('button', { name: 'Cancelar', exact: true }).click(); await page.getByRole('button', { name: /Descartar/ }).click();
    await page.locator('#geofence-g2').scrollIntoViewIfNeeded(); await page.screenshot({ path: join(shots, name + '-lugar-lista.png') });
  }
  // The place rule says what it adds to the plain arrival.
assert.match(await page.locator('#geofence-g2').innerText(), /Espera 15 min depois de chegar · só depois de \d\d\/\d\d[^\n]* · insiste · 2 itens/i); assert.doesNotMatch(await page.locator('#geofence-g1').innerText(), /Espera|insiste|itens/i);
  // Four controls fit in a row at 360 px without overflowing the card.
  await page.setViewportSize({ width: 360, height: 800 });
  assert.equal(await page.locator('#reminder-rang').evaluate(node => node.scrollWidth <= node.clientWidth + 1), true);
  assert.equal(await page.locator('.settings-dialog').evaluate(node => node.scrollWidth <= node.clientWidth + 1), true);
  assert.deepEqual(pageErrors, []);
  console.log(JSON.stringify({ passed: 1, pageErrors }));
} finally { await browser?.close(); await server.close(); }
