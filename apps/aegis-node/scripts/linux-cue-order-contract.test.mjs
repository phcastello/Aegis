// SPDX-License-Identifier: AGPL-3.0-only
// Copyright (C) 2026 Pedro Hasson Castello
// See ADDITIONAL_TERMS.md for the attribution term.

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

test('a Linux cue failure before submission runs the cue effects once, unless the session is cancelled', () => {
  const cycle = hands.slice(hands.indexOf('fn cycle('), hands.indexOf('fn converse('));
  const helper = hands.slice(hands.indexOf('fn cue_with_effects<'), hands.indexOf('fn queued_blocks('));
  for (const effect of ['drop(detector)', 'shared.publish("capturing")', '"aegis-linux-voice-conversation"']) {
    assert.equal(cycle.split(effect).length - 1, 1, `${effect} is written once`);
  }
  const played = helper.indexOf('let cue = play(&mut');
  const fallback = helper.indexOf('if cue.is_err() && !cancel.is_cancelled()');
  assert.ok(played >= 0 && fallback > played, 'the fallback runs after the cue returns');
  assert.ok(helper.indexOf('effects.take()', fallback) > fallback, 'the fallback runs the effects only when still pending');
  const call = cycle.indexOf('cue_with_effects(');
  const record = cycle.indexOf('record_cue(');
  const returned = cycle.indexOf('cue?;');
  assert.ok(cycle.indexOf('play_cue(') > call && call < record && record < returned, 'the fallback sits between play_cue and the cue error return');
});
