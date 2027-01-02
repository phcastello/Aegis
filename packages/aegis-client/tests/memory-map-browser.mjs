// Copyright (C) 2026-2027 Pedro Hasson Castello. All rights reserved.

// Memory map in the shared client, with the chat from apps/aegis-node (dev server on 127.0.0.1:1420) and an isolated
// fixture API. Invented data only. Software WebGL, so this is not a GPU or device test.
import assert from 'node:assert/strict';
import http from 'node:http';
import { mkdirSync, readFileSync } from 'node:fs';
import { tmpdir } from 'node:os';
import { join } from 'node:path';
import { chromium } from 'playwright-core';
import { memoryData, realisticData, sizedData } from './memoryMapFixtures.mjs';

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
  await page.locator('.mm-root[data-state="ready"][data-renderer]').waitFor({ timeout: 30000 });
  await page.waitForFunction(() => window.__mapa);
};
const clickMapButton = async page => {
  const expand = page.locator('#sidebar-expand-button');
  if (await expand.isVisible()) await expand.click();
  await page.locator('.memory-map-button').click();
};
// Largest colour step between the pixels just outside and just inside the list header's edges.
const headerSeam = async page => {
  const box = await page.locator('.list-head').boundingBox();
  const shot = (await page.screenshot()).toString('base64');
  return page.evaluate(async ({ shot, box }) => {
    const image = await createImageBitmap(await (await fetch('data:image/png;base64,' + shot)).blob());
    const canvas = new OffscreenCanvas(image.width, image.height), draw = canvas.getContext('2d');
    draw.drawImage(image, 0, 0);
    const ratio = image.width / innerWidth, at = (x, y) => draw.getImageData(Math.round(x * ratio), Math.round(y * ratio), 1, 1).data;
    let step = 0;
    const compare = (a, b) => { for (let c = 0; c < 3; c += 1) step = Math.max(step, Math.abs(a[c] - b[c])); };
    for (const edge of [box.x, box.x + box.width]) for (const y of [box.y + 3, box.y + 8]) compare(at(edge - 5, y), at(edge + 5, y));
    const middle = box.x + box.width / 2;
    if (box.y >= 4) compare(at(middle, box.y - 3), at(middle, box.y + 3));
    return step;
  }, { shot, box });
};
const closeMap = async page => {
  await page.locator('.mm-close').click();
  await page.locator('.mm-root').waitFor({ state: 'detached' });
};
const pause = ms => new Promise(resolve => setTimeout(resolve, ms));
const labels = page => page.evaluate(() => window.__mapa.labels());
const nodes = page => page.evaluate(() => window.__mapa.nodes());
const overlapsAny = boxes => {
  for (let i = 0; i < boxes.length; i++) {
    for (let j = i + 1; j < boxes.length; j++) {
      const p = boxes[i], q = boxes[j];
      if (p.x0 < q.x1 && p.x1 > q.x0 && p.y0 < q.y1 && p.y1 > q.y0) return `${p.t} / ${q.t}`;
    }
  }
  return null;
};
// Two names may cross while one fades out and the other fades in (0.12 s time constant, gone in 26 frames), and a
// placed name keeps its spot with up to 2.5 px of intrusion so that it does not flicker. Anything beyond that is a collision.
const lastingOverlap = page => page.evaluate(() => {
  const m = window.__mapa, run = new Map(); let found = null;
  m.hold(true);
  for (let f = 0; f < 600 && !found; f++) {
    m.updOnly(1); m.prepOnly(1); m.textOnly(1);
    const l = m.labels(), now = new Set();
    for (let i = 0; i < l.length; i++) for (let j = i + 1; j < l.length; j++) {
      const p = l[i], q = l[j];
      if (p.b !== q.b && Math.min(p.x1, q.x1) - Math.max(p.x0, q.x0) > 3 && Math.min(p.y1, q.y1) - Math.max(p.y0, q.y0) > 3) now.add(`${p.t} / ${q.t}`);
    }
    for (const k of run.keys()) if (!now.has(k)) run.delete(k);
    for (const k of now) { run.set(k, (run.get(k) || 0) + 1); if (run.get(k) > 30) found = k; }
  }
  m.hold(false);
  return found;
});
const isOn = (page, sel) => page.locator(sel).evaluate(el => el.classList.contains('on') || el.classList.contains('open'));

