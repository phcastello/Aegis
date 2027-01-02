// Copyright (C) 2026-2027 Pedro Hasson Castello. All rights reserved.

import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';
import { test } from 'node:test';

const source = path => readFileSync(new URL(`../${path}`, import.meta.url), 'utf8');
const android = name => source(`src-tauri/gen/android/app/src/main/java/com/aegis/node/${name}.kt`);
const METHODS = [['echoTestState', 'State', 'state', 'this'], ['echoTestStart', 'Start', 'start', 'this,payload'], ['echoTestPause', 'Pause', 'pause', 'this'],
  ['echoTestEnd', 'End', 'end', 'this'], ['echoTestList', 'List', 'list', 'this'], ['echoTestClip', 'Clip', 'clip', 'this,payload'],
  ['echoTestDiscard', 'Discard', 'discard', 'this,payload'], ['echoTestSend', 'Send', 'send', 'this']];

test('the echo test rides the existing hands-free command, Rust checks every word and a computer has no such screen', () => {
  const rust = source('src-tauri/src/hands_free.rs');
  assert.doesNotMatch(source('src-tauri/build.rs'), /echoTest/i);
  for (const [operation, suffix] of METHODS) assert.ok(rust.includes(`"${operation}"`) && rust.includes(`"handsFreeEchoTest${suffix}"`), operation);
  assert.ok(rust.includes('"speaker_builtin" | "speaker_own" | "headphones"'));
  assert.ok(rust.includes('if operation.starts_with("echoTest") { return Err(HandsFreeError::new("invalid_request")); }'));
});

test('every native method exists on the activity and survives shrinking, and leaving the app stops the test', () => {
  const activity = android('MainActivity');
  const keep = source('src-tauri/gen/android/app/proguard-rules.pro');
  for (const [, suffix, target, args] of METHODS) {
    assert.ok(activity.includes(`fun handsFreeEchoTest${suffix}(payload:String):String=NodeEchoTest.${target}(${args})`), suffix);
    assert.ok(keep.includes(`public java.lang.String handsFreeEchoTest${suffix}(java.lang.String);`), suffix);
  }
  const control = android('NodeHandsFreeMusicTestControl');
  assert.match(control, /NodeCallRecord\.cancel\(why\)\s+NodeEchoTest\.cancel\(why\)/);
  assert.match(control, /NodeEchoTest\.join\(\)/);
  assert.match(control, /fun busy\(\) = [^\n]*NodeEchoTest\.alive\(\)/);
});

test('the recording keeps clips for review, hears the way it promises, asks only by screen and uploads only what was reviewed', () => {
  const engine = android('NodeHandsFreeEchoTest');
  assert.ok(engine.includes('host.open(way.capture)') && engine.includes('host.acquireListening()'));
  assert.doesNotMatch(engine, /Vibrat|ToneGenerator|MediaPlayer|SoundPool|Log\.|println/);
  const control = android('NodeEchoTest');
  assert.ok(control.includes('dataset.keep(') && !control.includes('dataset.persist('));
  assert.match(control, /fun send\(context: Context\): String \{ NodeWakeDataset\.get\(context\)\.let \{ it\.releaseKept\(it\.echoIds\(\)\) \}/);
  assert.match(control, /\/api\/nodes\/me\/echo-tests\/reading\//);
  // Her voice is played from the same samples that are stored as the reference.
  assert.match(engine, /keep\("phrase", i, phrase, LEAD_MS, window, voice, i \* slot\)/);
  // The call-record screen leaves the echo clips alone.
  const calls = android('NodeCallRecord');
  assert.match(calls, /kept\(false\)/); assert.match(calls, /releaseKept\(except = it\.echoIds\(\)\)/); assert.match(calls, /discardKept\([^\n]*dataset\.echoIds\(\)\)/);
});

test('the screen is reachable only from the Android hands-free settings, never starts by itself and records nothing in the page', () => {
  const settings = source('src/components/HandsFreeSettings.vue');
  assert.match(settings, /<EchoTestScreen v-if="echoTestOpen"/);
  assert.ok(settings.indexOf('<EchoTestScreen') > settings.indexOf("props.platform === 'android'"));
  const screen = source('src/components/EchoTestScreen.vue');
  assert.doesNotMatch(screen, /MediaRecorder|getUserMedia|AudioContext|localStorage|sessionStorage|data:audio/);
  const script = screen.split('</script>')[0];
  assert.doesNotMatch(script.slice(script.indexOf('onMounted(')), /echoTestStart|start\(/);
  assert.match(screen, /URL\.createObjectURL\(new Blob\(/);
  assert.match(screen, /URL\.revokeObjectURL\(playerUrl\)/);
});
