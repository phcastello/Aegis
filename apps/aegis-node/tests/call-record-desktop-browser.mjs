// Copyright (C) 2026-2027 Pedro Hasson Castello. All rights reserved.

import assert from 'node:assert/strict';
import { createRequire } from 'node:module';
import { mkdirSync, readdirSync, readFileSync } from 'node:fs';
import { fileURLToPath, pathToFileURL } from 'node:url';
import { createServer as createNetServer } from 'node:net';
import { join } from 'node:path';

// UI integration only. The native side is a script here; this proves the screen, not the microphone.
// AEGIS_CALL_RECORD_SHOTS=<directory> also saves a screenshot of each state at a Windows window width.
// The page is served with the app's real content security policy, played with the real Audio element, and every button gets a real touch.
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
// The policy the packaged app enforces (tauri.conf.json), except that the dev server needs to reach itself for connect-src.
const conf = JSON.parse(readFileSync(new URL('../src-tauri/tauri.conf.json', import.meta.url), 'utf8')).app.security;
const connect = /connect-src [^;]+/.exec(conf.devCsp)[0];
const csp = conf.csp.replace(/connect-src [^;]+/, connect);
assert.match(csp, /media-src 'self' blob:(;|$)/, 'the real policy allows only blob: media');
// Five seconds of silence, 16 kHz mono, so the real element can decode it and is still playing when Parar is touched.
const wav = (() => { const n = 16000 * 5, b = Buffer.alloc(44 + n * 2); b.write('RIFF', 0); b.writeUInt32LE(36 + n * 2, 4); b.write('WAVEfmt ', 8); b.writeUInt32LE(16, 16); b.writeUInt16LE(1, 20); b.writeUInt16LE(1, 22);
  b.writeUInt32LE(16000, 24); b.writeUInt32LE(32000, 28); b.writeUInt16LE(2, 32); b.writeUInt16LE(16, 34); b.write('data', 36); b.writeUInt32LE(n * 2, 40); return b.toString('base64'); })();
const browser = await chromium.launch({ executablePath: executable, headless: true });

// Windows and Fedora share the screen and the operations of the phone; what differs is the text (no vibration, "computador") and that the detector needs not be installed.
const ID = n => `00000000-0000-4000-8000-00000000000${n}`;
const clip = (n, withCall = true, level = -28) => ({ id: ID(n), situation: 'shower', speaker: 'woman', withCall, at: Date.UTC(2027, 0, 1, 12, n), level, block: 'b1' });

