// Copyright (C) 2026-2027 Pedro Hasson Castello. All rights reserved.

import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';
import { test } from 'node:test';

const read = (path) => readFileSync(new URL(`../${path}`, import.meta.url), 'utf8');
const app = 'src-tauri/gen/android/app/src/main';
const manifest = read(`${app}/AndroidManifest.xml`);

test('the widget provider and everything it opens are private, and only Android 12 and newer turn it on', () => {
  for (const name of ['NodeWidgetProvider', 'NodeWidgetActionReceiver', 'NodeWidgetListActivity', 'NodeWidgetVoiceActivity']) {
    const tag = manifest.match(new RegExp(`<(?:receiver|activity)[^>]*android:name="\\.${name}"[^>]*>`))?.[0];
    assert.ok(tag, name);
    assert.match(tag, /android:exported="false"/, name);
  }
  assert.match(manifest, /android:name="\.NodeWidgetProvider"[^>]*android:enabled="@bool\/widget_enabled"/);
  assert.match(read(`${app}/res/values/widget.xml`), /name="widget_enabled">false</);
  assert.match(read(`${app}/res/values-v31/widget.xml`), /name="widget_enabled">true</);
});

test('the widget is for the home screen only, on every Android, and asks for no new permission or service', () => {
  for (const file of ['xml/aegis_widget_info.xml', 'xml-v36/aegis_widget_info.xml']) {
    const info = read(`${app}/res/${file}`);
    assert.match(info, /android:widgetCategory="home_screen/, file);
    assert.match(info, /android:updatePeriodMillis="0"/, file);
    assert.match(info, /android:targetCellWidth="5"/, file);
    assert.match(info, /android:targetCellHeight="2"/, file);
  }
  assert.match(read(`${app}/res/xml-v36/aegis_widget_info.xml`), /not_keyguard/);
  assert.doesNotMatch(read(`${app}/res/xml/aegis_widget_info.xml`), /keyguard/);
  assert.doesNotMatch(manifest, /<service[^>]*NodeWidget/);
});

test('the microphone has a fallback that starts recording in the open app', () => {
  assert.match(read(`${app}/java/com/aegis/node/NodeWidgetActivities.kt`), /putExtra\("widgetVoice", true\)/);
  assert.match(read(`${app}/java/com/aegis/node/MainActivity.kt`), /aegis-widget-voice/);
  const vue = read('src/App.vue');
  assert.match(vue, /addEventListener\('aegis-widget-voice', widgetVoice\)/);
  assert.match(vue, /removeEventListener\('aegis-widget-voice', widgetVoice\)/);
  assert.match(read('../../packages/aegis-client/src/views/ChatView.vue'), /startRecording: toggleRecording/);
});
