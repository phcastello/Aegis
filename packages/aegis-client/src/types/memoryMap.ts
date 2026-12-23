// SPDX-License-Identifier: AGPL-3.0-only
// Copyright (C) 2026 Pedro Hasson Castello
// See ADDITIONAL_TERMS.md for the attribution term.

// Contract of GET /api/memory/map. Only active memories leave the server.
export type MemoryCertainty = 'firm' | 'tentative';

export interface MemoryMapFact {
  id: string;
  text: string;
  createdAt: string;
  validFrom: string | null;
  validUntil: string | null;
  saidBy: string | null;
  certainty: MemoryCertainty | null;
}

export interface MemoryMapNode {
  id: string;
  name: string;
  aliases: string[];
  kind: string | null;
  isOwner: boolean;
  createdAt: string;
  facts: MemoryMapFact[];
  mentions: MemoryMapFact[];
}

export interface MemoryMapLink {
  id: string;
  from: string;
  to: string;
  label: string;
  ended: boolean;
  validFrom: string | null;
  validUntil: string | null;
  createdAt: string;
  certainty: MemoryCertainty | null;
  facts: string[];
}

export interface MemoryMapData {
  generatedAt: string;
  truncated: boolean;
  nodes: MemoryMapNode[];
  links: MemoryMapLink[];
  unlinked: MemoryMapFact[];
}
