// SPDX-License-Identifier: AGPL-3.0-only
// Copyright (C) 2026 Pedro Hasson Castello
// See ADDITIONAL_TERMS.md for the attribution term.

import assert from 'node:assert/strict';
import test from 'node:test';
import { loadTypeScript } from './loadTypeScript.mjs';

const text = await loadTypeScript('../src/services/memoryMapText.ts');
// Fixed-width font: 7 px per code point, enough to test fit and overlap without a browser.
const measure = (value) => Array.from(value).length * 7;
const font = 'test';

test('cut keeps text that already fits and cuts the rest with an ellipsis', () => {
  assert.equal(text.cut('Ana', 100, measure, font), 'Ana');
  const cut = text.cut('Maria Clara da Silva Souza', 70, measure, font);
  assert.ok(measure(cut, font) <= 70);
  assert.ok(cut.endsWith('…'));
});

test('cut never splits an emoji', () => {
  const cut = text.cut('😀😀😀😀😀😀😀😀', 40, measure, font);
  assert.ok(cut.endsWith('…'));
  for (const ch of Array.from(cut.slice(0, -1))) assert.equal(ch, '😀');
});

test('wrapLines makes at most two lines that fit, by whole words when possible', () => {
  const lines = text.wrapLines('Uma lembrança bem comprida sobre a casa dos avós no interior', 140, measure, font);
  assert.ok(lines.length <= 2);
  for (const line of lines) assert.ok(measure(line, font) <= 140);
});

test('LabelBoard refuses overlapping and out-of-area boxes', () => {
  const board = new text.LabelBoard({ x0: 0, y0: 0, x1: 200, y1: 200 });
  assert.equal(board.free({ x0: 10, y0: 10, x1: 50, y1: 26 }), true);
  board.add({ x0: 10, y0: 10, x1: 50, y1: 26 });
  assert.equal(board.free({ x0: 40, y0: 20, x1: 80, y1: 36 }), false);
  assert.equal(board.free({ x0: 190, y0: 10, x1: 210, y1: 26 }), false);
  assert.equal(board.free({ x0: 60, y0: 10, x1: 90, y1: 26 }), true);
});

test('placed names never overlap each other, even when crowded', () => {
  let seed = 3;
  const rand = () => ((seed = (seed * 16807) % 2147483647) / 2147483647);
  const board = new text.LabelBoard({ x0: 0, y0: 0, x1: 800, y1: 600 });
  const placed = [];
  for (let i = 0; i < 160; i++) {
    const sx = rand() * 800, sy = rand() * 600, width = 40 + rand() * 120;
    const at = text.placeName(board, sx, sy, 3 + rand() * 6, width, 0);
    // The board stores the padded box (3 px each side), so the check uses the same box.
    if (at) placed.push({ x0: at.x - 3, y0: at.y, x1: at.x + width + 3, y1: at.y + 16 });
  }
  assert.ok(placed.length > 40, `placed ${placed.length}`);
  for (let i = 0; i < placed.length; i++) {
    for (let j = i + 1; j < placed.length; j++) {
      assert.equal(text.overlaps(placed[i], placed[j]), false, `labels ${i} and ${j} overlap`);
    }
  }
});

test('preferred sides follow the direction of the neighbour', () => {
  assert.deepEqual(text.preferredSides(10, 0).slice(0, 1), [0]);
  assert.deepEqual(text.preferredSides(-10, 0).slice(0, 1), [1]);
  assert.deepEqual(text.preferredSides(0, 10).slice(0, 1), [2]);
  assert.deepEqual(text.preferredSides(0, -10).slice(0, 1), [3]);
});
