// Copyright (C) 2026-2027 Pedro Hasson Castello. All rights reserved.

import assert from 'node:assert/strict';
import { afterEach, test } from 'node:test';
import { clearMocks, mockIPC } from '@tauri-apps/api/mocks';
import { musicTest, parseMusicTestState, reasonText, summarize } from '../.test-build/services/musicTest.js';
import { musicTestFixture } from './fixtures/music-test.mjs';

afterEach(() => clearMocks());

test('each operation reaches the one hands-free command with only the closed fields', async () => {
  globalThis.window = {};
  const calls = [];
  mockIPC((command, args) => { calls.push({ command, args }); return { status: 'idle', send: 'idle' }; });
  await musicTest('musicTestStart');
  await musicTest('musicTestAnswer', 'little');
  await musicTest('musicTestSend');
  assert.deepEqual(calls, [
    { command: 'node_hands_free', args: { operation: 'musicTestStart' } },
    { command: 'node_hands_free', args: { operation: 'musicTestAnswer', musicAnswer: 'little' } },
    { command: 'node_hands_free', args: { operation: 'musicTestSend' } }
  ]);
});

test('a malformed or unknown native reply is rejected instead of drawn', async () => {
  globalThis.window = {};
  for (const reply of [null, 'x', { status: 'surprise' }, { status: 'running', step: { kind: 'dance' } },
    { status: 'finished', result: { schemaVersion: 2, ways: [] } }, { status: 'idle', send: 'maybe' },
    { status: 'finished', result: { schemaVersion: 1, ways: [{ way: 'radio', calls: [] }] } }]) {
    mockIPC(() => reply);
    await assert.rejects(musicTest('musicTestState'), { message: 'invalid_response' });
  }
  mockIPC(() => { throw 'native secret detail'; });
  await assert.rejects(musicTest('musicTestState'), { message: 'invalid_response' });
});

test('a running reply keeps the step the screen needs and no results', () => {
  const state = parseMusicTestState({ status: 'running', reason: null, send: 'idle', step: { kind: 'call', secondsLeft: 3, distance: 2, attempt: 1, attempts: 2, way: 1, ways: 4 } });
  assert.equal(state.step.distance, 2);
  assert.equal(state.result, null);
  assert.equal(state.sendable, false);
});

test('the summary says in plain words how many calls would have woken her, per way and distance', () => {
  const state = parseMusicTestState(musicTestFixture());
  const rows = summarize(state.result);
  assert.deepEqual(rows.map(row => row.title), [
    'Como a escuta é hoje', 'Microfone para reconhecer voz',
    'Cancelador de eco do fabricante, sem mudar o modo do áudio',
    'Cancelador de eco do fabricante, mudando o modo do áudio', 'Permissão para ouvir o áudio do celular']);
  assert.deepEqual(rows[0].lines.slice(0, 4), [
    'A 1 metro: a Aegis acordaria em 1 de 2 chamadas.', 'A 2 metros: a Aegis acordaria em 0 de 2 chamadas.',
    'A 3 metros: a Aegis acordaria em 0 de 2 chamadas.', 'No total: 1 de 6.']);
  assert.ok(rows[0].lines.includes('A música sozinha chega ao microfone a -24,3 dB.'));
  assert.ok(rows[1].lines.includes('A música sozinha chega ao microfone a -30,3 dB, 6,0 dB menos que hoje.'));
  assert.deepEqual(rows[2].lines, ['Não deu para medir: este celular não tem cancelador de eco do fabricante.']);
  assert.ok(rows[3].lines.includes('O celular mudou o volume e o caminho do som.'));
  assert.ok(rows[3].lines.includes('Você disse que a música mudou um pouco.'));
  assert.ok(rows[0].lines.includes('Você não respondeu se a música mudou.'));
  assert.deepEqual(rows[4].lines, ['Você ainda não deu essa permissão; não medi. Ela não foi pedida agora.']);
});

test('the reference row reports the playing app letting the audio through or not', () => {
  const state = parseMusicTestState(musicTestFixture());
  const open = summarize({ ...state.result, reference: { consent: true, hits: 7, tries: 10, rmsDb: -40 } });
  assert.deepEqual(open.at(-1).lines, ['O aplicativo de música deixou passar: 7 de 10 leituras com som.']);
  const closed = summarize({ ...state.result, reference: { consent: true, hits: 0, tries: 10, rmsDb: null } });
  assert.deepEqual(closed.at(-1).lines, ['O aplicativo de música não deixou passar nada: 0 de 10 leituras com som.']);
});

test('a failed restoration is shown as a warning and never hidden', () => {
  const state = parseMusicTestState(musicTestFixture());
  const rows = summarize({ ...state.result, restoreFailed: true });
  assert.equal(rows.at(-1).title, 'Atenção');
  const mode = summarize({ ...state.result, restored: { mode: false, volume: true } });
  assert.equal(mode.at(-1).title, 'Atenção');
  assert.ok(!summarize(state.result).some(row => row.title === 'Atenção'));
});

test('every reason code is plain Portuguese and an unknown one falls back to a safe sentence', () => {
  for (const code of ['no_music', 'no_permission', 'microphone_muted', 'in_call', 'busy', 'no_model', 'left', 'stopped', 'unexpected']) {
    assert.match(reasonText(code), /^[A-ZÀ-Ú]/);
    assert.doesNotMatch(reasonText(code), /_|undefined/);
  }
  assert.equal(reasonText('anything'), reasonText('unexpected'));
  assert.equal(reasonText(null), reasonText('unexpected'));
});

test('the summary says when the music stopped mid-way or woke her alone, and only then', () => {
  const state = parseMusicTestState(musicTestFixture().state ?? musicTestFixture());
  const plain = summarize(state.result).flatMap(row => row.lines).join('\n');
  assert.ok(!plain.includes('A música parou') && !plain.includes('também acordaria'));
  const ways = state.result.ways.map(way => (way.unavailable ? way : { ...way, musicAloneWakes: true, changes: { ...way.changes, playerStopped: true } }));
  const text = summarize({ ...state.result, ways }).flatMap(row => row.lines).join('\n');
  assert.match(text, /A música parou no meio desta etapa/);
  assert.match(text, /a Aegis também acordaria/);
  const lost = summarize({ ...state.result, ways: [{ ...state.result.ways[0], unavailable: 'silenced' }] })[0].lines[0];
  assert.match(lost, /tomou o microfone/);
});

test('a recording state carries only counts and the kind of music asked for', async () => {
  globalThis.window = {};
  const calls = [];
  mockIPC((command, args) => { calls.push(args); return { status: 'running', step: { kind: 'block', secondsLeft: 9, distance: 2, attempt: 1, attempts: 10, way: 2, ways: 3 }, record: { done: 10, total: 30, block: 2, kind: 'singing' } }; });
  const state = await musicTest('musicTestRecord');
  assert.deepEqual([calls[0].operation, state.mode, state.record.done, state.step.kind], ['musicTestRecord', 'record', 10, 'block']);
  assert.throws(() => parseMusicTestState({ status: 'running', record: { done: 1, total: 30, block: 1, kind: 'a song title' } }));
  assert.equal(parseMusicTestState({ status: 'idle' }).mode, 'test');
  assert.match(reasonText('no_collection'), /Amostras e coleta/);
});
