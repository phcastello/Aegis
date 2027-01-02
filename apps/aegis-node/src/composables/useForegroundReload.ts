// Copyright (C) 2026-2027 Pedro Hasson Castello. All rights reserved.

import { getCurrentScope, onScopeDispose } from 'vue';

// Calls reload when the owner comes back to the app, without any timer.
// The caller guards open editors and in-flight work; this only throttles repeats.
// The touch that brings the app back may already be on a button. Screens disable their buttons while they reload, so the
// reload waits for that touch to become a click.
const AFTER_TAP_MS = 400;
export function useForegroundReload(reload: () => void): () => void {
  let last = 0;
  let timer: ReturnType<typeof setTimeout> | undefined;
  const run = () => {
    const now = Date.now();
    if (now - last < 1000) return;
    last = now;
    clearTimeout(timer);
    timer = setTimeout(reload, AFTER_TAP_MS);
  };
  const onVisible = () => { if (document.visibilityState === 'visible') run(); };
  const onFocus = () => run();
  document.addEventListener('visibilitychange', onVisible);
  window.addEventListener('focus', onFocus);
  window.addEventListener('aegis-app-visibility', onVisible);
  const stop = () => {
    clearTimeout(timer);
    document.removeEventListener('visibilitychange', onVisible);
    window.removeEventListener('focus', onFocus);
    window.removeEventListener('aegis-app-visibility', onVisible);
  };
  if (getCurrentScope()) onScopeDispose(stop);
  return stop;
}
