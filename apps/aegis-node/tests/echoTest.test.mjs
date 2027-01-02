// Copyright (C) 2026-2027 Pedro Hasson Castello. All rights reserved.

import assert from 'node:assert/strict';
import { afterEach, test } from 'node:test';
import { clearMocks, mockIPC } from '@tauri-apps/api/mocks';
import { readFileSync } from 'node:fs';
import { PHRASES, TIMING, WAYS, allDone, echoTestClip, echoTestDiscard, echoTestList, echoTestStart, echoTestState, parseEchoTestState, partName, reasonText } from '../.test-build/services/echoTest.js';

afterEach(() => clearMocks());

const stages = { speaker_builtin: 0, speaker_own: 0, headphones: 0 };
const idle = { status: 'idle', reason: null, stages, collection: true, kept: 0, waiting: 0, sendStatus: 'ready' };
const kotlin = readFileSync(new URL('../src-tauri/gen/android/app/src/main/java/com/aegis/node/NodeHandsFreeEchoTest.kt', import.meta.url), 'utf8');

test('each operation reaches the one hands-free command with only the closed fields', async () => {
  globalThis.window = {};
  const calls = [];
  mockIPC((command, args) => { calls.push({ command, args }); return args.operation === 'echoTestList' ? { clips: [] } : args.operation === 'echoTestClip' ? { wav: 'AAAA' } : idle; });
  await echoTestState();
  await echoTestStart('speaker_own');
  await echoTestStart();
  await echoTestList();
  await echoTestDiscard('all');
  assert.equal(await echoTestClip('0f8fad5b-d9cb-469f-a165-70867728950e'), 'AAAA');
  assert.deepEqual(calls.map(call => [call.command, call.args]), [
    ['node_hands_free', { operation: 'echoTestState' }],
    ['node_hands_free', { operation: 'echoTestStart', callArg: 'speaker_own' }],
    ['node_hands_free', { operation: 'echoTestStart', callArg: '' }],
    ['node_hands_free', { operation: 'echoTestList' }],
    ['node_hands_free', { operation: 'echoTestDiscard', callArg: 'all' }],
    ['node_hands_free', { operation: 'echoTestClip', callArg: '0f8fad5b-d9cb-469f-a165-70867728950e' }]
  ]);
});

test('a malformed or unknown native reply is rejected instead of drawn', async () => {
  globalThis.window = {};
  for (const reply of [null, 'x', { ...idle, status: 'surprise' }, { ...idle, kept: 'many' }, { ...idle, stages: { ...stages, headphones: 'x' } }, { ...idle, stages: undefined },
    { ...idle, step: { kind: 'dance', secondsLeft: 1, index: 0 } }, { ...idle, echo: { way: 'loudspeaker', stage: 1 } }]) {
    assert.throws(() => parseEchoTestState(reply), { message: 'invalid_response' });
  }
  mockIPC(() => ({ clips: [{ id: 'a', way: 'headphones', part: 'music', phrase: '', at: 1, level: -20 }] }));
  await assert.rejects(echoTestList(), { message: 'invalid_response' });
  mockIPC(() => ({ wav: '' }));
  await assert.rejects(echoTestClip('0f8fad5b-d9cb-469f-a165-70867728950e'), { message: 'invalid_response' });
  mockIPC(() => { throw new Error('boom'); });
  await assert.rejects(echoTestState(), { message: 'invalid_response' });
});

test('a running line parses, the way is done at stage 3 and every stop reason has plain words', () => {
  const running = parseEchoTestState({ ...idle, status: 'running', step: { kind: 'line', secondsLeft: 2, index: 4, phrase: 'nao_e_terca', next: 'e_amanha' }, echo: { way: 'speaker_own', stage: 1 } });
  assert.equal(running.step.phrase, 'nao_e_terca'); assert.equal(running.echo.way, 'speaker_own');
  assert.equal(allDone(parseEchoTestState({ ...idle, stages: { speaker_builtin: 3, speaker_own: 3, headphones: 3 } })), true);
  assert.equal(allDone(parseEchoTestState({ ...idle, stages: { speaker_builtin: 3, speaker_own: 3, headphones: 2 } })), false);
  for (const code of ['need_speaker', 'need_headphones', 'reading_unavailable', 'tv', 'no_collection', 'paused', 'storage_full']) assert.notEqual(reasonText(code), reasonText('unexpected'), code);
  assert.equal(partName({ part: 'phrase', phrase: 'nao_e_terca' }), 'Frase: não, é terça');
});

test('the lengths, the ways and the lines shown to the owner are the ones the phone runs', () => {
  const constant = name => Number(new RegExp(`const val ${name} = (\\d+)`).exec(kotlin)?.[1]);
  assert.deepEqual(TIMING, { ready: constant('READY_SECONDS'), alone: constant('ALONE_SECONDS'), lines: 12, lineSlot: constant('SLOT_MS') / 1000, tv: constant('TV_SECONDS') });
  const phrases = /val PHRASES = listOf\(([^)]*)\)/.exec(kotlin)[1].split(',').map(item => item.trim().replaceAll('"', ''));
  assert.equal(phrases.length, TIMING.lines);
  for (const code of phrases) assert.ok(code in PHRASES, code);
  assert.deepEqual(WAYS.map(way => way.id), [...kotlin.matchAll(/\("([a-z_]+)", MusicWay/g)].map(match => match[1]));
  // Six minutes in all, as the design says, counting the three seconds to get ready before each of the three parts.
  const total = 3 * (3 * TIMING.ready + TIMING.alone + TIMING.lines * TIMING.lineSlot + TIMING.tv);
  assert.ok(total >= 5.5 * 60 && total <= 6.75 * 60, `${total} s`);
});
