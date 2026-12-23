// SPDX-License-Identifier: AGPL-3.0-only
// Copyright (C) 2026 Pedro Hasson Castello
// See ADDITIONAL_TERMS.md for the attribution term.

import assert from 'node:assert/strict';
import test from 'node:test';
import { loadTypeScript } from './loadTypeScript.mjs';

const { layoutConstellations } = await loadTypeScript('../src/services/memoryMapLayout.ts');

const input = (groupSizes, extra = {}) => {
  const group = [-1]; groupSizes.forEach((size, g) => { for (let i = 0; i < size; i++) group.push(g); });
  return { count: group.length, group, groupSize: groupSizes, edges: [], dust: 0, aspect: 0.45, ...extra };
};

test('the owner is the centre and every star has a finite place', () => {
  const r = layoutConstellations(input([6, 4, 3]));
  assert.equal(r.x[0], 0); assert.equal(r.y[0], 0);
  for (let i = 0; i < r.x.length; i++) assert.ok(Number.isFinite(r.x[i]) && Number.isFinite(r.y[i]) && Number.isFinite(r.z[i]));
});

test('stars stay inside their constellation and constellations do not touch', () => {
  const sizes = [12, 7, 5, 3, 3, 2];
  const r = layoutConstellations(input(sizes));
  let index = 1;
  sizes.forEach((size, g) => {
    const s = r.slots[g];
    for (let i = 0; i < size; i++, index++) assert.ok(Math.hypot(r.x[index] - s.cx, r.y[index] - s.cy) <= s.r * 1.13, 'inside the slot');
  });
  for (let a = 0; a < sizes.length; a++) for (let b = a + 1; b < sizes.length; b++) {
    assert.ok(Math.hypot(r.slots[a].cx - r.slots[b].cx, r.slots[a].cy - r.slots[b].cy) > r.slots[a].r + r.slots[b].r, 'dark space between');
  }
});

test('a phone gets a tall sky and a desktop a wide one', () => {
  const tall = layoutConstellations(input([5, 5, 5, 5], { aspect: 0.45 })).bounds;
  const wide = layoutConstellations(input([5, 5, 5, 5], { aspect: 1.6 })).bounds;
  assert.ok((tall.y1 - tall.y0) / (tall.x1 - tall.x0) > 1.5);
  assert.ok((wide.x1 - wide.x0) / (wide.y1 - wide.y0) > 1.1);
});

test('the unlinked facts get a cloud of their own, apart from the constellations', () => {
  const r = layoutConstellations(input([5, 4], { dust: 52 }));
  assert.ok(r.dust);
  assert.equal(r.dustPoints.length, 104);
  for (const s of r.slots) assert.ok(Math.hypot(s.cx - r.dust.cx, s.cy - r.dust.cy) > s.r + r.dust.r);
  for (let i = 0; i < 52; i++) assert.ok(Math.hypot(r.dustPoints[i * 2] - r.dust.cx, r.dustPoints[i * 2 + 1] - r.dust.cy) <= r.dust.r + 1);
});

test('empty, one star, two stars and a thousand stars all lay out', () => {
  for (const sizes of [[], [1], [2], [250, 250, 250, 250]]) {
    const r = layoutConstellations(input(sizes));
    assert.ok(r.bounds.x1 > r.bounds.x0 && r.bounds.y1 > r.bounds.y0);
  }
});

test('more than eight constellations go on outer rings, none on top of another', () => {
  const r = layoutConstellations(input(new Array(20).fill(3)));
  for (let a = 0; a < 20; a++) for (let b = a + 1; b < 20; b++) assert.ok(Math.hypot(r.slots[a].cx - r.slots[b].cx, r.slots[a].cy - r.slots[b].cy) > 40);
});
