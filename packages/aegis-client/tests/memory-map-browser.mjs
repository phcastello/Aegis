// SPDX-License-Identifier: AGPL-3.0-only
// Copyright (C) 2026 Pedro Hasson Castello
// See ADDITIONAL_TERMS.md for the attribution term.

// Memory map in the shared client, with the chat from apps/aegis-node (dev server on 127.0.0.1:1420) and an isolated
// fixture API. Invented data only. Software WebGL, so this is not a GPU or device test.
import assert from 'node:assert/strict';
import http from 'node:http';
import { mkdirSync, readFileSync } from 'node:fs';
import { tmpdir } from 'node:os';
import { join } from 'node:path';
import { chromium } from 'playwright-core';
import { memoryData } from './memoryMapFixtures.mjs';

const version = JSON.parse(readFileSync(new URL('../../../apps/aegis-node/package.json', import.meta.url), 'utf8')).version;
const port = 18095;
const shots = process.env.AEGIS_MM_SHOTS || join(tmpdir(), 'aegis-memory-map-shots');
mkdirSync(shots, { recursive: true });
let mapStatus = 200;
let mapBody = memoryData({ count: 12, unlinked: 3 });
const json = (res, body, status = 200) => {
  res.writeHead(status, { 'Content-Type': 'application/json', 'Cache-Control': 'no-store' });
  res.end(body === null ? '' : JSON.stringify(body));
};
const server = http.createServer(async (req, res) => {
  res.setHeader('Access-Control-Allow-Origin', 'http://127.0.0.1:1420');
  res.setHeader('Access-Control-Allow-Headers', 'Content-Type');
  res.setHeader('Access-Control-Allow-Methods', 'GET,POST,OPTIONS');
  if (req.method === 'OPTIONS') return json(res, null, 204);
  const url = new URL(req.url, 'http://localhost');
  for await (const _ of req) { /* drain */ }
  const path = url.pathname;
  if (path === '/api/memory/map') return mapStatus === 200 ? json(res, mapBody) : json(res, { error: 'fixture' }, mapStatus);
  if (path === '/api/health') return json(res, { status: 'ok' });
  if (path === '/api/voice/status') return json(res, { enabled: false, available: false });
  if (path === '/api/voice/transcription/status') return json(res, { enabled: false, configured: false });
  if (path === '/api/email/status') return json(res, { isConnected: true });
  if (path === '/api/notifications/configuration') return json(res, { enabled: false });
  if (path === '/api/chat/proactive-activity') return json(res, []);
  if (path === '/api/chat/conversations') return json(res, { items: [], hasMore: false });
  if (path === '/api/chat/model-settings') return json(res, {
    model: 'opus-fixture', reasoningEffort: 'high', saved: true, revision: 'r1',
    models: [{ id: 'opus-fixture', label: 'Modelo de teste' }], efforts: [{ id: 'high', label: 'Alto' }]
  });
  return json(res, { error: 'Unknown fixture path' }, 404);
});
await new Promise(resolve => server.listen(port, '127.0.0.1', resolve));

const browser = await chromium.launch({
  executablePath: process.env.PLAYWRIGHT_CHROMIUM_EXECUTABLE,
  headless: true,
  args: ['--use-gl=angle', '--use-angle=swiftshader', '--enable-unsafe-swiftshader']
});
const errors = [];
const tauriMock = (platform, backendUrl) => ({ version, platform, backendUrl });
async function newPage(context, platform) {
  await context.addInitScript(({ info }) => {
    localStorage.setItem('aegis.voice.autoSpeak', 'false');
    window.__TAURI_INTERNALS__ = { invoke: async command => {
      if (command === 'runtime_info') return { platform: info.platform, backendUrl: info.backendUrl, version: info.version, processSessionId: 'memory-map-fixture' };
      if (command === 'node_read_visibility') return true;
      if (command === 'node_status') return { state: 'unpaired', node: null, error: null };
      if (command === 'node_transport_status') return { transportState: 'online' };
      if (command === 'node_action_state') return { pendingActions: 0 };
      if (command === 'node_notification_settings') return { granted: false, pushConfigured: false };
      if (command === 'node_consume_reminder_open') return { reminderId: null, conversationId: null };
      if (command === 'check_backend') return { status: 'connected' };
      return;
    } };
  }, { info: tauriMock(platform, `http://127.0.0.1:${port}`) });
  const page = await context.newPage();
  page.on('pageerror', error => errors.push(error.message));
  await page.goto('http://127.0.0.1:1420');
  await page.locator('.chat-panel').waitFor();
  return page;
}

