// Copyright (C) 2026-2027 Pedro Hasson Castello. All rights reserved.

import test from 'node:test';
import assert from 'node:assert/strict';
import { loadTypeScript } from './loadTypeScript.mjs';
const { parseMessageLink, snippetParts, createSearchRunner, hitTitle } = await loadTypeScript('../src/services/conversationSearch.ts');

const a = '0a0a0a0a-0a0a-4a0a-8a0a-0a0a0a0a0a0a';
const b = '1B1B1B1B-1b1b-4b1b-9b1b-1b1b1b1b1b1b';
const hit = (title) => ({ conversationId: a, messageId: null, title, isPrimary: false, role: 'user', createdAt: '2026-12-12T00:00:00Z', snippet: 'x', marks: [] });
const later = (ms = 5) => new Promise(resolve => setTimeout(resolve, ms));

test('message links need valid ids, everything else is not a link of ours', () => {
  assert.deepEqual(parseMessageLink(`aegis-message:${a}:${b}`), { conversationId: a, messageId: b.toLowerCase() });
  assert.deepEqual(parseMessageLink(`aegis-message:${a}`), { conversationId: a, messageId: undefined });
  for (const bad of ['aegis-message:x:y', `aegis-message:${a}:`, `aegis-message:${a}:${b}:${a}`, `aegis-video:${a}`, `javascript:alert(1)`, `aegis-message:${a}/../`])
    assert.equal(parseMessageLink(bad), null);
});

test('a snippet with markup is split into plain text parts around the marks', () => {
  const parts = snippetParts('<b>restaurante</b> longe', [[3, 11]]);
  assert.deepEqual(parts, [{ text: '<b>', mark: false }, { text: 'restaurante', mark: true }, { text: '</b> longe', mark: false }]);
  assert.deepEqual(snippetParts('abc', [[2, 9], [-1, 1]]), [{ text: 'abc', mark: false }]);
});

test('the main conversation is named by its flag, not by its title', () => {
  assert.equal(hitTitle({ ...hit('x'), isPrimary: true }), 'Conversa principal');
  assert.equal(hitTitle(hit('  ')), 'Nova conversa');
});

test('typing waits for a pause, and an older answer never replaces a newer one', async () => {
  const states = [];
  const calls = [];
  const fetcher = (query) => new Promise(resolve => calls.push({ query, resolve }));
  const runner = createSearchRunner(fetcher, state => states.push(state), 1);
  runner.input('p'); await later();
  assert.equal(calls.length, 0);
  runner.input('pi'); await later();
  runner.input('piz'); await later();
  assert.deepEqual(calls.map(c => c.query), ['pi', 'piz']);
  calls[1].resolve({ hits: [hit('novo')], more: false });
  await later();
  calls[0].resolve({ hits: [hit('velho')], more: false });
  await later();
  const last = states.at(-1);
  assert.equal(last.status, 'done');
  assert.equal(last.hits[0].title, 'novo');
  runner.input(''); // erasing brings the list back
  assert.equal(states.at(-1).status, 'idle');
});

test('no hit, no server and timeout each say so in plain words', async () => {
  const run = async (fetcher, query = 'restaurante') => {
    const states = [];
    createSearchRunner(fetcher, state => states.push(state), 0).input(query);
    await later(10);
    return states.at(-1);
  };
  assert.equal((await run(async () => ({ hits: [], more: false }))).message, "Não achei 'restaurante' nas conversas.");
  assert.equal((await run(async () => { throw new TypeError('network'); })).message, 'Sem conexão. A busca precisa do servidor.');
  assert.equal((await run(async () => { throw Object.assign(new Error('x'), { status: 503 }); })).message, 'A busca demorou. Tente de novo.');
});
