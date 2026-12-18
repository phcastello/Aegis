// SPDX-License-Identifier: AGPL-3.0-only
// Copyright (C) 2026 Pedro Hasson Castello
// See ADDITIONAL_TERMS.md for the attribution term.

import { invoke } from '@tauri-apps/api/core';

export type Platform = 'android' | 'windows' | 'linux' | 'unsupported';
export type BackendStatus = 'connected' | 'unavailable';

export interface RuntimeInfo {
  platform: Platform;
  backendUrl: string | null;
  version: string;
  versionCode?: number;
  sourceCommit?: string | null;
  sourceVersion?: string | null;
  processSessionId?: string;
}

export interface HealthResult {
  status: BackendStatus;
  message: string | null;
}

export interface DiagnosticServices {
  runtimeInfo(): Promise<RuntimeInfo>;
  checkBackend(): Promise<HealthResult>;
}

// The WebView cannot supply URLs, methods or headers to the native HTTP client.
export const diagnosticServices: DiagnosticServices = {
  runtimeInfo: () => invoke<RuntimeInfo>('runtime_info'),
  checkBackend: () => invoke<HealthResult>('check_backend')
};
