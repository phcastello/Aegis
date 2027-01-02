// Copyright (C) 2026-2027 Pedro Hasson Castello. All rights reserved.

import { ref } from 'vue';
import { tripsApi } from '../services/domains.js';
import { clearTripCopy, loadTripCopy, refreshTripCopy, type TripCopy } from '../services/trips.js';

// One copy for the whole app: the Trip screen reads it, and the app refreshes it in the background (on opening, on coming back and after each reply),
// so it is on the device even when the screen is closed and the connection is gone.
const copy = ref<TripCopy | null>(null);
const failed = ref(false);
const busy = ref(false);
let running: Promise<void> | null = null;

export function useTripCopy() {
  function load(nodeId: string) { if (copy.value?.nodeId !== nodeId) copy.value = loadTripCopy(nodeId); }
  // The device is not known yet (cold start, weak signal): show what is kept, if anything.
  function preview() { if (!copy.value) copy.value = loadTripCopy(null); }
  // `after` is for a change just made (a delete): a list already on its way may predate it, so wait for it and ask again.
  async function refresh(nodeId: string, after = false): Promise<void> {
    load(nodeId);
    if (after && running) await running;
    running ??= (async () => {
      busy.value = true;
      try {
        const fresh = await refreshTripCopy(nodeId, () => tripsApi('list'));
        failed.value = fresh === null;
        if (fresh) copy.value = fresh;
      } finally { busy.value = false; running = null; }
    })();
    return running;
  }
  // Another device or no device: nothing of the trip stays on this one.
  function forget() { copy.value = null; failed.value = false; clearTripCopy(); }
  return { copy, failed, busy, load, preview, refresh, forget };
}
