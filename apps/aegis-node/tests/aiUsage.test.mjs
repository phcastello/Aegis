// Copyright (C) 2026-2027 Pedro Hasson Castello. All rights reserved.

import assert from 'node:assert/strict';
import { test } from 'node:test';
import { barPercent, dollars, lineDetail, purposeLabel } from '../.test-build/services/aiUsage.js';

const line = (purpose, costUsd, tokens = 0, extra = {}) => ({ purpose, calls: 2, tokens, cacheReadTokens: 0, outputTokens: 0, webSearches: 0, costUsd, unpricedCalls: 0, failures: 0, ...extra });

test('money is shown in dollars with a decimal comma, and a tiny sum is not shown as zero', () => {
  assert.equal(dollars(1.25), 'US$ 1,25');
  assert.equal(dollars(0), 'US$ 0,00');
  assert.equal(dollars(0.004), 'menos de US$ 0,01');
});

test('every purpose the server writes has a name and an unknown one is "Outros usos"', () => {
  for (const purpose of ['chat', 'voice', 'research', 'sentinel_evaluation', 'title', 'memory_learning', 'embedding', 'voice_warm', 'sentinel_initiative_think'])
    assert.notEqual(purposeLabel(purpose), 'Outros usos', purpose);
  assert.equal(purposeLabel('new_kind'), 'Outros usos');
});

test('bars are relative to the largest line, by cost and by tokens when nothing has a price', () => {
  const lines = [line('chat', 4), line('title', 1)];
  assert.equal(barPercent(lines[0], lines), 100);
  assert.equal(barPercent(lines[1], lines), 25);
  const unpriced = [line('chat', 0, 1000), line('title', 0, 10)];
  assert.equal(barPercent(unpriced[0], unpriced), 100);
  assert.equal(barPercent(unpriced[1], unpriced), 2);
  assert.equal(barPercent(line('chat', 0), [line('chat', 0)]), 0);
});

test('the detail line names calls, missing prices and failures in plain words', () => {
  assert.equal(lineDetail(line('chat', 1, 0, { calls: 1 })), '1 chamada');
  assert.equal(lineDetail(line('chat', 1, 0, { calls: 5, unpricedCalls: 2, failures: 1 })), '5 chamadas, 2 sem preço conhecido, 1 falhou');
});
