// SPDX-License-Identifier: AGPL-3.0-only
// Copyright (C) 2026 Pedro Hasson Castello
// See ADDITIONAL_TERMS.md for the attribution term.

import type { MemoryMapData, MemoryMapFact, MemoryMapLink, MemoryMapNode } from '../types/memoryMap';
import { foldText, kindName, normalizeKind } from './memoryMapLabels';

export interface MapStar {
  index: number;
  id: string;
  name: string;
  aliases: string[];
  kind: string | null;
  isOwner: boolean;
  month: number;
  facts: MemoryMapFact[];
  mentions: MemoryMapFact[];
  group: number;
}

export interface MapLink {
  index: number;
  id: string;
  from: string;
  to: string;
  a: number;
  b: number;
  label: string;
  ended: boolean;
  validUntilMonth: number | null;
  month: number;
  certainty: MemoryMapLink['certainty'];
  facts: string[];
}

export interface MapGroup {
  index: number;
  key: string;
  members: number[];
  caption: string | null;
  kind: string | null;
}

export interface MapModel {
  stars: MapStar[];
  links: MapLink[];
  groups: MapGroup[];
  unlinked: MemoryMapFact[];
  factTextById: Map<string, string>;
  monthMin: number;
  monthMax: number;
  truncated: boolean;
  owner: number;
  indexById: Map<string, number>;
}

export function monthOf(iso: string | null | undefined): number | null {
  if (!iso) return null;
  const time = Date.parse(iso);
  return Number.isNaN(time) ? null : new Date(time).getUTCFullYear() * 12 + new Date(time).getUTCMonth();
}

function findRoot(parent: number[], value: number): number {
  let root = value;
  while (parent[root] !== root) root = parent[root];
  for (let node = value; parent[node] !== root; ) {
    const next = parent[node];
    parent[node] = root;
    node = next;
  }
  return root;
}

// Communities: linked memories without the owner. Memories with no such link fall back to their kind.
function groupStars(stars: MapStar[], links: MapLink[], owner: number): MapGroup[] {
  const parent = stars.map((_, index) => index);
  for (const link of links) {
    if (link.a === owner || link.b === owner) continue;
    parent[findRoot(parent, link.a)] = findRoot(parent, link.b);
  }
  const sizes = new Map<number, number>();
  stars.forEach((_, index) => {
    if (index === owner) return;
    const root = findRoot(parent, index);
    sizes.set(root, (sizes.get(root) ?? 0) + 1);
  });
  const buckets = new Map<string, number[]>();
  stars.forEach((star, index) => {
    if (index === owner) return;
    const root = findRoot(parent, index);
    const community = (sizes.get(root) ?? 0) >= 2;
    const key = community ? `c:${root}` : `k:${normalizeKind(star.kind) ?? ''}`;
    buckets.set(key, [...(buckets.get(key) ?? []), index]);
  });
  const groups = [...buckets].map(([key, members]) => {
    const kinds = new Set(members.map(index => normalizeKind(stars[index].kind)));
    const single = kinds.size === 1 ? [...kinds][0] : null;
    return { key, members, kind: single, caption: single ? kindName(single, true) : null };
  });
  groups.sort((p, q) => q.members.length - p.members.length || p.key.localeCompare(q.key));
  return groups.map((group, index) => ({ ...group, index }));
}

export function buildMapModel(data: MemoryMapData): MapModel {
  const owners = data.nodes.filter(node => node.isOwner);
  const ownerId = owners[0]?.id ?? null;
  const factTextById = new Map<string, string>();
  const nodes: MemoryMapNode[] = [];
  for (const node of data.nodes) {
    for (const fact of [...node.facts, ...node.mentions]) factTextById.set(fact.id, fact.text);
    if (node.facts.length || node.mentions.length || node.isOwner) nodes.push(node);
  }
  for (const fact of data.unlinked) factTextById.set(fact.id, fact.text);
  const indexById = new Map<string, number>();
  const stars: MapStar[] = nodes.map((node, index) => {
    indexById.set(node.id, index);
    const facts = [...node.facts].sort((p, q) => (monthOf(q.createdAt) ?? 0) - (monthOf(p.createdAt) ?? 0));
    return {
      index, id: node.id, name: node.name, aliases: node.aliases, kind: node.kind,
      isOwner: node.id === ownerId, month: monthOf(node.createdAt) ?? 0,
      facts, mentions: node.mentions, group: -1
    };
  });
  const owner = ownerId ? indexById.get(ownerId) ?? -1 : -1;
  const links: MapLink[] = [];
  for (const link of data.links) {
    const a = indexById.get(link.from), b = indexById.get(link.to);
    if (a === undefined || b === undefined || a === b) continue;
    links.push({
      index: links.length, id: link.id, from: link.from, to: link.to, a, b, label: link.label, ended: link.ended,
      validUntilMonth: monthOf(link.validUntil), month: monthOf(link.createdAt) ?? 0,
      certainty: link.certainty, facts: link.facts
    });
  }
  const groups = groupStars(stars, links, owner);
  for (const group of groups) for (const member of group.members) stars[member].group = group.index;
  const months = [...stars.map(s => s.month), ...links.map(l => l.month), ...stars.flatMap(s => s.facts.map(f => monthOf(f.createdAt) ?? 0))];
  const nowMonth = monthOf(data.generatedAt) ?? months[0] ?? 0;
  return {
    stars, links, groups, unlinked: data.unlinked, factTextById,
    monthMin: months.length ? Math.min(...months) : nowMonth,
    monthMax: Math.max(nowMonth, ...months), truncated: data.truncated,
    owner, indexById
  };
}

// Visibility at the chosen month of the timeline; the layout never depends on it.
export function starVisible(star: MapStar, month: number): boolean { return star.month <= month; }
export function linkVisible(link: MapLink, model: MapModel, month: number): boolean {
  return link.month <= month && starVisible(model.stars[link.a], month) && starVisible(model.stars[link.b], month);
}
export function linkEnded(link: MapLink, month: number, monthMax: number): boolean {
  if (link.validUntilMonth !== null) return link.validUntilMonth <= month;
  return link.ended && month >= monthMax;
}
export function factsAt(star: MapStar, month: number): MemoryMapFact[] {
  return star.facts.filter(fact => (monthOf(fact.createdAt) ?? 0) <= month);
}

// Search: name and aliases, accent and case insensitive, names starting with the term first.
export function searchStars(model: MapModel, query: string, month: number, limit = 6): MapStar[] {
  const term = foldText(query.trim());
  if (!term) return [];
  const hits = model.stars.filter(star => starVisible(star, month) && [star.name, ...star.aliases].some(name => foldText(name).includes(term)));
  const starts = (star: MapStar) => (foldText(star.name).startsWith(term) ? 0 : 1);
  return hits.sort((p, q) => starts(p) - starts(q) || factsAt(q, month).length - factsAt(p, month).length || p.index - q.index).slice(0, limit);
}
