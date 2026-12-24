// SPDX-License-Identifier: AGPL-3.0-only
// Copyright (C) 2026 Pedro Hasson Castello
// See ADDITIONAL_TERMS.md for the attribution term.

// The border between the server's data and the engine: groups, captions, the three times of a fact, and seeds by id. Invented data only.
import assert from 'node:assert/strict';
import test from 'node:test';
import { loadTypeScript } from './loadTypeScript.mjs';
import { memoryData, fact } from './memoryMapFixtures.mjs';

const model = await loadTypeScript('../src/services/memoryMapModel.ts');
const scene = await loadTypeScript('../src/services/memoryMapScene.ts');
const layout = await loadTypeScript('../src/services/memoryMapLayout.ts');
const math = await loadTypeScript('../src/services/memoryMapMath.ts');

const group = (key, kind, members, extra = {}) => ({ key, kind, entityId: null, label: key, featured: false, members, ...extra });

test('a group that is not featured has no place on the map: its stars sit in their families, and it stays in the list and the search', () => {
  const data = memoryData({ count: 8 });
  data.groups = [group('b:amigo', 'bond', ['n0', 'n1', 'n2'], { label: 'Amigos' }), group('c:n4', 'theme', ['n4', 'n5', 'n6'], { label: 'Cerâmica', featured: true })];
  data.nodes.find(n => n.id === 'n0').group = 'b:amigo';
  data.nodes.find(n => n.id === 'n4').group = 'c:n4';
  const built = model.buildMapModel(data);
  const sc = scene.buildScene(built);
  assert.equal(sc.serverGroups, true);
  assert.ok(sc.all.some(g => g.key === 'b:amigo' && g.g === -1 && g.members.length === 3), 'listed with its members, not drawn');
  const ceramics = sc.groups.find(g => g.key === 'c:n4');
  assert.ok(ceramics && ceramics.cap && ceramics.count === 1, 'featured and drawn with a caption');
  assert.ok(sc.groups.every(g => g.key !== 'b:amigo'), 'no slot for a group that is not featured');
  const n0 = sc.nodes[built.indexById.get('n0')];
  assert.ok(sc.groups[n0.g].key.startsWith('f:'), 'sits in the family');
  assert.ok(n0.gs.some(i => sc.all[i].key === 'b:amigo'), 'still knows its group, for the chips');
  assert.ok(sc.all.filter(g => g.family).every(g => g.kind === 'family'));
});

test('every member of a group keeps one star: no star is repeated inside a group', () => {
  const data = memoryData({ count: 6 });
  data.groups = [group('t:coisa', 'type', ['n0', 'n1', 'n1', 'n2'], { featured: true })];
  const sc = scene.buildScene(model.buildMapModel(data));
  const members = sc.all.find(g => g.key === 't:coisa').members;
  assert.equal(new Set(members).size, members.length);
});

test('without groups from the server the map is as before: captions on the biggest constellations only', () => {
  const sc = scene.buildScene(model.buildMapModel(memoryData({ count: 12 })));
  assert.equal(sc.serverGroups, false);
  assert.ok(sc.groups.every(g => g.featured === false));
  assert.ok(sc.groups.filter(g => g.cap).length <= 12 && sc.groups.some(g => g.cap));
  assert.ok(sc.nodes.every(n => n.gs.length <= 1));
});

test('a map without an owner still builds: no sun, stars in groups and families', () => {
  const data = memoryData({ count: 6, owner: false });
  data.groups = [];
  data.hasOwner = false;
  const sc = scene.buildScene(model.buildMapModel(data));
  assert.equal(sc.sun, -1);
  assert.ok(sc.nodes.every(n => n.g >= 0));
});

test('the three times of a fact are told apart, and an imported history does not look recent', () => {
  const told = fact('f1', 'Plantou o limoeiro.', '2026-12-01T00:00:00Z', { firstToldAt: '2024-02-10T00:00:00Z', timeText: 'no verão de 2019', validFrom: '2019-01-01T00:00:00Z', timePrecision: 'Year' });
  const dates = scene.factDates(told, '2026-12-24T00:00:00Z');
  assert.equal(dates.h, 'Quando: no verão de 2019');
  assert.equal(dates.x, null);
  const from = scene.factDates(fact('f2', 'x', '2026-12-01T00:00:00Z', { validFrom: '2019-03-05T00:00:00Z', timePrecision: 'day' }), '2026-12-24T00:00:00Z');
  assert.equal(from.h, 'Quando: desde 5 mar 2019');
  assert.equal(scene.factDates(fact('f2b', 'x', '2026-12-01T00:00:00Z', { validFrom: '2019-03-05T00:00:00Z', timePrecision: 'Exact' }), '2026-12-24T00:00:00Z').h, 'Quando: desde 5 mar 2019');
  assert.equal(scene.factDates(fact('f2c', 'x', '2026-12-01T00:00:00Z', { validFrom: '2019-03-05T00:00:00Z', timePrecision: 'Approximate' }), '2026-12-24T00:00:00Z').h, 'Quando: desde mar 2019 (aproximado)');
  assert.equal(scene.factDates(fact('f2d', 'x', '2026-12-01T00:00:00Z', { validFrom: '2019-03-05T00:00:00Z', timePrecision: 'Unknown' }), '2026-12-24T00:00:00Z').h, 'Quando: desde mar 2019');
  const over = scene.factDates(fact('f3', 'x', '2026-12-01T00:00:00Z', { ended: true, validUntil: '2025-06-20T00:00:00Z' }), '2026-12-24T00:00:00Z');
  assert.equal(over.x, 'terminou em jun 2025');
  assert.equal(scene.factDates(fact('f4', 'x', '2026-12-01T00:00:00Z', { ended: true }), '2026-12-24T00:00:00Z').x, 'já não vale');
  assert.equal(scene.factDates(fact('f5', 'x', '2026-12-01T00:00:00Z', { validUntil: '2030-01-01T00:00:00Z' }), '2026-12-24T00:00:00Z').x, null, 'a date still ahead is not an end');

  const data = memoryData({ count: 2 });
  data.nodes[1].facts = [told];
  const sc = scene.buildScene(model.buildMapModel(data));
  const f = sc.nodes[1].F[0];
  assert.equal(f.told, true);
  assert.ok(f.l !== null && f.l > f.i, 'first told earlier than last told');
  assert.equal(sc.maxM - f.i, (2026 - 2024) * 12 + 10, 'placed by the first telling: 2024-02 to 2026-12');
});

