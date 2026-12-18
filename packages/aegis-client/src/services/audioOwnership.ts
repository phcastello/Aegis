// SPDX-License-Identifier: AGPL-3.0-only
// Copyright (C) 2026 Pedro Hasson Castello
// See ADDITIONAL_TERMS.md for the attribution term.

import { clientEnvironment } from './clientEnvironment';

/** The returned lease is idempotent, including late callbacks after cancellation. */
export async function acquireAudio(kind: 'capture' | 'playback'): Promise<() => Promise<void>> {
  const release = await clientEnvironment().acquireAudio?.(kind);
  let released = false;
  return async () => {
    if (released) return;
    released = true;
    await release?.();
  };
}
