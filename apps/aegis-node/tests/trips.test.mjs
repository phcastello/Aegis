// Copyright (C) 2026-2027 Pedro Hasson Castello. All rights reserved.

import assert from 'node:assert/strict';
import { afterEach, test } from 'node:test';
import { mockIPC, clearMocks } from '@tauri-apps/api/mocks';
import { TRIP_COPY_KEY, parseTripAnswer, loadTripCopy, saveTripCopy, clearTripCopy, refreshTripCopy, deviceHour, instantOf, groupByDay, hourLabel, dayLabel, savedLabel } from '../.test-build/services/trips.js';
import { useTripCopy } from '../.test-build/composables/useTripCopy.js';
globalThis.window = {};
afterEach(() => clearMocks());

const bus = { itemId: '0b5c1e0e-0000-4000-8000-000000000001', trip: 'Volta', kind: 'ground', title: 'Lisboa → Porto', place: 'Rodoviária de Lisboa, plataforma 12', code: 'BUS4471', details: 'poltrona 14',
  start: '2027-01-09T21:30', startZone: 'Europe/Lisbon', end: '2027-01-10T06:15', endZone: 'Europe/Lisbon', cancelled: false, check: null, origin: 'e-mail de bus.example, 02/01', link: 'https://mail.google.com/mail/#all/t1' };
const answer = { generatedAt: '2027-01-02T17:10:00Z', trip: { items: [bus], hasMore: false, missing: ['Sem hospedagem de 9 a 10 de janeiro.'] } };
const memory = () => { const data = new Map(); return { getItem: k => data.get(k) ?? null, setItem: (k, v) => data.set(k, v), removeItem: k => data.delete(k), data }; };

