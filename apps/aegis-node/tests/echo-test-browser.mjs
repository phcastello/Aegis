// Copyright (C) 2026-2027 Pedro Hasson Castello. All rights reserved.

import assert from 'node:assert/strict';
import { createRequire } from 'node:module';
import { mkdirSync, readdirSync, readFileSync } from 'node:fs';
import { fileURLToPath, pathToFileURL } from 'node:url';
import { createServer as createNetServer } from 'node:net';
import { join } from 'node:path';

// UI integration only. The native side is a script here; this proves the screen, not the microphone.
// AEGIS_ECHO_TEST_SHOTS=<directory> also saves a screenshot of each state at 360 and 390 px.
// The page is served with the app's real content security policy, played with the real Audio element, and every button gets a real touch.
const shots = process.env.AEGIS_ECHO_TEST_SHOTS;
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
// The policy the packaged app enforces (tauri.conf.json), except that the dev server needs to reach itself for connect-src.
const conf = JSON.parse(readFileSync(new URL('../src-tauri/tauri.conf.json', import.meta.url), 'utf8')).app.security;
const connect = /connect-src [^;]+/.exec(conf.devCsp)[0];
const csp = conf.csp.replace(/connect-src [^;]+/, connect);
assert.match(csp, /media-src 'self' blob:(;|$)/, 'the real policy allows only blob: media');
// Five seconds of silence, 16 kHz mono, so the real element can decode it and is still playing when Parar is touched.
const wav = (() => { const n = 16000 * 5, b = Buffer.alloc(44 + n * 2); b.write('RIFF', 0); b.writeUInt32LE(36 + n * 2, 4); b.write('WAVEfmt ', 8); b.writeUInt32LE(16, 16); b.writeUInt16LE(1, 20); b.writeUInt16LE(1, 22);
  b.writeUInt32LE(16000, 24); b.writeUInt32LE(32000, 28); b.writeUInt16LE(2, 32); b.writeUInt16LE(16, 34); b.write('data', 36); b.writeUInt32LE(n * 2, 40); return b.toString('base64'); })();
const browser = await chromium.launch({ executablePath: executable, headless: true });

// UI integration only. The native side is a script here; this proves the screen and the bridge calls, not the microphone or the vibration.
const ID = n => `00000000-0000-4000-8000-00000000000${n}`;
const clip = (n, block, withCall = true, level = -28) => ({ id: ID(n), situation: 'shower', speaker: 'woman', withCall, at: Date.UTC(2026, 11, 31, 12, n), level, block });

