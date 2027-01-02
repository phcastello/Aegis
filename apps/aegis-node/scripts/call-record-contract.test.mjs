// Copyright (C) 2026-2027 Pedro Hasson Castello. All rights reserved.

import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';
import { test } from 'node:test';

const source = path => readFileSync(new URL(`../${path}`, import.meta.url), 'utf8');
const android = name => source(`src-tauri/gen/android/app/src/main/java/com/aegis/node/${name}.kt`);
const METHODS = [['callRecordState', 'State', 'state', 'this'], ['callRecordStart', 'Start', 'start', 'this,payload'], ['callRecordPause', 'Pause', 'pause', 'this'],
  ['callRecordEnd', 'End', 'end', 'this'], ['callRecordList', 'List', 'list', 'this'], ['callRecordClip', 'Clip', 'clip', 'this,payload'],
  ['callRecordDiscard', 'Discard', 'discard', 'this,payload'], ['callRecordSend', 'Send', 'send', 'this']];

test('guided recording rides the existing hands-free command and Rust checks every word before the phone sees it', () => {
  const rust = source('src-tauri/src/hands_free.rs');
  assert.doesNotMatch(source('src-tauri/build.rs'), /callRecord/i);
  for (const [operation, suffix] of METHODS) assert.ok(rust.includes(`"${operation}"`) && rust.includes(`"handsFreeCallRecord${suffix}"`), operation);
  assert.ok(rust.includes('matches!(*speaker, "me" | "other_man" | "woman")'));
  assert.ok(rust.includes('(1..=50).contains(&count)'));
});

test('every native method exists on the activity and survives shrinking', () => {
  const activity = android('MainActivity');
  const keep = source('src-tauri/gen/android/app/proguard-rules.pro');
  for (const [, suffix, target, args] of METHODS) {
    assert.ok(activity.includes(`fun handsFreeCallRecord${suffix}(payload:String):String=NodeCallRecord.${target}(${args})`), suffix);
    assert.ok(keep.includes(`public java.lang.String handsFreeCallRecord${suffix}(java.lang.String);`), suffix);
  }
  // Leaving the app or the screen going off stops the block through the same stop as the music test.
  assert.match(android('NodeHandsFreeMusicTestControl'), /NodeMusicRecord\.cancel\(why\)\s+NodeCallRecord\.cancel\(why\)/);
});

test('the block hears what the wake word listening hears, asks without any sound, and keeps clips away from the upload until sent', () => {
  const engine = android('NodeHandsFreeCallRecording');
  assert.ok(engine.includes('host.open(MusicWay.MIC)'));
  assert.ok(engine.includes('host.acquireListening()'));
  assert.ok(engine.indexOf('vibrate()') < engine.indexOf('WAIT_MS * RATE / 1000') && engine.indexOf('WAIT_MS * RATE / 1000') < engine.indexOf('kind = "call"'));
  for (const name of ['NodeHandsFreeCallRecording', 'NodeCallRecord']) assert.doesNotMatch(android(name), /ToneGenerator|MediaPlayer|SoundPool|AudioTrack|Log\.|println/, name);
  const control = android('NodeCallRecord');
  assert.ok(control.includes('dataset.keep('));
  assert.doesNotMatch(control, /dataset\.persist\(/);
  assert.match(control, /fun send\(context: Context\): String \{ NodeWakeDataset\.get\(context\)\.let \{ it\.releaseKept\(except = it\.echoIds\(\)\) \}/);
});

test('the screen is reachable only from the Android hands-free settings, never starts by itself and records nothing in the page', () => {
  const settings = source('src/components/HandsFreeSettings.vue');
  assert.match(settings, /<CallRecordScreen v-if="callRecordOpen"/);
  const screen = source('src/components/CallRecordScreen.vue');
  assert.doesNotMatch(screen, /MediaRecorder|getUserMedia|AudioContext|localStorage|sessionStorage/);
  const script = screen.split('</script>')[0];
  assert.doesNotMatch(script.slice(script.indexOf('onMounted(')), /callRecordStart|start\(/);
});

test('clips play from a Blob URL, the only media source the app policy allows, and the engine never trims a window', () => {
  const screen = source('src/components/CallRecordScreen.vue');
  assert.doesNotMatch(screen, /data:audio/);
  assert.match(screen, /URL\.createObjectURL\(new Blob\(/);
  assert.match(screen, /URL\.revokeObjectURL\(playerUrl\)/);
  const engine = android('NodeHandsFreeCallRecording');
  assert.doesNotMatch(engine, /fun cut\(|KEEP_SAMPLES/);
  assert.ok(engine.indexOf('kind = "ask"') < engine.indexOf('kind = "lead"') && engine.indexOf('kind = "lead"') < engine.indexOf('kind = "call"'));
});

test('the collection screen says that waiting clips go away with the collection', () => {
  assert.match(source('src/components/HandsFreeSettings.vue'), /hf-kept-warning[^]*Se você desligar a coleta/);
});
