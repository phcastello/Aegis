// SPDX-License-Identifier: AGPL-3.0-only
// Copyright (C) 2026 Pedro Hasson Castello
// See ADDITIONAL_TERMS.md for the attribution term.

// Contract check: the Android photo picker is reachable from the web view and its result joins the shared-file intake.
import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';
import { dirname, join, resolve } from 'node:path';
import { test } from 'node:test';
import { fileURLToPath } from 'node:url';

const root = resolve(dirname(fileURLToPath(import.meta.url)), '../../..');
const read = path => readFileSync(join(root, path), 'utf8');

test('the web bridge calls the Rust command that calls the Android picker', () => {
  assert.match(read('apps/aegis-node/src/main.ts'), /pickSharedMedia: runtime\.platform === 'android' \? \(\) => invoke\('node_pick_media'\)/);
  assert.match(read('apps/aegis-node/src-tauri/src/node_domains.rs'), /pub async fn node_pick_media[\s\S]*run_mobile_plugin_async\("pickMedia"/);
  assert.match(read('apps/aegis-node/src-tauri/src/lib.rs'), /node_domains::node_pick_media,/);
});

test('the Android picker result goes through the shared-file intake, not a second transfer', () => {
  const plugin = read('apps/aegis-node/src-tauri/gen/android/app/src/main/java/com/aegis/node/NodeNotificationsPlugin.kt');
  assert.match(plugin, /fun pickMedia\(invoke:Invoke\)/);
  assert.match(plugin, /SharedChatAttachments\.accept\(Intent\(Intent\.ACTION_SEND_MULTIPLE\)/);
  assert.doesNotMatch(plugin, /READ_MEDIA|READ_EXTERNAL_STORAGE/);
});
