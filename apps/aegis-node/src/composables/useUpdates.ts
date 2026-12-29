// Copyright (C) 2026-2027 Pedro Hasson Castello. All rights reserved.

import { computed, ref, shallowRef } from 'vue';
import type { AvailableUpdate, InstallStatus } from '../services/updates.js';
import { updateFailure, type UpdatePhase } from '../services/updateDiagnostics.js';

export const CHECK_INTERVAL = 30 * 60 * 1000;
const FAILED_CHECK_INTERVAL = 60 * 1000;

export function useUpdates(check: () => Promise<AvailableUpdate | null>, pollMs = 2000, readStatus?: () => Promise<InstallStatus>) {
  const update = shallowRef<AvailableUpdate | null>(null);
  const state = ref<'idle' | 'checking' | 'available' | 'installing' | 'opened' | 'ready' | 'permissionRequired' | 'restarting' | 'stalled' | 'error'>('idle');
  const error = ref<string | null>(null);
  const progress = ref<number | null>(null);
  const checkedMessage = ref<string | null>(null);
  const diagnostic = ref<{ code: string; phase: UpdatePhase } | null>(null);
  const checkedAt = ref<number | null>(null);
  const step = ref<InstallStatus['status'] | null>(null);
  const lastAttempt = ref<InstallStatus | null>(null);
  const preparedVersion = ref<string | null>(null);
  const readyToInstall = computed(() => preparedVersion.value !== null && preparedVersion.value === update.value?.version);
  let nextAutomaticCheck = 0;
  let dismissedVersion: string | null = null;
  const busy = computed(() => ['checking', 'installing', 'restarting'].includes(state.value));
  const visible = computed(() => ['available', 'installing', 'opened', 'ready', 'permissionRequired', 'restarting', 'stalled', 'error'].includes(state.value));
  let timer: ReturnType<typeof setInterval> | null = null;
  function stopPolling(): void { if (timer) { clearInterval(timer); timer = null; } }
  // Android answers the installer on its own schedule, so the page asks until it has a final word.
  function poll(): void {
    const current = update.value;
    if (!current?.status || timer) return;
    timer = setInterval(async () => {
      try {
        const s = await current.status!();
        step.value = s.status; lastAttempt.value = s;
        if (state.value !== 'opened') return;
        if (s.status === 'failed' || s.status === 'cancelled' || s.status === 'no_answer') {
          const failure = updateFailure(s.code, 'installer_launch'); diagnostic.value = failure; error.value = failure.message;
          state.value = s.status === 'no_answer' ? 'stalled' : 'error'; stopPolling();
        } else if (s.status === 'success') stopPolling();
      } catch { /* The next question may get an answer. */ }
    }, pollMs);
  }
  async function restartApp(): Promise<void> {
    stopPolling();
    try { await update.value?.restart?.(); } catch (cause) { const failure = updateFailure(cause, 'installer_launch'); diagnostic.value = failure; error.value = failure.message; state.value = 'error'; }
  }
  async function start(manual = false): Promise<void> {
    if (busy.value || (!manual && (Date.now() < nextAutomaticCheck || ['opened', 'ready', 'permissionRequired', 'stalled'].includes(state.value)))) return;
    nextAutomaticCheck = Date.now() + CHECK_INTERVAL;
    state.value = 'checking';
    error.value = null; checkedMessage.value = null; diagnostic.value = null;
    try {
      const next = await check();
      const previous = update.value;
      if (previous && next?.version === previous.version) {
        try { if (next !== previous) await next.dispose?.(); } catch { /* Keep the existing usable handle. */ }
      } else {
        update.value = next; preparedVersion.value = null;
        try { await previous?.dispose?.(); } catch { /* Disposal cannot hide a successfully discovered version. */ }
      }
      state.value = update.value && (manual || update.value.version !== dismissedVersion) ? readyToInstall.value ? 'ready' : 'available' : 'idle';
      checkedMessage.value = update.value
        ? `${update.value.distributionKind === 'rollback' ? 'Atualização de recuperação' : 'Versão recomendada'} ${update.value.version} disponível.`
        : 'Você está usando a versão mais recente disponível para este Node.';
    } catch (cause) {
      state.value = update.value && (manual || update.value.version !== dismissedVersion) ? readyToInstall.value ? 'ready' : 'available' : 'idle';
      nextAutomaticCheck = Date.now() + FAILED_CHECK_INTERVAL;
      const failure = updateFailure(cause, 'discovery'); diagnostic.value = failure; checkedMessage.value = failure.message;
    } finally {
      try { lastAttempt.value = (await (update.value?.status ?? readStatus)?.()) ?? lastAttempt.value; } catch { /* Diagnostics never block a check. */ }
      checkedAt.value = Date.now();
    } // Errors remain visible in Updates without interrupting chat.
  }
  function dismiss(): void { if (!busy.value) { stopPolling(); dismissedVersion = update.value?.version ?? null; state.value = 'idle'; } }
  async function install(route?: 'session' | 'installer'): Promise<void> {
    if (!update.value || busy.value) return;
    state.value = 'installing'; error.value = null; progress.value = null; diagnostic.value = null; step.value = null;
    poll();
    try {
      if (update.value.prepare && !readyToInstall.value) { await update.value.prepare((received,total) => {progress.value = total ? Math.min(100,Math.round(received/total*100)) : null;}); preparedVersion.value = update.value.version; state.value = 'ready'; return; }
      const result = await update.value.install((received, total) => { progress.value = total ? Math.min(100, Math.round(received / total * 100)) : null; }, route === 'installer' ? 'installer' : 'session');
      if (result?.status !== 'installer_opened') stopPolling();
      if (result?.status === 'failed') { const failure = updateFailure(result.code, result.phase); diagnostic.value = failure; error.value = failure.message; state.value = 'error'; return; }
      if (result?.status === 'restarting') { preparedVersion.value = null; state.value = 'restarting'; return; }
      state.value = result?.status === 'permission_required' ? 'permissionRequired' : 'opened';
    } catch (cause) { stopPolling(); const failure = updateFailure(cause, readyToInstall.value ? 'installer_launch' : 'download'); state.value = 'error'; error.value = failure.message; diagnostic.value = failure; }
  }
  // The old route (the Android installer opens the verified file) is offered once the session route failed, was blocked or went silent.
  const installerOffered = computed(() => update.value?.kind === 'apk' && ['error', 'stalled'].includes(state.value) && diagnostic.value?.phase === 'installer_launch');
  const installerFirst = computed(() => installerOffered.value && (lastAttempt.value?.failures ?? 0) >= 2 && (lastAttempt.value?.target === undefined || lastAttempt.value.target === update.value?.versionCode));
  const browserUrl = computed(() => installerOffered.value ? update.value?.url ?? null : null);
  return { installerOffered, installerFirst, browserUrl, update, state, step, lastAttempt, restartApp, busy, visible, error, progress, readyToInstall, checkedMessage, diagnostic, checkedAt, start, dismiss, install };
}
