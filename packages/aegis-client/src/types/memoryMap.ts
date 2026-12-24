// SPDX-License-Identifier: AGPL-3.0-only
// Copyright (C) 2026 Pedro Hasson Castello
// See ADDITIONAL_TERMS.md for the attribution term.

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
  // createdAt is the last time it was told; firstToldAt the first (an imported history is not recent), ended says it stopped being true
  ended?: boolean;
  timeText?: string | null;
  timePrecision?: string | null;
  firstToldAt?: string | null;
  // mode: "actual" | "intended" | null (older server); when: the ready phrase about the time, from the server
  mode?: string | null;
  when?: string | null;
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
  // real counts when the server cut facts or links of this node; the rest is loaded on demand
  factCount?: number;
  linkCount?: number;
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
  totalFacts?: number;
  totalLinks?: number;
}

// GET /api/memory/map/entities/{id}: the facts and links of one entity that the map cut. An older server answers 404 and the map keeps what it has.
export interface MemoryMapEntityDetail { id: string; facts: MemoryMapFact[]; mentions: MemoryMapFact[]; links: MemoryMapLink[]; truncated: boolean }
// GET /api/memory/map/search?q=: entities (by name or alias) and facts (by text, with the entities they are about) that the map did not send.
export interface MemoryMapSearchResult { entities: string[]; facts: Array<{ fact: MemoryMapFact; entities: string[] }> }