try {
  for (const platform of ['windows', 'linux']) {
    const context = await browser.newContext({ viewport: { width: 1100, height: 900 } });
    await context.route(origin + '/', async route => { const response = await route.fetch(); await route.fulfill({ response, headers: { ...response.headers(), 'content-security-policy': csp } }); });
    await context.route('**/api/**', route => route.fulfill({ status: 503, contentType: 'application/json', body: '{}' }));
    await context.addInitScript(({ wavData, platform }) => {
      localStorage.setItem('aegis.voice.autoSpeak', 'false');
      // The detector is NOT installed and the listening is off: recording must still be offered.
      const ready = { enabled: false, diagnostic: false, assistantSelected: true, permissionGranted: true, modelReady: false, captureConfirmed: false, status: 'disabled', message: 'Escuta desligada.', generation: 1,
        wakeSync: { enabled: true, status: 'ready', pendingEvents: 0, rejectedEvents: 0, pendingBytes: 0, maximumBytes: 104857600, skippedEvents: 0 } };
      const idle = { status: 'idle', reason: null, collection: true, kept: 0, waiting: 0, sendStatus: 'ready', step: null, record: null };
      window.sim = { calls: [], call: { ...idle }, clips: [], violations: [], wav: wavData };
      document.addEventListener('securitypolicyviolation', event => window.sim.violations.push(event.violatedDirective + ' ' + event.blockedURI.slice(0, 20)));
      window.__TAURI_EVENT_PLUGIN_INTERNALS__ = { unregisterListener() {} };
      window.__TAURI_INTERNALS__ = { transformCallback: () => 1, invoke: async (command, args) => {
        if (command === 'plugin:event|listen') return 1;
        if (command === 'runtime_info') return { platform, backendUrl: location.origin, version: '0.0.0' };
        if (command === 'node_status') return { state: 'unpaired', node: null, error: null };
        if (command === 'node_notification_settings') return { granted: true, pendingActions: 0, failedActions: 0, actionDiagnosticsAvailable: true, actionDiagnostics: [] };
        if (command === 'node_transport_status') return { transportState: 'offline' };
        if (command === 'node_consume_reminder_open') return { reminderId: null };
        if (command === 'node_list' || command === 'node_places') return [];
        if (command === 'check_windows_update' || command === 'check_linux_update' || command === 'check_android_update') return null;
        if (command === 'check_backend') return { status: 'unavailable', message: null };
        if (command === 'node_settings_open' || command === 'node_hide_keyboard') return;
        if (command !== 'node_hands_free') throw new Error('unexpected command ' + command);
        if (args.operation === 'conversationChanges') return { generation: '00000000-0000-4000-8000-000000000001', changes: [] };
        const sim = window.sim;
        if (!args.operation.startsWith('callRecord')) return ready;
        if (args.operation !== 'callRecordState') sim.calls.push({ ...args });
        if (args.operation === 'callRecordList') return { clips: sim.clips };
        if (args.operation === 'callRecordClip') return { wav: sim.wav };
        if (args.operation === 'callRecordDiscard') sim.clips = args.callArg === 'all' ? [] : sim.clips.filter(c => c.id !== args.callArg);
        if (args.operation === 'callRecordSend') { sim.call = { ...sim.call, waiting: sim.clips.length, sendStatus: 'waiting' }; sim.clips = []; }
        if (args.operation === 'callRecordStart') sim.call = { ...sim.call, status: 'running', reason: null, step: { kind: 'ready', secondsLeft: 5 }, record: { done: 0, target: 20, situation: 'shower', speaker: 'woman', withCall: true } };
        if (args.operation === 'callRecordPause') sim.call = { ...sim.call, status: 'stopped', reason: 'paused', step: null };
        return { ...sim.call, kept: sim.clips.length };
      } };
    }, { wavData: wav, platform });
    const page = await context.newPage();
    const failures = [];
    page.on('pageerror', error => failures.push(error.message));
    await page.goto(origin);
    await page.getByRole('button', { name: 'Configurações da Aegis', exact: true }).click();
    const settings = page.getByRole('dialog', { name: 'Configurações', exact: true });
    const item = settings.getByRole('button', { name: 'Áudio e voz', exact: true });
    if (!await item.isVisible()) await settings.getByRole('button', { name: 'Voltar', exact: true }).click();
    await item.click();
    const hf = page.getByRole('region', { name: 'Hands-free', exact: true });
    const sim = value => page.evaluate(next => { window.sim.call = { ...window.sim.call, ...next }; }, value);
    const shot = async name => { if (shots && platform === 'windows') await page.screenshot({ path: join(shots, `record-${name}-windows.png`) }); };
    const text = async () => (await page.locator('.call-record').innerText());

    // Offered with the detector missing and the listening off; no music test on a computer.
    await hf.getByRole('button', { name: 'Gravar chamadas', exact: true }).click();
    assert.equal(await hf.getByRole('button', { name: 'Teste com música', exact: true }).count(), 0);
    let intro = await text();
    assert.match(intro, /só pela tela/); assert.match(intro, /no computador/); assert.doesNotMatch(intro, /vibra|celular/i);
    await shot('intro');
    await page.locator('.call-record').getByRole('button', { name: 'Entendi, quero gravar', exact: true }).click();
    const start = page.locator('.call-record').getByRole('button', { name: /^Começar/ });
    assert.equal(await start.isDisabled(), false, 'no detector and no listening must not block recording');
    const form = await text();
    assert.match(form, /tela mostra “Prepare-se”/); assert.doesNotMatch(form, /vibra|celular|modelo/i);
    await shot('choose');
    await start.click();
    const started = await page.evaluate(() => window.sim.calls.find(call => call.operation === 'callRecordStart'));
    assert.equal(started.callArg, 'near|me|aegis|20');
    await page.locator('.call-record-stage').waitFor();
    const stage = await text();
    assert.match(stage, /Prepare-se/); assert.doesNotMatch(stage, /vibra|celular/i);
    await shot('ready');
    await sim({ step: { kind: 'rest', secondsLeft: 2 } });
    await page.getByText('A próxima chamada vem logo.').waitFor();
    await sim({ step: { kind: 'call', secondsLeft: 3 } });
    await page.getByText('Agora: diga “Aegis”').waitFor();
    await shot('now');

    // Review: play one clip through the real Audio element, send everything.
    await page.evaluate(([a, b]) => { window.sim.clips = [a, b]; window.sim.call = { ...window.sim.call, status: 'finished', step: null, kept: 2, record: { done: 20, target: 20, situation: 'shower', speaker: 'woman', withCall: true } }; }, [clip(1), clip(2, true, -70)]);
    await page.getByRole('button', { name: /Revisar e enviar/ }).click();
    assert.match(await text(), /quase sem som/);
    await shot('review');
    await page.locator('.call-record').getByRole('button', { name: /Enviar tudo/ }).click();
    const sent = await page.evaluate(() => window.sim.calls.map(call => call.operation));
    assert.ok(sent.includes('callRecordSend'));
    assert.deepEqual(await page.evaluate(() => window.sim.violations), []);
    assert.deepEqual(failures, []);
    await context.close();
  }
} finally {
  await browser.close();
  await server.close();
}
console.log('call record desktop browser: ok');
