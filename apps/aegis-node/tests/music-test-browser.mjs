// Copyright (C) 2026-2027 Pedro Hasson Castello. All rights reserved.

import assert from 'node:assert/strict';
import { createRequire } from 'node:module';
import { mkdirSync, readdirSync } from 'node:fs';
import { fileURLToPath, pathToFileURL } from 'node:url';
import { createServer as createNetServer } from 'node:net';
import { join } from 'node:path';
import { musicTestFixture } from './fixtures/music-test.mjs';

// UI integration only. The native side is a script here; this proves the screen, not the microphone.
// AEGIS_MUSIC_TEST_SHOTS=<directory> also saves a screenshot of each state at 320 and 412 px.
const shots = process.env.AEGIS_MUSIC_TEST_SHOTS;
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
const recording = (kind, done, status = 'running', extra = {}) => ({ status, reason: status === 'stopped' ? 'stopped' : null, send: 'idle', sendable: false, record: { done, total: 30, block: Math.floor(done / 10) + 1, kind: ['calm', 'singing', 'heavy'][Math.floor(done / 10)] }, step: { kind, secondsLeft: 3, distance: 2, attempt: 1, attempts: 10, way: 1, ways: 3, ...extra } });
const running = (kind, extra = {}) => ({ status: 'running', reason: null, send: 'idle', sendable: false, step: { kind, secondsLeft: 3, distance: 2, attempt: 1, attempts: 2, way: 2, ways: 4, ...extra } });

