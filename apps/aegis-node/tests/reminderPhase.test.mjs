// Copyright (C) 2026-2027 Pedro Hasson Castello. All rights reserved.

import assert from 'node:assert/strict';
import { test } from 'node:test';
import { phaseOf, reminderSections, isOpenPhase } from '../.test-build/services/reminderPhase.js';

const row = (reminderId, extra) => ({ reminderId, text: reminderId, dueAt: '2027-01-02T12:00:00Z', timeZoneId: 'UTC', status: 'Scheduled', seriesId: null, revision: 1, generation: 1, deliveryPolicy: 'allEligible', ...extra });

test('the server phase wins and an older server is read from its fields', () => {
  assert.equal(phaseOf(row('a', { phase: 'seen', status: 'Triggered', acknowledgedAt: 'x' })), 'seen');
  assert.equal(phaseOf(row('a', { phase: 'surprise' })), 'scheduled');
  assert.equal(phaseOf(row('a', { status: 'Triggered', triggeredAt: 'x' })), 'rang');
  assert.equal(phaseOf(row('a', { status: 'Triggered', triggeredAt: 'x', acknowledgedAt: 'y' })), 'acknowledged');
  assert.equal(phaseOf(row('a', { status: 'Failed' })), 'failed');
  assert.equal(phaseOf(row('a', { status: 'Cancelled' })), 'cancelled');
});

test('open means the task is not finished, and a seen task is open while an old OK is not', () => {
  for (const phase of ['scheduled', 'rang', 'seen', 'untimed', 'waiting', 'failed', 'paused']) assert.equal(isOpenPhase(phase), true, phase);
  for (const phase of ['done', 'expired', 'cancelled', 'acknowledged']) assert.equal(isOpenPhase(phase), false, phase);
});

test('sections keep the server order, hide the history until asked and skip empty ones', () => {
  const items = [row('rang', { phase: 'rang' }), row('seen', { phase: 'seen' }), row('none', { phase: 'untimed', dueAt: null }), row('next', { phase: 'scheduled' }), row('old', { phase: 'done' })];
  const closed = reminderSections(items, false);
  assert.deepEqual(closed.map(section => [section.key, section.items.map(item => item.reminderId)]), [['open', ['rang', 'seen', 'none']], ['scheduled', ['next']]]);
  const withHistory = reminderSections(items, true);
  assert.deepEqual(withHistory.map(section => section.key), ['open', 'scheduled', 'history']);
  assert.deepEqual(reminderSections([row('next', { phase: 'scheduled' })], false).map(section => section.key), ['scheduled']);
});
