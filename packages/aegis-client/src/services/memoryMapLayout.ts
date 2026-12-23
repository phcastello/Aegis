// SPDX-License-Identifier: AGPL-3.0-only
// Copyright (C) 2026 Pedro Hasson Castello
// See ADDITIONAL_TERMS.md for the attribution term.

import type { MapModel } from './memoryMapModel';

export interface MapBounds { x0: number; y0: number; x1: number; y1: number }
export interface MapLayout {
  x: Float32Array;
  y: Float32Array;
  groupX: Float32Array;
  groupY: Float32Array;
  groupR: Float32Array;
  bounds: MapBounds;
  dust: { x: number; y: number; r: number } | null;
}

// Small deterministic generator: the same data always lays out the same way.
function seeded(seed: number): () => number {
  let state = seed >>> 0;
  return () => {
    state = (state + 0x6d2b79f5) >>> 0;
    let t = Math.imul(state ^ (state >>> 15), 1 | state);
    t = (t + Math.imul(t ^ (t >>> 7), 61 | t)) ^ t;
    return ((t ^ (t >>> 14)) >>> 0) / 4294967296;
  };
}

export function groupRadius(count: number): number {
  return 30 * Math.sqrt(Math.max(count, 3)) + 18;
}

// Ring for a few constellations, a golden-angle spiral for many. Both keep a gap around the owner.
export function groupCenters(radii: number[]): { x: number[]; y: number[] } {
  const n = radii.length;
  const max = radii.reduce((m, r) => Math.max(m, r), 0);
  const xs: number[] = [], ys: number[] = [];
  if (n <= 6) {
    const ring = max * 1.72 + 40;
    radii.forEach((_, i) => {
      const angle = -Math.PI / 2 + (i * 2 * Math.PI) / n;
      xs.push(Math.cos(angle) * ring); ys.push(Math.sin(angle) * ring);
    });
  } else {
    const gap = max * 2 + 40;
    radii.forEach((_, i) => {
      const angle = i * 2.39996323;
      const dist = gap * Math.sqrt(i + 1);
      xs.push(Math.cos(angle) * dist); ys.push(Math.sin(angle) * dist);
    });
  }
  return { x: xs, y: ys };
}

// Members of one constellation repel each other and pull along their links, inside a disc.
function settleGroup(model: MapModel, members: number[], cx: number, cy: number, radius: number, x: Float32Array, y: Float32Array, rand: () => number): void {
  const n = members.length;
  const local = new Map(members.map((star, i) => [star, i]));
  const vx = new Float32Array(n), vy = new Float32Array(n);
  for (const star of members) {
    const a = rand() * Math.PI * 2, d = Math.sqrt(rand()) * radius * 0.8;
    x[star] = cx + Math.cos(a) * d; y[star] = cy + Math.sin(a) * d;
  }
  const springs: number[] = [];
  for (const link of model.links) {
    const ia = local.get(link.a), ib = local.get(link.b);
    if (ia !== undefined && ib !== undefined) springs.push(ia, ib);
  }
  const px = new Float32Array(n), py = new Float32Array(n);
  members.forEach((star, i) => { px[i] = x[star]; py[i] = y[star]; });
  const iterations = Math.min(220, Math.max(40, Math.round(4e6 / (n * n + 1))));
  for (let it = 0, al = 1; it < iterations; it++, al *= 0.988) {
    for (let i = 0; i < n; i++) {
      for (let j = i + 1; j < n; j++) {
        const dx = px[i] - px[j], dy = py[i] - py[j], d2 = dx * dx + dy * dy + 60, d = Math.sqrt(d2);
        const f = (2600 * al) / d2, fx = (dx / d) * f, fy = (dy / d) * f;
        vx[i] += fx; vy[i] += fy; vx[j] -= fx; vy[j] -= fy;
      }
    }
    for (let s = 0; s < springs.length; s += 2) {
      const a = springs[s], b = springs[s + 1];
      const dx = px[b] - px[a], dy = py[b] - py[a], d = Math.sqrt(dx * dx + dy * dy) + 0.01;
      const f = (d - 60) * 0.02 * al;
      vx[a] += (dx / d) * f; vy[a] += (dy / d) * f; vx[b] -= (dx / d) * f; vy[b] -= (dy / d) * f;
    }
    for (let i = 0; i < n; i++) {
      vx[i] += (cx - px[i]) * 0.006; vy[i] += (cy - py[i]) * 0.006;
      vx[i] *= 0.62; vy[i] *= 0.62; px[i] += vx[i]; py[i] += vy[i];
      const ox = px[i] - cx, oy = py[i] - cy, od = Math.hypot(ox, oy), lim = radius * 1.12;
      if (od > lim) { px[i] = cx + (ox / od) * lim; py[i] = cy + (oy / od) * lim; }
    }
  }
  members.forEach((star, i) => { x[star] = px[i]; y[star] = py[i]; });
}

export function layoutMap(model: MapModel, seed = 5): MapLayout {
  const rand = seeded(seed);
  const count = model.stars.length;
  const x = new Float32Array(count), y = new Float32Array(count);
  const radii = model.groups.map(group => groupRadius(group.members.length));
  const centers = groupCenters(radii);
  model.groups.forEach((group, g) => settleGroup(model, group.members, centers.x[g], centers.y[g], radii[g], x, y, rand));
  if (model.owner >= 0) { x[model.owner] = 0; y[model.owner] = 0; }
  const groupX = Float32Array.from(centers.x), groupY = Float32Array.from(centers.y), groupR = Float32Array.from(radii);
  let bounds: MapBounds = { x0: -200, y0: -200, x1: 200, y1: 200 };
  if (radii.length || model.owner >= 0) {
    bounds = { x0: -40, y0: -40, x1: 40, y1: 40 };
    radii.forEach((r, g) => {
      bounds.x0 = Math.min(bounds.x0, centers.x[g] - r); bounds.x1 = Math.max(bounds.x1, centers.x[g] + r);
      bounds.y0 = Math.min(bounds.y0, centers.y[g] - r); bounds.y1 = Math.max(bounds.y1, centers.y[g] + r);
    });
  }
  let dust: MapLayout['dust'] = null;
  if (model.unlinked.length) {
    const r = Math.min(110, 46 + 4 * Math.sqrt(model.unlinked.length));
    // Bottom-left, outside the constellations; the bounds grow to hold it.
    dust = { x: bounds.x0 + r, y: bounds.y1 + r * 0.9, r };
    bounds = { x0: Math.min(bounds.x0, dust.x - r), y0: bounds.y0, x1: bounds.x1, y1: dust.y + r };
  }
  return { x, y, groupX, groupY, groupR, bounds, dust };
}
