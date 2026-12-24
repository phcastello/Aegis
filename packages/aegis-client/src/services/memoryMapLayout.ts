// SPDX-License-Identifier: AGPL-3.0-only
// Copyright (C) 2026 Pedro Hasson Castello
// See ADDITIONAL_TERMS.md for the attribution term.

// Constellation layout of the approved prototype: groups on an ellipse around the owner's sun, dark space between them,
// stars of one group relaxed by repulsion and by their own links. Slots beyond eight go on outer rings.
import { rng } from './memoryMapMath';

export interface LayoutInput {
  count: number;                       // stars
  group: number[];                     // per star: group index, -1 for the sun
  groupSize: number[];                 // stars per group
  edges: Array<[number, number]>;      // links between stars (any)
  dust: number;                        // unlinked facts: a faint cloud in a slot of its own
  aspect: number;                      // width / height
  seed?: number[];                     // per star: seed from its id and group key; without it the array position seeds (old behaviour)
  groupSeed?: number[];                // per group: seed from its key, for the order and depth of the slots
  skip?: boolean[];                    // per star: not drawn (beyond the first 24 of a group until it is expanded); it takes no room
}
export interface Slot { cx: number; cy: number; r: number; z: number }
export interface LayoutResult { x: Float64Array; y: Float64Array; z: Float64Array; slots: Slot[]; dust: Slot | null; dustPoints: Float32Array; bounds: { x0: number; y0: number; x1: number; y1: number } }

const SLOT_Z = [50, -60, 70, -40, 55, -70];
const DEPTH = 1.0;

export function layoutConstellations(input: LayoutInput): LayoutResult {
  const { count, group, groupSize, edges, dust, aspect: asp, seed, groupSeed, skip } = input;
  const R = rng(5);
  const slots: Slot[] = groupSize.map(c => ({ r: (asp < 1 ? 38 : 27) * Math.sqrt(Math.max(c, 3)) + 18, cx: 0, cy: 0, z: 0 }));
  const dustSlot: Slot | null = dust > 0 ? { r: 15 * Math.sqrt(Math.max(dust, 6)) + 34, cx: 0, cy: 0, z: 0 } : null;
  const all = dustSlot ? [...slots, dustSlot] : slots;
  const radii = all.map(s => s.r).sort((p, q) => q - p), maxr = ((radii[0] ?? 0) + (radii[1] ?? radii[0] ?? 0)) / 2; // two big neighbours set the ring; one big group among small ones must not push them away
  const R0b = maxr * (asp < 1 ? 1.5 : 1.72) + 40;
  // tall screens: stretch the ring upwards and downwards (the width is what limits the zoom)
  const rx0 = asp < 1 ? R0b * .8 : R0b * Math.pow(asp, .85), ry0 = asp < 1 ? R0b / Math.pow(asp, 1.1) : R0b;
  if (all.length <= 8) {
    let placed = 0, ring = 1;
    while (placed < all.length) {
      const here = Math.min(all.length - placed, 8 * ring), off = ring % 2 ? 0 : Math.PI / here;
      for (let i = 0; i < here; i++) {
        const s = all[placed + i], a = -Math.PI / 2 + off + i * 2 * Math.PI / here;
        s.cx = Math.cos(a) * rx0 * ring; s.cy = Math.sin(a) * ry0 * ring; s.z = SLOT_Z[(placed + i) % SLOT_Z.length] * DEPTH;
      }
      placed += here; ring++;
    }
  } else packSlots(all, asp, groupSeed);
  const x = new Float64Array(count), y = new Float64Array(count), z = new Float64Array(count);
  const vx = new Float64Array(count), vy = new Float64Array(count);
  const members: number[] = [];
  for (let i = 0; i < count; i++) {
    if (group[i] < 0 || skip?.[i]) continue;
    const SR = seed ? rng(seed[i]) : R;
    const G = slots[group[i]], a = SR() * 6.283, d = Math.sqrt(SR()) * G.r * .8;
    x[i] = G.cx + Math.cos(a) * d; y[i] = G.cy + Math.sin(a) * d; members.push(i);
  }
  const rest = (asp < 1 ? 110 : 60);
  const E = edges.filter(([a, b]) => group[a] >= 0 && group[a] === group[b] && !skip?.[a] && !skip?.[b]);
  const big = members.length > 300;
  const byGroup: number[][] = groupSize.map(() => []), pos = new Int32Array(count); for (const m of members) { pos[m] = byGroup[group[m]].length; byGroup[group[m]].push(m); }
  // a big sky relaxes for fewer rounds when its groups are big too: the work is the pairs inside each group, so it stays about the same
  const pairs = byGroup.reduce((c, g) => c + g.length * (g.length - 1) / 2, 0);
  const iterations = big ? Math.max(40, Math.min(90, Math.floor(2.5e6 / Math.max(1, pairs)))) : members.length > 150 ? 180 : 320;
  const repel = asp < 1 ? 5200 : 2600;
  for (let it = 0, al = 1; it < iterations; it++, al *= Math.pow(.988, 320 / iterations)) {
    for (let i = 0; i < members.length; i++) {
      const a = members[i];
      // big skies: only stars of the same constellation push each other (the others are far apart by construction), so pairs are taken from the lists of each group
      const pool = big ? byGroup[group[a]] : members;
      for (let j = (big ? pos[a] : i) + 1; j < pool.length; j++) {
        const b = pool[j], same = group[a] === group[b];
        const dx = x[a] - x[b], dy = y[a] - y[b], d2 = dx * dx + dy * dy + 60, d = Math.sqrt(d2), f = (same ? repel : 1800) * al / d2;
        const fx = dx / d * f, fy = dy / d * f; vx[a] += fx; vy[a] += fy; vx[b] -= fx; vy[b] -= fy;
      }
      const dx = x[a], dy = y[a], d2 = dx * dx + dy * dy + 60, d = Math.sqrt(d2), f = 2600 * al / d2; vx[a] += dx / d * f; vy[a] += dy / d * f;
    }
    for (const [a, b] of E) {
      const dx = x[b] - x[a], dy = y[b] - y[a], d = Math.sqrt(dx * dx + dy * dy) + .01, f = (d - rest * Math.max(1, slots[group[a]].r / 120)) * .02 * al;
      vx[a] += dx / d * f; vy[a] += dy / d * f; vx[b] -= dx / d * f; vy[b] -= dy / d * f;
    }
    for (const n of members) {
      const G = slots[group[n]]; vx[n] += (G.cx - x[n]) * .006; vy[n] += (G.cy - y[n]) * .006;
      vx[n] *= .62; vy[n] *= .62; x[n] += vx[n]; y[n] += vy[n];
      const ox = x[n] - G.cx, oy = y[n] - G.cy, od = Math.hypot(ox, oy), lim = G.r * 1.12;
      if (od > lim) { x[n] = G.cx + ox / od * lim; y[n] = G.cy + oy / od * lim; }
    }
  }
  const zj = rng(11);
  for (let i = 0; i < count; i++) { const j = seed ? rng(seed[i] ^ 11)() : zj(); z[i] = group[i] < 0 ? 0 : slots[group[i]].z + (j - .5) * 70; }
  // dust: two scales of clustering, so the cloud has some grain
  const dustPoints = new Float32Array(dust * 2);
  if (dustSlot) {
    const D = rng(17), knots = Array.from({ length: 5 }, () => [D() * 6.283, Math.sqrt(D()) * dustSlot.r * .55]);
    for (let i = 0; i < dust; i++) {
      const k = knots[i % knots.length], a = D() * 6.283, d = Math.sqrt(D()) * dustSlot.r * (i % 3 ? .42 : .85);
      let px = Math.cos(k[0]) * k[1] + Math.cos(a) * d, py = Math.sin(k[0]) * k[1] + Math.sin(a) * d;
      const l = Math.hypot(px, py); if (l > dustSlot.r) { px *= dustSlot.r / l; py *= dustSlot.r / l; }
      dustPoints[i * 2] = dustSlot.cx + px; dustPoints[i * 2 + 1] = dustSlot.cy + py;
    }
  }
  const bounds = { x0: 1e9, y0: 1e9, x1: -1e9, y1: -1e9 };
  for (const s of all) { bounds.x0 = Math.min(bounds.x0, s.cx - s.r); bounds.x1 = Math.max(bounds.x1, s.cx + s.r); bounds.y0 = Math.min(bounds.y0, s.cy - s.r); bounds.y1 = Math.max(bounds.y1, s.cy + s.r); }
  if (!all.length) { bounds.x0 = bounds.y0 = -60; bounds.x1 = bounds.y1 = 60; }
  bounds.x0 -= 40; bounds.y0 -= 40; bounds.x1 += 40; bounds.y1 += 40;
  return { x, y, z, slots, dust: dustSlot, dustPoints, bounds };
}

