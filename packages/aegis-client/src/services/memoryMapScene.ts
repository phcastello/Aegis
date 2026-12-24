// SPDX-License-Identifier: AGPL-3.0-only
// Copyright (C) 2026 Pedro Hasson Castello
// See ADDITIONAL_TERMS.md for the attribution term.

// The border between the data of the server and the engine of the prototype: what the engine reads, in its own words.
import type { MemoryMapEntityDetail, MemoryMapFact } from '../types/memoryMap';
import type { MapModel } from './memoryMapModel';
import { monthOf } from './memoryMapModel';
import { relationInfo, kindName, normalizeKind, type KindKey } from './memoryMapLabels';
import { TINTS } from './memoryMapShaders';

export type LookKey = KindKey | 'voce' | 'neutro';
// i: month it was first told (timeline); told: that month came from firstToldAt, l: last month told when it differs.
// h: when it happened, in words; x: when it stopped being true, in words (null while it holds).
export interface SceneFact { id: string; t: string; w: string | null; i: number; u: boolean; told: boolean; l: number | null; h: string | null; x: string | null }
export interface SceneNode {
  id: string; n: string; al: string[]; k: LookKey; kind: string | null; kindName: string | null; g: number; s: number;
  F: SceneFact[]; M: SceneFact[]; sun: boolean;
  gs: number[];    // every group of the star, as indexes of scene.all
  tf: number;      // facts it really has (the server may have sent fewer)
  tl: number;      // links it really has (0 when the server did not say)
}
// t: 'f' firm, 'i' uncertain, 'n' certainty not known. r reads from a to b.
export interface SceneLink { id: string; a: number; b: number; r: string; sentence: string | null; t: 'f' | 'i' | 'n'; s: number; e: number | null; ended: boolean }
// A group with a place on the map (stars sit in it). cap: it carries a caption and a tint of the sky.
export interface SceneGroup { key: string; caption: string; community: boolean; featured: boolean; cap: boolean; col: [number, number, number]; count: number; ref: number }
// Every group, drawn or not: for the list, the search and the chips. g is its place on the map, -1 when its stars sit elsewhere.
export interface SceneGroupRef { key: string; caption: string; kind: string; family: boolean; featured: boolean; members: number[]; g: number }
export interface Scene {
  nodes: SceneNode[]; links: SceneLink[]; groups: SceneGroup[]; all: SceneGroupRef[]; serverGroups: boolean; dust: SceneFact[];
  base: number; maxM: number; sun: number; truncated: boolean;
}

const COMMUNITY_COLOURS: Array<[number, number, number]> = [[.45, .72, 1], [1, .45, .62], [.35, .9, .7], [.72, .62, 1], [1, .74, .4], [.45, .55, .95]];
const FAMILY_COLOURS: Record<string, [number, number, number]> = { people: [.72, .62, 1], places: [1, .74, .4], things: [.45, .72, 1], events: [1, .45, .62] };

const MESES = ['jan', 'fev', 'mar', 'abr', 'mai', 'jun', 'jul', 'ago', 'set', 'out', 'nov', 'dez'];
// "mar 2026", "2026" or "5 mar 2026", by how precisely the server knows the date.
export function dateWords(iso: string | null | undefined, precision?: string | null): string | null {
  if (!iso) return null;
  const time = Date.parse(iso);
  if (Number.isNaN(time)) return null;
  const d = new Date(time), year = d.getUTCFullYear(), month = MESES[d.getUTCMonth()];
  // the server says Exact (the day is known), Approximate or Unknown (the month is the safe reading); year and day are accepted too
  const p = (precision ?? '').toLowerCase();
  if (p.startsWith('year') || p.startsWith('ano')) return String(year);
  if (p.startsWith('exact') || p.startsWith('day') || p.startsWith('dia')) return `${d.getUTCDate()} ${month} ${year}`;
  return p.startsWith('approx') ? `${month} ${year} (aproximado)` : `${month} ${year}`;
}

// The three times of a fact, told apart: when (the server's phrase, else timeText or validFrom, never "Aconteceu" for a plan), when it was told, when it stopped being true.
export function factDates(fact: MemoryMapFact, generatedAt: string): { h: string | null; x: string | null } {
  const from = dateWords(fact.validFrom, fact.timePrecision);
  const text = fact.timeText?.trim();
  const h = fact.when?.trim() || (text ? `Quando: ${text}` : from ? `Quando: desde ${from}` : null);
  const until = fact.validUntil ? Date.parse(fact.validUntil) : NaN;
  const now = Date.parse(generatedAt);
  const over = fact.ended === true || (!Number.isNaN(until) && !Number.isNaN(now) && until <= now);
  const x = over ? (fact.validUntil ? `terminou em ${dateWords(fact.validUntil, fact.timePrecision)}` : 'já não vale') : null;
  return { h, x };
}

