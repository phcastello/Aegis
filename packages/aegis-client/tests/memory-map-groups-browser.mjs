// Copyright (C) 2026-2027 Pedro Hasson Castello. All rights reserved.

// The memory map with server groups, on a phone and on a desktop: measures the open, the frames, a group and the search,
// takes screenshots and looks for captions that overlap or sit on stars. Fictional data, software WebGL: not a GPU or device test.
// Needs the dev server of apps/aegis-node (AEGIS_DEV_URL, default http://127.0.0.1:1420) and playwright-core (PLAYWRIGHT_CORE, a path or a name).
import assert from 'node:assert/strict';
import http from 'node:http';
import { mkdirSync, readFileSync, writeFileSync } from 'node:fs';
import { tmpdir } from 'node:os';
import { join } from 'node:path';
import { groupedData } from './memoryMapFixtures.mjs';

const { chromium } = await import(process.env.PLAYWRIGHT_CORE || 'playwright-core');
const version = JSON.parse(readFileSync(new URL('../../../apps/aegis-node/package.json', import.meta.url), 'utf8')).version;
const devUrl = process.env.AEGIS_DEV_URL || 'http://127.0.0.1:1420';
const port = 18097;
const shots = process.env.AEGIS_MM_SHOTS || join(tmpdir(), 'aegis-memory-map-groups');
mkdirSync(shots, { recursive: true });
let mapBody = null, details = {};
const json = (res, body, status = 200) => { res.writeHead(status, { 'Content-Type': 'application/json', 'Cache-Control': 'no-store' }); res.end(body === null ? '' : JSON.stringify(body)); };
const server = http.createServer(async (req, res) => {
  res.setHeader('Access-Control-Allow-Origin', new URL(devUrl).origin);
  res.setHeader('Access-Control-Allow-Headers', 'Content-Type');
  if (req.method === 'OPTIONS') return json(res, null, 204);
  for await (const _ of req) { /* drain */ }
  const path = new URL(req.url, 'http://localhost').pathname;
  if (path === '/api/memory/map') return json(res, mapBody);
  const entity = path.match(/^\/api\/memory\/map\/entities\/(.+)$/);
  if (entity) return details[entity[1]] ? json(res, details[entity[1]]) : json(res, { error: 'none' }, 404);
  if (path === '/api/health') return json(res, { status: 'ok' });
  if (path === '/api/voice/status') return json(res, { enabled: false, available: false });
  if (path === '/api/voice/transcription/status') return json(res, { enabled: false, configured: false });
  if (path === '/api/email/status') return json(res, { isConnected: true });
  if (path === '/api/notifications/configuration') return json(res, { enabled: false });
  if (path === '/api/chat/proactive-activity') return json(res, []);
  if (path === '/api/chat/conversations') return json(res, { items: [], hasMore: false });
  if (path === '/api/chat/model-settings') return json(res, { model: 'm', reasoningEffort: 'high', saved: true, revision: 'r1', models: [{ id: 'm', label: 'Modelo de teste' }], efforts: [{ id: 'high', label: 'Alto' }] });
  return json(res, { error: 'Unknown fixture path' }, 404);
});
await new Promise(resolve => server.listen(port, '127.0.0.1', resolve));
const browser = await chromium.launch({ executablePath: process.env.PLAYWRIGHT_CHROMIUM_EXECUTABLE, headless: true, args: ['--use-gl=angle', '--use-angle=swiftshader', '--enable-unsafe-swiftshader'] });
const errors = [];
const results = {};
const pause = ms => new Promise(resolve => setTimeout(resolve, ms));
const median = a => [...a].sort((p, q) => p - q)[Math.floor(a.length / 2)];
const pct = (a, p) => [...a].sort((x, y) => x - y)[Math.min(a.length - 1, Math.floor(a.length * p))];
const round = v => Math.round(v * 10) / 10;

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
  }, { info: { version, platform, backendUrl: `http://127.0.0.1:${port}` } });
  const page = await context.newPage();
  page.setDefaultTimeout(180_000); // a full-size frame in software WebGL can take longer than the default 30 s to capture
  page.on('pageerror', error => errors.push(error.message));
  await page.goto(devUrl);
  await page.locator('.chat-panel').waitFor();
  return page;
}
const openMap = async page => {
  const expand = page.locator('#sidebar-expand-button');
  if (await expand.isVisible()) await expand.click();
  await page.locator('.memory-map-button').click();
  await page.locator('.mm-root[data-state="ready"][data-renderer]').waitFor({ timeout: 60000 });
  await page.waitForFunction(() => window.__mapa);
};
const overlaps = boxes => { const out = []; for (let i = 0; i < boxes.length; i++) for (let j = i + 1; j < boxes.length; j++) { const p = boxes[i], q = boxes[j]; if (p.x0 < q.x1 && p.x1 > q.x0 && p.y0 < q.y1 && p.y1 > q.y0) out.push(`${p.t} / ${q.t}`); } return out; };
// a caption sitting on a star hides it: stars drawn (v > .5) inside the caption box with a small margin
const starsUnderCaptions = async page => page.evaluate(() => {
  const nodes = window.__mapa.nodes().filter(n => n.v > 0.5), out = [];
  for (const c of window.__mapa.caps()) {
    if (c.a < 0.3 || !c.nm) continue;
    for (const n of nodes) if (n.sx > c.x - c.w / 2 - 3 && n.sx < c.x + c.w / 2 + 3 && n.sy > c.y - 9 && n.sy < c.y + 8) out.push(`${n.n} under ${c.nm}`);
  }
  return out;
});
const tap = (page, platform, p) => platform === 'phone' ? page.touchscreen.tap(p.x, p.y) : page.mouse.click(p.x, p.y);

