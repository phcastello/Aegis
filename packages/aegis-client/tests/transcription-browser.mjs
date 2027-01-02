// Copyright (C) 2026-2027 Pedro Hasson Castello. All rights reserved.

import assert from 'node:assert/strict';
import { createRequire } from 'node:module';
import { readFileSync } from 'node:fs';
import { dirname, join, resolve } from 'node:path';
import { fileURLToPath, pathToFileURL } from 'node:url';
import { chromium } from 'playwright-core';
import { createServer as createNetServer } from 'node:net';

// Integration of the real native App on Android and Windows and its WebView-compatible MediaRecorder/WebAudio.
// getUserMedia is replaced with an oscillator/silence destination. No physical
// capture, native device claim, outbound backend request or paid STT is involved.
const root = resolve(dirname(fileURLToPath(import.meta.url)), '../../..');
const requireNative = createRequire(join(root, 'apps/aegis-node/package.json'));
const { createServer } = await import(pathToFileURL(requireNative.resolve('vite')).href);
const version = JSON.parse(readFileSync(join(root, 'apps/aegis-node/package.json'), 'utf8')).version;
const servers = [];
const browser = await chromium.launch({ executablePath: process.env.PLAYWRIGHT_CHROMIUM_EXECUTABLE, headless: true });
try {
  {
    const port = await new Promise((resolve, reject) => { const probe = createNetServer(); probe.once('error', reject); probe.listen(0, '127.0.0.1', () => { const { port } = probe.address(); probe.close(error => error ? reject(error) : resolve(port)); }); });
    const server = await createServer({ root: join(root, 'apps/aegis-node'), server: { host: '127.0.0.1', port, strictPort: false } });
    await server.listen(); servers.push(server);
    const origin = `http://127.0.0.1:${server.httpServer.address().port}`;
    for (const platform of ['android', 'windows']) {
      if (process.env.TRANSCRIPTION_BROWSER_PLATFORM && process.env.TRANSCRIPTION_BROWSER_PLATFORM !== platform) continue;
      const context = await browser.newContext({ viewport: { width: 1100, height: 900 } });
      let spokenScenario = false;
      let uploads = 0, transcriptionText = 'Texto sintético', transcriptionFailure = false, sendFailure = false, transcriptionGate = null, deletionGate = null, deleted = false;
      const prompts = [], acceptedPrompts = [], speechRequests = [], documents = new Map();
      const conversationId = 'a788174a-fb06-4ce2-8356-ea170f33f6c3';
      const notices = ['Aviso anterior para ouvir.', 'Aviso mais recente.'].map((content, i) => ({
        id: crypto.randomUUID(), conversationId, role: 'assistant', content, isProactive: true, proactiveSequence: i + 1,
        createdAt: new Date(2026, 0, i + 1).toISOString()
      }));
      const conversation = () => ({ id: conversationId, title: 'Voz sintética', createdAt: new Date().toISOString(), updatedAt: new Date().toISOString(), messageCount: acceptedPrompts.length * 2 + notices.length,
        messages: [...notices, ...acceptedPrompts.flatMap((request, index) => [{ id: `user-${index}`, conversationId, role: 'user', content: request.content,
          attachments: request.attachmentUploadIds?.map((id, i) => ({ id: `file-${index}-${i}`, ...documents.get(id).meta })),
          createdAt: new Date().toISOString() }, { id: `assistant-${index}`, conversationId, role: 'assistant', content: 'Resposta sintética.', createdAt: new Date().toISOString() }])] });
      await context.route('**/api/**', async route => {
        const path = new URL(route.request().url()).pathname;
        let body;
        if (path === '/api/health') body = { status: 'ok' };
        else if (path === '/api/voice/status') body = { enabled: spokenScenario, available: spokenScenario };
        else if (path === '/api/voice/speech' && route.request().method() === 'POST') {
          speechRequests.push(route.request().postDataJSON());
          return route.fulfill({ contentType: 'application/octet-stream', body: Buffer.alloc(24000, 16), headers: {
            'X-Aegis-Audio-Format': 'pcm_s16le', 'X-Aegis-Sample-Rate': '24000', 'X-Aegis-Channels': '1'
          } });
        }
        else if (path === '/api/voice/transcription/status') body = { enabled: true, configured: true, maxRecordingSeconds: 90 };
        else if (path === '/api/voice/transcriptions') {
          uploads++;
          if (transcriptionGate) await transcriptionGate;
          if (transcriptionFailure) return route.fulfill({ status: 503, contentType: 'application/json', body: JSON.stringify({ error: 'Falha sintética de transcrição.' }) });
          body = { text: transcriptionText };
        }
        else if (path === '/api/chat/uploads') {
          const meta = route.request().postDataJSON(), id = crypto.randomUUID();
          documents.set(id, { meta });
          body = { id, chunkSize: 4 * 1024 * 1024, sizeBytes: meta.sizeBytes };
        }
        else if (path.startsWith('/api/chat/uploads/') && route.request().method() === 'PUT') {
          documents.get(path.split('/')[4]).bytes = route.request().postDataBuffer();
          return route.fulfill({ status: 204 });
        }
        else if (path === '/api/chat/messages/stream') {
          const request = route.request().postDataJSON(); prompts.push(request);
          if (sendFailure) return route.fulfill({ status: 503, contentType: 'application/json', body: JSON.stringify({ error: 'Falha sintética antes da aceitação.' }) });
          acceptedPrompts.push(request);
          const lines = [
            { type: 'conversation', turnId: request.turnId, conversationId },
            { type: 'token', turnId: request.turnId, content: 'Resposta sintética.' },
            { type: 'done', turnId: request.turnId, conversationId, messageId: `assistant-${acceptedPrompts.length - 1}`, conversationTitle: 'Voz sintética' }
          ];
          return route.fulfill({ contentType: 'application/x-ndjson', body: lines.map(line => JSON.stringify(line)).join('\n') + '\n' });
        }
        else if (path === '/api/email/status') body = { isConnected: false };
        else if (path === '/api/chat/proactive-activity') body = [];
        else if (path === '/api/chat/conversations') body = { items: acceptedPrompts.length && !deleted ? [conversation()] : [], hasMore: false };
        else if (path === `/api/chat/conversations/${conversationId}`) {
          if (route.request().method() === 'DELETE') {
            if (deletionGate) await deletionGate;
            deleted = true;
            return route.fulfill({ status: 204 });
          }
          body = conversation();
        }
        else if (path === '/api/notifications/configuration') body = { enabled: false };
        else body = {};
        await route.fulfill({ contentType: 'application/json', body: JSON.stringify(body) });
      });
      await context.addInitScript(({ version, platform }) => {
        const testSpoken = localStorage.getItem('test.spoken-reminders') === 'true';
        localStorage.setItem('aegis.voice.autoSpeak', String(testSpoken));
        localStorage.setItem('aegis.reminders.spoken', String(testSpoken));
        window.syntheticReminder = { eligible: false, offer: null, actions: [], signal: false, idleMilliseconds: 200,
          opportunityChecks: 0, readinessChecks: 0, claimAttempts: [],
          preference: { enabled: false, configured: false } };
        const savedNetworks = new Map();
        window.currentSyntheticNetwork = 'Casa';
        const callbacks = new Map(), listeners = new Map();
        let eventSequence = 0;
        window.syntheticNativeEvent = (name, payload = null) => {
          for (const [id, listener] of listeners) {
            if (listener.event === name) callbacks.get(listener.handler)?.({ event: name, id, payload });
          }
        };
        if (testSpoken) {
          const query = navigator.permissions.query.bind(navigator.permissions);
          navigator.permissions.query = descriptor => descriptor.name === 'microphone'
            ? Promise.resolve({ state: 'granted' })
            : query(descriptor);
        }
        window.syntheticAudio = { silence: false, captures: [], constraints: [], decodes: [] };
        window.syntheticHandsFree = { enabled: false, diagnostic: false, assistantSelected: false, permissionGranted: false, modelReady: false, status: 'disabled', message: 'Escuta desligada.', calls: [], lease: null };
        const originalDecode = AudioContext.prototype.decodeAudioData;
        AudioContext.prototype.decodeAudioData = async function(...args) {
          try {
            const result = await originalDecode.apply(this, args);
            let peak = 0;
            for (let c = 0; c < result.numberOfChannels; c++) for (const sample of result.getChannelData(c)) peak = Math.max(peak, Math.abs(sample));
            window.syntheticAudio.decodes.push({ peak, samples: result.length });
            return result;
          } catch(error) { window.syntheticAudio.decodes.push({error:error.name}); throw error; }
        };
        const devices = [
          { kind: 'audioinput', deviceId: 'synthetic-a', label: 'Entrada sintética A', groupId: 'synthetic' },
          { kind: 'audioinput', deviceId: 'synthetic-b', label: 'Entrada sintética B', groupId: 'synthetic' }
        ];
        window.syntheticDevices = { failOnce: false, named: true };
        Object.defineProperty(navigator.mediaDevices, 'enumerateDevices', { value: async () => {
          if (window.syntheticDevices.failOnce) { window.syntheticDevices.failOnce = false; throw Error('synthetic enumerate failure'); }
          return window.syntheticDevices.named ? devices : devices.map(device => ({ ...device, label: '' }));
        } });
        Object.defineProperty(navigator.mediaDevices, 'getUserMedia', { value: async constraints => {
          if (platform === 'android' && !window.syntheticHandsFree.lease) throw Error('Native audio lease required before recording');
          window.syntheticAudio.constraints.push(constraints);
          const context = new AudioContext(); await context.resume();
          const oscillator = context.createOscillator(), gain = context.createGain(), destination = context.createMediaStreamDestination();
          gain.gain.value = testSpoken ? (window.syntheticReminder.signal ? 0.08 : 0) : window.syntheticAudio.silence ? 0 : 0.005;
          if (testSpoken) setTimeout(() => { gain.gain.value = 0; }, 450);
          oscillator.connect(gain); gain.connect(destination); oscillator.start();
          const track = destination.stream.getAudioTracks()[0], originalStop = track.stop.bind(track);
          track.stop = () => { originalStop(); oscillator.stop(); void context.close(); };
          window.syntheticAudio.captures.push({ context, stream: destination.stream });
          return destination.stream;
        } });
        window.__TAURI_INTERNALS__ = { transformCallback: callback => {
          const id = ++eventSequence;
          callbacks.set(id, callback);
          return id;
        }, invoke: async (command, args) => {
          if (command === 'plugin:event|listen') {
            const id = ++eventSequence;
            listeners.set(id, args);
            return id;
          }
          if (command === 'plugin:event|unlisten') { listeners.delete(args.eventId); return; }
          if (command === 'node_hands_free') {
            const hf = window.syntheticHandsFree; hf.calls.push({ ...args });
            if (args.operation === 'playSpeech') return { played: true };
            if (args.operation === 'manualAcquire') { if (hf.lease) return { acquired: false }; hf.lease = args.leaseId; return { acquired: true }; }
            if (args.operation === 'manualRelease') {
              if (hf.lease === args.leaseId) {
                if (window.syntheticAudio.captures.some(input => input.stream.getTracks().some(track => track.readyState === 'live'))) throw Error('Tracks still active at lease release');
                hf.lease = null;
              }
              return {};
            }
            if (args.operation === 'configure') { hf.enabled = args.enabled; hf.diagnostic = args.diagnostic; }
            if (args.operation === 'permission') hf.permissionGranted = true;
            if (args.operation === 'assistant') hf.assistantSelected = true;
            if (args.operation === 'import') hf.modelReady = true;
            hf.status = hf.enabled ? hf.permissionGranted && hf.assistantSelected && hf.modelReady ? 'listening' : 'unavailable' : 'disabled';
            hf.message = hf.status === 'listening' ? 'Escutando “Aegis”.' : hf.status === 'disabled' ? 'Escuta desligada.' : 'Confira as permissões, o assistente e o modelo.';
            return JSON.parse(JSON.stringify(hf));
          }
          if (command === 'runtime_info') return { platform, backendUrl: location.origin, version };
          if (command === 'check_backend') return { status: 'connected', message: null };
          if (command === 'node_status') return { state: testSpoken ? 'paired' : 'unpaired', node: null, error: null };
          // Windows keeps the spoken reminder switch in the desktop Node, Android in its reminders bridge.
          if (platform === 'windows' ? command === 'node_spoken_reminders_preference'
            : command === 'node_reminders' && args.operation === 'spokenPreference') {
            const reminder = window.syntheticReminder;
            const enabled = platform === 'windows' ? args?.enabled : args.payload?.enabled;
            if (typeof enabled === 'boolean') reminder.preference = { enabled, configured: true };
            return { ...reminder.preference };
          }
          if (command === 'node_location' && ['homeNetworkStatus', 'saveHomeNetwork', 'removeHomeNetwork', 'setHomeQuietHours'].includes(args.operation)) {
            const current = window.currentSyntheticNetwork;
            if (args.operation === 'saveHomeNetwork' && !savedNetworks.has(current))
              savedNetworks.set(current, { id: current, name: current, accessPointCount: 1, quietStartMinutes: 1320, quietEndMinutes: 420 });
            if (args.operation === 'setHomeQuietHours') {
              const { networkId, quietStartMinutes, quietEndMinutes } = args.payload;
              if (!savedNetworks.has(networkId)) throw Error('Unknown home Wi-Fi');
              Object.assign(savedNetworks.get(networkId), { quietStartMinutes, quietEndMinutes });
            }
            const removed = args.operation === 'removeHomeNetwork' && savedNetworks.delete(args.payload.networkId);
            return { supported: true, paired: true, configured: savedNetworks.size > 0, canSave: true, wifiIdentified: true, preciseLocation: true,
              backgroundLocation: true, locationEnabled: true, state: savedNetworks.has(current) ? 'home' : 'unknown',
              networks: [...savedNetworks.values()], saved: args.operation === 'setHomeQuietHours' || savedNetworks.has(current), removed };
          }
          if (command === 'node_reminder_readiness') {
            const reminder = window.syntheticReminder;
            reminder.readinessChecks++;
            return reminder.eligible
              ? { idleMilliseconds: reminder.idleMilliseconds, privateAudio: false, mediaPlaying: false }
              : null;
          }
          if (command === 'node_reminders') {
            const reminder = window.syntheticReminder;
            if (args.operation === 'spokenOpportunity') {
              reminder.opportunityChecks++;
              return reminder.offer ? { requiresPrivateAudio: reminder.offer.requiresPrivateAudio } : null;
            }
            if (args.operation === 'claimSpoken') {
              const report = args.payload;
              if (report?.useReportedActivity === true) {
                if (!reminder.claimAttempts.length) throw Error('No prior activity report');
              } else if (report?.idleMilliseconds !== reminder.idleMilliseconds || report?.privateAudio !== false ||
                  report?.mediaPlaying !== false) {
                throw Error('Invalid local activity signal');
              }
              reminder.claimAttempts.push(report);
              const offer = reminder.offer;
              reminder.offer = null;
              return offer;
            }
            if (args.operation === 'action') {
              reminder.actions.push(args);
              return { applied: true };
            }
          }
          if (command === 'node_notification_settings') return { granted: true, pendingActions: 0, failedActions: 0, actionDiagnostics: [], actionDiagnosticsAvailable: true };
          if (command === 'node_transport_status') return { transportState: 'online' };
          if (command === 'node_consume_reminder_open') return { reminderId: null };
          if (command === 'node_list') return [];
          if (command === 'node_places') return args.operation === 'list' ? [] : { tileUrl: null, attribution: '', geocodingConfigured: false };
          if (command === 'check_android_update' || command === 'plugin:updater|check') return null;
          if (command === 'node_settings_open') return;
          throw Error('Unavailable synthetic native command');
        } };
      }, { version, platform });
      const page = await context.newPage();
      try {
        await page.goto(origin);
        const record = page.getByRole('button', { name: 'Gravar mensagem de voz', exact: true });
        await record.waitFor(); await page.waitForFunction(() => !document.querySelector('.record-button')?.disabled);
        assert.equal(await page.evaluate(() => window.syntheticAudio.captures.length), 0, 'idle never captures');
        await page.locator('.composer textarea').fill('Rascunho preservado');
        await record.click();
        await page.waitForFunction(() => [...document.querySelectorAll('.recording-waveform-bar')].some(bar => parseFloat(bar.style.height) > 3));
        assert.equal(await page.locator('.composer textarea').count(), 0, 'dedicated recording UI replaces the textarea');
        assert.equal(await page.locator('meter').count(), 0, 'no diagnostic meter in composer');
        const controls = await Promise.all(['Descartar gravação', 'Parar e transcrever para revisão', 'Parar, transcrever e enviar'].map(name => page.getByRole('button', { name, exact: true }).boundingBox()));
        assert.ok(controls.every(Boolean)); assert.ok(controls[0].x < controls[1].x && controls[1].x < controls[2].x, 'cancel, microphone and send ordered horizontally');
        // Rapid shrink/grow across the drawer breakpoint must fit even while the
        // waveform still has its pre-resize bar count, not only after a render settles.
        for (const width of [320, 390, 720, 1100, 320, 1100, 320, 1100]) {
          await page.setViewportSize({ width, height: 900 });
          const boxes = await Promise.all(['Descartar gravação', 'Parar e transcrever para revisão', 'Parar, transcrever e enviar'].map(name => page.getByRole('button', { name, exact: true }).boundingBox()));
          assert.ok(boxes.every(box => box && box.x >= 0 && box.x + box.width <= width), `recording controls fit ${width}px`);
          assert.ok(boxes.every(box => Math.abs(box.y - boxes[0].y) <= 1), 'controls share one line');
          const geometry = await page.locator('.recording-waveform').evaluate(el => ({ width: el.clientWidth, bars: [...el.querySelectorAll('i')].map(b => ({ x: b.getBoundingClientRect().x, width: b.getBoundingClientRect().width })) }));
          assert.ok(geometry.bars.length >= 8 && geometry.bars.every(b => Math.abs(b.width - 3) < .1));
          assert.ok(geometry.bars.at(-1).x - geometry.bars[0].x >= geometry.width * .8, 'fixed thin bars use the full available recording strip');
        }
        await page.emulateMedia({ reducedMotion: 'reduce' });
        assert.equal(await page.locator('.recording-waveform-bar').first().evaluate(bar => getComputedStyle(bar).transitionDuration), '0s');
        await page.emulateMedia({ reducedMotion: 'no-preference' });
        await page.getByRole('button', { name: 'Descartar gravação', exact: true }).click();
        await page.waitForFunction(() => window.syntheticAudio.captures.every(input => input.stream.getTracks().every(track => track.readyState === 'ended')));
        assert.equal(uploads, 0, 'discard never uploads');
        assert.equal(await page.locator('.composer textarea').inputValue(), 'Rascunho preservado');
        await page.locator('.composer textarea').evaluate(input => input.setSelectionRange(input.value.length, input.value.length));
        await record.click(); await page.waitForTimeout(250);
        await page.getByRole('button', { name: 'Parar e transcrever para revisão', exact: true }).click();
        await page.waitForFunction(() => document.querySelector('.composer textarea')?.value === 'Rascunho preservado Texto sintético');
        assert.equal(await page.locator('.composer textarea').evaluate(input => document.activeElement === input), true, 'review returns focus to the editor after recording UI unmounts');
        assert.equal(uploads, 1, 'quiet synthetic signal uploaded once');
        assert.equal(prompts.length, 0, 'microphone transcribes for review without sending');
        await page.locator('.composer textarea').fill('');
        await page.evaluate(() => { window.syntheticAudio.silence = true; });
        await record.click(); await page.waitForTimeout(350);
        await page.waitForFunction(() => [...document.querySelectorAll('.recording-waveform-bar')].every(bar => parseFloat(bar.style.height) === 3));
        await page.getByRole('button', { name: 'Parar, transcrever e enviar', exact: true }).click();
        await page.getByText('A gravação contém apenas silêncio digital.', { exact: false }).waitFor();
        assert.equal(uploads, 1, 'digital silence never uploaded');
        assert.equal(prompts.length, 0, 'digital silence never sends');
        const decoded = await page.evaluate(() => window.syntheticAudio.decodes);
        assert.equal(decoded.length, 2, 'both complete recordings decoded in Chromium');
        assert.ok(decoded[0].peak > 0.001 && decoded[0].peak < 0.01, 'quiet synthetic signal preserved');
        assert.ok(decoded[1].peak <= 1e-30, 'digital-zero codec residue far below PCM resolution');
        await page.getByRole('button', { name: 'Configurações da Aegis', exact: true }).click();
        const settings = page.getByRole('dialog', { name: 'Configurações', exact: true });
        // On a phone the section list is its own view: leave the open section before choosing another.
        const openSection = async name => {
          const item = settings.getByRole('button', { name, exact: true });
          if (!(await item.isVisible())) await settings.getByRole('button', { name: 'Voltar', exact: true }).click();
          await item.click();
        };
        if (platform === 'android') {
          // The home Wi-Fi networks are configured with the places.
          await openSection('Lugares');
          const homeNetwork = settings.getByRole('region', { name: 'Redes Wi-Fi de casa' });
          await homeNetwork.getByRole('button', { name: 'Adicionar Wi-Fi atual' }).click();
          await homeNetwork.getByRole('status').filter({ hasText: 'Wi-Fi de casa detectado neste celular.' }).waitFor();
          await page.evaluate(() => { window.currentSyntheticNetwork = 'Casa Visitantes'; });
          await homeNetwork.getByRole('button', { name: 'Adicionar Wi-Fi atual' }).click();
          await homeNetwork.getByRole('button', { name: 'Remover Casa Visitantes', exact: true }).waitFor();
          const homeRow = homeNetwork.getByRole('listitem').filter({ has: page.getByText('Casa', { exact: true }) });
          const guestRow = homeNetwork.getByRole('listitem').filter({ has: page.getByText('Casa Visitantes', { exact: true }) });
          await homeRow.getByRole('button', { name: 'Ajustar silêncio de Casa', exact: true }).click();
          await homeRow.getByLabel('Início do silêncio').fill('00:00');
          await homeRow.getByLabel('Fim do silêncio').fill('00:00');
          assert.equal(await homeRow.getByRole('button', { name: 'Salvar horário' }).isDisabled(), true);
          await homeRow.getByLabel('Fim do silêncio').fill('08:00');
          await homeRow.getByRole('button', { name: 'Salvar horário' }).click();
          await homeRow.getByText('Silêncio das 00:00 às 08:00', { exact: false }).waitFor();
          await guestRow.getByText('Silêncio das 22:00 às 07:00', { exact: false }).waitFor();
          await homeNetwork.getByRole('button', { name: 'Remover Casa Visitantes', exact: true }).click();
          await homeNetwork.getByRole('button', { name: 'Remover Casa', exact: true }).waitFor();
          await homeNetwork.getByRole('status').filter({ hasText: 'Este ponto de acesso do Wi-Fi ainda não foi cadastrado.' }).waitFor();
        }
        await openSection('Áudio e voz');
        if (platform === 'android') {
          assert.equal(await settings.getByRole('region', { name: 'Redes Wi-Fi de casa' }).count(), 0, 'home Wi-Fi no longer sits in audio settings');
          // The group is titled "Palavra de ativação"; its region keeps the name "Hands-free".
          const handsFree = settings.getByRole('region', { name: 'Hands-free', exact: true });
          await handsFree.waitFor();
          // Collection and diagnostics are folded areas of the group: open one by its title.
          const expand = title => handsFree.locator('details.settings-expander > summary').filter({ hasText: title }).click();
          await settings.getByRole('button', { name: 'Permitir microfone', exact: true }).click();
          await settings.getByRole('button', { name: 'Selecionar assistente no Android', exact: true }).click();
          await settings.getByRole('button', { name: 'Importar modelo privado', exact: true }).click();
          await settings.getByRole('checkbox', { name: 'Escutar “Aegis”', exact: true }).check();
          await settings.getByText('Escutando “Aegis”.', { exact: true }).waitFor();
          await expand('Diagnóstico');
          await settings.getByRole('checkbox', { name: 'Diagnóstico: detectar chamadas sem enviar comandos', exact: true }).check();
          await expand('Amostras e coleta');
          await settings.getByRole('button', { name: 'Exportar métricas e ativações (ZIP)', exact: true }).click();
          assert.equal(await page.evaluate(() => window.syntheticHandsFree.diagnostic), true);
          assert.equal(uploads, 1, 'hands-free configuration never uploads audio');
          assert.equal(prompts.length, 0, 'hands-free configuration never sends typed drafts');
        } else assert.equal(await settings.getByRole('region', { name: 'Hands-free', exact: true }).count(), 1);
        // The microphone is a group that is always open in audio settings.
        // The input list reloads on devicechange; there is no refresh control.
        await page.evaluate(() => navigator.mediaDevices.dispatchEvent(new Event('devicechange')));
        // Listing can fail once: the error offers a retry; a foreground return lists again and keeps the selection.
        const inputStatus = settings.locator('.voice-input-status');
        await page.evaluate(() => Object.assign(window.syntheticDevices, { named: false, failOnce: true }));
        await page.evaluate(() => navigator.mediaDevices.dispatchEvent(new Event('devicechange')));
        await inputStatus.getByText('Não foi possível listar as entradas.', { exact: false }).waitFor();
        await inputStatus.getByRole('button', { name: 'Tentar novamente', exact: true }).click();
        await page.waitForFunction(() => [...document.querySelectorAll('#voice-input-device option')].some(option => option.textContent === 'Microfone 2'));
        assert.equal(await inputStatus.getByRole('button', { name: 'Tentar novamente', exact: true }).count(), 0, 'retry clears the failure');
        await settings.getByLabel('Entrada de áudio', { exact: true }).selectOption('synthetic-b');
        await page.evaluate(() => Object.assign(window.syntheticDevices, { named: true }));
        await page.evaluate(() => window.dispatchEvent(new Event('focus')));
        await page.waitForFunction(() => [...document.querySelectorAll('#voice-input-device option')].some(option => option.textContent === 'Entrada sintética A'));
        assert.equal(await settings.getByLabel('Entrada de áudio', { exact: true }).inputValue(), 'synthetic-b', 'foreground listing keeps the selected input');
        await settings.getByRole('button', { name: 'Fechar configurações', exact: true }).click();
        await page.evaluate(() => { window.syntheticAudio.silence = false; });
        await record.click();
        await page.waitForFunction(() => window.syntheticAudio.constraints.at(-1).audio.deviceId?.exact === 'synthetic-b');
        await page.getByRole('button', { name: 'Descartar gravação', exact: true }).click();

        await page.locator('.composer textarea').fill('Antes');
        const fileBytes = Buffer.from('Laboratório 42');
        await page.locator('input[aria-label="Selecionar arquivos"]').setInputFiles({ name: 'aula.txt', mimeType: 'text/plain', buffer: fileBytes });
        await page.locator('.composer textarea').evaluate(input => input.setSelectionRange(input.value.length, input.value.length));
        await record.click(); await page.waitForTimeout(250);
        await page.getByRole('button', { name: 'Parar, transcrever e enviar', exact: true }).click();
        await page.getByText('Resposta sintética.', { exact: true }).waitFor();
        assert.deepEqual(prompts.map(prompt => prompt.content), ['Antes Texto sintético'], 'send uses the normal textual turn with prior draft');
        assert.equal(prompts[0].replyToMessageId, undefined, 'ordinary voice recording works without a replay');
        const doc = documents.get(prompts[0].attachmentUploadIds[0]);
        assert.deepEqual(doc.meta, { fileName: 'aula.txt', contentType: 'text/plain', sizeBytes: fileBytes.length });
        assert.deepEqual(doc.bytes, fileBytes, 'the spoken question references its original binary upload');
        assert.equal(await page.locator('.composer textarea').inputValue(), '');
        assert.equal(uploads, 2);

        for (const failure of ['empty', 'transcription', 'send']) {
          transcriptionText = failure === 'empty' ? '  \n ' : 'Texto sintético';
          transcriptionFailure = failure === 'transcription'; sendFailure = failure === 'send';
          const before = prompts.length;
          await page.locator('.composer textarea').fill('Recuperável');
          await page.locator('.composer textarea').evaluate(input => input.setSelectionRange(input.value.length, input.value.length));
          await record.click(); await page.waitForTimeout(250);
          await page.getByRole('button', { name: 'Parar, transcrever e enviar', exact: true }).click();
          const expectedError = failure === 'empty' ? 'A transcrição não contém texto.' : failure === 'transcription' ? 'Falha sintética de transcrição.' : 'Falha sintética antes da aceitação.';
          await page.getByText(expectedError, { exact: false }).first().waitFor();
          const expectedDraft = failure === 'send' ? 'Recuperável Texto sintético' : 'Recuperável';
          await page.waitForFunction(text => document.querySelector('.composer textarea')?.value === text, expectedDraft);
          assert.equal(prompts.length, before + (failure === 'send' ? 1 : 0));
          assert.equal(acceptedPrompts.length, 1, 'failures do not duplicate accepted turns');
        }

        transcriptionFailure = false; sendFailure = false; transcriptionText = 'Resposta tardia inválida';
        for (const action of ['escape', 'navigate']) {
          let release;
          transcriptionGate = new Promise(resolve => { release = resolve; });
          const before = prompts.length;
          await page.locator('.composer textarea').fill('Rascunho de origem');
          await record.click(); await page.waitForTimeout(250);
          const request = page.waitForRequest('**/api/voice/transcriptions');
          await page.getByRole('button', { name: 'Parar, transcrever e enviar', exact: true }).click();
          await request;
          await page.getByText('Transcrevendo…', { exact: true }).waitFor();
          assert.equal(await page.getByRole('button', { name: 'Cancelar transcrição', exact: true }).evaluate(button => document.activeElement === button), true, 'upload keeps keyboard cancellation reachable');
          if (action === 'escape') await page.keyboard.press('Escape');
          else await page.getByRole('button', { name: 'Nova conversa', exact: true }).click();
          release(); transcriptionGate = null;
          await page.waitForTimeout(100);
          assert.equal(prompts.length, before, 'late STT cannot send after capture/context invalidation');
          assert.equal(await page.locator('.composer textarea').inputValue(), action === 'escape' ? 'Rascunho de origem' : '');
          if (action === 'navigate') {
            await page.getByRole('button', { name: 'Voz sintética', exact: true }).click();
            assert.equal(await page.locator('.composer textarea').inputValue(), 'Rascunho de origem', 'navigation preserves the original draft');
          }
        }

        // The native notification opens its exact message and the normal mic replies without replaying it.
        await page.locator('.composer textarea').fill('');
        await page.reload();
        await record.waitFor();
        const openedNotice = notices[1];
        await page.evaluate(({ conversationId, messageId }) => {
          window.dispatchEvent(new CustomEvent('aegis-conversation-open', { detail: { conversationId, messageId } }));
        }, { conversationId, messageId: openedNotice.id });
        await page.waitForFunction(id => document.activeElement?.getAttribute('data-chat-message-id') === id, openedNotice.id);
        assert.equal(await page.locator('.composer textarea').inputValue(), '', 'notification fixture starts with an empty draft');

        const sendRecorded = async text => {
          transcriptionText = text;
          const sent = page.waitForResponse(response => new URL(response.url()).pathname === '/api/chat/messages/stream');
          await record.click(); await page.waitForTimeout(250);
          await page.getByRole('button', { name: 'Parar, transcrever e enviar', exact: true }).click();
          await sent;
          const prompt = prompts.at(-1);
          assert.equal(prompt.content, text);
          assert.equal(prompt.conversationId, conversationId);
          return prompt;
        };
        const beforeDiscard = prompts.length;
        const beforeSpeech = speechRequests.length;
        await record.click();
        await page.getByRole('button', { name: 'Descartar gravação', exact: true }).click();
        await page.waitForFunction(() => window.syntheticHandsFree.lease === null &&
          window.syntheticAudio.captures.every(input => input.stream.getTracks().every(track => track.readyState === 'ended')));
        assert.equal(prompts.length, beforeDiscard, 'discarding a recording creates no turn');
        const fromPush = await sendRecorded('O que mudou no aviso da notificação?');
        assert.equal(fromPush.replyToMessageId, openedNotice.id, 'discard keeps the exact notification reference available to the normal microphone');
        assert.equal(speechRequests.length, beforeSpeech, 'the notification reply needs no replay over HTTP');
        assert.equal(await page.evaluate(() => window.syntheticHandsFree.calls.some(call => call.operation === 'playSpeech')), false,
          'the notification reply needs no native replay');

        // Replaying an older notice supplies its own reference even when it was not the one opened.
        const notice = page.getByRole('article').filter({ hasText: notices[0].content });
        const listen = notice.getByRole('button', { name: 'Ouvir resposta', exact: true });
        const playback = platform === 'android'
          ? page.waitForFunction(id => window.syntheticHandsFree.calls.some(call =>
            call.operation === 'playSpeech' && call.assistantMessageId === id), notices[0].id)
          : page.waitForRequest(request => request.method() === 'POST' && new URL(request.url()).pathname === '/api/voice/speech' &&
            request.postDataJSON()?.assistantMessageId === notices[0].id);
        await listen.click();
        await playback;
        await listen.waitFor();
        assert.equal(await page.getByRole('button', { name: 'Responder por voz', exact: true }).count(), 0, 'playback adds no extra microphone button');

        transcriptionText = 'Qual foi a data anterior?';
        await record.click(); await page.waitForTimeout(250);
        await page.getByRole('button', { name: 'Parar e transcrever para revisão', exact: true }).click();
        await page.waitForFunction(text => document.querySelector('.composer textarea')?.value === text, transcriptionText);
        assert.equal(await page.getByText('Respondendo ao aviso.', { exact: false }).count(), 0, 'review adds no forced reply label');
        const replySent = page.waitForResponse(response => new URL(response.url()).pathname === '/api/chat/messages/stream');
        await page.getByRole('button', { name: 'Enviar mensagem', exact: true }).click();
        await replySent;
        assert.equal(prompts.at(-1).content, transcriptionText);
        assert.equal(prompts.at(-1).conversationId, conversationId);
        assert.equal(prompts.at(-1).replyToMessageId, notices[0].id, 'replay binds the ordinary microphone to the exact notice heard');

        const ordinaryVoice = await sendRecorded('Agora uma pergunta comum.');
        assert.equal(ordinaryVoice.replyToMessageId, undefined, 'one contextual send cannot pin subsequent ordinary voice messages');

        let releaseTranscription, releaseDeletion;
        transcriptionGate = new Promise(resolve => { releaseTranscription = resolve; });
        deletionGate = new Promise(resolve => { releaseDeletion = resolve; });
        const beforeDeletion = prompts.length;
        await page.locator('.composer textarea').fill('Não enviar depois de excluir');
        await record.click(); await page.waitForTimeout(250);
        const pendingUpload = page.waitForRequest('**/api/voice/transcriptions');
        await page.getByRole('button', { name: 'Parar, transcrever e enviar', exact: true }).click();
        await pendingUpload;
        await page.getByRole('button', { name: 'Menu da conversa', exact: true }).click();
        await page.getByRole('menuitem', { name: 'Excluir', exact: true }).click();
        const pendingDeletion = page.waitForRequest(request => request.method() === 'DELETE' && new URL(request.url()).pathname === `/api/chat/conversations/${conversationId}`);
        await page.getByRole('dialog', { name: 'Apagar conversa', exact: true }).getByRole('button', { name: 'Apagar', exact: true }).click();
        await pendingDeletion;
        releaseTranscription(); transcriptionGate = null;
        await page.waitForTimeout(100);
        assert.equal(prompts.length, beforeDeletion, 'STT cannot start a turn while its conversation is being deleted');
        releaseDeletion(); deletionGate = null;
        await page.getByRole('dialog', { name: 'Apagar conversa', exact: true }).waitFor({ state: 'detached' });
        assert.equal(await page.locator('.composer textarea').inputValue(), '');
        assert.equal(await page.getByRole('button', { name: 'Voz sintética', exact: true }).count(), 0, 'deleted conversation is not resurrected');
        await page.waitForFunction(() => window.syntheticAudio.captures.every(input => input.context.state === 'closed'));
        if (platform === 'android') {
          await page.waitForFunction(() => window.syntheticHandsFree.lease === null);
          const calls = await page.evaluate(() => window.syntheticHandsFree.calls);
          assert.equal(calls.filter(call => call.operation === 'manualAcquire').length, calls.filter(call => call.operation === 'manualRelease').length);
        }
        spokenScenario = true;
        deleted = false;
        await page.evaluate(() => localStorage.setItem('test.spoken-reminders', 'true'));
        await page.reload();
        await record.waitFor();
        await page.locator('.composer textarea').click();
        if (platform === 'android') {
          await page.waitForFunction(() => window.syntheticReminder.opportunityChecks > 0);
        } else {
          await page.waitForFunction(() => window.syntheticReminder.preference.enabled &&
            localStorage.getItem('aegis.reminders.spoken') === null);
        }
        const idleChecks = await page.evaluate(() => window.syntheticReminder.opportunityChecks);
        await page.waitForTimeout(5250);
        assert.deepEqual(await page.evaluate(() => [window.syntheticReminder.opportunityChecks, window.syntheticReminder.readinessChecks]),
          [idleChecks, 0], 'idle reminders avoid periodic network and native activity checks');

        const announce = async (text, signal, generation, content = 'Lembrete: buscar o livro.') => {
          transcriptionText = text;
          const messageId = crypto.randomUUID();
          const reminderId = crypto.randomUUID();
          notices.push({ id: messageId, conversationId, role: 'assistant', content,
            isProactive: true, proactiveSequence: notices.length + 1, createdAt: new Date().toISOString() });
          await page.evaluate(({ notice, signal, platform }) => {
            window.syntheticReminder.signal = signal;
            if (platform === 'windows') {
              window.syntheticNativeEvent('aegis-desktop-reminder-spoken', {
                ...notice, spokenAt: Date.now(), focusedAtCompletion: document.hasFocus()
              });
              return;
            }
            window.syntheticReminder.offer = notice;
            window.syntheticReminder.eligible = true;
            window.syntheticNativeEvent('aegis-reminder-opportunity');
          }, { notice: { reminderId, revision: 3, generation, conversationId, messageId, requiresPrivateAudio: false }, signal, platform });
          return { reminderId, messageId };
        };
        const beforeSpokenPrompts = prompts.length;
        const recognized = await announce('Ok.', true, 4);
        await page.getByText('Lembrete reconhecido.', { exact: true }).waitFor();
        let actions = await page.evaluate(() => window.syntheticReminder.actions);
        assert.equal(actions[0].id, recognized.reminderId);
        assert.equal(actions[0].payload.action, 'acknowledge');
        assert.equal(actions[0].payload.generation, 4);
        assert.equal(actions[0].payload.expectedRevision, 3);

        const deferred = await announce('Me lembra daqui a quinze minutos.', true, 5);
        await page.getByText('Lembrete adiado por 15 minutos.', { exact: true }).waitFor();
        actions = await page.evaluate(() => window.syntheticReminder.actions);
        assert.equal(actions[1].id, deferred.reminderId);
        assert.equal(actions[1].payload.snoozeMinutes, 15);
        assert.equal(prompts.length, beforeSpokenPrompts, 'voice actions update the occurrence directly');

        const question = await announce('Qual era o livro?', true, 6);
        await page.waitForFunction(() => document.querySelector('.composer textarea')?.value === 'Qual era o livro?');
        assert.equal(prompts.length, beforeSpokenPrompts, 'other transcriptions wait for review');
        const related = page.waitForResponse(response => new URL(response.url()).pathname === '/api/chat/messages/stream');
        await page.getByRole('button', { name: 'Enviar mensagem', exact: true }).click();
        await related;
        assert.equal(prompts.at(-1).replyToMessageId, question.messageId);

        const beforeQuiet = uploads;
        await announce('Esse texto não deve chegar ao servidor', false, 7);
        const recording = page.getByRole('button', { name: 'Descartar gravação', exact: true });
        await recording.waitFor({ state: 'visible' });
        await recording.waitFor({ state: 'hidden' });
        assert.equal(uploads, beforeQuiet, 'an unanswered announcement does not upload silence');
        assert.equal(await page.evaluate(() => window.syntheticReminder.actions.length), 2);
        if (platform === 'windows') {
          await page.getByRole('button', { name: 'Nova conversa', exact: true }).click();
          const previousCaptures = await page.evaluate(() => window.syntheticAudio.captures.length);
          await page.evaluate(() => {
            window.syntheticFocused = false;
            Object.defineProperty(document, 'hasFocus', { value: () => window.syntheticFocused });
          });
          const content = 'Lembrete falado na bandeja.';
          const desktopNotice = await announce('Nunca capturar fora do chat.', true, 8, content);
          await page.evaluate(() => {
            window.syntheticFocused = true;
            window.dispatchEvent(new Event('focus'));
          });
          assert.equal(await page.getByText(content, { exact: true }).count(), 0, 'opening the window does not select a different chat');
          await page.getByRole('button', { name: 'Voz sintética', exact: true }).click();
          await page.getByText(content, { exact: true }).waitFor();
          const desktopReply = page.waitForResponse(response => new URL(response.url()).pathname === '/api/chat/messages/stream');
          await page.locator('.composer textarea').fill('Qual é o próximo passo?');
          await page.getByRole('button', { name: 'Enviar mensagem', exact: true }).click();
          await desktopReply;
          assert.equal(prompts.at(-1).replyToMessageId, desktopNotice.messageId);
          assert.equal(await page.evaluate(() => window.syntheticAudio.captures.length), previousCaptures,
            'hearing without focus does not enable automatic capture in the background or when returning');
          assert.ok(!speechRequests.some(request => request.assistantMessageId === desktopNotice.messageId),
            'the desktop WebView does not replay the reminder already delivered by the Node');
          assert.deepEqual(await page.evaluate(() => [window.syntheticReminder.opportunityChecks,
            window.syntheticReminder.readinessChecks, window.syntheticReminder.claimAttempts]), [0, 0, []],
          'the desktop WebView leaves the delivery decision entirely to the native Node');
        }
        console.log(`native/${platform}: MediaRecorder/WebAudio, review, direct send, spoken notice reply, drafts and cleanup PASS`);
      } finally { await context.close(); }
    }
  }
} finally { await browser.close(); for (const server of servers) await server.close(); }
