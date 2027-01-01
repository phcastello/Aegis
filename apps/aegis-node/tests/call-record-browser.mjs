// Copyright (C) 2026-2027 Pedro Hasson Castello. All rights reserved.

import assert from 'node:assert/strict';
import { createRequire } from 'node:module';
import { mkdirSync, readdirSync } from 'node:fs';
import { fileURLToPath, pathToFileURL } from 'node:url';
import { createServer as createNetServer } from 'node:net';
import { join } from 'node:path';

// UI integration only. The native side is a script here; this proves the screen, not the microphone.
// AEGIS_CALL_RECORD_SHOTS=<directory> also saves a screenshot of each state at 320 and 412 px.
const shots = process.env.AEGIS_CALL_RECORD_SHOTS;
if (shots) mkdirSync(shots, { recursive: true });
const require = createRequire(new URL('../package.json', import.meta.url));
const clientRequire = createRequire(new URL('../../../packages/aegis-client/package.json', import.meta.url));
const { chromium } = clientRequire('playwright-core');
const { createServer } = await import(pathToFileURL(require.resolve('vite')).href);
const root = fileURLToPath(new URL('../', import.meta.url));
const port = await new Promise((resolve, reject) => {
  const probe = createNetServer();
  probe.once('error', reject);
  probe.listen(0, '127.0.0.1', () => { const { port } = probe.address(); probe.close(error => error ? reject(error) : resolve(port)); });
});
const server = await createServer({ root, server: { host: '127.0.0.1', port, strictPort: false } });
await server.listen();
const origin = `http://127.0.0.1:${server.httpServer.address().port}`;
const executable = process.env.PLAYWRIGHT_CHROMIUM_EXECUTABLE || (() => {
  const base = join(process.env.HOME ?? '', '.cache/ms-playwright');
  const dir = readdirSync(base).filter(name => name.startsWith('chromium-')).sort().at(-1);
  return join(base, dir, 'chrome-linux64/chrome');
})();
const browser = await chromium.launch({ executablePath: executable, headless: true });

// UI integration only. The native side is a script here; this proves the screen and the bridge calls, not the microphone or the vibration.
const ID = n => `00000000-0000-4000-8000-00000000000${n}`;
const clip = (n, block, withCall = true, level = -28) => ({ id: ID(n), situation: 'shower', speaker: 'woman', withCall, at: Date.UTC(2026, 11, 31, 12, n), level, block });

