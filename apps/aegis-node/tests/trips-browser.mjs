// Copyright (C) 2026-2027 Pedro Hasson Castello. All rights reserved.

// Real browser clicks against the production TripPanel and SettingsShell, with the network cut: the copy kept on the device must open.
// Only native IPC is replaced; fixtures use invented bookings and never touch personal data or the real backend.
import assert from 'node:assert/strict';
import { createRequire } from 'node:module';
import { dirname, join, resolve } from 'node:path';
import { fileURLToPath } from 'node:url';
import { createServer } from 'vite';
import vue from '@vitejs/plugin-vue';
const appRoot = resolve(dirname(fileURLToPath(import.meta.url)), '..');
const repoRoot = resolve(appRoot, '../..');
const require = createRequire(join(repoRoot, 'packages/aegis-client/package.json'));
const { chromium } = require('playwright-core');
const virtualId = 'virtual:aegis-trips-browser';
const fixtureEntry = `import {createApp,h,ref} from 'vue';
import TripPanel from '/src/components/TripPanel.vue';
import SettingsShell from '/@fs/${join(repoRoot, 'packages/aegis-client/src/components/SettingsShell.vue')}';
import '/@fs/${join(repoRoot, 'packages/aegis-client/src/styles.css')}';
import '/src/styles.css';
createApp({setup(){const section=ref('trips');return ()=>h(SettingsShell,{section:section.value,dirty:false,onClose:()=>section.value=null,onNavigate:value=>section.value=value},()=>section.value==='trips'?h(TripPanel,{nodeId:'node-test'}):h('p','Outra seção'));}}).mount('#app');`;
const page = `<!doctype html><html lang="pt-BR"><meta charset="UTF-8"><meta name="viewport" content="width=device-width,initial-scale=1"><body><div id="app"></div><script type="module">import '${virtualId}';</script></body></html>`;
const server = await createServer({ root: appRoot, configFile: false, cacheDir: join(appRoot, 'node_modules/.vite-trips-browser'), resolve: { dedupe: ['vue'] }, plugins: [vue(), {
  name: 'aegis-trips-browser-fixture', resolveId: id => id === virtualId ? '\0' + virtualId : null, load: id => id === '\0' + virtualId ? fixtureEntry : null,
  configureServer(vite) { vite.middlewares.use('/__trips_browser__', async (_request, response, next) => { try { response.setHeader('Content-Type', 'text/html; charset=utf-8'); response.end(await vite.transformIndexHtml('/__trips_browser__', page)); } catch (error) { next(error); } }); }
}], server: { host: '127.0.0.1', port: 0, hmr: false, watch: null, fs: { allow: [repoRoot] } } });

const bus = { itemId: '0b5c1e0e-0000-4000-8000-000000000001', trip: 'Volta', kind: 'ground', title: 'Lisboa → Porto', place: 'Rodoviária de Lisboa, plataforma 12', code: 'BUS4471', details: 'poltrona 14',
  start: '2027-01-09T21:30', startZone: 'Europe/Lisbon', end: '2027-01-10T06:15', endZone: 'Europe/Lisbon', cancelled: false, check: 'dia e mês', origin: 'e-mail de bus.example, 02/01', link: 'https://mail.google.com/mail/#all/t1' };
const answer = { generatedAt: '2027-01-02T17:10:00Z', trip: { items: [bus], hasMore: false, missing: ['Sem hospedagem de 9 a 10 de janeiro.'] } };