function sceneFact(f: MemoryMapFact, generatedAt: string, base: number, monthMax: number): SceneFact {
  const rel = (month: number | null) => Math.max(0, (month ?? monthMax) - base);
  const first = monthOf(f.firstToldAt), last = monthOf(f.createdAt);
  const { h, x } = factDates(f, generatedAt);
  return {
    id: f.id, t: f.text.replace(/\s+/g, ' ').trim(), w: f.saidBy, i: rel(first ?? last), u: f.certainty === 'tentative',
    told: first !== null, l: first !== null && last !== null && last !== first ? rel(last) : null, h, x
  };
}

// What the server cut from one star and sent when asked: its facts, what cites it, and links the sky does not draw (the sheet lists them).
export interface SceneExtra { F: SceneFact[]; M: SceneFact[]; rels: Array<{ id: string; other: string; sentence: string | null; phrase: string; ended: boolean; soft: boolean }> }
export function sceneExtra(model: MapModel, base: number, detail: MemoryMapEntityDetail, star: string): SceneExtra {
  const fact = (f: MemoryMapFact) => sceneFact(f, model.generatedAt, base, model.monthMax);
  const texts = new Map(model.factTextById);
  for (const f of [...detail.facts, ...detail.mentions]) texts.set(f.id, f.text);
  return {
    F: detail.facts.map(fact).sort((p, q) => p.i - q.i), M: detail.mentions.map(fact).sort((p, q) => p.i - q.i),
    rels: detail.links.map(link => ({ link, other: link.from === star ? link.to : link.from })).map(({ link, other }) => {
      const info = relationInfo(link, texts);
      return { id: link.id, other, sentence: info.sentence, phrase: info.phrase, ended: link.ended, soft: link.certainty === 'tentative' };
    })
  };
}

export function buildScene(model: MapModel): Scene {
  const base = Math.min(model.monthMin, model.monthMax - 1);
  const rel = (month: number | null) => Math.max(0, (month ?? model.monthMax) - base);
  const fact = (f: MemoryMapFact) => sceneFact(f, model.generatedAt, base, model.monthMax);
  // groups with stars sitting in them get a place on the map; the others live only in the list, the search and the chips
  const placed = new Map<number, number>();
  model.groups.forEach(group => { if (model.stars.some(star => star.group === group.index)) placed.set(group.index, placed.size); });
  const sitting = new Map<number, number>();
  for (const star of model.stars) if (star.group >= 0) sitting.set(star.group, (sitting.get(star.group) ?? 0) + 1);
  let communities = 0;
  const groups: SceneGroup[] = model.groups.filter(group => placed.has(group.index)).map(group => ({
    key: group.key, caption: group.caption ?? '', community: group.community, featured: group.featured,
    cap: model.fromServer ? group.featured || group.family !== null : false,
    count: sitting.get(group.index) ?? 0, ref: group.index,
    col: group.family ? FAMILY_COLOURS[group.family] : COMMUNITY_COLOURS[communities++ % COMMUNITY_COLOURS.length]
  }));
  // without server groups the biggest constellations carry the captions, as before
  if (!model.fromServer) groups.map((group, i) => ({ i, c: group.count })).sort((p, q) => q.c - p.c || p.i - q.i).slice(0, TINTS).forEach(e => { groups[e.i].cap = true; });
  const all: SceneGroupRef[] = model.groups.map(group => ({
    key: group.key, caption: group.caption ?? '', kind: group.kind ?? (group.family ? 'family' : 'community'), family: group.family !== null,
    featured: group.featured, members: group.members, g: placed.get(group.index) ?? -1
  }));
  const nodes: SceneNode[] = model.stars.map(star => {
    const F = star.facts.map(fact).sort((p, q) => p.i - q.i);
    const key = normalizeKind(star.kind);
    return {
      id: star.id, n: star.name, al: star.aliases, k: star.isOwner ? 'voce' : key ?? 'neutro', kind: star.kind, kindName: star.isOwner ? 'Pessoa' : kindName(star.kind),
      g: placed.get(star.group) ?? -1, s: Math.min(rel(star.month), F.length ? F[0].i : 1e9), F, M: star.mentions.map(fact).sort((p, q) => p.i - q.i), sun: star.isOwner,
      gs: star.groups, tf: Math.max(star.total, F.length), tl: star.totalLinks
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
  return { nodes, links, groups, all, serverGroups: model.fromServer, dust: model.unlinked.map(fact), base, maxM: model.monthMax - base, sun: model.owner, truncated: model.truncated };
}
