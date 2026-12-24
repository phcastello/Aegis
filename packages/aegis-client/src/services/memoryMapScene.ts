// SPDX-License-Identifier: AGPL-3.0-only
// Copyright (C) 2026 Pedro Hasson Castello
// See ADDITIONAL_TERMS.md for the attribution term.

// The border between the data of the server and the engine of the prototype: what the engine reads, in its own words.
import type { MapModel } from './memoryMapModel';
import { monthOf } from './memoryMapModel';
import { relationInfo, kindName, normalizeKind, type KindKey } from './memoryMapLabels';

export type LookKey = KindKey | 'voce' | 'neutro';
export interface SceneFact { id: string; t: string; w: string | null; i: number; u: boolean }
export interface SceneNode {
  id: string; n: string; al: string[]; k: LookKey; kind: string | null; kindName: string | null; g: number; s: number;
  F: SceneFact[]; M: SceneFact[]; sun: boolean;
}
// t: 'f' firm, 'i' uncertain, 'n' certainty not known. r reads from a to b.
export interface SceneLink { id: string; a: number; b: number; r: string; sentence: string | null; t: 'f' | 'i' | 'n'; s: number; e: number | null; ended: boolean }
export interface SceneGroup { key: string; caption: string; community: boolean; featured: boolean; col: [number, number, number]; count: number }
export interface Scene {
  nodes: SceneNode[]; links: SceneLink[]; groups: SceneGroup[]; dust: SceneFact[];
  base: number; maxM: number; sun: number; truncated: boolean;
}

const COMMUNITY_COLOURS: Array<[number, number, number]> = [[.45, .72, 1], [1, .45, .62], [.35, .9, .7], [.72, .62, 1], [1, .74, .4], [.45, .55, .95]];
const FAMILY_COLOURS: Record<string, [number, number, number]> = { people: [.72, .62, 1], places: [1, .74, .4], things: [.45, .72, 1], events: [1, .45, .62] };

export function buildScene(model: MapModel): Scene {
  const base = Math.min(model.monthMin, model.monthMax - 1);
  const rel = (month: number | null) => Math.max(0, (month ?? model.monthMax) - base);
  const fact = (f: { id: string; text: string; createdAt: string; saidBy: string | null; certainty: string | null }): SceneFact =>
    ({ id: f.id, t: f.text.replace(/\s+/g, ' ').trim(), w: f.saidBy, i: rel(monthOf(f.createdAt)), u: f.certainty === 'tentative' });
  let communities = 0;
  const groups: SceneGroup[] = model.groups.map(group => ({
    key: group.key, caption: group.caption ?? '', community: group.community, featured: group.featured, count: group.members.length,
    col: group.family ? FAMILY_COLOURS[group.family] : COMMUNITY_COLOURS[communities++ % COMMUNITY_COLOURS.length]
  }));
  const nodes: SceneNode[] = model.stars.map(star => {
    const F = star.facts.map(fact).sort((p, q) => p.i - q.i);
    const key = normalizeKind(star.kind);
    return {
      id: star.id, n: star.name, al: star.aliases, k: star.isOwner ? 'voce' : key ?? 'neutro', kind: star.kind, kindName: star.isOwner ? 'Pessoa' : kindName(star.kind),
      g: star.group, s: Math.min(rel(star.month), F.length ? F[0].i : 1e9), F, M: star.mentions.map(fact).sort((p, q) => p.i - q.i), sun: star.isOwner
    };
  });
  const links: SceneLink[] = model.links.map(link => {
    const info = relationInfo(link, model.factTextById);
    return {
      id: link.id, a: link.a, b: link.b, r: info.phrase, sentence: info.sentence,
      t: link.certainty === 'tentative' ? 'i' : link.certainty === 'firm' ? 'f' : 'n', s: rel(link.month),
      e: link.validUntilMonth === null ? null : rel(link.validUntilMonth), ended: link.ended
    };
  });
  return { nodes, links, groups, dust: model.unlinked.map(fact), base, maxM: model.monthMax - base, sun: model.owner, truncated: model.truncated };
}
