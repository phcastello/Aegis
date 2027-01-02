// Copyright (C) 2026-2027 Pedro Hasson Castello. All rights reserved.

import assert from 'node:assert/strict';
import { test } from 'node:test';
import { changeSummary, snoozeOptions, snoozePayload, whenLabel } from '../.test-build/services/reminderSnooze.js';

const keys = now => snoozeOptions(now).map(option => option.key);
test('"Hoje à noite" is offered until 20:00 and is gone after it; it stays at 00:30', () => {
  assert.deepEqual(keys(new Date(2027, 0, 2, 19, 59)), ['ten', 'hour', 'tonight', 'tomorrow']);
  assert.deepEqual(keys(new Date(2027, 0, 2, 20, 1)), ['ten', 'hour', 'tomorrow']);
  assert.deepEqual(keys(new Date(2027, 0, 2, 20, 0)), ['ten', 'hour', 'tomorrow']);
  assert.deepEqual(keys(new Date(2027, 0, 3, 0, 30)), ['ten', 'hour', 'tonight', 'tomorrow']);
});
test('each option shows its day and hour, and "amanhã" is 09:00 of the next day, also at the end of a month', () => {
  const options = snoozeOptions(new Date(2026, 11, 31, 19, 59));
  assert.deepEqual(options.map(option => option.when.getTime()), [new Date(2026, 11, 31, 20, 9), new Date(2026, 11, 31, 20, 59), new Date(2026, 11, 31, 20, 0), new Date(2027, 0, 1, 9, 0)].map(date => date.getTime()));
});
test('minutes go as snoozeMinutes and a moment goes as until alone', () => {
  const [ten, , tonight] = snoozeOptions(new Date(2027, 0, 2, 12, 0));
  assert.deepEqual(snoozePayload(ten), { snoozeMinutes: 10 });
  assert.deepEqual(snoozePayload(tonight), { until: new Date(2027, 0, 2, 20, 0).toISOString() });
});
test('an option says "hoje", "amanhã" or the date, with the hour', () => {
  const now = new Date(2026, 11, 31, 19, 59);
  assert.equal(whenLabel(new Date(2026, 11, 31, 20, 9), now), 'hoje, 20:09');
  assert.equal(whenLabel(new Date(2027, 0, 1, 9, 0), now), 'amanhã, 09:00');
  assert.equal(whenLabel(new Date(2027, 0, 5, 18, 30), now), '05/01/2027, 18:30');
});
test('the summary of many changes says how many changed and how many did not', () => {
  assert.equal(changeSummary(3, 1), '3 mudaram. 1 não mudou.');
  assert.equal(changeSummary(1, 2), '1 mudou. 2 não mudaram.');
  assert.equal(changeSummary(2, 0), '2 mudaram.');
  assert.equal(changeSummary(0, 1), '1 não mudou.');
});
