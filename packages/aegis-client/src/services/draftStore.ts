// Copyright (C) 2026-2027 Pedro Hasson Castello. All rights reserved.

// What the owner was typing in each conversation, kept on this device only. It never reaches the server.
const PREFIX = 'aegis.draft.';
export const DRAFT_MINIMUM = 6;
export const DRAFT_MAXIMUM = 99_999;
const keyOf = (id: string | null): string => PREFIX + (id ?? 'new');

export function loadDraft(id: string | null, storage: Storage = localStorage): string {
  try {
    const saved = JSON.parse(storage.getItem(keyOf(id)) ?? 'null') as { text?: unknown } | null;
    return typeof saved?.text === 'string' ? saved.text : '';
  } catch { return ''; }
}

export function removeDraft(id: string | null, storage: Storage = localStorage): void {
  try { storage.removeItem(keyOf(id)); } catch { /* Storage may be blocked; the draft still lives in memory. */ }
}

export function saveDraft(id: string | null, text: string, storage: Storage = localStorage): void {
  const length = text.trim().length;
  if (length < DRAFT_MINIMUM || text.length > DRAFT_MAXIMUM) return removeDraft(id, storage);
  const value = JSON.stringify({ at: Date.now(), text });
  // The device storage is small: when it is full, the oldest drafts give way to the one being typed.
  for (;;) {
    try { return storage.setItem(keyOf(id), value); }
    catch { if (!removeOldest(keyOf(id), storage)) return; }
  }
}

function removeOldest(except: string, storage: Storage): boolean {
  let oldest: { key: string; at: number } | null = null;
  for (let index = 0; index < storage.length; index++) {
    const key = storage.key(index);
    if (!key?.startsWith(PREFIX) || key === except) continue;
    let at = 0;
    try { at = Number((JSON.parse(storage.getItem(key) ?? '{}') as { at?: number }).at) || 0; } catch { /* Unreadable: goes first. */ }
    if (!oldest || at < oldest.at) oldest = { key, at };
  }
  if (!oldest) return false;
  storage.removeItem(oldest.key);
  return true;
}

/** Writes shortly after the last key, and at once when the conversation changes or the app goes away. */
export function draftSaver(delay = 300, storage: Storage = localStorage) {
  let pending: { id: string | null; text: string } | null = null;
  let timer: ReturnType<typeof setTimeout> | undefined;
  const flush = (): void => {
    clearTimeout(timer);
    if (pending) saveDraft(pending.id, pending.text, storage);
    pending = null;
  };
  return {
    flush,
    forget(id: string | null): void { if (pending?.id === id) pending = null; removeDraft(id, storage); },
    change(id: string | null, text: string): void {
      if (pending && pending.id !== id) flush();
      pending = { id, text };
      clearTimeout(timer);
      timer = setTimeout(flush, delay);
    },
  };
}
