// SPDX-License-Identifier: AGPL-3.0-only
// Copyright (C) 2026 Pedro Hasson Castello
// See ADDITIONAL_TERMS.md for the attribution term.

// Shapes the engine of the approved prototype keeps for every star and thread. Field names are the prototype's.
import type { LookKey, SceneFact } from './memoryMapScene';

export type Rgb = number[];
export interface Star {
  ix: number; id: string; n: string; al: string[]; k: LookKey; kindName: string | null; g: number; s: number; F: SceneFact[]; M: SceneFact[]; hid: boolean; gs: number[]; tf: number; tl: number;
  x: number; y: number; z: number; tx: number; ty: number; tz: number; dx: number; dy: number; dz: number; ph: number; zj: number;
  v: number; vT: number; a: number; aT: number; bn: number; bnT: number; fl: number; lab: number; labT: number; hv: number;
  sx: number; sy: number; sc: number; cr: number; cnt: number; rk: number; lead: boolean; lp: number; nw: number;
  rgb: Rgb; kc: string; nb: boolean; pg: boolean; fx: number; fy: number;
  ox: number; oy: number; qx: number; qy: number; px: number; py: number; pvx: number; pvy: number; ptx: number; pty: number;
  cx: number; cy: number; cvx: number; cvy: number; cvz: number; ax: number; ay: number; ovx: number; ovy: number; qvx: number; qvy: number;
  act: number; dq: boolean; hm: number; hd: number; pk: number; pkv: number; pkT: number; dm: number; fdx: number; fdy: number; tsx: number; tsy: number;
  dl: number; ig: number; lrx: number; lry: number; lok: number; pa: number; lstr: string; lfont: string; lw: number;
  LP: number[]; sun: boolean; vx: number; vy: number; tc: string; ic: string; nk: number; ln: string; sl: string; sw: number; keepIn: boolean;
}
export interface Thread {
  a: Star; b: Star; r: string; sentence: string | null; t: 'f' | 'i' | 'n'; s: number; e: number | null; ended: boolean; id: string;
  bend: number; bz: number; ph: number; v: number; vT: number; em: number; emT: number; en: number; enT: number; fl: number;
  tw: number; tn: number; tv: number; len0: number; dl: number; kind: number; col: number[]; hit: boolean;
}