const openMap = async page => {
  const expand = page.locator('#sidebar-expand-button');
  if (await expand.isVisible()) await expand.click();
  await page.locator('.memory-map-button').click();
  await page.locator('.mm-root[data-state="ready"][data-renderer]').waitFor({ timeout: 20000 });
};
const closeMap = async page => {
  await page.locator('.mm-close').click();
  await page.locator('.mm-root').waitFor({ state: 'detached' });
};
const snapshot = page => page.evaluate(() => window.__aegisMemoryMap.engine().snapshot());
const screenOf = (page, index) => page.evaluate(i => window.__aegisMemoryMap.engine().screenOf(i), index);
// Arrival is staggered: wait until the star has appeared before measuring it.
const waitStar = (page, index) => page.waitForFunction(i => window.__aegisMemoryMap.engine().screenOf(i) !== null, index, { timeout: 15000 });
const starInfo = page => page.evaluate(() => {
  const m = window.__aegisMemoryMap.model();
  return { stars: m.stars.map(s => ({ index: s.index, name: s.name, isOwner: s.isOwner, factCount: s.facts.length })), links: m.links.map(l => ({ a: l.a, b: l.b })) };
});
const overlapsAny = boxes => {
  for (let i = 0; i < boxes.length; i++) {
    for (let j = i + 1; j < boxes.length; j++) {
      const p = boxes[i], q = boxes[j];
      if (p.x0 < q.x1 && p.x1 > q.x0 && p.y0 < q.y1 && p.y1 > q.y0) return [i, j];
    }
  }
  return null;
};
const pause = ms => new Promise(resolve => setTimeout(resolve, ms));

// Drag with one finger (phone, CDP touch) or one mouse button (desktop).
async function dragStar(page, platform, from, dx, dy) {
  if (platform === 'phone') {
    const cdp = await page.context().newCDPSession(page);
    await cdp.send('Input.dispatchTouchEvent', { type: 'touchStart', touchPoints: [{ x: from.x, y: from.y }] });
    for (let k = 1; k <= 14; k++) await cdp.send('Input.dispatchTouchEvent', { type: 'touchMove', touchPoints: [{ x: from.x + (dx * k) / 14, y: from.y + (dy * k) / 14 }] });
    await cdp.send('Input.dispatchTouchEvent', { type: 'touchEnd', touchPoints: [] });
    return;
  }
  await page.mouse.move(from.x, from.y);
  await page.mouse.down();
  for (let k = 1; k <= 14; k++) await page.mouse.move(from.x + (dx * k) / 14, from.y + (dy * k) / 14);
  await page.mouse.up();
}
async function tapAt(page, platform, point) {
  if (platform === 'phone') await page.touchscreen.tap(point.x, point.y);
  else await page.mouse.click(point.x, point.y);
}

