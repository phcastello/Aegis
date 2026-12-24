// SPDX-License-Identifier: AGPL-3.0-only
// Copyright (C) 2026 Pedro Hasson Castello
// See ADDITIONAL_TERMS.md for the attribution term.

import type { MemoryMapData, MemoryMapFact, MemoryMapLink, MemoryMapNode } from '../types/memoryMap';
import { FAMILY_CAPTION, FAMILY_ORDER, foldText, kindFamily, type Family } from './memoryMapLabels';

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
  // every group the star belongs to; group is its primary one (-1 for the owner)
  groups: number[];
  // facts it really has: the server may have cut some of the ones sent
  total: number;
  totalLinks: number;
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
  family: Family | null;
  community: boolean;
  featured: boolean;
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
  generatedAt: string;
  fromServer: boolean;
}

export function monthOf(iso: string | null | undefined): number | null {
  if (!iso) return null;
  const time = Date.parse(iso);
  return Number.isNaN(time) ? null : new Date(time).getUTCFullYear() * 12 + new Date(time).getUTCMonth();
}
// The month a fact was first told: an imported history keeps its own months and does not look recent.
export const toldMonth = (fact: MemoryMapFact): number | null => monthOf(fact.firstToldAt) ?? monthOf(fact.createdAt);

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

// Communities: stars linked to each other without the owner, when at least three share one.
// Everyone else goes by the family of the kind (people, places, things and projects, events).
const MIN_COMMUNITY = 3;
function groupStars(stars: MapStar[], links: MapLink[], owner: number): Omit<MapGroup, 'index'>[] {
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
  const communities = new Map<number, number[]>();
  const families = new Map<Family, number[]>();
  stars.forEach((star, index) => {
    if (index === owner) return;
    const root = findRoot(parent, index);
    if ((sizes.get(root) ?? 0) >= MIN_COMMUNITY) communities.set(root, [...(communities.get(root) ?? []), index]);
    else { const family = kindFamily(star.kind); families.set(family, [...(families.get(family) ?? []), index]); }
  });
  const groups: Omit<MapGroup, 'index'>[] = [];
  const lead = (members: number[]) => members.reduce((best, index) => (stars[index].facts.length > stars[best].facts.length ? index : best), members[0]);
  [...communities.values()].sort((p, q) => q.length - p.length || p[0] - q[0]).forEach(members => {
    const leader = stars[lead(members)];
    groups.push({ key: `c:${leader.id}`, members, kind: null, family: null, community: true, caption: `Em torno de ${leader.name}`, featured: false });
  });
  for (const family of FAMILY_ORDER) {
    const members = families.get(family);
    if (members?.length) groups.push({ key: `f:${family}`, members, kind: null, family, community: false, caption: FAMILY_CAPTION[family], featured: false });
  }
  return groups;
}

// Groups sent by the server. Members are listed once each and never include the owner; unknown members are dropped.
function serverGroups(data: MemoryMapData, indexById: Map<string, number>, owner: number): Omit<MapGroup, 'index'>[] {
  return (data.groups ?? []).flatMap(group => {
    const members = [...new Set(group.members.map(id => indexById.get(id)).filter((index): index is number => index !== undefined && index !== owner))];
    if (!members.length) return [];
    const community = group.kind === 'theme' || group.kind === 'entity';
    return [{ key: group.key, members, kind: group.kind, family: null, community, caption: group.label, featured: group.featured }];
  });
}

// A star sits in its primary group only when that group is featured (has a caption); otherwise it sits in its family, as before,
// and the group is reached by the list, the search and the chips. star.groups keeps every group the star belongs to.
function placeOnServerGroups(data: MemoryMapData, stars: MapStar[], owner: number, indexById: Map<string, number>): { groups: Omit<MapGroup, 'index'>[]; primary: number[]; memberships: number[][] } {
  const groups = serverGroups(data, indexById, owner);
  const primaryKey = new Map(data.nodes.map(node => [node.id, node.group ?? null]));
  const drawn = new Set(groups.filter(group => group.featured).map(group => group.key));
  const primary = stars.map(() => -1);
  const memberships: number[][] = stars.map(() => []);
  groups.forEach((group, groupIndex) => {
    for (const member of group.members) {
      memberships[member].push(groupIndex);
      const key = primaryKey.get(stars[member].id);
      if (key === group.key && drawn.has(key)) primary[member] = groupIndex;
    }
  });
  const families = new Map<Family, number[]>();
  stars.forEach((star, index) => {
    if (index === owner || primary[index] >= 0) return;
    const family = kindFamily(star.kind);
    families.set(family, [...(families.get(family) ?? []), index]);
  });
  for (const family of FAMILY_ORDER) {
    const members = families.get(family);
    if (!members?.length) continue;
    const groupIndex = groups.length;
    groups.push({ key: `f:${family}`, members, kind: null, family, community: false, caption: FAMILY_CAPTION[family], featured: false });
    for (const member of members) { primary[member] = groupIndex; memberships[member].push(groupIndex); }
  }
  return { groups, primary, memberships };
}