// Many groups: biggest first, each on the first free spot of a spiral around the sun (round packing with dark gaps), then the whole
// is stretched towards the screen shape so that it fills it. A ring of rings would send the outer groups far away.
function packSlots(all: Slot[], asp: number, groupSeed?: number[]) {
  const order = all.map((_, i) => i).sort((p, q) => all[q].r - all[p].r || (groupSeed ? (groupSeed[p] ?? 0) - (groupSeed[q] ?? 0) : 0) || p - q);
  const placed: Slot[] = [{ cx: 0, cy: 0, r: 70, z: 0 }]; // the sun keeps its place
  const gap = 46;
  for (const i of order) {
    const s = all[i];
    // nothing nearer than the sun's own clearance can be free, so the spiral starts there (same spot as starting at zero, much faster)
    const near = 70 + s.r + gap;
    for (let k = Math.floor(near * near / 25); k < 40000; k++) {
      const d = 5 * Math.sqrt(k), a = k * 2.399963;
      s.cx = Math.cos(a) * d; s.cy = Math.sin(a) * d;
      if (placed.every(o => { const dx = o.cx - s.cx, dy = o.cy - s.cy, need = o.r + s.r + gap; return dx * dx + dy * dy >= need * need; })) break;
    }
    s.z = SLOT_Z[(groupSeed?.[i] ?? i) % SLOT_Z.length] * DEPTH; placed.push(s);
  }
  let x0 = 1e9, x1 = -1e9, y0 = 1e9, y1 = -1e9;
  for (const s of all) { x0 = Math.min(x0, s.cx - s.r); x1 = Math.max(x1, s.cx + s.r); y0 = Math.min(y0, s.cy - s.r); y1 = Math.max(y1, s.cy + s.r); }
  const w = x1 - x0, h = y1 - y0, kx = Math.max(1, asp * h / w), ky = Math.max(1, w / (asp * h));
  for (const s of all) { s.cx *= kx; s.cy *= ky; }
}
