// Copyright (C) 2026-2027 Pedro Hasson Castello. All rights reserved.

// Run explicitly after `npx vite build`. The real built app, served with the real Tauri content security policy, with a fake phone and
// invented data: the "Iniciativa" screen at 360 and 1280 px in its server error, never-on, no-round-yet, late and filled states,
// every button clicked. AEGIS_SHOTS=<folder> saves a screenshot of each state.
import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';
import { createRequire } from 'node:module';
import { fileURLToPath, pathToFileURL } from 'node:url';

const require = createRequire(new URL('../package.json', import.meta.url));
const { chromium } = createRequire(new URL('../../../packages/aegis-client/package.json', import.meta.url))('playwright-core');
const { preview } = await import(pathToFileURL(require.resolve('vite')).href);
const csp = JSON.parse(readFileSync(new URL('../src-tauri/tauri.conf.json', import.meta.url))).app.security.csp;
const server = await preview({ root: fileURLToPath(new URL('../', import.meta.url)), preview: { host: '127.0.0.1', port: 5393, strictPort: false, headers: { 'Content-Security-Policy': csp } } });
const origin = `http://127.0.0.1:${server.httpServer.address().port}`;
const browser = await chromium.launch({ executablePath: process.env.CHROME_PATH || undefined, headless: true });
const subject = (name, date, told, why, next, question = null, waiting = false) => ({ subject: name, question, date, told, why, next, waiting });
const status = (extra = {}) => ({
  recent: [], nextRunAt: '2027-01-02T13:10:00+00:00', covered: 230, pool: 1382, problem: null, looks: [], passSince: '2026-12-25', late: false, boundDays: 14,
  subjects: [
    subject('Regras de um exame nacional', '2026-12-25', false, 'a pesquisa não achou fonte oficial', '2027-02-23', 'Quais são as regras públicas do exame nacional para concluintes?'),
    subject('Prazo de um imposto anual', '2026-12-30', true, 'era novidade que valia para você', '2027-03-01', 'Qual é o prazo público de entrega da declaração anual?'),
    subject('Assunto com dado pessoal', '2026-12-31', false, 'a pergunta teria dado pessoal, então não pesquisei', '2027-01-07'),
    subject('Assunto com dado pessoal (não mostrado)', '2026-12-31', false, 'achei que não valia avisar agora', null, 'Quais são as regras públicas de transferência?'),
    subject('Renovação de um documento', '2026-12-31', false, 'guardei o aviso: espero a conversa terminar para te contar', '2027-03-01', 'Qual é o prazo público de renovação do documento?', true),
    subject('Um assunto com um nome bem comprido para conferir que a linha quebra no celular sem empurrar nada para fora da tela', '2026-12-31', false, 'achei que não valia avisar agora', null),
  ],
  ...extra,
});
const modes = {
  error: null,
  none: { state: 'none', status: null },
  waiting: { state: 'active', status: null },
  empty: { state: 'active', status: status({ covered: 0, pool: 0, passSince: null, subjects: [] }) },
  late: { state: 'active', status: status({ late: true, problem: 'a pesquisa na internet falhou' }) },
  data: { state: 'active', status: status() },
  // Paused: the server sends no next look and no late, and the screen shows none even if a fixture still carries them.
  paused: { state: 'paused', status: status({ covered: 1382, late: true, problem: 'a pesquisa na internet falhou' }) },
  pausedClean: { state: 'paused', status: status({ covered: 1382, nextRunAt: null }) },
  tooBig: { state: 'active', status: status({ late: true, longestWaitDays: 18, tooBig: true, memoryChars: 1370000, readableChars: 1487000 }) },
};
try {
  for (const viewport of [{ width: 360, height: 740 }, { width: 1280, height: 800 }]) {
    const page = await browser.newPage({ viewport }); page.setDefaultTimeout(12000);
    const violations = [];
    // The app's other background fetches to /api are refused by connect-src here (the phone reaches the server through ipc);
    // the screen itself must not break a script, style or image rule.
    page.on('console', message => { if (/Content Security Policy/i.test(message.text()) && !/connect-src|\/api\//.test(message.text())) violations.push(message.text()); });
    await page.addInitScript(() => {
      window.mode = 'error'; window.calls = 0; window.modes = null;
      window.__TAURI_EVENT_PLUGIN_INTERNALS__ = { unregisterListener() {} };
      let id = 1;
      window.__TAURI_INTERNALS__ = { transformCallback: () => id++, invoke: async command => {
        if (command === 'runtime_info') return { platform: 'android', backendUrl: location.origin, version: '0.10.0-unstable.1' };
        if (command === 'node_status') return { state: 'unpaired', node: null, error: null };
        if (command === 'node_initiative') {
          window.calls++;
          if (window.mode === 'error') throw 'O servidor respondeu com erro (500).';
          return window.modes[window.mode];
        }
        if (command === 'node_list') return [];
        if (command === 'check_backend') return { status: 'unavailable', message: null };
        if (command.startsWith('plugin:event|')) return 0;
        throw new Error(`Unavailable in this test: ${command}`);
      } };
    });
    await page.addInitScript(data => { window.modes = data; }, modes);
    await page.route('**/api/**', route => route.fulfill({ status: 503, contentType: 'application/json', body: '{}' }));
    await page.goto(origin);
    const settings = page.locator('button', { hasText: 'Configurações' }).first();
    await settings.waitFor({ state: 'attached' }); await settings.evaluate(button => button.click());
    const dialog = page.getByRole('dialog', { name: 'Configurações', exact: true });
    await dialog.getByRole('button', { name: 'Iniciativa', exact: true }).click();
    const shot = async name => { if (process.env.AEGIS_SHOTS) { await page.evaluate(() => document.querySelectorAll('*').forEach(node => { if (node.scrollTop) node.scrollTop = 0; })); await page.screenshot({ path: `${process.env.AEGIS_SHOTS}/${name}-${viewport.width}.png` }); } };
    const covered = () => dialog.locator('button:visible').evaluateAll(buttons => buttons.filter(button => {
      button.scrollIntoView({ block: 'center' });
      const box = button.getBoundingClientRect();
      const hit = document.elementFromPoint(box.x + box.width / 2, box.y + box.height / 2);
      return !(hit && button.contains(hit));
    }).map(button => button.textContent.trim() || button.getAttribute('aria-label')));
    const show = async mode => { await page.evaluate(value => { window.mode = value; }, mode); await dialog.getByRole('button', { name: 'Atualizar' }).click(); };
    // Nothing runs off the side of the screen.
    const fits = async label => assert.ok(await page.evaluate(() => document.documentElement.scrollWidth <= window.innerWidth), `horizontal overflow (${label}) at ${viewport.width} px`);

    await dialog.getByRole('alert').filter({ hasText: 'O servidor respondeu com erro (500).' }).waitFor();
    assert.equal(await dialog.getByText('O que investiguei').count(), 0);
    assert.deepEqual(await covered(), [], `covered buttons (error) at ${viewport.width} px`);
    await shot('iniciativa-erro');

    await show('none');
    await dialog.getByText('A iniciativa não está ligada.', { exact: false }).waitFor();
    assert.equal(await dialog.getByRole('alert').count(), 0);
    await shot('iniciativa-desligada');

    await show('waiting');
    await dialog.getByText('Ainda não olhei nada.', { exact: false }).waitFor();
    await shot('iniciativa-sem-olhada');

    await show('empty');
    await dialog.getByText('Ainda não passei pelas suas memórias.').waitFor();
    await dialog.getByText('Ainda não investiguei nenhum assunto.').waitFor();
    await shot('iniciativa-vazia');

    await show('data');
    await dialog.getByText('Já passei por 230 de 1.382 memórias desde 25/12/2026.').waitFor();
    await dialog.getByText('a cada 14 dias', { exact: false }).waitFor();
    await dialog.getByText('no mais tardar, até 02/01/2027 às 10:10.').waitFor();
    await dialog.getByText('Regras de um exame nacional').waitFor();
    await dialog.getByText('25/12/2026 · Fiquei em silêncio · a pesquisa não achou fonte oficial').waitFor();
    await dialog.getByText('30/12/2026 · Avisei · era novidade que valia para você').waitFor();
    await dialog.getByText('Volto a olhar em 23/02/2027.').waitFor();
    // A notice found and still held is "Aviso guardado", never "Avisei"; a title the personal-data check refused shows the neutral text.
    await dialog.getByText('31/12/2026 · Aviso guardado · guardei o aviso: espero a conversa terminar para te contar').waitFor();
    assert.equal(await dialog.getByText('Avisei', { exact: false }).count(), 1);
    await dialog.getByText('Assunto com dado pessoal (não mostrado)', { exact: true }).waitFor();
    // The public question shows only where the server sent one; the refused subject has none.
    await dialog.getByText('Pergunta pública: Quais são as regras públicas do exame nacional para concluintes?').waitFor();
    assert.equal(await dialog.getByText('Pergunta pública:').count(), 4);
    assert.equal(await dialog.getByRole('alert').count(), 0);
    assert.deepEqual(await covered(), [], `covered buttons (data) at ${viewport.width} px`);
    await fits('data');
    await shot('iniciativa-cheia');

    await show('late');
    await dialog.getByRole('alert').filter({ hasText: 'Estou atrasada' }).waitFor();
    await dialog.getByRole('alert').filter({ hasText: 'Falha atual: a pesquisa na internet falhou.' }).waitFor();
    await fits('late');
    await shot('iniciativa-atrasada');

    await show('tooBig');
    await dialog.getByRole('alert').filter({ hasText: 'grandes demais para eu passar por todas a cada 14 dias' }).waitFor();
    await dialog.getByRole('alert').filter({ hasText: 'há 18 dias sem ser lida' }).waitFor();
    assert.equal(await dialog.getByText('servidor parado', { exact: false }).count(), 0);
    await fits('too big');
    await shot('iniciativa-memoria-grande');

    for (const mode of ['paused', 'pausedClean']) {
      await show(mode);
      await dialog.getByText('A iniciativa está pausada.', { exact: false }).waitFor();
      await dialog.getByText('Passei por todas as 1.382 memórias neste ciclo desde 25/12/2026.').waitFor();
      // Paused: no next look, no late warning, no failure report.
      assert.equal(await dialog.getByText('Olho de novo', { exact: false }).count(), 0, `next look shown while paused (${mode})`);
      assert.equal(await dialog.getByText('Ainda não há uma próxima olhada', { exact: false }).count(), 0);
      assert.equal(await dialog.getByText('Estou atrasada', { exact: false }).count(), 0, `late shown while paused (${mode})`);
      assert.equal(await dialog.getByRole('alert').count(), 0, `alert shown while paused (${mode})`);
    }
    await shot('iniciativa-pausada');
    assert.deepEqual(await covered(), [], `covered buttons (paused) at ${viewport.width} px`);
    assert.equal(await page.evaluate(() => window.calls), 9);
    assert.deepEqual(violations, [], 'content security policy violations');
    await page.close();
  }
  console.log('initiative screen OK');
} finally { await browser.close(); await server.close(); }