async function run(tag, { viewport, platform, throttle = 1, entities, facts, mutate, shoot = !process.env.AEGIS_MM_NOSHOTS, interact = true }) {
  const context = await browser.newContext({ viewport, hasTouch: platform === 'phone', deviceScaleFactor: platform === 'phone' ? 2 : 1, timezoneId: 'America/Sao_Paulo' });
  const page = await newPage(context, platform === 'phone' ? 'android' : 'windows');
  // AEGIS_MM_DATA: a response saved from a real server, to look at one's own memory on this machine
  const made = process.env.AEGIS_MM_DATA ? { data: JSON.parse(readFileSync(process.env.AEGIS_MM_DATA, 'utf8')), details: {} } : groupedData({ entities, facts });
  mapBody = made.data; details = made.details;
  if (mutate) mutate(mapBody);
  const cdp = await context.newCDPSession(page);
  if (throttle > 1) await cdp.send('Emulation.setCPUThrottlingRate', { rate: throttle });
  const out = { entities, facts, throttle, viewport };
  const t0 = Date.now();
  await openMap(page);
  out.openWallMs = Date.now() - t0;
  const marks = await page.evaluate(() => { const m = n => performance.getEntriesByName(n).at(-1)?.startTime; return { open: m('mm-open'), data: m('mm-data'), scene: m('mm-scene'), engine: m('mm-engine'), draw: m('mm-first-draw') }; });
  out.fetchMs = round(marks.data - marks.open); out.modelAndSceneMs = round(marks.scene - marks.data); out.engineWithLayoutMs = round(marks.engine - marks.scene); out.layoutMs = round(await page.evaluate(() => window.__mapa.layoutMs()));
  out.firstDrawAfterEngineMs = round(marks.draw - marks.engine); out.openToFirstDrawMs = round(marks.draw - marks.open);
  out.jsonKB = Math.round(JSON.stringify(mapBody).length / 1024);
  await pause(4200 * Math.min(2, throttle));
  await page.evaluate(() => window.__mapa.settle(1500));
  if (shoot) await page.screenshot({ path: join(shots, `${tag}-1-mapa.png`) });
  const hiddenAtStart = await page.evaluate(() => window.__mapa.hidden());
  out.starsHeldBack = hiddenAtStart;
  out.overlapsAtOpen = overlaps(await page.evaluate(() => window.__mapa.labels()));
  out.starsUnderCaptions = await starsUnderCaptions(page);
  out.captions = (await page.evaluate(() => window.__mapa.caps())).filter(c => c.a > 0.3).map(c => c.nm);
  // frame time of the engine itself while animating (CPU parts and the draw call, software GL)
  const frames = await page.evaluate(() => window.__mapa.cpuRun(90));
  // Software WebGL still has those 90 draws in its queue, well over 30 s on a slow host: let it drain before the next timed step.
  await page.evaluate(() => new Promise(resolve => requestAnimationFrame(() => requestAnimationFrame(resolve))));
  const cpu = frames.map(f => f[0] + f[2]), draw = frames.map(f => f[1]);
  out.frameCpuMs = { median: round(median(cpu)), p95: round(pct(cpu, .95)) };
  out.frameDrawCallMs = { median: round(median(draw)), p95: round(pct(draw, .95)) };
  // real frame spacing while the camera is dragged around
  await page.evaluate(() => { window.__dt = []; let last = performance.now(); window.__stop = false; const loop = t => { window.__dt.push(t - last); last = t; if (!window.__stop) requestAnimationFrame(loop); }; requestAnimationFrame(loop); });
  const cx = viewport.width / 2, cy = viewport.height / 2;
  if (platform === 'phone') {
    const c = await context.newCDPSession(page);
    for (let r = 0; r < 3; r++) { await c.send('Input.dispatchTouchEvent', { type: 'touchStart', touchPoints: [{ x: cx, y: cy }] }); for (let k = 1; k <= 20; k++) await c.send('Input.dispatchTouchEvent', { type: 'touchMove', touchPoints: [{ x: cx + (r % 2 ? -1 : 1) * k * 6, y: cy + k * 4 }] }); await c.send('Input.dispatchTouchEvent', { type: 'touchEnd', touchPoints: [] }); await pause(300); }
  } else {
    for (let r = 0; r < 3; r++) { await page.mouse.move(cx, cy); await page.mouse.down(); for (let k = 1; k <= 20; k++) await page.mouse.move(cx + (r % 2 ? -1 : 1) * k * 6, cy + k * 4); await page.mouse.up(); await pause(300); }
  }
  const dt = await page.evaluate(() => { window.__stop = true; return window.__dt.slice(2); });
  out.rafIntervalMs = { median: round(median(dt)), p95: round(pct(dt, .95)), frames: dt.length };
  if (!interact) { await context.close(); results[tag] = out; return out; }

  // open a group that holds back stars: by the "+N" caption when there is one
  const infos = await page.evaluate(() => window.__mapa.groups());
  const heavy = infos.filter(g => g.g >= 0 && g.hid > 0).sort((p, q) => q.hid - p.hid)[0];
  out.groupsInList = infos.length; out.groupsOnMap = infos.filter(g => g.g >= 0).length; out.groupsFeatured = infos.filter(g => g.featured).length;
  if (heavy) {
    const tm = await page.evaluate(i => { const t = performance.now(); window.__mapa.openGroup(i); return performance.now() - t; }, heavy.i);
    out.openGroupMs = round(tm); out.openGroup = `${heavy.caption} (+${heavy.hid})`;
    await page.evaluate(() => window.__mapa.settle(2500));
    out.heldBackAfterOpen = await page.evaluate(() => window.__mapa.hidden());
    out.overlapsAfterOpen = overlaps(await page.evaluate(() => window.__mapa.labels()));
    out.starsUnderCaptionsAfterOpen = await starsUnderCaptions(page);
    if (shoot) await page.screenshot({ path: join(shots, `${tag}-2-grupo.png`) });
    await page.evaluate(() => window.__mapa.fit());
    await page.evaluate(() => window.__mapa.settle(2000));
    if (shoot) await page.screenshot({ path: join(shots, `${tag}-2b-tudo-aberto.png`) });
  }
  // `advance` moves the map and its texts without the GL draw: hundreds of software draws would queue for minutes
  // looking elsewhere: a caption shows only while one of its own stars is on the screen
  out.captionsElsewhere = await page.evaluate(() => {
    const m = window.__mapa, advance = () => { m.updOnly(2); m.prepOnly(1); m.textOnly(1); }, wrong = [], shown = [], { x, y, s } = m.cam;
    m.hold(true);
    for (const c of m.caps().slice(0, 8)) {
      const at = m.nodes().find(n => n.id === m.members(c.g)[0]);
      m.cam.s = 1.3; m.cam.x = at.dx; m.cam.y = at.dy; for (let i = 0; i < 30; i++) advance();
      const { RG } = m.state(), stars = m.nodes().filter(n => n.v >= .2 && n.sx >= RG.x0 && n.sx <= RG.x1 && n.sy >= RG.y0 && n.sy <= RG.y1).map(n => n.id);
      for (const c of m.caps().filter(c => c.a > .3)) { shown.push(c.nm); if (!m.members(c.g).some(id => stars.includes(id))) wrong.push(c.nm); }
    }
    m.cam.s = s; m.cam.x = x; m.cam.y = y; m.step(30); m.hold(false);
    return { shown: shown.length, wrong };
  });
  if (out.captionsElsewhere.wrong.length) throw new Error('captions of groups outside the screen: ' + out.captionsElsewhere.wrong.join(', '));
  // the relation under a name keeps its natural width: it is cut with an ellipsis, never squeezed
  out.relationTexts = await page.evaluate(() => {
    const m = window.__mapa, advance = () => { m.updOnly(2); m.prepOnly(1); m.textOnly(1); }, c = document.createElement('canvas').getContext('2d'), out = { seen: 0, squeezed: [] };
    const hubs = m.nodes().sort((a, b) => b.cnt - a.cnt).slice(0, 8).map(n => n.id);
    for (const id of hubs) {
      m.focus(id); m.settle(1500); for (let i = 0; i < 40; i++) advance();
      c.font = m.chipFont;
      for (const l of m.labels().filter(l => /^← | →( · |$)/.test(l.t))) { out.seen++; if (c.measureText(l.t).width > l.x1 - l.x0 - 8) out.squeezed.push(l.t.length); }
    }
    m.clear(); m.settle(1200); return out;
  });
  if (out.relationTexts.squeezed.length) throw new Error('squeezed relation texts: ' + out.relationTexts.squeezed.length + ' of ' + out.relationTexts.seen);
  console.log('captions and relation texts', JSON.stringify([out.captionsElsewhere, out.relationTexts]));
  // a star that belongs to more groups, and one the server cut
  const multi = mapBody.nodes.find(n => !n.isOwner && mapBody.groups.filter(g => g.members.includes(n.id)).length > 1 && n.facts.length > 1);
  if (multi) {
    await page.evaluate(id => window.__mapa.focus(id), multi.id);
    await pause(900);
    await page.evaluate(() => window.__mapa.settle(1200));
    out.chips = await page.locator('.also .chip').allTextContents();
    if (shoot) await page.screenshot({ path: join(shots, `${tag}-3-painel.png`) });
    if (out.chips.length) { await page.locator('.also .chip').first().click(); await pause(900); await page.evaluate(() => window.__mapa.settle(1500)); out.chipOpened = out.chips[0]; if (shoot) await page.screenshot({ path: join(shots, `${tag}-3b-chip.png`) }); }
    await page.evaluate(() => { window.__mapa.closeList(); window.__mapa.clear(); });
    await pause(800);
  }
  const cutId = Object.keys(details)[0];
  if (cutId) {
    await page.evaluate(id => window.__mapa.focus(id), cutId);
    await pause(900);
    const before = await page.locator('#sbody .fact').count();
    const noteBefore = await page.locator('#sbody [data-more]').count();
    if (noteBefore) { await page.locator('[data-act="load"]').click(); await page.waitForFunction(n => document.querySelectorAll('#sbody .fact').length > n, before, { timeout: 8000 }).catch(() => {}); }
    out.cutStar = { factsBefore: before, factsAfter: await page.locator('#sbody .fact').count(), noteShown: noteBefore };
    if (shoot) await page.screenshot({ path: join(shots, `${tag}-4-carregar-resto.png`) });
    await page.evaluate(() => window.__mapa.clear());
  }
  // list by group
  const tl = await page.evaluate(() => { const t = performance.now(); window.__mapa.list(); return performance.now() - t; });
  out.listBuildMs = round(tl);
  await page.waitForFunction(() => document.querySelector('#list')?.classList.contains('on'), null, { timeout: 30000 });
  await pause(1500);
  out.listSub = await page.locator('#listSub').innerText();
  out.listSections = await page.locator('#listBody h3').count();
  out.listRows = await page.locator('#listBody li button').count();
  if (shoot) await page.screenshot({ path: join(shots, `${tag}-5-lista.png`) });
  await page.evaluate(() => window.__mapa.closeList());
  await pause(500);
  // search: a group name, and a star that is not drawn
  const groupName = (mapBody.groups.find(g => g.kind === 'theme') ?? mapBody.groups[0]).label;
  const ts = await page.evaluate(t => { const s = performance.now(); window.__mapa.search(t); return performance.now() - s; }, groupName.split(' ')[0].toLowerCase());
  out.searchMs = round(ts);
  await pause(1500);
  out.searchResults = await page.locator('#res button').allTextContents();
  if (shoot) await page.screenshot({ path: join(shots, `${tag}-6-busca-grupo.png`) });
  await page.evaluate(() => window.__mapa.closeSearch());
  await context.close();
  results[tag] = out;
  assert.deepEqual(out.starsUnderCaptions, [], `${tag}: no star under a caption at open`);
  if (heavy) { assert.ok(out.heldBackAfterOpen < out.starsHeldBack, `${tag}: opening a group draws its held-back stars`); assert.deepEqual(out.starsUnderCaptionsAfterOpen, [], `${tag}: no star under a caption after opening a group`); }
  if (multi) assert.ok(out.chips.length > 0 && out.chips.every(c => c.trim()), `${tag}: the panel lists the other groups`);
  if (cutId) assert.ok(out.cutStar.factsAfter > out.cutStar.factsBefore, `${tag}: loading the rest adds the facts the server cut`);
  assert.ok(out.searchResults[0]?.includes('Grupo ·'), `${tag}: search finds the group by name`);
  assert.ok(out.listRows >= out.listSections, `${tag}: the list has sections with rows`);
  return out;
}