try {
  for (const width of [320, 360, 390]) {
    const context = await browser.newContext({ viewport: { width, height: 780 }, hasTouch: true });
    await context.route(origin + '/', async route => { const response = await route.fetch(); await route.fulfill({ response, headers: { ...response.headers(), 'content-security-policy': csp } }); });
    await context.route('**/api/**', route => route.fulfill({ status: 503, contentType: 'application/json', body: '{}' }));
    await context.addInitScript(wavData => {
      localStorage.setItem('aegis.voice.autoSpeak', 'false');
      const ready = { enabled: true, diagnostic: false, assistantSelected: true, permissionGranted: true, modelReady: true, captureConfirmed: true, status: 'listening', message: 'Escutando.', modelName: 'Modelo de teste',
        collection: { enabled: true, ready: true, status: 'ready', limitMiB: 100, bytes: 3145728, skippedEvents: 0 } };
      const idle = { status: 'idle', reason: null, collection: true, kept: 0, waiting: 0, sendStatus: 'ready', step: null, record: null };
      window.sim = { calls: [], ready: { ...ready }, echo: { status: 'idle', reason: null, collection: true, kept: 0, waiting: 0, sendStatus: 'ready', step: null, echo: null, stages: { speaker_builtin: 0, speaker_own: 0, headphones: 0 } }, clips: [], played: [], violations: [] };
      // Nothing is faked: the real Audio element plays; play() is only wrapped to note what source really started.
      const play = HTMLMediaElement.prototype.play;
      HTMLMediaElement.prototype.play = function () { const src = this.src.slice(0, 5); const started = play.call(this); started.then(() => window.sim.played.push(src), error => window.sim.violations.push('play ' + error.name)); return started; };
      document.addEventListener('securitypolicyviolation', event => window.sim.violations.push(event.violatedDirective + ' ' + event.blockedURI.slice(0, 20)));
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
        if (args.operation.startsWith('echoTest')) {
          const sim = window.sim;
          sim.calls.push({ ...args });
          if (args.operation === 'echoTestList') return { clips: sim.clips };
          if (args.operation === 'echoTestClip') return { wav: window.sim.wav };
          if (args.operation === 'echoTestDiscard') sim.clips = args.callArg === 'all' ? [] : sim.clips.filter(c => c.id !== args.callArg);
          if (args.operation === 'echoTestSend') { sim.echo = { ...sim.echo, waiting: sim.clips.length, sendStatus: 'waiting' }; sim.clips = []; }
          if (args.operation === 'echoTestStart') sim.echo = { ...sim.echo, status: 'running', reason: null, step: { kind: 'preparing', secondsLeft: 0, index: 0, phrase: null, next: null },
            echo: { way: args.callArg || sim.echo.echo?.way || 'speaker_builtin', stage: 0 } };
          if (args.operation === 'echoTestStart' && sim.startAs) sim.echo = { ...sim.echo, ...sim.startAs };
          if (args.operation === 'echoTestPause') sim.echo = { ...sim.echo, status: 'stopped', reason: 'paused', step: null };
          if (args.operation === 'echoTestEnd') sim.echo = { ...sim.echo, status: 'idle', reason: null, step: null, echo: null };
          return { ...sim.echo, kept: sim.clips.length };
        }
        window.sim.calls.push({ ...args });
        return window.sim.ready;
      } };
      window.sim.wav = wavData;
    }, wav);
    const page = await context.newPage();
    const failures = [];
    page.on('pageerror', error => failures.push(error.message));
    await page.goto(origin);
    await page.getByRole('button', { name: 'Abrir histórico', exact: true }).tap();
    await page.getByRole('button', { name: 'Configurações da Aegis', exact: true }).tap();
    const settings = page.getByRole('dialog', { name: 'Configurações', exact: true });
    const item = settings.getByRole('button', { name: 'Áudio e voz', exact: true });
    if (!await item.isVisible()) await settings.getByRole('button', { name: 'Voltar', exact: true }).tap();
    await item.tap();
    const hf = page.getByRole('region', { name: 'Hands-free', exact: true });
    const toggle = hf.getByRole('button', { name: 'Teste de eco', exact: true });
    await toggle.waitFor();
    const operations = () => page.evaluate(() => window.sim.calls.map(call => call.operation).filter(name => name.startsWith('echoTest') && name !== 'echoTestState' && name !== 'echoTestList'));
    const last = () => page.evaluate(() => window.sim.calls.filter(call => call.operation.startsWith('echoTest') && call.operation !== 'echoTestState' && call.operation !== 'echoTestList').at(-1));
    const sim = value => page.evaluate(next => { window.sim.echo = { ...window.sim.echo, ...next }; }, value);
    const button = (name, exact = true) => page.locator('.echo-test').getByRole('button', { name, exact });
    const shot = async name => {
      if (!shots || width < 360) return;
      await page.locator('.echo-test').evaluate(element => element.scrollIntoView({ block: 'start' }));
      await page.screenshot({ path: join(shots, `echo-${name}-${width}.png`) });
    };
    const nothingOverflows = async label => {
      const overflow = await page.evaluate(() => { const panel = document.querySelector('.echo-test'); const box = panel.getBoundingClientRect();
        return { panel: panel.scrollWidth - panel.clientWidth, page: document.documentElement.scrollWidth - innerWidth, right: box.right - innerWidth }; });
      assert.ok(overflow.panel <= 0 && overflow.page <= 0 && overflow.right <= 0, `${label} overflows at ${width}px: ${JSON.stringify(overflow)}`);
    };
    const wayStep = step => sim({ status: 'running', reason: null, step: { index: 0, phrase: null, next: null, secondsLeft: 0, ...step } });

    // Opening the screen starts nothing, and the first thing said is that it records the surroundings and her voice.
    await toggle.tap();
    await page.locator('.echo-test').waitFor();
    await page.getByText('grava o ambiente em volta', { exact: false }).waitFor();
    await page.getByText('uns 6 no total', { exact: false }).waitFor();
    assert.deepEqual(await operations(), [], 'nothing starts by itself');
    await nothingOverflows('intro'); await shot('intro');
    await button('Voltar').tap();
    assert.equal(await page.locator('.echo-test').count(), 0, 'Voltar closes the screen');
    await toggle.tap();
    await button('Entendi, quero gravar').tap();
    assert.deepEqual(await operations(), [], 'only reads so far');

    // Three ways, in order, each with its own words; a way is started only by its own button.
    for (const name of ['Alto-falante, cancelador do celular', 'Alto-falante, cancelador da Aegis', 'Fone']) await page.locator('.echo-test h5', { hasText: name }).first().waitFor();
    assert.equal(await button('Começar').count(), 3);
    assert.equal(await button('Revisar e enviar (0)').isDisabled(), true);
    await nothingOverflows('ways'); await shot('ways');
    await button('Começar').nth(1).tap();
    await page.waitForFunction(() => window.sim.calls.some(c => c.operation === 'echoTestStart'));
    assert.deepEqual(await last(), { operation: 'echoTestStart', callArg: 'speaker_own' });

    // What the screen asks while it runs is visual only, and the line is the big thing on it.
    await wayStep({ kind: 'ready', secondsLeft: 3 });
    await page.getByText('Prepare-se', { exact: true }).waitFor();
    await wayStep({ kind: 'alone', secondsLeft: 41 });
    await page.getByText('Só ela fala', { exact: true }).waitFor();
    await page.getByText('41', { exact: true }).waitFor();
    await shot('alone');
    await wayStep({ kind: 'lead', index: 4, next: 'nao_e_terca' });
    await page.getByText('Já vem: “não, é terça”', { exact: false }).waitFor();
    await wayStep({ kind: 'line', index: 4, phrase: 'nao_e_terca', next: 'e_amanha', secondsLeft: 2 });
    await page.getByText('Diga: “não, é terça”', { exact: true }).waitFor();
    await page.getByText('Depois: “e amanhã?”', { exact: false }).waitFor();
    await page.getByText('Alto-falante, cancelador da Aegis · frase 4 de 12', { exact: true }).waitFor();
    await nothingOverflows('line'); await shot('line');
    await sim({ echo: { way: 'speaker_own', stage: 2 } });

    // The TV waits for the owner: the way asks, and only "Continuar" goes on, with no way name.
    await sim({ status: 'waiting', reason: 'tv', step: null, echo: { way: 'speaker_own', stage: 2 }, stages: { speaker_builtin: 0, speaker_own: 2, headphones: 0 } });
    await page.getByText('Ligue a TV', { exact: false }).waitFor();
    assert.equal(await button('Continuar').count(), 1);
    assert.equal(await button('Começar').first().isDisabled(), true, 'no other way starts while the TV is awaited');
    await shot('tv');
    await button('Continuar').tap();
    await page.waitForFunction(() => window.sim.calls.filter(c => c.operation === 'echoTestStart').length === 2);
    assert.deepEqual(await last(), { operation: 'echoTestStart', callArg: '' });
    await wayStep({ kind: 'tv', secondsLeft: 12 });
    await page.getByText('A TV fala, você não', { exact: true }).waitFor();
    await button('Pausar').tap();
    await page.waitForFunction(() => window.sim.calls.some(c => c.operation === 'echoTestPause'));
    await page.getByText('Pausado.', { exact: false }).waitFor();

    // A way that stopped part way says why, in plain words, and Continuar takes it up where it was.
    await sim({ stages: { speaker_builtin: 0, speaker_own: 1, headphones: 0 }, echo: { way: 'speaker_own', stage: 1 } });
    const resume = page.locator('.echo-test h5', { hasText: 'Alto-falante, cancelador da Aegis' }).locator('..').getByRole('button', { name: 'Continuar', exact: true });
    for (const [reason, words] of [['need_headphones', 'Coloque o fone para esta parte'], ['reading_unavailable', 'voz dela no seu servidor'], ['need_speaker', 'Tire o fone']]) {
      await page.evaluate(code => { window.sim.startAs = { status: 'stopped', reason: code, step: null }; window.sim.calls.length = 0; }, reason);
      await page.locator('.echo-test h5', { hasText: 'Alto-falante, cancelador da Aegis' }).locator('..').getByRole('button').tap();
      await page.waitForFunction(() => window.sim.calls.some(c => c.operation === 'echoTestStart'));
      assert.deepEqual(await last(), { operation: 'echoTestStart', callArg: '' }, 'a way stopped part way continues, it does not start over');
      await page.getByText(words, { exact: false }).waitFor();
    }
    await shot('stopped');
    await page.evaluate(() => { window.sim.startAs = undefined; });
    assert.equal(await resume.count(), 1);

    // All three done: the review plays a clip from a Blob, throws one away and sends only when touched.
    const ID = n => `00000000-0000-4000-8000-00000000000${n}`;
    const clip = (n, way, part, phrase = '') => ({ id: ID(n), way, part, phrase, at: Date.UTC(2027, 0, 2, 12, n), level: n === 3 ? -70 : -30 });
    await page.evaluate(clips => { window.sim.clips = clips; }, [clip(1, 'speaker_own', 'alone'), clip(2, 'speaker_own', 'phrase', 'para'), clip(3, 'headphones', 'tv')]);
    await page.evaluate(() => { window.sim.startAs = { status: 'finished', reason: null, step: null, stages: { speaker_builtin: 3, speaker_own: 3, headphones: 3 }, echo: { way: 'headphones', stage: 3 } }; });
    await resume.tap();
    await page.getByText('Os três jeitos estão gravados', { exact: false }).waitFor();
    await button('Revisar e enviar (3)').tap();
    await page.getByText('Frase: para', { exact: false }).waitFor();
    await page.getByText('quase sem som', { exact: false }).waitFor();
    assert.equal(await page.locator('.echo-test h5').count(), 2, 'grouped by way');
    await nothingOverflows('review'); await shot('review');
    await page.getByRole('button', { name: /^Ouvir Só ela/ }).tap();
    await page.waitForFunction(() => window.sim.played.length > 0);
    assert.deepEqual(await page.evaluate(() => window.sim.played), ['blob:'], 'played from a Blob URL');
    await page.getByRole('button', { name: /^Jogar fora Só ela/ }).tap();
    await page.waitForFunction(() => window.sim.calls.some(c => c.operation === 'echoTestDiscard' && c.callArg === '00000000-0000-4000-8000-000000000001'));
    assert.equal((await operations()).includes('echoTestSend'), false, 'nothing is sent before the button');
    await button('Enviar tudo (2)').tap();
    await page.waitForFunction(() => window.sim.calls.some(c => c.operation === 'echoTestSend'));
    await page.getByText('Nenhuma gravação esperando.', { exact: true }).waitFor();
    // The upload ends later, on the phone: the screen learns it by itself and never says "sent" for a refused clip.
    await page.getByText('Esperando conexão ou enviando.', { exact: true }).waitFor();
    await sim({ sendStatus: 'rejected', waiting: 0 });
    await page.getByText('O servidor recusou uma das gravações.', { exact: true }).waitFor({ timeout: 8000 });
    assert.equal(await page.getByText('Tudo enviado', { exact: false }).count(), 0);
    await button('Voltar').tap();
    assert.deepEqual(await page.evaluate(() => window.sim.violations), [], 'the real content security policy refused nothing');

    // Without the collection the test cannot start and says what to do.
    await page.evaluate(() => { window.sim.startAs = undefined; });
    await sim({ collection: false, status: 'idle', step: null, stages: { speaker_builtin: 0, speaker_own: 0, headphones: 0 }, echo: null, kept: 0 });
    await button('Voltar').tap();
    await toggle.tap();
    await button('Entendi, quero gravar').tap();
    await page.getByText('A coleta de amostras está desligada', { exact: false }).waitFor();
    assert.equal(await button('Começar').first().isDisabled(), true);
    await shot('blocked');
    assert.deepEqual(failures, []);
    await context.close();
    console.log(`echo test screen at ${width}px PASS (mock IPC)`);
  }
} finally {
  await browser.close();
  await server.close();
}
