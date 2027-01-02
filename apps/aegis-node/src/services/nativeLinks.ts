// Copyright (C) 2026-2027 Pedro Hasson Castello. All rights reserved.

import { invoke } from '@tauri-apps/api/core';
import { openUrl } from '@tauri-apps/plugin-opener';

const gmailThreadUrl = /^https:\/\/mail\.google\.com\/mail\/#all\/([A-Za-z0-9_-]{1,128})$/;

export async function openNativeLink(url: string, platform: string): Promise<void> {
  const thread = platform === 'android' ? gmailThreadUrl.exec(url)?.[1] : undefined;
  if (thread) {
    const opened = await invoke<boolean>('node_open_gmail_thread', { threadId: thread }).catch(() => false);
    if (opened === true) return;
  }
  await openUrl(url);
}
