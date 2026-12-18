// SPDX-License-Identifier: AGPL-3.0-only
// Copyright (C) 2026 Pedro Hasson Castello
// See ADDITIONAL_TERMS.md for the attribution term.

import assert from 'node:assert/strict';
import { readFile } from 'node:fs/promises';
import test from 'node:test';
import { transform } from 'esbuild';
async function load(path) {
  const source = await readFile(new URL(path, import.meta.url), 'utf8');
  const compiled = (await transform(source, { loader: 'ts', format: 'esm', target: 'es2022' })).code;
  return import(`data:text/javascript;base64,${Buffer.from(compiled).toString('base64')}`);
}
const { parseReminderPush, handleReminderClick } = await load('../src/services/reminderNotification.ts');
const payload = { type: 'reminder', reminderId: 'aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa', text: 'Comprar ração', acknowledgeToken: 'ack', openToken: 'open' };
test('legacy displayed notification payload validates type, identity and bounds', () => {
  assert.deepEqual(parseReminderPush(payload), payload);
  assert.equal(parseReminderPush({ ...payload, reminderId: '../other' }), null);
  assert.equal(parseReminderPush({ ...payload, text: 'X'.repeat(601) }), null);
  assert.equal(parseReminderPush({ ...payload, type: 'email' }), null);

});
test('OK only records acknowledgement and never opens the application', async () => {
  const calls = [];
  await handleReminderClick(payload, 'acknowledge', async (...args) => calls.push(args), async () => calls.push('opened'));
  assert.deepEqual(calls, [[payload.reminderId, 'acknowledge', 'ack']]);
});
test('body click records opening separately and focuses app even if recording fails', async () => {
  const calls = [];
  await handleReminderClick(payload, '', async (...args) => { calls.push(args); throw new Error('offline'); }, async () => calls.push('opened'));
  assert.deepEqual(calls, [[payload.reminderId, 'open', 'open'], 'opened']);
});
