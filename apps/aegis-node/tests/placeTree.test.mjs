// SPDX-License-Identifier: AGPL-3.0-only
// Copyright (C) 2026 Pedro Hasson Castello
// See ADDITIONAL_TERMS.md for the attribution term.

import assert from 'node:assert/strict';
import { test } from 'node:test';
import { placeTreeRows } from '../.test-build/services/placeTree.js';

test('tree rows mark the last child and pass a guide line for each ancestor with later siblings', () => {
  const rows = placeTreeRows([
    { id: 'casa', name: 'Casa', parentId: null },
    { id: 'quarto', name: 'Quarto', parentId: 'casa' },
    { id: 'armario', name: 'Armário', parentId: 'quarto' },
    { id: 'cama', name: 'Cama', parentId: 'quarto' },
    { id: 'sala', name: 'Sala', parentId: 'casa' },
    { id: 'praca', name: 'Praça', parentId: null },
  ]);
  assert.deepEqual(rows.map(row => [row.place.id, row.depth, row.last, row.guides]), [
    ['casa', 0, false, []],
    ['quarto', 1, false, []],
    ['armario', 2, false, [true]],
    ['cama', 2, true, [true]],
    ['sala', 1, true, []],
    ['praca', 0, true, []],
  ]);
});