async function runMapSuite(platform, viewport) {
  const context = await browser.newContext({ viewport, hasTouch: platform === 'phone', timezoneId: 'America/Sao_Paulo' });
  const page = await newPage(context, platform === 'phone' ? 'android' : 'windows');
  mapBody = memoryData({ count: 12, unlinked: 3 });
  mapStatus = 200;

  // open, focus, back, escape, close
  await openMap(page);
  assert.equal(await page.evaluate(() => document.activeElement?.classList.contains('mm-text')), true, 'focus moves into the map');
  await pause(2500);
  await page.screenshot({ path: join(shots, `${platform}-full.png`) });
  const engineRef = await page.evaluate(() => { window.__mmRef = window.__aegisMemoryMap.engine(); return true; });
  assert.ok(engineRef);
  await closeMap(page);
  assert.equal(await page.evaluate(() => window.__mmRef.snapshot().disposed), true, 'engine disposed on close');
  assert.equal(await page.evaluate(() => typeof window.__aegisMemoryMap), 'undefined', 'test seam removed on close');
  assert.equal(await page.locator('.chat-panel').count(), 1, 'chat stays mounted');
  await openMap(page);
  await page.keyboard.press('Escape');
  await page.locator('.mm-root').waitFor({ state: 'detached' });
  await openMap(page);
  await page.evaluate(() => window.dispatchEvent(new Event('aegis-back', { cancelable: true })));
  await page.locator('.mm-root').waitFor({ state: 'detached' });

  // one star: drag it, release, it stays
  await openMap(page);
  const { stars, links } = await starInfo(page);
  const star = stars.find(s => !s.isOwner && s.factCount > 0);
  await waitStar(page, star.index);
  const before = await screenOf(page, star.index);
  assert.ok(before, 'star is on screen');
  await dragStar(page, platform, before, 90, 40);
  await pause(1200);
  const afterDrag = await screenOf(page, star.index);
  assert.ok(Math.hypot(afterDrag.x - before.x, afterDrag.y - before.y) > 60, `dragged star moved (${Math.round(afterDrag.x - before.x)}, ${Math.round(afterDrag.y - before.y)})`);
  const kept = (await snapshot(page)).offsets.find(o => o.index === star.index);
  await pause(2000);
  const later = (await snapshot(page)).offsets.find(o => o.index === star.index);
  assert.ok(kept && later, 'offset kept');
  assert.ok(Math.abs(later.x - kept.x) < 2 && Math.abs(later.y - kept.y) < 2, 'the star stays where it was left');
  assert.ok((await snapshot(page)).moved >= 1, 'Reorganizar is offered');
  await page.screenshot({ path: join(shots, `${platform}-dragged-after.png`) });

  // focus: tap a star, sheet with name and relation words, no codes
  const target = stars.find(s => !s.isOwner && s.factCount > 0 && s.index !== star.index);
  await waitStar(page, target.index);
  const at = await screenOf(page, target.index);
  await tapAt(page, platform, at);
  await page.locator('.mm-sheet h2').waitFor();
  assert.equal(await page.locator('.mm-sheet h2').innerText(), target.name);
  assert.equal((await snapshot(page)).selected, target.index);
  const degree = links.filter(l => l.a === target.index || l.b === target.index).length;
  assert.equal(await page.locator('.mm-rel').count(), degree, 'one relation row per link');
  const relTexts = await page.locator('.mm-rel-text').allInnerTexts();
  for (const text of relTexts) assert.ok(!/[A-Z]{2,}_[A-Z]/.test(text), `no code in "${text}"`);
  assert.equal(overlapsAny((await snapshot(page)).labels), null, 'no overlapping labels when focused');
  await page.screenshot({ path: join(shots, `${platform}-focus-panel.png`) });

  // relation in sheet moves focus
  await page.locator('.mm-rel').first().click();
  await pause(900);
  assert.notEqual((await snapshot(page)).selected, target.index);
  // on the phone the sheet covers the pill: close it before using the pill
  await page.locator('.mm-sheet .mm-icon').click();
  await page.locator('.mm-sheet').waitFor({ state: 'detached' });

  // unlinked list
  await page.locator('[aria-label="Lista de memórias"]').click();
  await page.locator('.mm-list h3', { hasText: 'Sem ligação' }).waitFor();
  await page.screenshot({ path: join(shots, `${platform}-list.png`) });
  await page.locator('.mm-list .mm-icon').click();
  await page.locator('.mm-list').waitFor({ state: 'detached' });

  // search, accent and case insensitive, then focus from the result
  await page.locator('[aria-label="Buscar"]').click();
  await page.locator('.mm-search input').fill('MEMORIA 3');
  await page.locator('.mm-results button').first().waitFor();
  await page.screenshot({ path: join(shots, `${platform}-search.png`) });
  await page.locator('.mm-results button').first().click();
  await page.locator('.mm-sheet h2').waitFor();
  await page.locator('.mm-search input').count().then(count => assert.equal(count, 0));
  await page.locator('.mm-sheet .mm-icon').click();
  await page.locator('.mm-sheet').waitFor({ state: 'detached' });
  await page.locator('[aria-label="Buscar"]').click();
  await page.locator('.mm-search input').fill('zzzz sem nome');
  await page.locator('.mm-none').waitFor();
  await page.screenshot({ path: join(shots, `${platform}-search-empty.png`) });
  await page.locator('[aria-label="Fechar busca"]').click();

  // timeline: earlier months hide later memories; back to today
  await page.locator('[aria-label="Linha do tempo"]').click();
  await page.evaluate(() => { const el = document.querySelector('.mm-range'); el.value = '0'; el.dispatchEvent(new Event('input')); });
  await pause(300);
  assert.equal(/^Hoje/.test(await page.locator('.mm-tl-label').innerText()), false, 'earlier month');
  await page.screenshot({ path: join(shots, `${platform}-timeline-past.png`) });
  await page.locator('.mm-pill-button', { hasText: 'Voltar a hoje' }).click();
  assert.equal(/^Hoje/.test(await page.locator('.mm-tl-label').innerText()), true);
  await page.locator('[aria-label="Linha do tempo"]').click();

  // resize and rotation: the picture and the text layers follow the viewport
  await page.setViewportSize({ width: viewport.height, height: viewport.width });
  await page.waitForFunction(() => { const r = document.querySelector('.mm-root').getBoundingClientRect(); const t = document.querySelector('.mm-text'); return t.width === Math.round(r.width) && t.height === Math.round(r.height); }, null, { timeout: 10000 });
  const sizes = await page.evaluate(() => {
    const root = document.querySelector('.mm-root').getBoundingClientRect();
    const text = document.querySelector('.mm-text');
    return { w: root.width, h: root.height, cw: text.width, ch: text.height };
  });
  assert.equal(sizes.cw, Math.round(sizes.w), 'text layer follows the width');
  assert.equal(sizes.ch, Math.round(sizes.h), 'text layer follows the height');
  await page.setViewportSize(viewport);
  await pause(300);

  // context loss and restore (WebGL only)
  if ((await snapshot(page)).mode === 'webgl') {
    await page.evaluate(() => { window.__lose = document.querySelector('.mm-picture').getContext('webgl2').getExtension('WEBGL_lose_context'); window.__lose.loseContext(); });
    await pause(300);
    await page.evaluate(() => window.__lose.restoreContext());
    await pause(500);
    assert.ok(await screenOf(page, stars[0].index) !== undefined, 'map still answers after restore');
  }
  await closeMap(page);
  await context.close();
}

