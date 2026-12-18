// SPDX-License-Identifier: AGPL-3.0-only
// Copyright (C) 2026 Pedro Hasson Castello
// See ADDITIONAL_TERMS.md for the attribution term.

import { invoke } from '@tauri-apps/api/core';
import type { Platform } from './runtime.js';
export type NodeState = 'unpaired' | 'pairing' | 'paired' | 'disabled' | 'revoked' | 'pairingError';
export interface NodeView {
  id: string; name: string; platform: Exclude<Platform, 'unsupported'>; enabled: boolean; receiveReminders?: boolean;
  appVersion: string; protocolVersion: number; pairedAt: string;
  availability?: 'online' | 'backgroundReachable' | 'offline'; lastSeenAt?: string | null; lastHeartbeatAt?: string | null;
  capabilities?: { name: string; version: number }[]; targetPriority?: number;
  createdAt: string; updatedAt: string | null; revokedAt: string | null;
}
export interface IdentityStatus { state: NodeState; node: NodeView | null; error: string | null }
export interface PairingCode { code: string; expiresAt: string }
export interface TargetRequest { requiredCapabilities: { name: string; minimumVersion: number }[]; preferredNodeId?: string | null }
export interface TargetResult { node: { id: string; name: string } | null; code: string | null; onlineNodes: number; capabilityCompatibleNodes: number }
export interface NodeServices {
  status(): Promise<IdentityStatus>;
  pair(name: string, code: string): Promise<IdentityStatus>;
  list(): Promise<NodeView[]>;
  rename(id: string, name: string): Promise<NodeView>;
  setEnabled(id: string, enabled: boolean): Promise<NodeView>;
  resolve(request: TargetRequest): Promise<TargetResult>;
  setPriority(id: string, priority: number): Promise<NodeView>;
  revoke(id: string): Promise<NodeView>;
  createPairingCode(): Promise<PairingCode>;
  setReminders(id: string, receiveReminders: boolean): Promise<NodeView>;
  remove(id: string): Promise<void>;
}
// Credentials and recovery keys are never IPC arguments/results.
export const nodeServices: NodeServices = {
  status: () => invoke('node_status'), pair: (name, code) => invoke('node_pair', { name, code }),
  list: () => invoke('node_list'), rename: (id, name) => invoke('node_rename', { id, name }),
  setEnabled: (id, enabled) => invoke('node_set_enabled', { id, enabled }),
  resolve: (request) => invoke('node_resolve_target', { request }),
  setPriority: (id, priority) => invoke('node_set_target_priority', { id, priority }),
  setReminders: (id, receiveReminders) => invoke('node_set_reminders', { id, receiveReminders }),
  remove: id => invoke('node_remove', { id }),
  revoke: (id) => invoke('node_revoke', { id }), createPairingCode: () => invoke('node_create_pairing_code')
};

export interface TransportStatus { transportState: 'connecting' | 'online' | 'reconnecting' | 'offline'; lastError: string | null; lastDiagnostic?: { phase: string; reason: string; httpStatus: number | null; closeCode: number | null } | null; conversationChanges?: boolean }
export const transportServices = {
  status: (): Promise<TransportStatus> => invoke('node_transport_status'),
  reconnect: (): Promise<void> => invoke('node_transport_reconnect')
};

export interface ReminderActionDiagnostic { type: 'acknowledge' | 'snooze'; ageSeconds: number; attempts: number; lastAttemptAt?: string | number | null; lastResult?: string | null; state: string; retryScheduled: boolean }
export interface NotificationSettings { granted: boolean; pushConfigured: boolean; autostart: boolean; pendingActions?: number; failedActions?: number; actionDiagnostics?: ReminderActionDiagnostic[]; actionDiagnosticsAvailable?: boolean; actionSyncState?: 'idle' | 'syncing' | 'temporarily_unavailable' | 'pending' | 'permanent_failure' | 'unavailable' }
export interface NotificationResult { node: {id:string;name:string}|null; reachability: string; transport: string|null; status:string; commandId:string|null; diagnosticCode?:string }
export const notificationServices = {
 test: (id:string):Promise<NotificationResult> => invoke('node_test_notification',{id}),
 settings: ():Promise<NotificationSettings> => invoke('node_notification_settings'),
 permission: ():Promise<void> => invoke('node_request_notification_permission'),
 autostart: (enabled:boolean):Promise<void> => invoke('node_set_autostart',{enabled})
};

// Defense in depth at the diagnostic UI boundary; arbitrary Node prose is never rendered.
export const notificationDiagnosticCodes = new Set([
  'android_jni_unavailable',
  'android_jni_call_failed',
  'android_native_timeout',
  'android_payload_parse_failed',
  'android_expiry_parse_failed',
  'android_invalid_command_id',
  'android_invalid_notification_payload',
  'android_permission_denied',
  'android_permission_check_failed',
  'android_channel_missing',
  'android_pending_intent_failed',
  'android_notification_build_failed',
  'android_notification_post_failed',
  'android_dedupe_read_failed',
  'android_dedupe_persist_failed',
  'windows_identity_unavailable',
  'windows_store_failed',
  'windows_winrt_initialize_failed',
  'windows_toast_xml_failed',
  'windows_toast_build_failed',
  'windows_notifier_failed',
  'windows_permission_check_failed',
  'windows_notification_post_failed'
]);
