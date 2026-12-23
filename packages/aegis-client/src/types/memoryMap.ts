// Copyright (C) 2026-2027 Pedro Hasson Castello. All rights reserved.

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
