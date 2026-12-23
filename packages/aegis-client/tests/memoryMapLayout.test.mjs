// SPDX-License-Identifier: AGPL-3.0-only
// Copyright (C) 2026 Pedro Hasson Castello
// See ADDITIONAL_TERMS.md for the attribution term.

import assert from 'node:assert/strict';
import test from 'node:test';
import { loadTypeScript } from './loadTypeScript.mjs';
import { memoryData } from './memoryMapFixtures.mjs';

const model = await loadTypeScript('../src/services/memoryMapModel.ts');
const layoutModule = await loadTypeScript('../src/services/memoryMapLayout.ts');

const build = data => model.buildMapModel(data);
const finite = values => values.every(value => Number.isFinite(value));

for (const count of [0, 1, 2, 48, 150, 1000]) {
  test(`layout with ${count} memories is finite, bounded and fast enough`, () => {
    const built = build(memoryData({ count, unlinked: count ? 3 : 0 }));
    const started = Date.now();
    const layout = layoutModule.layoutMap(built);
    const elapsed = Date.now() - started;
    assert.ok(finite(layout.x) && finite(layout.y), 'positions are finite');
    assert.ok(finite(layout.groupX) && finite(layout.groupY) && finite(layout.groupR), 'group geometry is finite');
    assert.ok(layout.bounds.x1 > layout.bounds.x0 && layout.bounds.y1 > layout.bounds.y0, 'bounds have area');
    assert.ok(elapsed < 4000, `layout took ${elapsed} ms`);
  });
}

test('the owner sits at the origin and every constellation keeps its own disc', () => {
  const built = build(memoryData({ count: 48 }));
  const layout = layoutModule.layoutMap(built);
  assert.equal(layout.x[built.owner], 0);
  assert.equal(layout.y[built.owner], 0);
  built.groups.forEach((group, g) => {
    for (const member of group.members) {
      const d = Math.hypot(layout.x[member] - layout.groupX[g], layout.y[member] - layout.groupY[g]);
      assert.ok(d <= layout.groupR[g] * 1.13 + 1e-3, `member inside its disc (${d.toFixed(1)} <= ${layout.groupR[g].toFixed(1)})`);
    }
  });
});

test('layout is deterministic for the same data', () => {
  const data = memoryData({ count: 30 });
  const a = layoutModule.layoutMap(build(data));
  const b = layoutModule.layoutMap(build(data));
  assert.deepEqual(Array.from(a.x), Array.from(b.x));
  assert.deepEqual(Array.from(a.y), Array.from(b.y));
});

test('unlinked facts get a dust cluster inside the bounds', () => {
  const layout = layoutModule.layoutMap(build(memoryData({ count: 6, unlinked: 5 })));
  assert.ok(layout.dust, 'dust exists');
  assert.ok(layout.dust.x - layout.dust.r >= layout.bounds.x0 - 1e-3);
  assert.ok(layout.dust.y + layout.dust.r <= layout.bounds.y1 + 1e-3);
  assert.equal(layoutModule.layoutMap(build(memoryData({ count: 6, unlinked: 0 }))).dust, null);
});

test('group ring: constellations are separated, not stacked', () => {
  const centers = layoutModule.groupCenters([120, 120, 120, 120]);
  const d = Math.hypot(centers.x[0] - centers.x[1], centers.y[0] - centers.y[1]);
  assert.ok(d > 120 * 2, 'neighbours do not touch');
  const many = layoutModule.groupCenters(Array.from({ length: 40 }, () => 100));
  assert.equal(many.x.length, 40);
  assert.ok(many.x.every((x, i) => Math.hypot(x, many.y[i]) > 100), 'no constellation on the owner');
});
