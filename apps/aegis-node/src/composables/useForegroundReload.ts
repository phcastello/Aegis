// SPDX-License-Identifier: AGPL-3.0-only
// Copyright (C) 2026 Pedro Hasson Castello
// See ADDITIONAL_TERMS.md for the attribution term.

import { getCurrentScope, onScopeDispose } from 'vue';

// Calls reload when the owner comes back to the app, without any timer.
// The caller guards open editors and in-flight work; this only throttles repeats.
export function useForegroundReload(reload: () => void): () => void {
  let last = 0;
  const run = () => {
    const now = Date.now();
    if (now - last < 1000) return;
    last = now;
    reload();
  };
  const onVisible = () => { if (document.visibilityState === 'visible') run(); };
  const onFocus = () => run();
  document.addEventListener('visibilitychange', onVisible);
  window.addEventListener('focus', onFocus);
  window.addEventListener('aegis-app-visibility', onVisible);
  const stop = () => {
    document.removeEventListener('visibilitychange', onVisible);
    window.removeEventListener('focus', onFocus);
    window.removeEventListener('aegis-app-visibility', onVisible);
  };
  if (getCurrentScope()) onScopeDispose(stop);
  return stop;
}
