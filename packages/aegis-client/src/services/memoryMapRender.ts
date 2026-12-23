// SPDX-License-Identifier: AGPL-3.0-only
// Copyright (C) 2026 Pedro Hasson Castello
// See ADDITIONAL_TERMS.md for the attribution term.

// What the engine hands to a renderer each frame. Both renderers read the same arrays.
export const MAX_STARS = 1280;
export const MAX_LINKS = 3200;
export const BG_COUNT = 460;

// Per star (12 floats): x, y, half size, blur, r, g, b, intensity, core ratio, spike, ring flag, unused.
export const STAR_STRIDE = 12;
// Per link (16 floats): a.x, a.y, b.x, b.y, control.x, control.y, width, kind, r, g, b, alpha, pulse, direction, phase, length.
export const LINK_STRIDE = 16;

export interface MapFrame {
  width: number;
  height: number;
  dpr: number;
  time: number;
  reduced: boolean;
  dim: number;
  parallaxX: number;
  parallaxY: number;
  stars: Float32Array;
  starCount: number;
  links: Float32Array;
  linkCount: number;
  // Six nebula tints: x, y, radius, weight (and their colours).
  nebula: Float32Array;
  nebulaColors: Float32Array;
}

export interface Renderer {
  readonly kind: 'webgl' | 'canvas2d';
  resize(width: number, height: number, dpr: number): void;
  draw(frame: MapFrame): void;
  dispose(): void;
  onContextLost?: (() => void) | null;
  onRestore?: (() => void) | null;
}

// Background stars: a fixed field, generated from a seed so the sky is the same every time.
export function backgroundField(): Float32Array {
  let seed = 21;
  const rand = (): number => {
    seed = (seed + 0x6d2b79f5) | 0;
    let t = Math.imul(seed ^ (seed >>> 15), 1 | seed);
    t = (t + Math.imul(t ^ (t >>> 7), 61 | t)) ^ t;
    return ((t ^ (t >>> 14)) >>> 0) / 4294967296;
  };
  const out = new Float32Array(BG_COUNT * 10);
  const depth = [0.05, 0.12, 0.26];
  for (let i = 0; i < BG_COUNT; i++) {
    const layer = i < BG_COUNT * 0.55 ? 0 : i < BG_COUNT * 0.85 ? 1 : 2;
    const size = [1.1, 1.5, 2.1][layer] * (0.7 + rand() * 0.7);
    const tw = rand() < 0.22;
    const warm = rand();
    const cr = warm < 0.2 ? [1, 0.86, 0.74] : warm < 0.5 ? [0.78, 0.86, 1] : [0.92, 0.95, 1];
    out.set([rand(), rand(), depth[layer], size, cr[0], cr[1], cr[2], (0.25 + rand() * 0.55) * [0.8, 1, 1.15][layer], rand() * 6.28, tw ? 0.8 + rand() * 1.8 : 0], i * 10);
  }
  return out;
}
