import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';
import { test } from 'node:test';

const hands = readFileSync(new URL('../src-tauri/src/linux_hands_free.rs', import.meta.url), 'utf8');
const audio = readFileSync(new URL('../src-tauri/src/linux_voice_audio.rs', import.meta.url), 'utf8');

test('a granted Linux activation requests the cue before releasing the detector and publishing capture', () => {
  const cycle = hands.slice(hands.indexOf('fn cycle('), hands.indexOf('fn converse('));
  const authorized = cycle.indexOf('wake.mark("activation_authorized"');
  const enqueued = cycle.indexOf('wake.mark("cue_enqueued"');
  const cue = cycle.indexOf('play_cue(');
  const release = cycle.indexOf('drop(detector)');
  const publish = cycle.indexOf('shared.publish("capturing")');
  const emit = cycle.indexOf('"aegis-linux-voice-conversation"');
  const record = cycle.indexOf('record_cue(');
  assert.ok(authorized >= 0 && authorized < enqueued && enqueued < cue);
  assert.ok(cue < release && release < publish && publish < emit && emit < record);
});

test('the Linux cue hands housekeeping over only after its PCM is submitted', () => {
  const cue = audio.slice(audio.indexOf('pub(crate) fn play_cue('));
  assert.match(cue, /mark\("cue_pcm_submitted", Instant::now\(\)\);\s*submitted\(\);\s*output\.finish\(cancel\)\?;/);
});