const PHONE = { width: 390, height: 844 }, DESK = { width: 1440, height: 900 };
const only = process.env.AEGIS_MM_ONLY;
const plan = [
  ['phone-grande', { viewport: PHONE, platform: 'phone', throttle: Number(process.env.AEGIS_MM_THROTTLE || 4), entities: 900, facts: 1500 }],
  ['phone-grande-sem-limite', { viewport: PHONE, platform: 'phone', throttle: 1, entities: 900, facts: 1500, interact: false }],
  ['desktop-grande', { viewport: DESK, platform: 'desktop', entities: 900, facts: 1500 }],
  ['phone-pequeno', { viewport: PHONE, platform: 'phone', throttle: 4, entities: 40, facts: 70 }],
  ['desktop-pequeno', { viewport: DESK, platform: 'desktop', entities: 40, facts: 70 }],
  ['desktop-servidor-antigo', { viewport: DESK, platform: 'desktop', entities: 40, facts: 70, interact: false, mutate: d => { delete d.groups; delete d.hasOwner; delete d.totalFacts; delete d.totalLinks; for (const n of d.nodes) { delete n.group; delete n.factCount; delete n.linkCount; for (const f of [...n.facts, ...n.mentions]) { delete f.firstToldAt; delete f.timeText; delete f.ended; } } } }],
  ['desktop-sem-dono', { viewport: DESK, platform: 'desktop', entities: 40, facts: 70, interact: false, mutate: d => { d.nodes = d.nodes.filter(n => !n.isOwner); d.links = d.links.filter(l => l.from !== 'owner' && l.to !== 'owner'); d.hasOwner = false; for (const g of d.groups) g.members = g.members.filter(m => m !== 'owner'); } }]
];
try {
  for (const [tag, opts] of plan) {
    if (only && !only.split(',').includes(tag)) continue;
    console.log('running', tag);
    await run(tag, opts);
    console.log(JSON.stringify({ [tag]: results[tag] }));
  }
} finally {
  writeFileSync(join(shots, 'medidas.json'), JSON.stringify({ errors, results }, null, 2));
  await browser.close();
  server.close();
}
assert.deepEqual(errors, [], 'no page errors');
console.log(`memory map groups browser run: ok (shots in ${shots})`);