test('a fact from an older server keeps today\'s words: only when it was told', () => {
  const sc = scene.buildScene(model.buildMapModel(memoryData({ count: 3 })));
  const f = sc.nodes[1].F[0];
  assert.deepEqual([f.told, f.l, f.h, f.x], [false, null, null, null]);
});

test('a star the server cut keeps its real totals and what was loaded on demand replaces the facts', () => {
  const data = memoryData({ count: 3 });
  data.nodes[1].factCount = 40; data.nodes[1].linkCount = 9;
  const built = model.buildMapModel(data);
  const sc = scene.buildScene(built);
  assert.equal(sc.nodes[1].tf, 40);
  assert.equal(sc.nodes[1].tl, 9);
  const detail = { id: data.nodes[1].id, facts: [fact('x1', 'Um.'), fact('x2', 'Dois.')], mentions: [], links: [{ id: 'lx', from: data.nodes[1].id, to: data.nodes[2].id, label: 'uses', ended: true, validFrom: null, validUntil: null, createdAt: '2021-01-01T00:00:00Z', certainty: 'tentative', facts: [] }], truncated: false };
  const extra = scene.sceneExtra(built, sc.base, detail, data.nodes[1].id);
  assert.equal(extra.F.length, 2);
  assert.deepEqual([extra.rels[0].other, extra.rels[0].ended, extra.rels[0].soft], [data.nodes[2].id, true, true]);
});

test('the same star gets the same place whatever its position in the list, and a hidden star takes no room', () => {
  const ids = Array.from({ length: 14 }, (_, i) => `e${i}`);
  const run = (order, skip = new Set()) => {
    const seed = order.map(id => math.hashSeed(`${id}|g`));
    const r = layout.layoutConstellations({ count: order.length, group: order.map(() => 0), groupSize: [order.length - skip.size], edges: [], dust: 0, aspect: 1.6, seed, groupSeed: [math.hashSeed('g')], skip: order.map(id => skip.has(id)) });
    return new Map(order.map((id, i) => [id, [r.x[i], r.y[i], r.z[i]]]));
  };
  const a = run(ids), b = run([...ids].reverse());
  for (const id of ids) for (let k = 0; k < 3; k++) assert.ok(Math.abs(a.get(id)[k] - b.get(id)[k]) < 1e-6, `${id} stays`);
  const hidden = run(ids, new Set(['e3', 'e9']));
  assert.deepEqual(hidden.get('e3'), [0, 0, hidden.get('e3')[2]], 'a hidden star is not placed');
});

test('slots of equal size are ordered by key, not by the position of the group', () => {
  const sizes = new Array(10).fill(4), seeds = sizes.map((_, i) => math.hashSeed('k' + i));
  const group = [-1]; sizes.forEach((c, g) => { for (let i = 0; i < c; i++) group.push(g); });
  const place = (perm) => {
    const r = layout.layoutConstellations({ count: group.length, group: group.map(g => (g < 0 ? g : perm.indexOf(g))), groupSize: perm.map(() => 4), edges: [], dust: 0, aspect: 1.6, groupSeed: perm.map(g => seeds[g]) });
    return perm.map((g, slot) => [g, r.slots[slot].cx, r.slots[slot].cy]).sort((p, q) => p[0] - q[0]);
  };
  const a = place([0, 1, 2, 3, 4, 5, 6, 7, 8, 9]), b = place([9, 8, 7, 6, 5, 4, 3, 2, 1, 0]);
  for (let i = 0; i < 10; i++) assert.ok(Math.abs(a[i][1] - b[i][1]) < 1e-6 && Math.abs(a[i][2] - b[i][2]) < 1e-6, `group ${i} keeps its place`);
});
