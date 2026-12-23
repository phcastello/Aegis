// SPDX-License-Identifier: AGPL-3.0-only
// Copyright (C) 2026 Pedro Hasson Castello
// See ADDITIONAL_TERMS.md for the attribution term.

import assert from 'node:assert/strict';
import test from 'node:test';
import { loadTypeScript } from './loadTypeScript.mjs';

const labels = await loadTypeScript('../src/services/memoryMapLabels.ts');
const facts = new Map([['f1', 'Trabalha na cozinha do restaurante da esquina, desde o começo do ano.']]);
const link = (label, extra = {}) => ({ label, from: 'a', facts: [], ...extra });

test('generic predicates become Portuguese words, from either side', () => {
  assert.equal(labels.linkChipText(link('friend_of'), facts, 'a'), 'é amigo de');
  assert.equal(labels.linkChipText(link('friend_of'), facts, 'b'), 'é amigo de');
  assert.equal(labels.linkChipText(link('lives_in'), facts, 'a'), 'mora em');
  assert.equal(labels.linkChipText(link('lives_in'), facts, 'b'), 'tem morador');
  assert.equal(labels.linkChipText(link('works-at'), facts, 'a'), 'trabalha em');
});

test('unknown predicates show the shortened supporting fact, never a code', () => {
  const text = labels.linkChipText(link('ESPECIAL_CODIGO', { facts: ['f1'] }), facts, 'a');
  assert.ok(text.length <= 48, 'shortened');
  assert.ok(text.endsWith('…'));
  assert.ok(!/[A-Z]{2,}_[A-Z]/.test(text));
});

test('an unknown predicate without a fact falls back to a neutral phrase, not UPPER_SNAKE', () => {
  assert.equal(labels.linkChipText(link('MYSTERY_LINK'), facts, 'a'), 'está ligado a');
  for (const raw of ['WEIRD', 'SOME_THING_ELSE', 'X_Y']) {
    assert.ok(!/^[A-Z0-9_]+$/.test(labels.linkChipText(link(raw), facts, 'a')));
  }
});

test('short fact text is not cut', () => {
  const short = new Map([['s', 'Mora perto.']]);
  assert.equal(labels.linkChipText(link('X', { facts: ['s'] }), short, 'a'), 'Mora perto.');
});

test('known kinds have names; unknown and missing kinds stay neutral', () => {
  assert.equal(labels.kindName('pessoa'), 'Pessoa');
  assert.equal(labels.kindName('lugar', true), 'Lugares');
  assert.equal(labels.kindName(null), null);
  assert.equal(labels.kindLook(null).known, false);
  assert.equal(labels.kindLook('evento').known, true);
});

test('search folds accents and case', () => {
  assert.equal(labels.foldText('São José'), 'sao jose');
  assert.equal(labels.foldText('ÉDER'), 'eder');
});

test('shortenText keeps emoji whole', () => {
  const out = labels.shortenText('😀'.repeat(60), 10);
  assert.equal(Array.from(out).length, 10);
  assert.ok(out.endsWith('…'));
});

test('relationInfo: a known predicate gives its word, a code never reaches the screen', () => {
  const facts = new Map([['f1', 'Combinou de ligar na sexta']]);
  assert.equal(labels.relationInfo({ label: 'develops', facts: [], from: 'a' }, facts).phrase, 'desenvolve');
  assert.equal(labels.relationInfo({ label: 'REMINDER_ABOUT', facts: [], from: 'a' }, facts).phrase, 'ligado a');
  assert.equal(labels.relationInfo({ label: 'follow_up_with', facts: ['f1'], from: 'a' }, facts).phrase, 'Combinou de ligar na sexta');
  assert.equal(labels.relationInfo({ label: 'planeja expandir', facts: [], from: 'a' }, facts).phrase, 'planeja expandir');
});