try {
  for (const width of [320, 360]) {
    const context = await browser.newContext({ viewport: { width, height: 780 } });
    await context.route('**/api/**', route => route.fulfill({ status: 503, contentType: 'application/json', body: '{}' }));
    await context.addInitScript(() => {
      localStorage.setItem('aegis.voice.autoSpeak', 'false');
      const ready = { enabled: true, diagnostic: false, assistantSelected: true, permissionGranted: true, modelReady: true, captureConfirmed: true, status: 'listening', message: 'Escutando.', modelName: 'Modelo de teste' };
      const idle = { status: 'idle', reason: null, collection: true, kept: 0, waiting: 0, sendStatus: 'ready', step: null, record: null };
      window.sim = { calls: [], ready: { ...ready }, call: { ...idle }, clips: [], played: [] };
      window.Audio = class { constructor(src) { this.src = src; } play() { window.sim.played.push(this.src.slice(0, 30)); return Promise.resolve(); } pause() {} };
      window.__TAURI_EVENT_PLUGIN_INTERNALS__ = { unregisterListener() {} };
      window.__TAURI_INTERNALS__ = { transformCallback: () => 1, invoke: async (command, args) => {
        if (command === 'plugin:event|listen') return 1;
        if (command === 'runtime_info') return { platform: 'android', backendUrl: location.origin, version: '0.0.0' };
        if (command === 'node_status') return { state: 'unpaired', node: null, error: null };
        if (command === 'node_notification_settings') return { granted: true, pendingActions: 0, failedActions: 0, actionDiagnosticsAvailable: true, actionDiagnostics: [] };
        if (command === 'node_transport_status') return { transportState: 'offline' };
        if (command === 'node_consume_reminder_open') return { reminderId: null };
        if (command === 'node_list' || command === 'node_places') return [];
        if (command === 'check_android_update' || command === 'check_linux_update') return null;
        if (command === 'check_backend') return { status: 'unavailable', message: null };
        if (command === 'node_settings_open' || command === 'node_hide_keyboard') return;
        if (command !== 'node_hands_free') throw new Error('unexpected command ' + command);
        if (args.operation === 'conversationChanges') return { generation: '00000000-0000-4000-8000-000000000001', changes: [] };
        if (args.operation.startsWith('callRecord')) {
          if (args.operation !== 'callRecordState') window.sim.calls.push({ ...args });
          const sim = window.sim;
          if (args.operation === 'callRecordList') return { clips: sim.clips };
          if (args.operation === 'callRecordClip') return { wav: 'UklGRg==' };
          if (args.operation === 'callRecordDiscard') sim.clips = args.callArg === 'all' ? [] : sim.clips.filter(c => c.id !== args.callArg);
          if (args.operation === 'callRecordSend') { sim.call = { ...sim.call, waiting: sim.clips.length, sendStatus: 'waiting' }; sim.clips = []; }
          if (args.operation === 'callRecordStart') sim.call = { ...sim.call, status: 'running', reason: null, step: { kind: 'preparing', secondsLeft: 0 } };
          if (args.operation === 'callRecordPause') sim.call = { ...sim.call, status: 'stopped', reason: 'paused', step: null };
          if (args.operation === 'callRecordEnd') sim.call = { ...sim.call, status: 'idle', reason: null, step: null, record: null };
          return { ...sim.call, kept: sim.clips.length };
        }
        window.sim.calls.push({ ...args });
        return window.sim.ready;
      } };
    });
    const page = await context.newPage();
    const failures = [];
    page.on('pageerror', error => failures.push(error.message));
    await page.goto(origin);
    await page.getByRole('button', { name: 'Abrir histórico', exact: true }).click();
    await page.getByRole('button', { name: 'Configurações da Aegis', exact: true }).click();
    const settings = page.getByRole('dialog', { name: 'Configurações', exact: true });
    const item = settings.getByRole('button', { name: 'Áudio e voz', exact: true });
    if (!await item.isVisible()) await settings.getByRole('button', { name: 'Voltar', exact: true }).click();
    await item.click();
    const hf = page.getByRole('region', { name: 'Hands-free', exact: true });
    const toggle = hf.getByRole('button', { name: 'Gravar chamadas', exact: true });
    await toggle.waitFor();
    const operations = () => page.evaluate(() => window.sim.calls.map(call => call.operation).filter(name => name.startsWith('callRecord')));
    const last = () => page.evaluate(() => window.sim.calls.filter(call => call.operation.startsWith('callRecord')).at(-1));
    const sim = value => page.evaluate(next => { window.sim.call = { ...window.sim.call, ...next }; }, value);
    const button = (name, exact = true) => page.locator('.call-record').getByRole('button', { name, exact });
    const shot = async name => {
      if (!shots) return;
      await page.locator('.call-record').evaluate(element => element.scrollIntoView({ block: 'start' }));
      await page.screenshot({ path: join(shots, `record-${name}-${width}.png`) });
    };
    const nothingOverflows = async label => {
      const overflow = await page.evaluate(() => { const panel = document.querySelector('.call-record'); const box = panel.getBoundingClientRect();
        return { panel: panel.scrollWidth - panel.clientWidth, page: document.documentElement.scrollWidth - innerWidth, right: box.right - innerWidth }; });
      assert.ok(overflow.panel <= 0 && overflow.page <= 0 && overflow.right <= 0, `${label} overflows at ${width}px: ${JSON.stringify(overflow)}`);
    };

    // Opening the screen starts nothing, and the first thing said is that it records the surroundings.
    await toggle.click();
    await page.locator('.call-record').waitFor();
    await page.getByText('grava o ambiente em volta', { exact: false }).waitFor();
    assert.deepEqual(await operations(), [], 'nothing starts by itself');
    await nothingOverflows('intro'); await shot('intro');
    await button('Voltar').click();
    assert.equal(await page.locator('.call-record').count(), 0, 'Voltar closes the screen');
    await toggle.click();
    await button('Entendi, quero gravar').click();

    // Every choice button is really clicked and shows it is pressed.
    const SITUATIONS = ['Perto', 'Longe', 'Outro cômodo', 'TV ligada', 'Chuveiro', 'Ventilador', 'Falando baixo', 'Com sono', 'Com pressa', 'Na rua', 'Outra'];
    for (const name of [...SITUATIONS, 'Eu', 'Outro homem', 'Uma mulher', 'A palavra Aegis', 'Outras coisas', '10', '20', '30', '50']) {
      await button(name).click();
      assert.equal(await button(name).getAttribute('aria-pressed'), 'true', name);
      assert.ok((await button(name).boundingBox()).height >= 44, `${name} is big enough to touch`);
    }
    await button('Chuveiro').click(); await button('Uma mulher').click(); await button('Outras coisas').click(); await button('10').click();
    assert.equal(await button('Perto').getAttribute('aria-pressed'), 'false');
    await nothingOverflows('choices'); await shot('choose');
    await button('Começar a gravar').click();
    await page.waitForFunction(() => window.sim.calls.some(c => c.operation === 'callRecordStart'));
    assert.deepEqual(await last(), { operation: 'callRecordStart', callArg: 'shower|woman|other|10' });

    // What the screen asks while the block runs: visual only.
    const record = done => ({ done, target: 10, situation: 'shower', speaker: 'woman', withCall: false });
    for (const [kind, big, secondsLeft] of [['ready', 'Prepare-se', 5], ['rest', 'Aguarde', 2], ['ask', 'Agora: diga outra coisa', 1], ['call', 'Agora: diga outra coisa', 3]]) {
      await sim({ status: 'running', step: { kind, secondsLeft }, record: record(3), kept: 3 });
      await page.getByText(big, { exact: true }).waitFor({ timeout: 3000 });
      await page.getByText('3 de 10 chamadas guardadas', { exact: true }).waitFor();
      await nothingOverflows(kind); await shot(`running-${kind}`);
    }
    await sim({ step: { kind: 'call', secondsLeft: 3 }, record: { ...record(3), withCall: true } });
    await page.getByText('Agora: diga “Aegis”', { exact: true }).waitFor({ timeout: 3000 });
    await button('Pausar').click();
    await page.waitForFunction(() => window.sim.calls.some(c => c.operation === 'callRecordPause'));
    await page.getByText('Pausado. A escuta da Aegis já voltou ao normal.', { exact: true }).waitFor({ timeout: 3000 });
    await page.getByText('Bloco parado: Chuveiro, Uma mulher, a palavra Aegis. 3 de 10 chamadas guardadas.', { exact: true }).waitFor();
    await shot('paused');
    await button('Continuar').click();
    await page.waitForFunction(() => window.sim.calls.filter(c => c.operation === 'callRecordStart').length === 2);
    assert.deepEqual(await last(), { operation: 'callRecordStart', callArg: '' });
    await sim({ status: 'running', step: { kind: 'rest', secondsLeft: 2 }, record: record(4) });
    await page.getByText('4 de 10 chamadas guardadas', { exact: true }).waitFor({ timeout: 3000 });
    await button('Encerrar').click();
    await page.waitForFunction(() => window.sim.calls.filter(c => c.operation === 'callRecordEnd').length === 1);
    await button('Começar a gravar').click(); // a new block, then paused and closed with "Encerrar bloco"
    await sim({ status: 'running', step: { kind: 'rest', secondsLeft: 2 }, record: record(4) });
    await page.evaluate(() => { window.sim.clips = [1, 2].map(n => ({ id: `00000000-0000-4000-8000-00000000000${n}`, situation: 'shower', speaker: 'woman', withCall: true, at: Date.UTC(2026, 11, 31, 12, n), level: n === 2 ? -70 : -28, block: 'a' }))
      .concat([3, 4].map(n => ({ id: `00000000-0000-4000-8000-00000000000${n}`, situation: 'tv_on', speaker: 'me', withCall: false, at: Date.UTC(2026, 11, 31, 13, n), level: -30, block: 'b' }))); });
    await button('Pausar').click();
    await button('Encerrar bloco').click();
    await page.waitForFunction(() => window.sim.calls.filter(c => c.operation === 'callRecordEnd').length === 2);
    await button('Começar a gravar').waitFor();

    // Review: hear, throw away one, throw away a block, send.
    await button('Revisar e enviar (4)').click();
    await page.getByText('Nada sobe antes de você tocar em “Enviar”.', { exact: false }).waitFor();
    assert.equal(await page.locator('.call-record-list li').count(), 4);
    await page.getByText('quase sem som', { exact: false }).waitFor();
    await nothingOverflows('review'); await shot('review');
    await page.getByRole('button', { name: /^Ouvir Chuveiro/ }).first().click();
    await page.waitForFunction(() => window.sim.played.length === 1);
    assert.deepEqual(await page.evaluate(() => window.sim.calls.filter(c => c.operation === 'callRecordClip')), [{ operation: 'callRecordClip', callArg: ID(1) }]);
    await page.getByRole('button', { name: /^Parar Chuveiro/ }).first().click();
    await page.getByRole('button', { name: /^Jogar fora Chuveiro.*/ }).nth(1).click();
    await page.waitForFunction(() => window.sim.clips.length === 3);
    assert.deepEqual(await page.evaluate(() => window.sim.calls.filter(c => c.operation === 'callRecordDiscard')), [{ operation: 'callRecordDiscard', callArg: ID(2) }]);
    assert.equal(await page.locator('.call-record-list li').count(), 3);
    await page.getByRole('button', { name: 'Jogar fora este bloco', exact: true }).nth(1).click();
    await page.waitForFunction(() => window.sim.clips.length === 1);
    assert.equal(await page.locator('.call-record-list li').count(), 1);
    await button('Enviar tudo (1)').click();
    await page.waitForFunction(() => window.sim.calls.some(c => c.operation === 'callRecordSend'));
    await page.getByText('Esperando conexão ou enviando.', { exact: true }).waitFor();
    await page.getByText('Nenhuma gravação esperando.', { exact: true }).waitFor();
    assert.equal(await button('Enviar tudo (0)').isDisabled(), true);
    assert.equal(await button('Jogar tudo fora').isDisabled(), true);
    await page.evaluate(() => { window.sim.clips = [1, 2].map(n => ({ id: `00000000-0000-4000-8000-00000000000${n}`, situation: 'far', speaker: 'me', withCall: true, at: 1, level: -30, block: 'c' })); });
    await button('Voltar').click();
    await button('Revisar e enviar (2)').click();
    await button('Jogar tudo fora').click();
    await page.waitForFunction(() => window.sim.calls.some(c => c.operation === 'callRecordDiscard' && c.callArg === '00000000-0000-4000-8000-000000000002'));
    await page.getByText('Nenhuma gravação esperando.', { exact: true }).waitFor();
    await button('Voltar').click();
    await button('Fechar').click();
    assert.equal(await page.locator('.call-record').count(), 0, 'Fechar closes the screen');

    // Without the collection the block cannot start and says what to do.
    await sim({ collection: false, status: 'idle', record: null, kept: 0 });
    await toggle.click();
    await button('Entendi, quero gravar').click();
    await page.getByText('A coleta de amostras está desligada', { exact: false }).waitFor();
    assert.equal(await button('Começar a gravar').isDisabled(), true);
    await shot('blocked');
    assert.deepEqual(failures, []);
    await context.close();
    console.log(`call record screen at ${width}px PASS (mock IPC)`);
  }
} finally {
  await browser.close();
  await server.close();
}