async function dragFrom(page, platform, from, dx, dy) {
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
const tapAt = (page, platform, p) => platform === 'phone' ? page.touchscreen.tap(p.x, p.y) : page.mouse.click(p.x, p.y);
// a visible star with a free neighbourhood, so that the tap lands on it
const pickStar = async (page, skip = []) => {
  const list = (await nodes(page)).filter(n => n.v > 0.9 && n.n !== 'Dona Exemplo' && !skip.includes(n.id) && n.sx > 40 && n.sy > 120);
  assert.ok(list.length > 3, 'stars are visible');
  return list[Math.floor(list.length / 2)];
};

async function runMapSuite(platform, viewport) {
  const context = await browser.newContext({ viewport, hasTouch: platform === 'phone', timezoneId: 'America/Sao_Paulo' });
  const page = await newPage(context, platform === 'phone' ? 'android' : 'windows');
  mapBody = realisticData();
  mapStatus = 200;
  await openMap(page);
  await pause(3000);
  await page.screenshot({ path: join(shots, `${platform}-full.png`) });

  // dialog: the background is inert and the focus stays inside
  assert.equal(await page.evaluate(() => !!document.querySelector('.chat-panel')?.closest('[inert]') || document.querySelector('.chat-panel')?.hasAttribute('inert') || [...document.querySelectorAll('[inert]')].some(e => e.contains(document.querySelector('.chat-panel')))), true, 'background is inert');
  assert.equal(await page.evaluate(() => document.querySelector('.mm-root').contains(document.activeElement)), true, 'focus is inside the dialog');
  for (let i = 0; i < 40; i++) {
    await page.keyboard.press('Tab');
    assert.equal(await page.evaluate(() => document.querySelector('.mm-root').contains(document.activeElement)), true, 'Tab stays inside the dialog');
  }

  // text: no prototype leftovers, first hint says stars can be dragged
  const html = await page.locator('.mm-root').innerHTML();
  assert.ok(!/Corrigir|Esquecer|protótipo/i.test(html), 'no Corrigir, Esquecer or prototype note');
  assert.match(await page.locator('#hint').innerText(), /Arraste uma estrela/);

  // the map is the real shape: dust nebula with the count of facts without a relation
  const dust = await page.evaluate(() => window.__mapa.dust());
  assert.equal(dust.n, 52, 'dust has one point per unlinked fact');
  await page.waitForFunction(() => /sem ligação · 52/i.test(window.__mapa.dust().cap), null, { timeout: 15000 });
  assert.match((await page.evaluate(() => window.__mapa.dust())).cap, /sem ligação · 52/i, 'Sem ligação caption with the count');
  assert.equal(overlapsAny(await labels(page)), null, 'no overlapping labels at open');

  // drag a star: it follows, stays where it was left, Reorganizar button appears and works
  assert.equal(await isOn(page, '#reset'), false, 'Reorganizar hidden at first');
  const star = await pickStar(page);
  await dragFrom(page, platform, { x: star.sx, y: star.sy }, 70, 50);
  await page.evaluate(() => window.__mapa.settle(2400));
  const moved = (await nodes(page)).find(n => n.id === star.id);
  assert.ok(Math.hypot(moved.sx - star.sx, moved.sy - star.sy) > 40, 'the dragged star moved');
  await page.evaluate(() => window.__mapa.settle(2400));
  const still = (await nodes(page)).find(n => n.id === star.id);
  assert.ok(Math.hypot(still.sx - moved.sx, still.sy - moved.sy) < 16, `the star stays where it was left, up to the gentle ambient float (${Math.round(still.sx - moved.sx)}, ${Math.round(still.sy - moved.sy)}; from ${Math.round(star.sx)},${Math.round(star.sy)} to ${Math.round(moved.sx)},${Math.round(moved.sy)})`);
  assert.equal(await isOn(page, '#reset'), true, 'Reorganizar is offered');
  await page.screenshot({ path: join(shots, `${platform}-dragged.png`) });
  await page.locator('#reset').click();
  await page.waitForFunction(() => !document.querySelector('#reset').classList.contains('on'));

  // focus by tap: sheet with name, relation rows without codes, tags without "certo" for null certainty
  const target = await pickStar(page, [star.id]);
  await tapAt(page, platform, { x: target.sx, y: target.sy });
  await page.locator('#sheet.on h2, #sheet h2').first().waitFor();
  await pause(1500);
  assert.equal(await page.evaluate(() => window.__mapa.state().focus), target.id, 'the tapped star has the focus');
  for (const text of await page.locator('#sheet .rs').allInnerTexts()) assert.ok(!/[A-Z]{2,}_[A-Z]/.test(text) && !/_/.test(text), `no code in "${text}"`);
  assert.equal(await page.locator('#sheet .tag').filter({ hasText: /^certo$/ }).count(), 0, 'no "certo" tag when certainty is unknown');
  assert.equal(overlapsAny(await labels(page)), null, 'no overlapping labels when focused');
  await page.screenshot({ path: join(shots, `${platform}-focus.png`) });
  const rel = page.locator('#sheet .rel').first();
  if (await rel.count()) { await rel.click(); await pause(1200); }
  await page.locator('#sheet [data-act="close"]').click();
  await page.waitForFunction(() => window.__mapa.state().focus === null);
  await page.evaluate(() => window.__mapa.settle(3000));
  assert.deepEqual(await page.evaluate(() => window.__mapa.nodes().filter(n => n.a < 0.99).map(n => n.id)), [], 'no star stays dimmed after the focus closes');

  // the list opens as a dialog, shows Sem ligação, closes with its button and gives the focus back
  await page.locator('#bList').click();
  await page.locator('#list h3', { hasText: 'Sem ligação' }).first().waitFor();
  await page.waitForTimeout(700);
  const seam = await headerSeam(page);
  assert.ok(seam <= 4, `the list header blends into the sheet, no box behind the title (step of ${seam} levels)`);
  assert.equal(await page.evaluate(() => document.querySelector('#pill').closest('[inert]') !== null || document.querySelector('#pill').hasAttribute('inert')), true, 'map is inert under the list');
  await page.screenshot({ path: join(shots, `${platform}-list.png`) });
  await page.locator('#listClose').click();
  await page.locator('#list').waitFor({ state: 'hidden' });

  // search, accent and case insensitive; result focuses the star
  await page.locator('#bSearch').click();
  await page.locator('#q').fill('MARINA');
  await page.locator('#res [role="option"]').first().waitFor();
  // Groups come first in the results and open a list; a memory focuses its star.
  assert.ok((await page.locator('#res [data-id]').count()) >= 2, 'the homonym gives two results');
  await page.screenshot({ path: join(shots, `${platform}-search.png`) });
  await page.locator('#res [data-id]').first().click();
  await page.waitForFunction(() => window.__mapa.state().focus !== null);
  for (let i = 0; i < 3 && (await page.evaluate(() => window.__mapa.state().focus)) !== null; i++) { await page.keyboard.press('Escape'); await pause(500); }
  assert.equal(await page.evaluate(() => window.__mapa.state().focus), null, 'Escape peels the search and the focus');
  await page.locator('#bSearch').click();
  await page.locator('#q').fill('zzzz sem nome');
  await pause(300);
  await page.locator('#qx').click();

  // timeline: an earlier month hides later memories; back to today
  await page.locator('#bTl').click();
  await page.evaluate(() => { const el = document.querySelector('#tlr'); el.value = '30'; el.dispatchEvent(new Event('input', { bubbles: true })); });
  await pause(1500);
  assert.equal(/^Hoje/.test(await page.locator('#tlLbl').innerText()), false, 'earlier month');
  await page.screenshot({ path: join(shots, `${platform}-timeline.png`) });
  await page.locator('#tlNow').click();
  await pause(800);
  assert.equal(/^Hoje/.test(await page.locator('#tlLbl').innerText()), true);
  await page.locator('#bTl').click();

  // resize: the canvases follow the viewport
  await page.setViewportSize({ width: viewport.height, height: viewport.width });
  await page.waitForFunction(() => { const r = document.querySelector('.mm-root').getBoundingClientRect(); const t = document.querySelector('#txt'); return t.width === Math.round(r.width * window.__mapa.state().DPR) || t.width === Math.round(r.width); });
  await page.setViewportSize(viewport);
  await pause(500);

  // real context loss: the picture is dropped, then it comes back and the map still draws
  if (await page.evaluate(() => window.__mapa.mode) === 'webgl') {
    await page.evaluate(() => { window.__ext = document.querySelector('#gl').getContext('webgl2').getExtension('WEBGL_lose_context'); window.__mapa.lost(); });
    await pause(500);
    await page.evaluate(() => { window.__lost = document.querySelector('#gl').getContext('webgl2'); });
    const lost = await page.evaluate(() => window.__lost === null || window.__lost.isContextLost());
    assert.equal(lost, true, 'context really lost');
    await page.evaluate(() => window.__ext.restoreContext());
    await page.waitForFunction(() => { const g = document.querySelector('#gl').getContext('webgl2'); return g && !g.isContextLost(); }, null, { timeout: 8000 });
    await pause(800);
    const px = await page.evaluate(() => { const g = document.querySelector('#gl').getContext('webgl2'); const w = g.drawingBufferWidth, h = g.drawingBufferHeight; const b = new Uint8Array(w * h * 4); window.__mapa.render(); g.readPixels(0, 0, w, h, g.RGBA, g.UNSIGNED_BYTE, b); let lit = 0; for (let i = 0; i < b.length; i += 4 * 17) if (b[i] + b[i + 1] + b[i + 2] > 120) lit++; return lit; });
    assert.ok(px > 20, `picture comes back after the restore (${px} bright samples)`);
  }
  await closeMap(page);
  await context.close();
}

async function runStateSuite() {
  const context = await browser.newContext({ viewport: { width: 412, height: 915 }, hasTouch: true, timezoneId: 'America/Sao_Paulo' });
  const page = await newPage(context, 'android');

  mapStatus = 500;
  await clickMapButton(page);
  await page.locator('.mm-state[role="alert"]').waitFor();
  assert.match(await page.locator('.mm-state[role="alert"]').innerText(), /Não foi possível abrir o mapa/);
  mapStatus = 200;
  await page.locator('.mm-retry').click();
  await page.locator('.mm-root[data-state="ready"]').waitFor();
  await closeMap(page);

  mapBody = memoryData({ count: 0, owner: false, unlinked: 0 });
  await clickMapButton(page);
  await page.locator('.mm-state', { hasText: 'Ainda não há nada no mapa' }).waitFor();
  await closeMap(page);

  mapBody = memoryData({ count: 12, truncated: true });
  await clickMapButton(page);
  await page.locator('.mm-truncated').waitFor();
  await closeMap(page);

  // sizes: labels never overlap and the whole sky is on screen
  for (const count of [0, 1, 2, 48, 150, 1000]) {
    mapBody = count === 48 ? realisticData() : sizedData(count);
    await clickMapButton(page);
    if (count === 0) {
      await page.locator('.mm-state', { hasText: 'Ainda não há nada no mapa' }).waitFor();
      await closeMap(page);
      continue;
    }
    await page.locator('.mm-root[data-state="ready"]').waitFor({ timeout: 30000 });
    await page.waitForFunction(() => window.__mapa, null, { timeout: 30000 });
    await pause(3000);
    assert.equal(await lastingOverlap(page), null, `no overlapping labels with ${count} memories`);
    const seen = (await nodes(page)).filter(n => n.v > 0.5);
    const out = seen.filter(n => n.sx < -2 || n.sy < -2 || n.sx > viewportW(page) || n.sy > 915);
    assert.deepEqual(out.map(n => n.id), [], `all ${count} memories are on screen at open`);
    await page.screenshot({ path: join(shots, `phone-${count}.png`) });
    await closeMap(page);
  }

  // cleanup: 20 open/close cycles leave no listener on window, document or media queries, and the heap does not grow
  mapBody = sizedData(150);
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
    await clickMapButton(page);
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
  assert.equal(listenersAfter, listenersBefore, 'no listener is left after 20 openings');
  assert.ok(heapAfter - heapBefore < 4 * 1024 * 1024, `heap after 20 openings grew ${Math.round((heapAfter - heapBefore) / 1024)} KiB`);
  assert.equal(await page.evaluate(() => typeof window.__mapa), 'undefined', 'test seam removed on close');
  console.log(`cleanup: listeners ${listenersBefore} -> ${listenersAfter}, heap ${Math.round(heapBefore / 1024)} -> ${Math.round(heapAfter / 1024)} KiB`);
  await context.close();
}
const viewportW = () => 412;

try {
  await runMapSuite('phone', { width: 412, height: 915 });
  await runMapSuite('desktop', { width: 1280, height: 800 });
  await runStateSuite();
  assert.deepEqual(errors, [], 'no page errors');
  console.log(`memory map browser test: ok (shots in ${shots})`);
} finally {
  await browser.close();
  server.close();
}
