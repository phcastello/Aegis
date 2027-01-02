// Copyright (C) 2026-2027 Pedro Hasson Castello. All rights reserved.

import assert from 'node:assert/strict';
import { test } from 'node:test';
import { useForegroundReload } from '../.test-build/composables/useForegroundReload.js';

function fakeTarget(extra = {}) {
  const listeners = new Map();
  return Object.assign(extra, {
    addEventListener(type, fn) { listeners.set(type, [...(listeners.get(type) ?? []), fn]); },
    removeEventListener(type, fn) { listeners.set(type, (listeners.get(type) ?? []).filter(item => item !== fn)); },
    fire(type) { for (const fn of listeners.get(type) ?? []) fn(); },
    listenerCount(type) { return (listeners.get(type) ?? []).length; }
  });
}

function setup(t, start = 10_000) {
  const doc = fakeTarget({ visibilityState: 'visible' });
  const win = fakeTarget();
  let now = start;
  t.mock.method(Date, 'now', () => now);
  t.mock.timers.enable({ apis: ['setTimeout'] });
  globalThis.document = doc;
  globalThis.window = win;
  t.after(() => { delete globalThis.document; delete globalThis.window; });
  return { doc, win, advance: ms => { now += ms; t.mock.timers.tick(ms); } };
}

test('visibility, focus and the Android visibility event reload only when the app is visible', t => {
  const { doc, win, advance } = setup(t);
  let calls = 0;
  useForegroundReload(() => { calls += 1; });
  doc.visibilityState = 'hidden';
  doc.fire('visibilitychange');
  win.fire('aegis-app-visibility');
  assert.equal(calls, 0, 'hidden app does not reload');
  doc.visibilityState = 'visible';
  doc.fire('visibilitychange');
  assert.equal(calls, 0, 'the touch that brought the app back becomes a click first');
  advance(1000);
  assert.equal(calls, 1);
  win.fire('focus');
  advance(1000);
  assert.equal(calls, 2);
  win.fire('aegis-app-visibility');
  advance(1000);
  assert.equal(calls, 3);
});

test('repeats within one second are ignored, and the stop function removes every listener', t => {
  const { doc, win, advance } = setup(t);
  let calls = 0;
  const stop = useForegroundReload(() => { calls += 1; });
  doc.fire('visibilitychange');
  win.fire('focus');
  win.fire('aegis-app-visibility');
  advance(1001);
  assert.equal(calls, 1, 'events within one second collapse into one reload');
  win.fire('focus');
  advance(1001);
  assert.equal(calls, 2);
  win.fire('focus');
  stop();
  advance(5000);
  doc.fire('visibilitychange');
  win.fire('focus');
  win.fire('aegis-app-visibility');
  assert.equal(calls, 2, 'no reload after stop');
  assert.equal(doc.listenerCount('visibilitychange') + win.listenerCount('focus') + win.listenerCount('aegis-app-visibility'), 0);
});
