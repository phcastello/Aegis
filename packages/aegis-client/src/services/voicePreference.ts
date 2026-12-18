// SPDX-License-Identifier: AGPL-3.0-only
// Copyright (C) 2026 Pedro Hasson Castello
// See ADDITIONAL_TERMS.md for the attribution term.

import { ref } from 'vue';
const key = 'aegis.voice.autoSpeak';
export const autoSpeak = ref(localStorage.getItem(key) !== 'false');
export function setAutoSpeakPreference(enabled: boolean): void {
  localStorage.setItem(key, String(enabled)); autoSpeak.value = enabled;
}
window.addEventListener('storage', event => { if (event.key === key) autoSpeak.value = event.newValue !== 'false'; });
