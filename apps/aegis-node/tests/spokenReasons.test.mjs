// SPDX-License-Identifier: AGPL-3.0-only
// Copyright (C) 2026 Pedro Hasson Castello
// See ADDITIONAL_TERMS.md for the attribution term.

import assert from 'node:assert/strict';
import { test } from 'node:test';
import { spokenReasonText } from '../.test-build/services/spokenReasons.js';

test('every reason code the server and the desktop send has a plain sentence', () => {
  for (const code of ['spoken_off', 'no_reference_phone', 'phone_not_home', 'no_recent_activity', 'session_not_active', 'do_not_disturb',
    'output_muted', 'output_unavailable', 'private_audio_required', 'playback_failed', 'in_call', 'hands_free_open', 'background_blocked', 'announcement_spacing', 'other_device_chosen'])
    assert.notEqual(spokenReasonText(code), 'Motivo desconhecido.', code);
  assert.equal(spokenReasonText(null), '');
  assert.equal(spokenReasonText('new_code'), 'Motivo desconhecido.');
});