test('a copy is read back only for the device that saved it and only when it has exactly the expected shape', () => {
  const storage = memory();
  saveTripCopy('node-a', answer, new Date('2027-01-02T17:11:00Z'), storage);
  const copy = loadTripCopy('node-a', storage);
  assert.equal(copy.answer.trip.items[0].code, 'BUS4471'); assert.equal(copy.savedAt, '2027-01-02T17:11:00.000Z');
  assert.equal(loadTripCopy('node-b', storage), null); assert.equal(storage.data.has(TRIP_COPY_KEY), false); // another device: gone
  saveTripCopy('node-a', answer, new Date(), storage);
  storage.setItem(TRIP_COPY_KEY, '{not json'); assert.equal(loadTripCopy('node-a', storage), null); assert.equal(storage.data.has(TRIP_COPY_KEY), false);
  for (const broken of [{ ...answer, generatedAt: 'x' }, { ...answer, trip: { ...answer.trip, items: [{ ...bus, kind: 'rocket' }] } }, { ...answer, trip: { ...answer.trip, items: [{ ...bus, start: 'amanhã' }] } },
    { ...answer, trip: { ...answer.trip, items: [{ ...bus, code: 42 }] } }, { ...answer, trip: { ...answer.trip, items: 'x' } }]) {
    storage.setItem(TRIP_COPY_KEY, JSON.stringify({ nodeId: 'node-a', savedAt: '2027-01-02T17:11:00Z', answer: broken })); assert.equal(loadTripCopy('node-a', storage), null);
  }
  saveTripCopy('node-a', answer, new Date(), storage); clearTripCopy(storage); assert.equal(storage.data.has(TRIP_COPY_KEY), false);
});
test('only https links survive, so a copied answer cannot hold a script link', () => {
  const parsed = parseTripAnswer({ ...answer, trip: { ...answer.trip, items: [{ ...bus, link: 'javascript:alert(1)' }] } });
  assert.equal(parsed.trip.items[0].link, null);
});
test('refresh keeps the old copy when the server cannot be reached or answers nonsense', async () => {
  globalThis.localStorage = memory();
  assert.equal((await refreshTripCopy('node-a', async () => answer, new Date('2027-01-02T17:11:00Z'))).answer.trip.items.length, 1);
  assert.equal(await refreshTripCopy('node-a', async () => { throw new Error('offline'); }), null);
  assert.equal(await refreshTripCopy('node-a', async () => ({ trip: 1 })), null);
  assert.equal(loadTripCopy('node-a').savedAt, '2027-01-02T17:11:00.000Z');
});
test('the shared copy shows the last answer and says it is old when the list call fails', async () => {
  globalThis.window = {}; globalThis.localStorage = memory();
  const { copy, failed, refresh, forget } = useTripCopy();
  mockIPC(command => { assert.equal(command, 'node_trips'); return answer; });
  await refresh('node-a'); assert.equal(failed.value, false); assert.equal(copy.value.answer.trip.items[0].title, 'Lisboa → Porto');
  clearMocks(); mockIPC(() => { throw 'Sem conexão'; });
  await refresh('node-a'); assert.equal(failed.value, true); assert.equal(copy.value.answer.trip.items.length, 1);
  forget(); assert.equal(copy.value, null); assert.equal(loadTripCopy('node-a'), null);
});
test('the hour of the place is shown as written and the device hour only when it is another one', () => {
  assert.equal(hourLabel('2027-01-09T21:30'), '21h30'); assert.equal(hourLabel('2027-01-09T08:00'), '8h'); assert.equal(hourLabel('2027-01-09'), null);
  assert.equal(dayLabel('2027-01-09T21:30'), 'sábado, 9 de janeiro');
  assert.equal(deviceHour('2027-01-09T21:30', 'Europe/Lisbon', 'Europe/Lisbon'), null);
  assert.equal(deviceHour('2027-01-09T21:30', 'Europe/Lisbon', 'America/Sao_Paulo'), '18h30 no seu aparelho');
  assert.equal(deviceHour('2027-01-10T01:30', 'Europe/Lisbon', 'America/Sao_Paulo'), '22h30 de 9/01 no seu aparelho');
  assert.equal(deviceHour('2027-01-09T21:30', 'America/Bahia', 'America/Sao_Paulo'), null); // same clock
  assert.equal(deviceHour('2027-01-09', 'Europe/Lisbon', 'America/Sao_Paulo'), null); assert.equal(deviceHour('2027-01-09T21:30', 'Mars/Olympus', 'America/Sao_Paulo'), null);
});
test('a wall-clock time is resolved in its own zone, also around the change to summer time', () => {
  assert.equal(new Date(instantOf('2027-01-09T21:30', 'Europe/Lisbon')).toISOString(), '2027-01-09T21:30:00.000Z');
  assert.equal(new Date(instantOf('2027-01-09T21:30', 'America/Sao_Paulo')).toISOString(), '2027-01-10T00:30:00.000Z');
  assert.equal(new Date(instantOf('2027-03-14T01:30', 'America/New_York')).toISOString(), '2027-03-14T06:30:00.000Z'); // before the gap: UTC-5
  assert.equal(new Date(instantOf('2027-03-14T03:30', 'America/New_York')).toISOString(), '2027-03-14T07:30:00.000Z'); // after the gap: UTC-4
});
test('items are grouped by day in time order and the ones without a date go last', () => {
  const later = { ...bus, itemId: 'b', start: '2027-01-10T08:00', title: 'B' }; const none = { ...bus, itemId: 'c', start: null, title: 'C' }; const same = { ...bus, itemId: 'd', start: '2027-01-09T10:00', title: 'D' };
  const days = groupByDay([none, later, bus, same]);
  assert.deepEqual(days.map(d => [d.day, d.items.map(i => i.title)]), [['2027-01-09', ['D', 'Lisboa → Porto']], ['2027-01-10', ['B']], [null, ['C']]]);
  assert.match(savedLabel('2027-01-02T17:11:00Z'), /^\d\d\/\d\d, \d\d:\d\d$/);
});

test('a long sender domain does not blank the whole screen, and the copy can be previewed before the device is known', () => {
  const long = { ...bus, origin: `e-mail de ${'a'.repeat(320)}, 02/01` };
  assert.equal(parseTripAnswer({ ...answer, trip: { ...answer.trip, items: [long] } })?.trip.items.length, 1);
  const storage = memory(); saveTripCopy('node-a', answer, new Date('2027-01-02T17:11:00Z'), storage);
  assert.equal(loadTripCopy(null, storage).nodeId, 'node-a'); assert.equal(storage.data.has(TRIP_COPY_KEY), true); // kept: the device may still be this one
  assert.equal(loadTripCopy('node-b', storage), null); assert.equal(storage.data.has(TRIP_COPY_KEY), false);
});
test('a refresh asked after a delete waits for the list already on its way and then asks again', async () => {
  globalThis.window = {}; globalThis.localStorage = memory();
  const { copy, refresh, forget } = useTripCopy(); forget();
  let release; const gate = new Promise(resolve => { release = resolve; }); let calls = 0;
  mockIPC(async () => { calls += 1; if (calls === 1) { await gate; return answer; } return { ...answer, trip: { ...answer.trip, items: [] } }; });
  const early = refresh('node-a'); const late = refresh('node-a', true);
  release(); await Promise.all([early, late]);
  assert.equal(calls, 2); assert.equal(copy.value.answer.trip.items.length, 0);
});
