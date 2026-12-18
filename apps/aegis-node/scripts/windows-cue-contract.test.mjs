// SPDX-License-Identifier: AGPL-3.0-only
// Copyright (C) 2026 Pedro Hasson Castello
// See ADDITIONAL_TERMS.md for the attribution term.

import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';
import { test } from 'node:test';

const source = readFileSync(new URL('../src-tauri/src/windows_hands_free.rs', import.meta.url), 'utf8');

test('only a granted Windows activation pauses media and plays the cue', () => {
  const cycle = source.slice(source.indexOf('fn cycle('), source.indexOf('const MEDIA_OPERATION_BUDGET'));
  const lookup = cycle.indexOf('let lookup = MediaManager::RequestAsync().ok()');
  const claim = cycle.indexOf('let grant = backend.claim(');
  const sample = cycle.indexOf('sample.record_election(grant)');
  const suppressed = cycle.indexOf('if !grant.is_ok_and(|claim| claim.granted) || cancel.is_cancelled()');
  const winner = cycle.indexOf('let granted_at =');
  const pause = cycle.indexOf('let _paused = PausedMedia::new(manager)');
  const cue = cycle.indexOf('windows_voice_audio::cue(');
  const endpoint = cycle.indexOf('endpoint.after_cue(mic.pending())');
  assert.ok(lookup >= 0 && lookup < claim && claim < sample && sample < suppressed);
  assert.ok(suppressed < winner && winner < pause && pause < cue && cue < endpoint);
  assert.match(cycle.slice(suppressed, winner), /operation\.Cancel\(\)[\s\S]*?return if cancel\.is_cancelled\(\)/);
  assert.doesNotMatch(cycle.slice(0,winner), /GetCurrentSession|TryPauseAsync|PausedMedia::new|windows_voice_audio::cue/);
  const guardStart = source.indexOf('impl PausedMedia');
  const pauseGuard = source.slice(guardStart, source.indexOf('#[cfg(test)]', guardStart));
  assert.match(pauseGuard, /Playback::Playing[\s\S]*?TryPauseAsync\(\)[\s\S]*?Ok\(Ok\(true\)\) => Some\(session\)/);
  assert.match(pauseGuard, /if let Some\(session\) = &self\.0[\s\S]*?Playback::Paused[\s\S]*?TryPlayAsync\(\)/);
});

test('desktop cue timing follows PCM submission and successful drain on both platforms', () => {
  for (const [host, entry] of [['windows', 'pub fn cue('], ['linux', 'pub(crate) fn play_cue(']]) {
    const audio = readFileSync(new URL(`../src-tauri/src/${host}_voice_audio.rs`, import.meta.url), 'utf8');
    const cue = audio.slice(audio.indexOf(entry));
    assert.match(cue, /Output::open\(\)\?;\s*mark\("cue_output_opened"/);
    assert.match(cue, /output\.write\(&samples, cancel\)\?;[\s\S]*?mark\("cue_pcm_submitted"/);
    assert.match(cue, /output\.finish\(cancel\)\?;\s*mark\("cue_finished"/);
    if (host === 'windows') {
      assert.match(cue, /output\.played_frames\(\)\.is_some_and\(\|frames\| frames > 0\) \{\s*mark\("cue_first_head_observed"/);
    } else {
      assert.doesNotMatch(cue, /cue_first_head_observed/);
    }
  }
});
