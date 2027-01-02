// Copyright (C) 2026-2027 Pedro Hasson Castello. All rights reserved.

import assert from 'node:assert/strict';
import { test } from 'node:test';
import { itemLines, itemsError, reminderEditorSnapshot } from '../.test-build/services/reminderEditor.js';

const form = { kind:'geographic', text:'Ao sair', due:'2026-10-20T08:00', timezone:'America/Sao_Paulo', policy:'allEligible', rule:{frequency:'daily',interval:1,localTime:'08:00',startDate:'2026-10-20',weekdays:[1],monthDay:1,lastDay:false}, ending:'never', untilDate:'', count:10, placeIds:['one','two'], observer:'phone', transition:'exit', repeat:false, starts:'', ends:'' };
test('geographic dirty state follows saved fields and clears when values are reverted', () => {
  const initial=reminderEditorSnapshot(form);
  assert.equal(initial,reminderEditorSnapshot({...form,placeIds:['two','one'],due:'different hidden default',rule:{...form.rule,interval:8}}));
  for(const change of [{text:'Changed'},{placeIds:['one']},{observer:'other'},{transition:'enter'},{repeat:true},{starts:'2026-11-01T08:00'},{ends:'2026-11-10T08:00'}])assert.notEqual(initial,reminderEditorSnapshot({...form,...change}));
  assert.equal(initial,reminderEditorSnapshot(structuredClone(form)));
});
test('urgency is a saved field of single, recurring and place reminders', () => {
  for (const kind of ['one', 'series', 'geographic']) assert.notEqual(reminderEditorSnapshot({ ...form, kind, urgent: false }), reminderEditorSnapshot({ ...form, kind, urgent: true }));
});
test('single and recurring dirty snapshots include editable schedule and delivery fields', () => {
  const one={...form,kind:'one'};
  assert.notEqual(reminderEditorSnapshot(one),reminderEditorSnapshot({...one,due:'2026-10-21T08:00'}));
  assert.equal(reminderEditorSnapshot(one),reminderEditorSnapshot({...one,observer:'hidden'}));
  const weekly={...form,kind:'series',rule:{...form.rule,frequency:'weekly',weekdays:[1,3]}};
  assert.equal(reminderEditorSnapshot(weekly),reminderEditorSnapshot({...weekly,rule:{...weekly.rule,weekdays:[3,1]}}));
  assert.notEqual(reminderEditorSnapshot(weekly),reminderEditorSnapshot({...weekly,rule:{...weekly.rule,weekdays:[1]}}));
  assert.notEqual(reminderEditorSnapshot(weekly),reminderEditorSnapshot({...weekly,ending:'count'}));
  assert.notEqual(reminderEditorSnapshot(weekly),reminderEditorSnapshot({...weekly,policy:'bestAvailable'}));
  const yearly={...form,kind:'series',rule:{...form.rule,frequency:'yearly',month:3,monthDay:12}};
  assert.notEqual(reminderEditorSnapshot(yearly),reminderEditorSnapshot({...yearly,rule:{...yearly.rule,month:4}}));
  assert.notEqual(reminderEditorSnapshot(yearly),reminderEditorSnapshot({...yearly,rule:{...yearly.rule,monthDay:13}}));
  const times={...form,kind:'series',rule:{...form.rule,moreTimes:['20:00','14:00']}};
  assert.equal(reminderEditorSnapshot(times),reminderEditorSnapshot({...times,rule:{...times.rule,moreTimes:['14:00','20:00']}}));
  assert.notEqual(reminderEditorSnapshot(times),reminderEditorSnapshot({...times,rule:{...times.rule,moreTimes:['14:00']}}));
});
test('items are one per line, limited like the server, and part of the saved fields of single and recurring reminders', () => {
  assert.deepEqual(itemLines(' dar sachê \n\n estender as roupas\n'), ['dar sachê', 'estender as roupas']);
  assert.equal(itemsError(itemLines('a\nb')), null);
  assert.ok(itemsError(Array.from({ length: 21 }, (_, i) => `item ${i}`)));
  assert.ok(itemsError(['x'.repeat(81)]));
  for (const kind of ['one', 'series']) assert.notEqual(reminderEditorSnapshot({ ...form, kind, items: 'a' }), reminderEditorSnapshot({ ...form, kind, items: 'a\nb' }));
  assert.equal(reminderEditorSnapshot({ ...form, kind: 'one', items: 'a\n\n b ' }), reminderEditorSnapshot({ ...form, kind: 'one', items: 'a\nb' }));
  // A place reminder now saves items, urgency, a delay and an hour floor too.
  assert.notEqual(reminderEditorSnapshot({ ...form, items: 'a' }), reminderEditorSnapshot({ ...form, items: 'b' }));
  assert.notEqual(reminderEditorSnapshot(form), reminderEditorSnapshot({ ...form, delayMinutes: 15 }));
  assert.notEqual(reminderEditorSnapshot(form), reminderEditorSnapshot({ ...form, notBefore: '2027-01-05T18:00' }));
});
