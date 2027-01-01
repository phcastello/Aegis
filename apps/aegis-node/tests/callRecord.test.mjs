// Copyright (C) 2026-2027 Pedro Hasson Castello. All rights reserved.

import assert from 'node:assert/strict';
import { afterEach, test } from 'node:test';
import { clearMocks, mockIPC } from '@tauri-apps/api/mocks';
import { callRecordClip, callRecordDiscard, callRecordList, callRecordStart, callRecordState, parseCallRecordState, reasonText, sendText } from '../.test-build/services/callRecord.js';

afterEach(() => clearMocks());

const idle = { status: 'idle', reason: null, collection: true, kept: 0, waiting: 0, sendStatus: 'ready' };

test('each operation reaches the one hands-free command with only the closed fields', async () => {
  globalThis.window = {};
  const calls = [];
  mockIPC((command, args) => { calls.push({ command, args }); return args.operation === 'callRecordList' ? { clips: [] } : args.operation === 'callRecordClip' ? { wav: 'AAAA' } : idle; });
  await callRecordState();
  await callRecordStart({ situation: 'shower', speaker: 'woman', word: 'other', count: 30 });
  await callRecordStart();
  await callRecordList();
  await callRecordDiscard('all');
  assert.equal(await callRecordClip('0f8fad5b-d9cb-469f-a165-70867728950e'), 'AAAA');
  assert.deepEqual(calls.map(call => call.args), [
    { operation: 'callRecordState' },
    { operation: 'callRecordStart', callArg: 'shower|woman|other|30' },
    { operation: 'callRecordStart', callArg: '' },
    { operation: 'callRecordList' },
    { operation: 'callRecordDiscard', callArg: 'all' },
    { operation: 'callRecordClip', callArg: '0f8fad5b-d9cb-469f-a165-70867728950e' }
  ]);
});

test('a malformed or unknown native reply is rejected instead of drawn', async () => {
  globalThis.window = {};
  for (const reply of [null, 'x', { ...idle, status: 'surprise' }, { ...idle, kept: 'many' }, { ...idle, step: { kind: 'dance', secondsLeft: 1 } },
    { ...idle, record: { done: 1, target: 20, situation: 'beach', speaker: 'me', withCall: true } }]) {
    assert.throws(() => parseCallRecordState(reply), { message: 'invalid_response' });
  }
  mockIPC(() => ({ clips: [{ id: 'a', situation: 'near', speaker: 'child', withCall: true, at: 1, level: -20 }] }));
  await assert.rejects(callRecordList(), { message: 'invalid_response' });
  mockIPC(() => ({ wav: '' }));
  await assert.rejects(callRecordClip('0f8fad5b-d9cb-469f-a165-70867728950e'), { message: 'invalid_response' });
  mockIPC(() => { throw new Error('boom'); });
  await assert.rejects(callRecordState(), { message: 'invalid_response' });
});

test('a running block parses and every stop reason has plain words', () => {
  const running = parseCallRecordState({ ...idle, status: 'running', step: { kind: 'call', secondsLeft: 3 }, record: { done: 4, target: 20, situation: 'tv_on', speaker: 'other_man', withCall: true }, kept: 4 });
  assert.equal(running.record.situation, 'tv_on');
  for (const code of ['no_collection', 'paused', 'left', 'storage_full', 'capture_failed', 'busy']) assert.notEqual(reasonText(code), reasonText('unexpected'), code);
  assert.match(sendText('server_old'), /Atualize o servidor/);
  assert.equal(sendText('ready'), '');
});
