// SPDX-License-Identifier: AGPL-3.0-only
// Copyright (C) 2026 Pedro Hasson Castello
// See ADDITIONAL_TERMS.md for the attribution term.

// Client-side measures of the memory map: model, scene and layout time, and the size of the response.
// Run from packages/aegis-client: node scripts/measure-memory-map.mjs [memories] [entities]
// Invented data only. Times are medians of five runs on the machine where it runs.
import { gzipSync } from 'node:zlib';
import { loadTypeScript } from '../tests/loadTypeScript.mjs';

const model = await loadTypeScript('../src/services/memoryMapModel.ts');
const scene = await loadTypeScript('../src/services/memoryMapScene.ts');
const layout = await loadTypeScript('../src/services/memoryMapLayout.ts');
const math = await loadTypeScript('../src/services/memoryMapMath.ts');

const memories = Number(process.argv[2] ?? 10000);
const entities = Number(process.argv[3] ?? 3000);
const KINDS = ['pessoa', 'animal', 'projeto', 'lugar', 'coisa', 'evento', 'jogo'];

// Deterministic generator: entities in chains of six (communities), owner linked to a few, facts spread over entities.
function generate(withGroups) {
  let seed = 7;
  const next = () => (seed = (seed * 1103515245 + 12345) & 0x7fffffff) / 0x7fffffff;
  const id = i => `e${String(i).padStart(5, '0')}`;
  const nodes = [{ id: 'owner', name: 'Dona Exemplo', aliases: [], kind: 'pessoa', isOwner: true, createdAt: '2019-01-05T00:00:00Z', facts: [], mentions: [], group: null }];
  for (let i = 0; i < entities; i++) {
    nodes.push({ id: id(i), name: `Entidade ${i}`, aliases: [], kind: KINDS[i % KINDS.length], isOwner: false, createdAt: `20${20 + (i % 5)}-0${(i % 9) + 1}-15T00:00:00Z`, facts: [], mentions: [], group: null });
  }
  for (let f = 0; f < memories; f++) {
    const node = nodes[1 + Math.floor(next() * entities)];
    node.facts.push({ id: `f${f}`, text: `Fato ${f} sobre ${node.name}.`, createdAt: `20${20 + (f % 6)}-0${(f % 9) + 1}-10T00:00:00Z`, validFrom: null, validUntil: null, saidBy: null, certainty: f % 5 ? 'firm' : 'tentative' });
  }
  const links = [];
  for (let i = 0; i + 1 < entities; i++) {
    if (i % 6 === 5) continue;
    links.push({ id: `l${i}`, from: id(i), to: id(i + 1), label: 'friend_of', ended: false, validFrom: null, validUntil: null, createdAt: '2021-01-01T00:00:00Z', certainty: 'firm', facts: [] });
  }
  for (let i = 0; i < 20; i++) links.push({ id: `o${i}`, from: 'owner', to: id(i * 37 % entities), label: 'friend_of', ended: false, validFrom: null, validUntil: null, createdAt: '2021-01-01T00:00:00Z', certainty: 'firm', facts: [] });
  const data = { generatedAt: '2026-12-24T00:00:00Z', truncated: false, nodes, links, unlinked: [], hasOwner: true };
  if (withGroups) {
    const byChain = [];
    for (let c = 0; c * 6 + 1 < entities; c++) byChain.push(Array.from({ length: 6 }, (_, k) => id(c * 6 + k)).filter((_, k) => c * 6 + k < entities));
    data.groups = [];
    byChain.slice(0, 120).forEach((members, c) => {
      data.groups.push({ key: `t:c${c}`, kind: 'theme', entityId: null, label: `Comunidade ${c}`, featured: c < 12, members });
    });
    for (const kind of KINDS) {
      data.groups.push({ key: `t:${kind}`, kind: 'type', entityId: null, label: kind, featured: false, members: nodes.filter(n => n.kind === kind).map(n => n.id) });
    }
    nodes.forEach(node => { const hit = data.groups.find(group => group.members.includes(node.id) && group.kind === 'theme'); node.group = hit ? hit.key : null; });
  }
  return data;
}

const median = values => values.sort((p, q) => p - q)[Math.floor(values.length / 2)];
function time(fn) {
  const samples = [];
  let last;
  for (let run = 0; run < 5; run++) { const start = performance.now(); last = fn(); samples.push(performance.now() - start); }
  return { ms: median(samples), last };
}

for (const withGroups of [false, true]) {
  const data = generate(withGroups);
  const json = JSON.stringify(data);
  const gz = gzipSync(json).length;
  const heapBefore = process.memoryUsage().heapUsed;
  const built = time(() => model.buildMapModel(data));
  const heapMb = (process.memoryUsage().heapUsed - heapBefore) / 1048576;
  const sc = time(() => scene.buildScene(built.last));
  // as the engine does: with server groups only the 24 stars with most facts of each group are drawn and laid out; seeds come from ids and keys
  const nodes = sc.last.nodes, shown = new Map(), skip = nodes.map(() => false);
  if (withGroups) {
    const byGroup = new Map();
    nodes.forEach((n, i) => { if (n.g >= 0) byGroup.set(n.g, [...(byGroup.get(n.g) ?? []), i]); });
    for (const members of byGroup.values()) members.sort((p, q) => nodes[q].tf - nodes[p].tf || (nodes[p].id < nodes[q].id ? -1 : 1)).forEach((i, rank) => { skip[i] = rank >= 24; });
  }
  nodes.forEach((n, i) => { if (n.g >= 0 && !skip[i]) shown.set(n.g, (shown.get(n.g) ?? 0) + 1); });
  const lay = time(() => layout.layoutConstellations({
    count: built.last.stars.length, group: nodes.map(n => n.g), groupSize: sc.last.groups.map((_, g) => shown.get(g) ?? 0),
    edges: built.last.links.map(l => [l.a, l.b]), dust: 0, aspect: 1.6, skip,
    seed: nodes.map(n => math.hashSeed(n.id + '|' + n.g)), groupSeed: sc.last.groups.map(g => math.hashSeed(g.key))
  }));
  console.log(JSON.stringify({
    groups: withGroups ? 'server' : 'client fallback', memories, entities,
    jsonRawKB: Math.round(json.length / 1024), jsonGzipKB: Math.round(gz / 1024),
    stars: built.last.stars.length, links: built.last.links.length, groupCount: built.last.groups.length,
    featured: built.last.groups.filter(g => g.featured).length,
    buildModelMs: Math.round(built.ms), buildSceneMs: Math.round(sc.ms), layoutMs: Math.round(lay.ms), starsLaidOut: skip.filter(v => !v).length,
    heapDeltaMB: Math.round(heapMb)
  }));
}
