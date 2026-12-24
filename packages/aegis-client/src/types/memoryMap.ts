// Copyright (C) 2026-2027 Pedro Hasson Castello. All rights reserved.

// Contract of GET /api/memory/map. Only active memories leave the server.
export type MemoryCertainty = 'firm' | 'tentative';

// Optional fields come from a newer server; an older server omits them and the client falls back.
export interface MemoryMapFact {
  id: string;
  text: string;
  createdAt: string;
  validFrom: string | null;
  validUntil: string | null;
  saidBy: string | null;
  certainty: MemoryCertainty | null;
  ended?: boolean;
  timeText?: string | null;
  timePrecision?: string | null;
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
  // Key of the primary group (where the star sits); null when it sits in the families.
  group?: string | null;
}

// kind: 'entity' | 'theme' | 'bond' | 'type'; an unknown kind is shown like any other group.
export interface MemoryMapGroupData {
  key: string;
  kind: string;
  entityId: string | null;
  label: string;
  featured: boolean;
  members: string[];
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
  groups?: MemoryMapGroupData[];
  hasOwner?: boolean;
}
