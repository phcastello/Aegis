// SPDX-License-Identifier: AGPL-3.0-only
// Copyright (C) 2026 Pedro Hasson Castello
// See ADDITIONAL_TERMS.md for the attribution term.

import assert from 'node:assert/strict';
import test from 'node:test';
import { loadTypeScript } from './loadTypeScript.mjs';
const composer = await loadTypeScript('../src/services/composerEnter.ts');

test('phone Enter never sends, with or without Shift, so the keyboard inserts a newline', () => {
  assert.equal(composer.enterSends('mobile', false), false);
  assert.equal(composer.enterSends('mobile', true), false);
});

test('desktop Enter sends and Shift+Enter keeps the newline', () => {
  assert.equal(composer.enterSends('desktop', false), true);
  assert.equal(composer.enterSends('desktop', true), false);
});

test('the host profile wins; the coarse pointer only decides without a host profile', () => {
  assert.equal(composer.composerProfile('mobile', false), 'mobile');
  assert.equal(composer.composerProfile('desktop', true), 'desktop');
  assert.equal(composer.composerProfile(undefined, true), 'mobile');
  assert.equal(composer.composerProfile(undefined, false), 'desktop');
});
