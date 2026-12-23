// SPDX-License-Identifier: AGPL-3.0-only
// Copyright (C) 2026 Pedro Hasson Castello
// See ADDITIONAL_TERMS.md for the attribution term.

import assert from 'node:assert/strict';
import test from 'node:test';
import { loadTypeScript } from './loadTypeScript.mjs';
import { memoryData } from './memoryMapFixtures.mjs';

const model = await loadTypeScript('../src/services/memoryMapModel.ts');
const timeline = await loadTypeScript('../src/services/memoryMapTimeline.ts');

test('month labels are Portuguese and count from the year', () => {
  assert.equal(timeline.monthLabel(2026 * 12 + 11), 'dez 2026');
  assert.equal(timeline.monthLabel(2026 * 12), 'jan 2026');
});

test('slider position and month convert both ways and stay in range', () => {
  const built = model.buildMapModel(memoryData({ count: 12 }));
  const span = timeline.timelineSpan(built);
  assert.equal(timeline.monthAt(built, -5), built.monthMin);
  assert.equal(timeline.monthAt(built, span + 50), built.monthMax);
  for (const position of [0, Math.floor(span / 2), span]) {
    assert.equal(timeline.positionOf(built, timeline.monthAt(built, position)), position);
  }
});

test('density curve is 0..1 with the requested buckets', () => {
  const curve = timeline.densityCurve(model.buildMapModel(memoryData({ count: 30 })), 96);
  assert.equal(curve.length, 96);
  assert.ok(curve.every(v => v >= 0 && v <= 1));
  assert.ok(curve.some(v => v === 1));
});

test('density of a view with no data is flat', () => {
  const built = model.buildMapModel(memoryData({ count: 0, owner: false }));
  assert.ok(timeline.densityCurve(built, 10).every(v => v === 0));
});

test('summary counts visible stars and links, and terminated ones', () => {
  const built = model.buildMapModel(memoryData({ count: 12, ended: 2 }));
  const all = timeline.timelineSummary(built, built.monthMax);
  const early = timeline.timelineSummary(built, built.monthMin);
  assert.equal(all.stars, built.stars.length);
  assert.ok(early.stars < all.stars);
  assert.ok(all.ended >= 1);
  assert.ok(early.links <= all.links);
});
