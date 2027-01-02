// Copyright (C) 2026-2027 Pedro Hasson Castello. All rights reserved.
import test from 'node:test';
import assert from 'node:assert/strict';
import { loadTypeScript } from './loadTypeScript.mjs';
const { sentPreviewUrl, sharedAttachmentFile } = await loadTypeScript('../src/services/chatAttachments.ts');

test('a file shared from Android shows the native preview in the sent bubble', () => {
  const preview = 'data:image/jpeg;base64,/9j/AA==';
  const shared = sharedAttachmentFile({ handle: 'h1', fileName: 'foto.jpg', contentType: 'image/jpeg', sizeBytes: 3500000, previewUrl: preview });
  assert.equal(sentPreviewUrl(shared), preview);
});

test('a picked browser file gets a local blob preview', () => {
  const file = { kind: 'file', localId: 1, source: new Blob(['x'], { type: 'image/jpeg' }), name: 'a.jpg', size: 1, type: 'image/jpeg' };
  assert.match(sentPreviewUrl(file), /^blob:/);
});

test('the sent bubble takes its local picture from sentPreviewUrl, not only from File sources', async () => {
  const { readFileSync } = await import('node:fs');
  const view = readFileSync(new URL('../src/views/ChatView.vue', import.meta.url), 'utf8');
  assert.match(view, /localPreviewUrl = picked \? sentPreviewUrl\(picked\)/);
});