let browser;
const results = [];
try {
  await server.listen();
  const address = server.httpServer.address(); assert.ok(address && typeof address === 'object');
  const base = `http://127.0.0.1:${address.port}/__trips_browser__`;
  browser = await chromium.launch({ executablePath: process.env.PLAYWRIGHT_CHROMIUM_EXECUTABLE, headless: true });
  const context = await browser.newContext({ viewport: { width: 360, height: 800 }, isMobile: true, hasTouch: true, timezoneId: 'America/Sao_Paulo' });
  const errors = []; let calls = [];
  await context.addInitScript(fixture => {
    const offline = location.search.includes('offline'); window.calls = [];
    const items = [structuredClone(fixture.bus)];
    window.__TAURI_INTERNALS__ = { invoke: async (command, args) => {
      window.calls.push({ command, operation: args?.operation, id: args?.id });
      if (command !== 'node_trips') return {};
      if (offline) throw 'Sem conexão com o servidor.';
      if (args.operation === 'remove') { items.splice(0, items.length); return { removed: 1 }; }
      return { generatedAt: fixture.generatedAt, trip: { items: structuredClone(items), hasMore: false, missing: items.length ? fixture.missing : [] } };
    } };
  }, { bus, generatedAt: answer.generatedAt, missing: answer.trip.missing });
  const open = async query => { const p = await context.newPage(); p.on('pageerror', e => errors.push(String(e))); await p.goto(base + query); await p.locator('#trip-title').waitFor(); return p; };
  const check = (name, ok) => { assert.ok(ok, name); results.push(name); };

  // 1. With the network: the hour of the place, the hour on the phone, the code, the address, what is missing, and a copy is kept.
  let p = await open('');
  await p.locator('[data-testid=trip-code]').waitFor();
  check('online: code', (await p.locator('[data-testid=trip-code]').innerText()) === 'BUS4471');
  check('online: place', (await p.locator('[data-testid=trip-place]').innerText()).includes('plataforma 12'));
  check('online: hour of the place', (await p.locator('[data-testid=trip-hour]').innerText()) === '21h30' && (await p.locator('.trip-zone').innerText()).includes('Lisbon'));
  check('online: hour on the device is shown when it differs', (await p.locator('[data-testid=trip-device]').innerText()).includes('18h30 no seu aparelho'));
  check('online: missing is on top', (await p.locator('#trip-missing').count()) === 1 && (await p.locator('body').innerText()).includes('Sem hospedagem de 9 a 10 de janeiro'));
  check('online: check note', (await p.locator('body').innerText()).includes('Confira dia e mês'));
  check('online: the Gmail link is a link', (await p.locator('a[href^="https://mail.google.com/"]').count()) === 1);
  const stored = await p.evaluate(() => JSON.parse(localStorage.getItem('aegis.trips.v1')));
  check('online: the copy is kept under the device id', stored.nodeId === 'node-test' && stored.answer.trip.items[0].code === 'BUS4471');
  await p.close();

  // 2. Network cut, app opened again: the copy opens with hour, code and address, and says from when it is.
  p = await open('?offline');
  await p.locator('[data-testid=trip-offline]').waitFor();
  check('offline: says it is without connection and from when', /Sem conexão\. Atualizado em \d\d\/\d\d, \d\d:\d\d\./.test(await p.locator('[data-testid=trip-offline]').innerText()));
  check('offline: code, address and hour are still there', (await p.locator('[data-testid=trip-code]').innerText()) === 'BUS4471'
    && (await p.locator('[data-testid=trip-place]').innerText()).includes('Rodoviária de Lisboa') && (await p.locator('[data-testid=trip-hour]').innerText()) === '21h30');
  await p.screenshot({ path: process.env.TRIPS_SCREENSHOT ?? '/tmp/trips-offline.png' });
  await p.close();

  // 3. A damaged copy is not shown and is removed; without any copy the screen says so instead of staying empty.
  const bad = await context.newPage(); await bad.goto(base.replace('__trips_browser__', '__trips_browser__') + '?offline'); await bad.evaluate(() => localStorage.setItem('aegis.trips.v1', '{"nodeId":"node-test","savedAt":"2027-01-02T17:11:00Z","answer":{"generatedAt":"x"}}')); await bad.close();
  p = await open('?offline');
  await p.locator('[data-testid=trip-nocopy]').waitFor();
  check('offline, damaged copy: no data shown and the copy is gone', (await p.locator('[data-testid=trip-code]').count()) === 0 && (await p.evaluate(() => localStorage.getItem('aegis.trips.v1'))) === null);
  await p.close();

  // 4. Another device's copy is not shown either.
  const other = await context.newPage(); await other.goto(base + '?offline'); await other.evaluate(a => localStorage.setItem('aegis.trips.v1', JSON.stringify({ nodeId: 'node-other', savedAt: '2027-01-02T17:11:00Z', answer: a })), answer); await other.close();
  p = await open('?offline'); await p.locator('[data-testid=trip-nocopy]').waitFor();
  check('offline, copy of another device: not shown', (await p.locator('[data-testid=trip-code]').count()) === 0);
  await p.close();

  // 5. Delete asks twice, calls the server with the item id and the list is empty afterwards.
  p = await open(''); await p.locator('[data-testid=trip-code]').waitFor();
  await p.getByRole('button', { name: 'Apagar Lisboa → Porto' }).click();
  await p.getByRole('button', { name: 'Apagar Lisboa → Porto' }).click(); // a double tap: the second one must not confirm
  check('delete: a double tap does not delete', (await p.evaluate(() => window.calls.filter(c => c.operation === 'remove').length)) === 0);
  await p.waitForTimeout(800);
  check('delete: first tap only asks', (await p.evaluate(() => window.calls.filter(c => c.operation === 'remove').length)) === 0 && (await p.getByRole('button', { name: 'Apagar Lisboa → Porto' }).innerText()).includes('Confirmar'));
  await p.getByRole('button', { name: 'Apagar Lisboa → Porto' }).click();
  await p.locator('[data-testid=trip-empty]').waitFor();
  check('delete: the server was asked with the item id and the screen is empty', (await p.evaluate(() => window.calls.find(c => c.operation === 'remove')?.id)) === bus.itemId && (await p.locator('[data-testid=trip-code]').count()) === 0);
  await p.close();
  assert.deepEqual(errors, []);
  console.log(JSON.stringify({ ok: true, checks: results }, null, 1));
} finally { await browser?.close(); await server.close(); }
