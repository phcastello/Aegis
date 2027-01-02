// Copyright (C) 2026-2027 Pedro Hasson Castello. All rights reserved.

import assert from 'node:assert/strict';
import { test } from 'node:test';
import { applyShopping, flushQueue, loadList, loadQueue, saveList, saveQueue } from '../.test-build/services/shoppingQueue.js';
const list = texts => texts.map(([text, done], n) => ({ number: n + 1, text, done }));
test('ticks go by text, ignore case and accents, and ticked items go last', () => {
  const out = applyShopping(list([['Leite', false], ['Café', false], ['Pão', false]]), [{ action: 'tick', item: 'cafe' }, { action: 'tick', item: 'leite' }]);
  assert.deepEqual(out.map(i => [i.text, i.done]), [['Pão', false], ['Leite', true], ['Café', true]]);
  assert.deepEqual(applyShopping(out, [{ action: 'tick', item: 'cafe' }]), out); // sending a tick twice changes nothing
});
test('adding what exists does not duplicate and unticks it; quantity in the text is found by tick', () => {
  const out = applyShopping(list([['2 leites', true], ['Café', false]]), [{ action: 'add', item: 'CAFÉ' }, { action: 'add', item: '2 Leites' }, { action: 'untick', item: 'leite' }]);
  assert.deepEqual(out.map(i => [i.text, i.done]), [['2 leites', false], ['Café', false]]);
  assert.equal(applyShopping(list([['2 leites', false]]), [{ action: 'add', item: 'leite' }]).length, 2); // add needs the same text
});
test('clear_done keeps the unticked and an op on a missing item is ignored', () => {
  const out = applyShopping(list([['a', true], ['b', false]]), [{ action: 'clear_done' }, { action: 'tick', item: 'zzz' }]);
  assert.deepEqual(out.map(i => i.text), ['b']);
});
test('the queue survives a restart and a lost connection keeps every op, in order', async () => {
  const store = {}; const storage = { getItem: k => store[k] ?? null, setItem: (k, v) => { store[k] = v; }, removeItem: k => { delete store[k]; } };
  const ops = [{ action: 'tick', item: 'a' }, { action: 'tick', item: 'b' }, { action: 'add', item: 'c' }];
  saveQueue(ops, storage); assert.deepEqual(loadQueue(storage), ops);
  const sent = []; let online = false;
  const send = async op => { if (!online) throw new Error('Sem conexão.'); sent.push(op.item); };
  assert.deepEqual(await flushQueue(loadQueue(storage), send), ops);
  online = true;
  assert.deepEqual(await flushQueue(ops, send), []); assert.deepEqual(sent, ['a', 'b', 'c']);
  saveQueue([], storage); assert.deepEqual(loadQueue(storage), []);
});
test('a refusal answer takes the op out and the next ones still go; a throw keeps the op and stops', async () => {
  const sent = [];
  const left = await flushQueue([{ action: 'add', item: 'x' }, { action: 'tick', item: 'y' }], async op => { if (op.item === 'x') return { refused: true }; sent.push(op.item); });
  assert.deepEqual(left, []); assert.deepEqual(sent, ['y']);
  const stuck = await flushQueue([{ action: 'tick', item: 'a' }, { action: 'tick', item: 'b' }], async () => { throw 'Não foi possível consultar o registro de Nodes.'; });
  assert.deepEqual(stuck.map(o => o.item), ['a', 'b']);
});
test('the last list is kept on the phone, dropped when empty, and a corrupt copy reads as empty', () => {
  const store = {}; const storage = { getItem: k => store[k] ?? null, setItem: (k, v) => { store[k] = v; }, removeItem: k => { delete store[k]; } };
  const items = list([['Leite', false], ['Pão', true]]);
  saveList(items, storage); assert.deepEqual(loadList(storage), items);
  saveList([], storage); assert.deepEqual(loadList(storage), []); assert.deepEqual(store, {});
  storage.setItem('aegis.shopping.list', '[{"text":5},null,{"text":"ok","done":false,"number":1}]'); assert.deepEqual(loadList(storage).map(i => i.text), ['ok']);
  storage.setItem('aegis.shopping.list', '{not json'); assert.deepEqual(loadList(storage), []);
});