export function buildMapModel(data: MemoryMapData): MapModel {
  const owners = data.nodes.filter(node => node.isOwner);
  const ownerId = owners[0]?.id ?? null;
  const factTextById = new Map<string, string>();
  const nodes: MemoryMapNode[] = [];
  const linked = new Set(data.links.flatMap(link => [link.from, link.to]));
  for (const node of data.nodes) {
    for (const fact of [...node.facts, ...node.mentions]) factTextById.set(fact.id, fact.text);
    // a node that only appears in a link is still a star: dropping it would drop the link too
    if (node.facts.length || node.mentions.length || node.isOwner || linked.has(node.id)) nodes.push(node);
  }
  for (const fact of data.unlinked) factTextById.set(fact.id, fact.text);
  const indexById = new Map<string, number>();
  const stars: MapStar[] = nodes.map((node, index) => {
    indexById.set(node.id, index);
    const facts = [...node.facts].sort((p, q) => (toldMonth(q) ?? 0) - (toldMonth(p) ?? 0));
    return {
      index, id: node.id, name: node.name, aliases: node.aliases, kind: node.kind,
      isOwner: node.id === ownerId, month: monthOf(node.createdAt) ?? 0,
      facts, mentions: node.mentions, group: -1, groups: [], total: node.factCount ?? facts.length, totalLinks: node.linkCount ?? 0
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
  let groups: MapGroup[];
  if (data.groups) {
    const placed = placeOnServerGroups(data, stars, owner, indexById);
    groups = placed.groups.map((group, index) => ({ ...group, index }));
    stars.forEach((star, index) => { star.group = placed.primary[index]; star.groups = placed.memberships[index]; });
  } else {
    groups = groupStars(stars, links, owner).map((group, index) => ({ ...group, index }));
    for (const group of groups) for (const member of group.members) { stars[member].group = group.index; stars[member].groups = [group.index]; }
  }
  const months = [...stars.map(s => s.month), ...links.map(l => l.month), ...stars.flatMap(s => s.facts.map(f => toldMonth(f) ?? 0))];
  const nowMonth = monthOf(data.generatedAt) ?? months[0] ?? 0;
  return {
    stars, links, groups, unlinked: data.unlinked, factTextById,
    monthMin: months.length ? Math.min(...months) : nowMonth,
    monthMax: Math.max(nowMonth, ...months), truncated: data.truncated,
    owner, indexById, generatedAt: data.generatedAt, fromServer: !!data.groups
  };
}

// Visibility at the chosen month of the timeline; the layout never depends on it.
export function starVisible(star: MapStar, month: number): boolean { return star.month <= month; }
export function linkVisible(link: MapLink, model: MapModel, month: number): boolean {
  return link.month <= month && starVisible(model.stars[link.a], month) && starVisible(model.stars[link.b], month);
}
// At the current month the server decides; a link that stopped earlier shows as ended from the month it stopped.
export function linkEnded(link: MapLink, month: number, monthMax: number): boolean {
  if (month >= monthMax) return link.ended;
  return link.validUntilMonth !== null && link.validUntilMonth <= month;
}
export function factsAt(star: MapStar, month: number): MemoryMapFact[] {
  return star.facts.filter(fact => (toldMonth(fact) ?? 0) <= month);
}

// Group names are searched too, featured first, so a group that is not drawn can still be opened.
export function searchGroups(model: MapModel, query: string, limit = 6): MapGroup[] {
  const term = foldText(query.trim());
  if (!term) return [];
  const hits = model.groups.filter(group => group.caption !== null && foldText(group.caption).includes(term));
  return hits.sort((p, q) => Number(q.featured) - Number(p.featured) || q.members.length - p.members.length || p.index - q.index).slice(0, limit);
}

// Search: name and aliases, accent and case insensitive, names starting with the term first.
export function searchStars(model: MapModel, query: string, month: number, limit = 6): MapStar[] {
  const term = foldText(query.trim());
  if (!term) return [];
  const hits = model.stars.filter(star => starVisible(star, month) && [star.name, ...star.aliases].some(name => foldText(name).includes(term)));
  const starts = (star: MapStar) => (foldText(star.name).startsWith(term) ? 0 : 1);
  return hits.sort((p, q) => starts(p) - starts(q) || factsAt(q, month).length - factsAt(p, month).length || p.index - q.index).slice(0, limit);
}
