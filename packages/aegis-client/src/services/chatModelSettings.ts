// SPDX-License-Identifier: AGPL-3.0-only
// Copyright (C) 2026 Pedro Hasson Castello
// See ADDITIONAL_TERMS.md for the attribution term.

export interface ChatModelOption { id: string; label: string }

// Mirrors GET/PUT /api/chat/model-settings. The catalog comes from the server.
export interface ChatModelSettings {
  model: string;
  reasoningEffort: string;
  saved: boolean;
  revision: string;
  models: ChatModelOption[];
  efforts: ChatModelOption[];
}

export interface ChatModelSaveResult {
  applied: boolean;
  settings: ChatModelSettings;
}

export function chatModelName(settings: ChatModelSettings): string {
  return settings.models.find(option => option.id === settings.model)?.label ?? settings.model;
}

export function chatModelEffort(settings: ChatModelSettings): string {
  return settings.efforts.find(option => option.id === settings.reasoningEffort)?.label ?? settings.reasoningEffort;
}

export function chatModelSummary(settings: ChatModelSettings): string {
  return `${chatModelName(settings)} · ${chatModelEffort(settings)}`;
}