async function runStateSuite() {
  const context = await browser.newContext({ viewport: { width: 1280, height: 800 }, timezoneId: 'America/Sao_Paulo' });
  const page = await newPage(context, 'windows');

  // error with retry
  mapStatus = 500;
  await page.locator('.memory-map-button').click();
  await page.locator('.mm-state[role="alert"]').waitFor();
  assert.match(await page.locator('.mm-state[role="alert"]').innerText(), /Não foi possível abrir o mapa/);
  mapStatus = 200;
  await page.locator('.mm-state button', { hasText: 'Tentar novamente' }).click();
  await page.locator('.mm-root[data-state="ready"]').waitFor();
  await closeMap(page);

  // empty
  mapBody = memoryData({ count: 0, owner: false, unlinked: 0 });
  await page.locator('.memory-map-button').click();
  await page.locator('.mm-state', { hasText: 'Ainda não há nada no mapa' }).waitFor();
  await page.screenshot({ path: join(shots, 'desktop-empty.png') });
  await closeMap(page);

  // truncated note
  mapBody = memoryData({ count: 12, truncated: true });
  await page.locator('.memory-map-button').click();
  await page.locator('.mm-truncated').waitFor();
  await closeMap(page);

  // sizes: owner only, 1, 2, 48, 150, 1000 memories; labels never overlap in the default view
  for (const count of [0, 1, 2, 48, 150, 1000]) {
    mapBody = memoryData({ count, unlinked: 3 });
    await page.locator('.memory-map-button').click();
    await page.locator('.mm-root[data-state="ready"]').waitFor({ timeout: 30000 });
    await pause(2200);
    const state = await snapshot(page);
    assert.equal(overlapsAny(state.labels), null, `no overlapping labels with ${count} memories`);
    assert.ok(state.dust, 'dust cluster is drawn');
    // the first view frames the whole sky: every star is on screen
    await page.waitForFunction(() => { const api = window.__aegisMemoryMap; return api.model().stars.every(s => api.engine().screenOf(s.index)); }, null, { timeout: 30000 });
    const outside = await page.evaluate(() => {
      const api = window.__aegisMemoryMap;
      return api.model().stars.filter(s => { const p = api.engine().screenOf(s.index); return !p || p.x < 0 || p.y < 0 || p.x > innerWidth || p.y > innerHeight; }).map(s => { const p = api.engine().screenOf(s.index); return `${s.index}:${p ? Math.round(p.x) + ',' + Math.round(p.y) : 'hidden'}`; });
    });
    assert.deepEqual(outside, [], `all ${count} memories are on screen when the map opens`);
    await page.screenshot({ path: join(shots, `desktop-${count}.png`) });
    await closeMap(page);
  }

  // cleanup: opening and closing 20 times leaves no listener on window, document or media queries, and the heap does not grow
  mapBody = memoryData({ count: 150, unlinked: 3 });
  await page.evaluate(() => {
    const tracked = t => t === window || t === document || t instanceof MediaQueryList;
    const add = EventTarget.prototype.addEventListener, remove = EventTarget.prototype.removeEventListener;
    const items = [];
    EventTarget.prototype.addEventListener = function (type, l, o) { if (tracked(this) && l) items.push({ t: this, type, l, c: typeof o === 'object' ? !!o?.capture : !!o }); return add.call(this, type, l, o); };
    EventTarget.prototype.removeEventListener = function (type, l, o) {
      const c = typeof o === 'object' ? !!o?.capture : !!o;
      const i = items.findIndex(x => x.t === this && x.type === type && x.l === l && x.c === c);
      if (i >= 0) items.splice(i, 1);
      return remove.call(this, type, l, o);
    };
    window.__liveListeners = () => items.length;
  });
  const cdp = await context.newCDPSession(page);
  const heap = async () => { await cdp.send('HeapProfiler.collectGarbage'); const { metrics } = await cdp.send('Performance.getMetrics'); return metrics.find(m => m.name === 'JSHeapUsedSize').value; };
  await cdp.send('Performance.enable');
  const cycle = async () => {
    await page.locator('.memory-map-button').click();
    await page.locator('.mm-root[data-state="ready"]').waitFor({ timeout: 30000 });
    await pause(250);
    await closeMap(page);
  };
  for (let i = 0; i < 3; i++) await cycle();
  const listenersBefore = await page.evaluate(() => window.__liveListeners());
  const heapBefore = await heap();
  for (let i = 0; i < 20; i++) await cycle();
  const listenersAfter = await page.evaluate(() => window.__liveListeners());
  const heapAfter = await heap();
  assert.equal(listenersAfter, listenersBefore, 'no listener is left on window, document or media queries after 20 openings');
  assert.ok(heapAfter - heapBefore < 4 * 1024 * 1024, `heap after 20 openings grew ${Math.round((heapAfter - heapBefore) / 1024)} KiB`);
  console.log(`cleanup: listeners ${listenersBefore} -> ${listenersAfter}, heap ${Math.round(heapBefore / 1024)} -> ${Math.round(heapAfter / 1024)} KiB`);

  // reduced motion: nothing drifts
  const reduced = await browser.newContext({ viewport: { width: 1280, height: 800 }, reducedMotion: 'reduce' });
  const reducedPage = await newPage(reduced, 'windows');
  mapBody = memoryData({ count: 12 });
  await reducedPage.locator('.memory-map-button').click();
  await reducedPage.locator('.mm-root[data-state="ready"]').waitFor();
  await pause(500);
  const index = (await starInfo(reducedPage)).stars.find(s => !s.isOwner).index;
  await waitStar(reducedPage, index);
  const first = await screenOf(reducedPage, index);
  await pause(700);
  const second = await screenOf(reducedPage, index);
  assert.ok(Math.abs(first.x - second.x) < 0.5 && Math.abs(first.y - second.y) < 0.5, 'reduced motion: no drift');
  await reduced.close();
  await context.close();
}

try {
  mapBody = memoryData({ count: 12, unlinked: 3 });
  await runMapSuite('phone', { width: 412, height: 915 });
  await runMapSuite('desktop', { width: 1280, height: 800 });
  await runStateSuite();
  assert.deepEqual(errors, [], 'no page errors');
  console.log(`memory map browser test: ok (shots in ${shots})`);
} finally {
  await browser.close();
  server.close();
}
