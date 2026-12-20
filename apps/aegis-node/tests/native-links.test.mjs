// SPDX-License-Identifier: AGPL-3.0-only
// Copyright (C) 2026 Pedro Hasson Castello
// See ADDITIONAL_TERMS.md for the attribution term.

import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';
import { afterEach, test } from 'node:test';
import { clearMocks, mockIPC } from '@tauri-apps/api/mocks';
import { openNativeLink } from '../.test-build/services/nativeLinks.js';

const gmailThread = 'https://mail.google.com/mail/#all/19ab123456789abc';

afterEach(() => clearMocks());

function recordNativeCalls(result) {
  const calls = [];
  globalThis.window = {};
  mockIPC((command, arguments_) => {
    calls.push([command, arguments_]);
    if (command === 'node_open_gmail_thread') {
      if (result instanceof Error) throw result;
      return result;
    }
  });
  return calls;
}

test('Android opens a canonical thread in Gmail without also opening its web URL', async () => {
  const calls = recordNativeCalls(true);
  await openNativeLink(gmailThread, 'android');
  assert.deepEqual(calls, [['node_open_gmail_thread', { threadId: '19ab123456789abc' }]]);
});

test('Android falls back to the exact same URL when native Gmail is unavailable', async () => {
  for (const result of [false, new Error('Native bridge missing')]) {
    const calls = recordNativeCalls(result);
    await openNativeLink(gmailThread, 'android');
    assert.deepEqual(calls.map(([command]) => command), ['node_open_gmail_thread', 'plugin:opener|open_url']);
    assert.equal(calls[1][1].url, gmailThread);
  }
});

test('Desktop, consent pages and noncanonical Gmail links keep the standard opener', async () => {
  const calls = recordNativeCalls(true);
  const examples = [
    [gmailThread, 'windows'],
    [gmailThread, 'linux'],
    ['https://accounts.google.com/o/oauth2/v2/auth', 'android'],
    ['https://mail.google.com.evil.example/mail/#all/1234', 'android'],
    ['https://mail.google.com/mail/?view=cm#all/1234', 'android'],
    ['https://mail.google.com/mail/#all/12%2f34', 'android'],
  ];
  for (const [url, platform] of examples) await openNativeLink(url, platform);
  assert.deepEqual(calls.map(([command, args]) => [command, args.url]),
    examples.map(([url]) => ['plugin:opener|open_url', url]));
});

test('The native thread command is granted only to the local Android main window', () => {
  const config = JSON.parse(readFileSync(new URL('../src-tauri/tauri.conf.json', import.meta.url)));
  const scope = JSON.parse(readFileSync(new URL('../src-tauri/capabilities/android-gmail-links.json', import.meta.url)));
  assert.ok(config.app.security.capabilities.includes(scope.identifier));
  assert.deepEqual(scope.platforms, ['android']);
  assert.deepEqual(scope.windows, ['main']);
  assert.notEqual(scope.local, false);
  assert.equal(scope.remote, undefined);
  assert.deepEqual(scope.permissions, ['allow-node-open-gmail-thread']);
});

test('Chat links on Android go through the same native opener as the Gmail thread command', () => {
  const main = readFileSync(new URL('../src/main.ts', import.meta.url), 'utf8');
  assert.match(main, /openExternalUrl: url => openNativeLink\(url, runtime\.platform\)/);
});