try {
  for (const width of [320, 412]) {
    const context = await browser.newContext({ viewport: { width, height: 780 } });
    await context.route('**/api/**', route => route.fulfill({ status: 503, contentType: 'application/json', body: '{}' }));
    await context.addInitScript(({ fixture }) => {
      localStorage.setItem('aegis.voice.autoSpeak', 'false');
      const ready = { enabled: true, diagnostic: false, assistantSelected: true, permissionGranted: true, modelReady: true, captureConfirmed: true, status: 'listening', message: 'Escutando.', modelName: 'Modelo de teste' };
      window.sim = { calls: [], ready: { ...ready }, music: { status: 'idle', send: 'idle' } };
      window.__TAURI_EVENT_PLUGIN_INTERNALS__ = { unregisterListener() {} };
      window.__TAURI_INTERNALS__ = { transformCallback: () => 1, invoke: async (command, args) => {
        if (command === 'plugin:event|listen') return 1;
        if (command === 'runtime_info') return { platform: 'android', backendUrl: location.origin, version: '0.0.0' };
        if (command === 'node_status') return { state: 'unpaired', node: null, error: null };
        if (command === 'node_notification_settings') return { granted: true, pendingActions: 0, failedActions: 0, actionDiagnosticsAvailable: true, actionDiagnostics: [] };
        if (command === 'node_transport_status') return { transportState: 'offline' };
        if (command === 'node_consume_reminder_open') return { reminderId: null };
        if (command === 'node_list') return [];
        if (command === 'node_places') return [];
        if (command === 'check_android_update' || command === 'check_linux_update') return null;
        if (command === 'check_backend') return { status: 'unavailable', message: null };
        if (command === 'node_settings_open' || command === 'node_hide_keyboard') return;
        if (command !== 'node_hands_free') throw new Error('unexpected command ' + command);
        if (args.operation === 'conversationChanges') return { generation: '00000000-0000-4000-8000-000000000001', changes: [] };
        if (args.operation.startsWith('musicTest')) {
          if (args.operation !== 'musicTestState') window.sim.calls.push({ ...args });
          if (args.operation === 'musicTestStart') window.sim.music = { status: 'running', reason: null, send: 'idle', sendable: false, step: { kind: 'preparing', secondsLeft: 0, distance: 0, attempt: 0, attempts: 2, way: 1, ways: 4 } };
          if (args.operation === 'musicTestStop' && !window.sim.music.record) window.sim.music = { ...fixture, status: 'stopped', reason: 'stopped', result: { ...fixture.result, status: 'stopped', reason: 'stopped', ways: fixture.result.ways.slice(0, 1) } };
          if (args.operation === 'musicTestSend') window.sim.music = { ...window.sim.music, send: 'sending' };
          return window.sim.music;
        }
        window.sim.calls.push({ ...args });
        return window.sim.ready;
      } };
      window.fixtureResult = fixture;
    }, { fixture: musicTestFixture() });
    const page = await context.newPage();
    const failures = [];
    page.on('pageerror', error => failures.push(error.message));
    await page.goto(origin);
    await page.getByRole('button', { name: 'Abrir histórico', exact: true }).click().catch(async error => { console.error(await page.locator('body').innerText().then(t => t.slice(0, 400)), await page.getByRole('button').evaluateAll(b => b.map(x => x.getAttribute('aria-label') || x.innerText).slice(0, 12))); throw error; });
    await page.getByRole('button', { name: 'Configurações da Aegis', exact: true }).click();
    const settings = page.getByRole('dialog', { name: 'Configurações', exact: true });
    const item = settings.getByRole('button', { name: 'Áudio e voz', exact: true });
    if (!await item.isVisible()) await settings.getByRole('button', { name: 'Voltar', exact: true }).click();
    await item.click();
    const hf = page.getByRole('region', { name: 'Hands-free', exact: true });
    const toggle = hf.getByRole('button', { name: 'Teste com música', exact: true });
    await toggle.waitFor();
    const operations = () => page.evaluate(() => window.sim.calls.map(call => call.operation));
    const sim = value => page.evaluate(next => { window.sim.music = next; }, value);
    const shot = async name => {
      if (!shots) return;
      await page.locator('.music-test').evaluate(element => element.scrollIntoView({ block: 'start' }));
      await page.screenshot({ path: join(shots, `music-test-${name}-${width}.png`) });
    };
    const nothingOverflows = async label => {
      const overflow = await page.evaluate(() => { const panel = document.querySelector('.music-test'); const box = panel.getBoundingClientRect();
        return { panel: panel.scrollWidth - panel.clientWidth, page: document.documentElement.scrollWidth - innerWidth, right: box.right - innerWidth }; });
      assert.ok(overflow.panel <= 0 && overflow.page <= 0 && overflow.right <= 0, `${label} overflows at ${width}px: ${JSON.stringify(overflow)}`);
    };

    // Opening the screen starts nothing.
    await toggle.click();
    const screen = hf.getByRole('region', { name: 'Teste com música' }).or(page.locator('.music-test'));
    await screen.first().waitFor();
    assert.ok(!(await operations()).some(name => name === 'musicTestStart'), 'nothing starts by itself');
    assert.equal(await page.locator('.music-test-steps li').count(), 3);
    await page.getByText('Leva uns 6 minutos', { exact: false }).waitFor();
    await page.getByText('Nada é gravado', { exact: false }).waitFor();
    const start = page.getByRole('button', { name: 'Começar o teste', exact: true });
    assert.equal(await start.isEnabled(), true);
    assert.ok((await start.boundingBox()).height >= 56, 'large buttons for wet hands');
    await nothingOverflows('intro');
    await shot('intro');

    // Step by step while it runs.
    await start.click();
    await page.getByRole('button', { name: 'Parar o teste', exact: true }).waitFor();
    assert.deepEqual((await operations()).filter(name => name.startsWith('musicTest')), ['musicTestStart']);
    for (const [kind, big, extra] of [['music', 'Fique em silêncio', {}], ['prompt', 'Vá para 2 metros do celular', {}], ['call', 'Agora: diga “Aegis”', {}], ['call', 'Agora: diga “Aegis”', { distance: 1 }]]) {
      await sim(running(kind, extra));
      await page.getByText(big, { exact: true }).waitFor({ timeout: 3000 });
      await page.getByText('Etapa 2 de 4', { exact: true }).waitFor();
    }
    await sim(running('call', { distance: 3, secondsLeft: 4 }));
    await page.getByText('A 3 metros do celular. Chamada 1 de 2.', { exact: true }).waitFor({ timeout: 3000 });
    assert.equal(await page.locator('.music-test-count').innerText(), '4');
    await nothingOverflows('call');
    await shot('call');
    await sim(running('prompt', { distance: 1, secondsLeft: 2 }));
    await page.getByText('Vá para 1 metro do celular', { exact: true }).waitFor({ timeout: 3000 });
    await shot('prompt');
    await sim(running('question'));
    await page.getByText('A música mudou?', { exact: true }).waitFor({ timeout: 3000 });
    assert.equal(await page.locator('.music-test-answers button').count(), 3);
    await nothingOverflows('question');
    await shot('question');
    await page.getByRole('button', { name: 'Mudou um pouco', exact: true }).click();
    assert.deepEqual(await page.evaluate(() => window.sim.calls.filter(c => c.operation === 'musicTestAnswer')), [{ operation: 'musicTestAnswer', musicAnswer: 'little' }]);

    // Stopping at any time.
    await page.getByRole('button', { name: 'Parar o teste', exact: true }).click();
    await page.getByText('Teste parado. Tudo voltou ao normal.', { exact: true }).waitFor();
    assert.ok((await operations()).includes('musicTestStop'));
    assert.equal(await page.getByRole('button', { name: 'Enviar resultado', exact: true }).count(), 1, 'a partial result can still be sent');
    await shot('stopped');

    // A refusal says why in plain words.
    await sim({ status: 'failed', reason: 'no_music', send: 'idle', sendable: false, step: null, result: null });
    await page.getByRole('button', { name: 'Fazer de novo', exact: true }).click();
    await sim({ status: 'failed', reason: 'no_music', send: 'idle', sendable: false, step: null, result: null });
    await page.getByText('Não ouvi música tocando', { exact: false }).waitFor({ timeout: 3000 });
    assert.equal(await page.getByRole('button', { name: 'Enviar resultado' }).count(), 0, 'nothing to send without numbers');
    await shot('no-music');

    // The final result in plain words and the send button.
    await page.getByRole('button', { name: 'Fazer de novo', exact: true }).click();
    await sim(await page.evaluate(() => window.fixtureResult));
    await page.getByText('Terminei. A escuta da Aegis já voltou ao normal.', { exact: true }).waitFor({ timeout: 3000 });
    await page.getByText('A 1 metro: a Aegis acordaria em 1 de 2 chamadas.', { exact: true }).first().waitFor();
    await page.getByText('Não deu para medir: este celular não tem cancelador de eco do fabricante.', { exact: true }).waitFor();
    await page.getByText('Você ainda não deu essa permissão; não medi. Ela não foi pedida agora.', { exact: true }).waitFor();
    await nothingOverflows('summary');
    await shot('summary');
    const send = page.getByRole('button', { name: /Enviar resultado|Enviando…/ });
    await send.click();
    await page.getByRole('button', { name: 'Enviando…', exact: true }).waitFor();
    assert.equal(await page.getByRole('button', { name: 'Enviando…', exact: true }).isDisabled(), true, 'no double send while sending');
    await sim({ ...(await page.evaluate(() => window.fixtureResult)), send: 'failed' });
    await page.getByText('Não consegui enviar.', { exact: false }).waitFor({ timeout: 3000 });
    await shot('send-failed');
    await page.getByRole('button', { name: 'Enviar resultado', exact: true }).click();
    await sim({ ...(await page.evaluate(() => window.fixtureResult)), send: 'sent' });
    await page.getByText('Resultado enviado para o seu servidor.', { exact: true }).waitFor({ timeout: 3000 });
    assert.equal(await page.getByRole('button', { name: 'Enviar resultado', exact: true }).isDisabled(), true, 'sent once; no double send');
    assert.equal((await operations()).filter(name => name === 'musicTestSend').length, 2, 'one send and one deliberate retry');

    // Leaving while it runs stops it (closing the screen, and the app going out of sight).
    await page.getByRole('button', { name: 'Fazer de novo', exact: true }).click();
    await sim(running('call'));
    await page.getByRole('button', { name: 'Parar o teste', exact: true }).waitFor();
    const stopsBefore = (await operations()).filter(name => name === 'musicTestStop').length;
    await page.evaluate(() => { Object.defineProperty(document, 'visibilityState', { value: 'hidden', configurable: true }); document.dispatchEvent(new Event('visibilitychange')); });
    await page.waitForFunction(count => window.sim.calls.filter(c => c.operation === 'musicTestStop').length > count, stopsBefore);
    await page.evaluate(() => { Object.defineProperty(document, 'visibilityState', { value: 'visible', configurable: true }); });
    await page.getByRole('button', { name: 'Fazer de novo', exact: true }).click();
    await sim(running('call'));
    await page.getByRole('button', { name: 'Parar o teste', exact: true }).waitFor();
    const stopsMid = (await operations()).filter(name => name === 'musicTestStop').length;
    await toggle.click();
    await page.waitForFunction(count => window.sim.calls.filter(c => c.operation === 'musicTestStop').length > count, stopsMid);
    assert.equal(await page.locator('.music-test').count(), 0);

    // Recording calls with music: nothing starts before he accepts; blocks ask for the music; pause keeps the count and continues.
    await toggle.click();
    await page.getByRole('button', { name: 'Gravar chamadas com música', exact: true }).click();
    await page.getByText('As gravações ficam só no seu servidor', { exact: false }).waitFor();
    await page.getByText('Você apaga tudo em “Amostras e coleta”', { exact: false }).waitFor();
    assert.equal(await page.getByRole('button', { name: 'Começar a gravar' }).count(), 0);
    assert.ok(!(await operations()).includes('musicTestRecord'));
    await page.getByRole('button', { name: 'Aceito e quero gravar', exact: true }).click();
    await sim(recording('preparing', 0));
    await page.getByRole('button', { name: 'Começar a gravar', exact: true }).click();
    await page.waitForFunction(() => window.sim.calls.some(c => c.operation === 'musicTestRecord'));
    await sim(recording('block', 10, 'running', { distance: 2 }));
    await page.getByText('Troque a música: com cantor', { exact: true }).waitFor({ timeout: 3000 });
    await page.getByText('10 de 30 chamadas guardadas', { exact: true }).waitFor();
    await sim(recording('call', 14, 'running', { distance: 3 }));
    await page.getByText('Agora: diga “Aegis”', { exact: true }).waitFor({ timeout: 3000 });
    await page.getByText('A 3 metros do celular. Bloco 2 de 3 · chamada 15 de 30', { exact: true }).waitFor();
    await page.getByRole('button', { name: 'Pausar', exact: true }).click();
    await page.waitForFunction(() => window.sim.calls.some(c => c.operation === 'musicTestStop'));
    await sim(recording('done', 14, 'stopped'));
    await page.getByText('Pausado. A escuta da Aegis já voltou ao normal.', { exact: true }).waitFor({ timeout: 3000 });
    await page.getByRole('button', { name: 'Continuar', exact: true }).waitFor();
    await shot('record-paused');
    await sim({ status: 'idle', send: 'idle' });
    await toggle.click();

    // Without the microphone permission or the model the test cannot start and says what to do.
    await page.evaluate(() => { window.sim.ready = { ...window.sim.ready, permissionGranted: false }; window.dispatchEvent(new Event('focus')); });
    await hf.getByRole('button', { name: 'Permitir microfone', exact: true }).waitFor();
    await toggle.click();
    await page.getByText('Falta permitir o microfone', { exact: false }).waitFor();
    assert.equal(await page.getByRole('button', { name: /Começar o teste|Fazer de novo/ }).isDisabled(), true);
    await shot('blocked');
    assert.deepEqual(failures, []);
    await context.close();
    console.log(`music test screen at ${width}px PASS (mock IPC)`);
  }
} finally {
  await browser.close();
  await server.close();
}
