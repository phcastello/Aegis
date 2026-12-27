// Copyright (C) 2026-2027 Pedro Hasson Castello. All rights reserved.

import assert from 'node:assert/strict';
import { test } from 'node:test';
import { loadTypeScript } from './loadTypeScript.mjs';

const { draftSaver, loadDraft, saveDraft } = await loadTypeScript('../src/services/draftStore.ts');

function storage(quota = Infinity) {
  const map = new Map();
  return {
    get length() { return map.size; },
    key: index => [...map.keys()][index] ?? null,
    getItem: key => map.get(key) ?? null,
    removeItem: key => { map.delete(key); },
    setItem(key, value) {
      const used = [...map].reduce((sum, [name, text]) => name === key ? sum : sum + text.length, 0);
      if (used + value.length > quota) throw new Error('QuotaExceededError');
      map.set(key, value);
    },
  };
}

test('keeps texts of 6 to 99,999 characters, one per conversation', () => {
  const box = storage();
  saveDraft('a', 'cinco', box); assert.equal(loadDraft('a', box), '');
  saveDraft('a', 'seis66', box); assert.equal(loadDraft('a', box), 'seis66');
  saveDraft(null, 'conversa nova', box); assert.equal(loadDraft(null, box), 'conversa nova');
  assert.equal(loadDraft('b', box), '');
  saveDraft('a', 'x'.repeat(99_999), box); assert.equal(loadDraft('a', box).length, 99_999);
  saveDraft('a', 'x'.repeat(100_000), box); assert.equal(loadDraft('a', box), '');
});

test('a full device drops the oldest draft and never throws', () => {
  const box = storage(260);
  box.setItem('aegis.draft.old', JSON.stringify({ at: 1, text: 'o'.repeat(80) }));
  box.setItem('aegis.draft.new', JSON.stringify({ at: 2, text: 'n'.repeat(80) }));
  saveDraft('now', 'a'.repeat(80), box);
  assert.equal(loadDraft('old', box), ''); assert.equal(loadDraft('new', box).length, 80); assert.equal(loadDraft('now', box).length, 80);
  assert.doesNotThrow(() => saveDraft('huge', 'h'.repeat(500), box));
});

test('changing conversation writes the previous text at once, and a sent text is forgotten', () => {
  const box = storage(); const saver = draftSaver(60_000, box);
  saver.change('a', 'texto da conversa A'); saver.change('b', 'texto da conversa B');
  assert.equal(loadDraft('a', box), 'texto da conversa A'); assert.equal(loadDraft('b', box), '');
  saver.flush(); assert.equal(loadDraft('b', box), 'texto da conversa B');
  saver.change('b', 'texto da conversa B, enviado'); saver.forget('b'); saver.flush();
  assert.equal(loadDraft('b', box), '');
});
