// Copyright (C) 2026-2027 Pedro Hasson Castello. All rights reserved.

import { Channel, invoke, Resource } from '@tauri-apps/api/core';
import { validateWindowsUpdate, type DistributionDetails } from './updateMetadata.js';
import type { RuntimeInfo } from './runtime.js';
import type { UpdatePhase } from './updateDiagnostics.js';

type InstallResult = { status: 'permission_required' | 'installer_opened' | 'restarting'; route?: 'session' | 'installer' } | { status: 'failed'; phase: UpdatePhase; code: string };
/** What Android last said about the running update; only Android installs report it. */
export type InstallStatus = { status: 'idle' | 'downloading' | 'verifying' | 'installing' | 'waiting_user' | 'success' | 'failed' | 'cancelled' | 'no_answer' | 'handed_off' | 'not_finished'; code: string; android?: number; target?: number; route?: 'session' | 'installer'; failures?: number; returns?: number[]; startedAt: number; committedAt: number; pendingAt: number; confirmedAt: number; endedAt: number; trace?: [number, string, string][] };
type UpdateDetails = Pick<DistributionDetails, 'version'> & Partial<Omit<DistributionDetails, 'version'>> & { url?: string };
type DesktopUpdateKind = 'installer' | 'rpm';

export interface AvailableUpdate extends UpdateDetails {
  kind: DesktopUpdateKind | 'apk';
  prepare?(onProgress: (received: number, total?: number) => void): Promise<void>;
  dispose?(): Promise<void>;
  status?(): Promise<InstallStatus>;
  restart?(): Promise<void>;
  install(onProgress: (received: number, total?: number) => void, route?: 'session' | 'installer'): Promise<void | InstallResult>;
}

function desktopUpdate(details: UpdateDetails, resource: Resource, kind: DesktopUpdateKind): AvailableUpdate {
  const prepareCommand = kind === 'rpm' ? 'prepare_linux_update' : 'prepare_windows_update';
  const installCommand = kind === 'rpm' ? 'install_linux_update' : 'install_windows_update';
  let verifiedBytes: Resource | null = null;
  return {
    ...details, kind,
    async dispose() {
      try { await verifiedBytes?.close(); }
      finally { verifiedBytes = null; await resource.close(); }
    },
    async prepare(onProgress) {
      if (verifiedBytes) return;
      const progress = new Channel<{ received: number; total?: number | null }>();
      progress.onmessage = event => onProgress(event.received, event.total ?? undefined);
      const bytesRid = await invoke<number>(prepareCommand, { updateRid: resource.rid, onProgress: progress });
      // Only native signature and SHA-256 verification can produce this handle.
      verifiedBytes = new Resource(bytesRid);
    },
    async install() {
      if (!verifiedBytes) throw new Error('update_archive_invalid');
      await invoke<void>(installCommand, { updateRid: resource.rid, bytesRid: verifiedBytes.rid });
      verifiedBytes = null;
      if (kind === 'rpm') return { status: 'restarting' };
    }
  };
}

/** The last attempt, readable even when no update is available. */
export const androidInstallStatus = () => invoke<InstallStatus>('android_update_control', { action: 'status' });

export async function checkUpdate(runtime: RuntimeInfo): Promise<AvailableUpdate | null> {
  const platform = runtime.platform;
  if (platform === 'windows') {
    const { check } = await import('@tauri-apps/plugin-updater');
    const update = await check({ timeout: 10000 });
    if (!update) return null;
    let details: DistributionDetails;
    try {
      details = validateWindowsUpdate(update.rawJson, update.version, runtime);
    } catch (error) {
      await update.close();
      throw error;
    }
    return desktopUpdate(details, update, 'installer');
  }
  if (platform === 'android') {
    const update = await invoke<Omit<DistributionDetails, 'distributionKind'> & { url: string; kind: 'normal' | 'rollback' } | null>('check_android_update');
    if (!update) return null;
    return { ...update, distributionKind: update.kind, kind: 'apk',
      status: () => invoke<InstallStatus>('android_update_control', { action: 'status' }),
      restart: async () => { await invoke('android_update_control', { action: 'restart' }); },
      install: (_progress, route) => invoke<InstallResult>('install_android_update', { version: update.version, route }) };
  }
  if (platform === 'linux') {
    const result = await invoke<(Pick<DistributionDetails, 'version' | 'sourceCommit' | 'publishedAt'> & { updateRid: number }) | null>('check_linux_update');
    if (!result) return null;
    const { updateRid, ...details } = result;
    return desktopUpdate({ ...details, distributionKind: 'normal' }, new Resource(updateRid), 'rpm');
  }
  return null;
}
