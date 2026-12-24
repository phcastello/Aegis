// SPDX-License-Identifier: AGPL-3.0-only
// Copyright (C) 2026 Pedro Hasson Castello
// See ADDITIONAL_TERMS.md for the attribution term.

// The engine of the approved prototype (2026-12-23), moved into the client with the least change that TypeScript, Vue and real data need.
// Names, constants and formulas are the prototype's; the sections keep its order. Data comes in through the scene, DOM through the root.
import { clamp, hashSeed, rng } from './memoryMapMath';
import { KIND_LOOKS, NEUTRAL_LOOK, OWNER_LOOK } from './memoryMapLabels';
import type { Scene, SceneExtra, SceneFact, SceneGroup, SceneLink, SceneNode } from './memoryMapScene';
import type { Star, Thread, Rgb } from './memoryMapEngineTypes';
import { createGlRenderer, type FrameBuffers, type Renderer } from './memoryMapGl';
import { createFallbackRenderer } from './memoryMapCanvas';
import { layoutConstellations } from './memoryMapLayout';
import { listHtml, resultsHtml, sheetBodyHtml, sheetHeadHtml, type FactLine, type ListData, type ResultItem, type SheetData } from './memoryMapHtml';
import { TINTS } from './memoryMapShaders';

export interface EngineOptions { loadEntity?: (id: string) => Promise<SceneExtra | null>; reducedMotion?: boolean; dpr?: number; onFocus?: (id: string | null) => void; onModal?: (list: boolean) => void }
export interface MapEngine {
  readonly mode: 'webgl' | 'canvas2d';
  dispose(): void;
  back(): boolean;
  focusId(id: string): void;
  disposed(): boolean;
}

const MESES = ['jan', 'fev', 'mar', 'abr', 'mai', 'jun', 'jul', 'ago', 'set', 'out', 'nov', 'dez'];
const norm = (s: string) => s.normalize('NFD').replace(/\p{M}/gu, '').toLowerCase();
const hexRGB = (h: string): Rgb => { const n = parseInt(h.slice(1), 16); return [(n >> 16 & 255) / 255, (n >> 8 & 255) / 255, (n & 255) / 255]; };
const D0 = 900;
let hintShown = false; // the first hint is shown once while the app runs; nothing is written to storage

interface Look { nome: string; plural: string; hue: string; ic: string; rgb: Rgb; p2: Path2D }
const mkLook = (nome: string, plural: string, hue: string, ic: string): Look => ({ nome, plural, hue, ic, rgb: hexRGB(hue), p2: new Path2D(ic) });
function buildLooks(): Record<string, Look> {
  const out: Record<string, Look> = {};
  for (const [key, look] of Object.entries(KIND_LOOKS)) out[key] = mkLook(look.one, look.many, look.hue, look.icon);
  out.voce = mkLook('Pessoa', 'Pessoas', OWNER_LOOK.hue, OWNER_LOOK.icon);
  out.neutro = mkLook('Memória', 'Memórias', NEUTRAL_LOOK.hue, NEUTRAL_LOOK.icon);
  return out;
}

interface Gesture { mode: 'tap' | 'drag' | 'pan' | 'rot' | 'pinch'; down: number; sx: number; sy: number; node: Star | null; moved: number; rot: boolean; d: number; ang: number; mx: number; my: number; zv: number; t: number; back: Glide | null }
interface Glide { d: number; f: { x: number; y: number; z: number; l: number }; t: { x: number; y: number; z: number; l: number }; m: { x: number; y: number; z: number; l: number }; sw: number }
interface Pair { o: Star; l: Thread; sc: number; all: number; rel: number }
interface Item { o: Star; l: Thread; e: Pair; ang: number; ox: number; oy: number; blk: Block; bx: number; by: number; ra: boolean }
interface Block { o: Star; l: Thread | null; lines: string[]; nw: number; lh: number; font: string; big: boolean; chip: string | null; cw: number; w: number; h: number; cap?: string; capw?: number; dashed?: boolean; ended?: boolean; veil?: boolean; bx?: number; by?: number; ra?: boolean }
interface GroupCap { a: number; x: number; y: number; ok: number; nm: string; w: number; ci?: number }
interface Prev { x: number; y: number; z: number; s: number }
interface LastFocus { f: Star; items: Item[]; fb: Block; lt: number }
type Box4 = [number, number, number, number];

export function createMemoryMapEngine(root: HTMLElement, scene: Scene, options: EngineOptions = {}): MapEngine {
  let D0e = D0; // camera distance: grows with big skies, so that the slight tilt does not magnify the near edge
  /* ---------- helpers ---------- */
  const $ = <T extends HTMLElement = HTMLElement>(s: string): T => root.querySelector<T>(s) as T;
  const teardown: Array<() => void> = [];
  // Every listener goes through here, so closing the map removes all of them.
  const on = (t: EventTarget, type: string, fn: (e: any) => void, opt?: AddEventListenerOptions) => { t.addEventListener(type, fn, opt); teardown.push(() => t.removeEventListener(type, fn, opt)); };
  const timers = new Set<ReturnType<typeof setTimeout>>();
  const later = (fn: () => void, ms: number) => { const id = setTimeout(() => { timers.delete(id); fn(); }, ms); timers.add(id); return id; };
  let dead = false;
  const MAXM = Math.max(1, scene.maxM), MES0 = scene.base;
  const mLabel = (i: number) => { const a = i + MES0; return MESES[((a % 12) + 12) % 12] + ' ' + Math.floor(a / 12); };
  const RM_Q = matchMedia('(prefers-reduced-motion: reduce)');
  let RM = options.reducedMotion ?? RM_Q.matches;
  on(RM_Q, 'change', (e: MediaQueryListEvent) => { if (options.reducedMotion === undefined) { RM = e.matches; kick(); } });
  const DESK_Q = matchMedia('(min-width:760px)');
  const desk = () => DESK_Q.matches;
  const LOOK = buildLooks();

  /* ---------- build model ---------- */
  // each star draws its own phases from its id: a new star does not change the drift of the others
  const mkStar = (r: SceneNode, ix: number): Star => ((R0 = rng(hashSeed('s:' + r.id))) => ({
    ix, id: r.id, n: r.n, al: r.al, k: r.k, kindName: r.kindName, g: r.g, s: r.s, F: r.F, M: r.M, hid: false, gs: r.gs, tf: r.tf, tl: r.tl,
    x: 0, y: 0, z: 0, tx: 0, ty: 0, tz: 0, dx: 0, dy: 0, dz: 0, ph: R0() * 6.283, zj: (R0() - .5),
    v: 0, vT: 0, a: 1, aT: 1, bn: 0, bnT: 0, fl: 0, lab: 0, labT: 0, hv: 0,
    sx: 0, sy: 0, sc: 1, cr: 2, cnt: 0, rk: 99, lead: false, lp: 0, nw: 0,
    rgb: LOOK[r.k].rgb, kc: LOOK[r.k].hue, nb: false, pg: false, fx: 0, fy: 0,
    ox: 0, oy: 0, qx: 0, qy: 0, px: 0, py: 0, pvx: 0, pvy: 0, ptx: 0, pty: 0,
    cx: 0, cy: 0, cvx: 0, cvy: 0, cvz: 0, ax: 0, ay: 0, ovx: 0, ovy: 0, qvx: 0, qvy: 0, act: 0, dq: false, hm: 0, hd: 0, pk: 0, pkv: 0, pkT: 0, dm: 1, fdx: 0, fdy: 0, tsx: 0, tsy: 0, dl: 0, ig: 0,
    lrx: 0, lry: 0, lok: 0, pa: 0, lstr: '', lfont: '', lw: 0,
    LP: [R0() * 6.28, R0() * 6.28, R0() * 6.28, R0() * 6.28, R0() * 6.28, R0() * 6.28, R0(), R0()],
    sun: r.sun, vx: 0, vy: 0, tc: '', ic: '', nk: 0, ln: '', sl: '', sw: 0, keepIn: false
  }))();
  const NODES: Star[] = scene.nodes.map(mkStar);
  const BY: Record<string, Star> = {}; NODES.forEach(n => { BY[n.id] = n; });
  // without an owner there is no sun to draw: a phantom that is never visible keeps the formulas of the prototype whole
  const SUN: Star = NODES[scene.sun] ?? mkStar({ id: '', n: '', al: [], k: 'voce', kind: null, kindName: null, g: -1, s: 1e9, F: [], M: [], sun: true, gs: [], tf: 0, tl: 0 }, -1);
  SUN.sun = true;
  const pairSeen: Record<string, number> = {};
  const LINKS: Thread[] = scene.links.map((r: SceneLink, ix) => {
    const a = NODES[r.a], b = NODES[r.b];
    const key = [r.a, r.b].sort().join('|');
    const k = pairSeen[key] || 0; pairSeen[key] = k + 1;
    return {
      a, b, r: r.r, sentence: r.sentence, t: r.t, s: r.s, e: r.e, ended: r.ended, id: r.id || String(ix),
      bend: (k % 2 ? -1 : 1) * (0.1 + 0.09 * (k >> 1)) * ((hashSeed(a.id) ^ hashSeed(b.id)) & 1 ? 1 : -1), bz: ((hashSeed(a.id) % 5 + hashSeed(b.id) % 3) % 5 - 2) / 10, ph: rng(hashSeed('l:' + (r.id || ix)))(),
      v: 0, vT: 0, em: 1, emT: 1, en: 0, enT: 0, fl: 0, tw: 0, tn: 0, tv: 0, len0: 0, dl: 0,
      kind: r.t === 'i' ? 1 : 0, col: [0, 0, 0], hit: false
    };
  });
  LINKS.forEach(l => { for (let i = 0; i < 3; i++) l.col[i] = l.a.rgb[i] * .5 + l.b.rgb[i] * .5; for (let i = 0; i < 3; i++) l.col[i] = l.col[i] * .62 + [.78, .86, 1][i] * .38; });
  const MAXN = NODES.length, MAXL = LINKS.length;
  const isEnded = (l: Thread, m: number) => m >= MAXM ? l.ended : (l.e !== null && m >= l.e);
  const GROUPS: SceneGroup[] = scene.groups;
  const GN = GROUPS.length;
  // Stars of a group, the ones with most facts first (then by id): only the first SHOWN are drawn until the group is expanded.
  const SHOWN = scene.serverGroups ? 24 : Infinity;   // without server groups every star is drawn, as before
  const GROUPN: Star[][] = GROUPS.map(() => []); NODES.forEach(n => { if (n.g >= 0) GROUPN[n.g].push(n); });
  for (const arr of GROUPN) arr.sort((p, q) => q.tf - p.tf || (p.id < q.id ? -1 : 1));
  const EXPANDED = new Set<number>();
  const HIDN = new Int32Array(GN);   // stars of the group that are not drawn and already exist at the chosen month
  GROUPN.forEach(arr => arr.forEach((n, i) => { n.hid = i >= SHOWN; }));
  const GROUP = (g: number) => (g >= 0 && GROUPS[g] ? GROUPS[g].caption : '');
  const FAMILY = (g: number) => (g >= 0 && GROUPS[g] && !GROUPS[g].community ? GROUPS[g].caption : '');
  const GCOL: number[][] = GROUPS.map(g => g.col);
  const GKEY = new Map(scene.all.map((r, i) => [r.key, i]));
  // captions and sky tints: the groups with a caption, featured first, then the biggest; the sky has TINTS tints and the dust one more when there is room
  const CAPG = GROUPS.map((g, i) => ({ i, c: g.count, f: g.featured })).filter((_, i) => GROUPS[i].cap).sort((p, q) => Number(q.f) - Number(p.f) || q.c - p.c || p.i - q.i).map(e => e.i);
  const TG = CAPG.slice(0, TINTS);
  const DUSTN = scene.dust.length;
  const NTINT = Math.min(TINTS, TG.length + (DUSTN ? 1 : 0));
  const DUST_COL = [.55, .66, .88];

  /* ---------- constellation layout: groups on an ellipse around the sun, dark space between ---------- */
  interface Slot { cx: number; cy: number; r: number; c: number }
  const GINFO: Slot[] = GROUPS.map(g => ({ cx: 0, cy: 0, r: 0, c: g.count }));
  const drawnCount = (g: number) => GROUPN[g].reduce((c, n) => c + (n.hid ? 0 : 1), 0);
  const GZ: number[] = GROUPS.map(() => 0);
  let DUSTI: Slot = { cx: 0, cy: 0, r: 0, c: DUSTN };
  const DUSTX = new Float32Array(DUSTN), DUSTY = new Float32Array(DUSTN), DUSTV = new Float32Array(DUSTN), DUSTVT = new Float32Array(DUSTN);
  const DUSTM = scene.dust.map(f => f.i);
  let layoutAsp = 0;
  let BND = { x0: -500, y0: -500, x1: 500, y1: 500 };
  let layoutMs = 0;
  function buildLayout(asp: number, keepOffsets = false) {
    const started = performance.now();
    layoutAsp = asp; if (!keepOffsets) resetOffsets();
    const edges: Array<[number, number]> = LINKS.map(l => [l.a.ix, l.b.ix]);
    GROUPS.forEach((_, g) => { GINFO[g].c = drawnCount(g); });
    const res = layoutConstellations({
      count: MAXN, group: NODES.map(n => n.g), groupSize: GINFO.map(g => g.c), edges, dust: DUSTN, aspect: asp,
      seed: NODES.map(n => hashSeed(n.id + '|' + (n.g >= 0 ? GROUPS[n.g].key : ''))), groupSeed: GROUPS.map(g => hashSeed(g.key)), skip: NODES.map(n => n.hid)
    });
    D0e = D0 * Math.max(1, Math.max(res.bounds.x1 - res.bounds.x0, res.bounds.y1 - res.bounds.y0) / 2 / 1000);
    NODES.forEach((n, i) => { n.x = res.x[i]; n.y = res.y[i]; n.z = res.z[i]; n.vx = n.vy = 0; });
    SUN.x = SUN.y = SUN.z = 0;
    res.slots.forEach((s, g) => { GINFO[g].cx = s.cx; GINFO[g].cy = s.cy; GINFO[g].r = s.r; GZ[g] = s.z; });
    if (res.dust) DUSTI = { cx: res.dust.cx, cy: res.dust.cy, r: res.dust.r, c: DUSTN };
    for (let i = 0; i < DUSTN; i++) { DUSTX[i] = res.dustPoints[i * 2]; DUSTY[i] = res.dustPoints[i * 2 + 1]; }
    BND = res.bounds;
    layoutMs = performance.now() - started;
  }

  /* ---------- time model ---------- */
  let M = MAXM, focusN: Star | null = null, sheetOpen = false, tlOpen = false, hover: Star | null = null, initTime = true;
  const countF = (n: Star, m: number) => { let c = 0; for (const f of n.F) if (f.i <= m) c++; return c; };
  let RANKED: Star[] = NODES.slice();
  function applyTime() {
    // Brightness is relative to the star with most facts, so a long history does not turn every group into one white spot.
    const glowFull = Math.log(1 + NODES.reduce((most, n) => n === SUN ? most : Math.max(most, countF(n, M)), 14));
    for (const n of NODES) {
      const vt = n.s <= M && !n.hid ? 1 : 0;
      if (!initTime && vt && !n.vT) n.fl = 1;            // ignites when it appears
      n.vT = vt; n.cnt = countF(n, M);
      n.bnT = vt ? Math.log(1 + n.cnt) / glowFull : 0;
    }
    for (const l of LINKS) {
      const vt = (l.s <= M && l.a.vT && l.b.vT) ? 1 : 0, en = isEnded(l, M) ? 1 : 0;
      if (!initTime && ((vt && !l.vT) || (en !== l.enT && vt))) l.fl = 1;   // thread appears or breaks: a quick spark
      l.vT = vt; l.enT = en;
    }
    for (let i = 0; i < DUSTN; i++) { const vt = DUSTM[i] <= M ? 1 : 0; if (!initTime && vt && !DUSTVT[i]) DUSTV[i] = -.4; DUSTVT[i] = vt; }
    RANKED = NODES.filter(n => n.vT).sort((p, q) => q.cnt - p.cnt || p.ix - q.ix);
    RANKED.forEach((n, i) => { n.rk = i; n.lead = false; });
    NODES.forEach(n => { if (!n.vT) n.rk = 999; });
    GROUPN.forEach((arr, g) => { let b: Star | null = null, hid = 0; for (const n of arr) { if (n.vT && (!b || n.cnt > b.cnt)) b = n; if (n.hid && n.s <= M) hid++; } HIDN[g] = hid; if (b) b.lead = true; });
    SUN.lead = true;
    initTime = false;
    retarget();
    kick();
  }

  /* ---------- camera ---------- */
  const MIN_S = .06;
  const cam = { x: 0, y: 0, z: 0, s: 1 };
  let W = 0, H = 0, DPR = 1, CX = 0, CY = 0, tCX = 0, tCY = 0, T = 0, vx = 0, vy = 0, panning = false, glide: Glide | null = null, gt = 0, swing = 0, dolly = 0;
  let uYaw = 0, uPit = 0, tilx = 0, tily = 0, oa = 1, frozen = false;
  let m00 = 1, m02 = 0, m10 = 0, m11 = 1, m12 = 0, m20 = 0, m21 = 0, m22 = 1, Dc = D0e, Fc = D0e, PX = 0, PY = 0, PS = 1;
  function setCamMat() {
    const yaw = oa * .3 * Math.sin(T * .075) + uYaw + tilx + swing, pit = oa * (.11 * Math.sin(T * .05 + 1.2) + .05) + uPit + tily;
    const c = Math.cos(yaw), s = Math.sin(yaw), cp = Math.cos(pit), sp = Math.sin(pit);
    m00 = c; m02 = s; m10 = sp * s; m11 = cp; m12 = -sp * c; m20 = -cp * s; m21 = sp; m22 = cp * c;
    Dc = D0e * (1 - dolly); Fc = cam.s * Dc;
  }
  function proj(x: number, y: number, z: number) {
    const dx = x - cam.x, dy = y - cam.y, dz = z - cam.z;
    const x2 = m00 * dx + m02 * dz, y2 = m10 * dx + m11 * dy + m12 * dz, z2 = m20 * dx + m21 * dy + m22 * dz;
    let dep = Dc - z2; if (dep < 80) dep = 80;
    const k = Fc / dep; PX = CX + x2 * k; PY = CY + y2 * k; PS = k / cam.s;
  }
  const cv = { x: 0, y: 0, z: 0, l: 0 }; let pcx = 0, pcy = 0, pcz = 0, pcl = 0, zmom: { v: number; x: number; y: number } | null = null, zc: { l: number; z: number } | null = null;
  // flights are cubic Hermite curves that start with the speed the camera has right now and end at rest: no jump when interrupted
  function flyTo(x: number, y: number, z: number, s: number, dur: number) {
    s = clamp(s, MIN_S, 5);
    if (RM || !dur) { cam.x = x; cam.y = y; cam.z = z; cam.s = s; glide = null; swing = dolly = 0; vx = vy = 0; kick(); return; }
    const l0 = Math.log(cam.s), l1 = Math.log(s);
    const mv = (v: number, p0: number, p1: number) => { const d = dur / 1000, lim = Math.abs(p1 - p0) * 1.4 + 20; return clamp(v * d, -lim, lim); };
    glide = { d: dur / 1000, f: { x: cam.x, y: cam.y, z: cam.z, l: l0 }, t: { x, y, z, l: l1 }, m: { x: mv(cv.x, cam.x, x), y: mv(cv.y, cam.y, y), z: mv(cv.z, cam.z, z), l: mv(cv.l, l0, l1) }, sw: (x > cam.x ? 1 : -1) };
    gt = 0; vx = vy = 0; zmom = null; zc = null; kick();
  }
  const camEdge = (v: number, lo: number, hi: number) => v < lo ? v - lo : v > hi ? v - hi : 0;
  function zoomAt(sx: number, sy: number, ns: number) {
    ns = clamp(ns, MIN_S, 5);
    const k0 = cam.s; cam.x += (sx - CX) / k0 * (1 - k0 / ns); cam.y += (sy - CY) / k0 * (1 - k0 / ns); cam.s = ns;
  }

  /* ---------- regions (where the map is visible) ---------- */
  let RG = { x0: 0, y0: 0, x1: 0, y1: 0 }, sheetH = 0; const SHEETW = 390; let sheetState: 'peek' | 'mid' | 'full' = 'mid';
  const midH = () => Math.round(Math.max(300, H * .46)), fullH = () => Math.round(H * .9);
  // the safe areas come from the app's insets (env(safe-area-inset-*)), read through a probe the stylesheet pads with them
  const probe = $('#probe');
  const insetOf = (side: 'Top' | 'Right' | 'Bottom' | 'Left') => parseFloat(getComputedStyle(probe)['padding' + side as 'paddingTop']) || 0;
  function calcRegion() {
    const top = Math.round(46 + insetOf('Top'));
    let r = 0, b = 88 + insetOf('Bottom');
    if (sheetOpen) { if (desk()) { r = SHEETW; b = 84 + insetOf('Bottom'); } else b = Math.min(sheetH, midH()) + (sheetState === 'peek' ? 72 : 6); }
    RG = { x0: insetOf('Left'), y0: top, x1: W - r - insetOf('Right'), y1: Math.max(top + 200, H - b) };
    tCX = (RG.x0 + RG.x1) / 2; tCY = (RG.y0 + RG.y1) / 2;
  }

  /* ---------- on-demand rendering / pacing ---------- */
  let raf = 0, actUntil = 0, lastR = 0, lastT = 0, nextR = 0, settling = false;
  const PERF = { cpu: new Float32Array(240), dt: new Float32Array(240), i: 0, n: 0, dpr: 1, auto: options.dpr === undefined };
  const listEl = $('#list');
  const paused = () => document.hidden || (sheetOpen && sheetState === 'full' && !desk()) || (!listEl.hidden && listEl.classList.contains('on'));
  function kick(ms?: number) { if (dead) return; actUntil = Math.max(actUntil, performance.now() + (ms || 1400)); if (!raf && !document.hidden) raf = requestAnimationFrame(frame); }
  on(document, 'visibilitychange', () => { if (document.hidden) { cancelAnimationFrame(raf); raf = 0; } else { lastT = 0; kick(); } });

  /* ---------- WebGL (or the canvas fallback) ---------- */
  let glc = $<HTMLCanvasElement>('#gl'); const txc = $<HTMLCanvasElement>('#txt'), tx = txc.getContext('2d') as CanvasRenderingContext2D;
  const ND = new Float32Array((MAXN + DUSTN) * 12), LD = new Float32Array(MAXL * 16);
  const UG = new Float32Array(TINTS * 4), UGC = new Float32Array(TINTS * 3);
  const buffers: FrameBuffers = { ND, LD, UG, UGC };
  const NBG = MAXN > 120 ? 520 : 460;
  let renderer: Renderer | null = createGlRenderer(glc, buffers, NBG, () => kick());
  if (!renderer) {
    if (!glc.getContext('2d')) { const c2 = glc.cloneNode() as HTMLCanvasElement; glc.replaceWith(c2); glc = c2; }
    renderer = createFallbackRenderer(glc, buffers, i => (i < TG.length ? GCOL[TG[i]] : DUST_COL), () => cam);
  }
  const MODE = renderer.mode;

  /* ---------- state targets (focus arrangement, recede, links) ---------- */
  const FN: { list: Pair[]; start: number; total: number; items: Item[]; N: number; fb: Block | null; more: number } = { list: [], start: 0, total: 0, items: [], N: 0, fb: null, more: 0 };
  function bestLinkPair(n: Star): Pair[] {
    // one entry per neighbour: the most relevant link
    const m = new Map<Star, Pair>();
    for (const l of LINKS) {
      if (!l.vT) continue;
      const o = l.a === n ? l.b : l.b === n ? l.a : null; if (!o || o === n) continue;
      const ended = isEnded(l, M);
      const sc = (l.t === 'i' ? 1 : 4) - (ended ? 8 : 0) + l.s * .001;
      const cur = m.get(o); if (!cur || sc > cur.sc) m.set(o, { o, l, sc, all: cur ? cur.all + 1 : 1, rel: 0 }); else cur.all++;
    }
    const arr = [...m.values()];
    for (const e of arr) { e.rel = e.sc + e.o.cnt * 1.2 + (e.o === SUN ? 100 : 0); }
    arr.sort((p, q) => q.rel - p.rel || p.o.ix - q.o.ix);
    return arr;
  }
  function retarget() {
    for (const n of NODES) { n.tx = n.x; n.ty = n.y; n.tz = n.z; n.nb = false; n.pg = false; }
    if (!focusN) {
      for (const n of NODES) { n.aT = 1; }
      for (const l of LINKS) { l.emT = 1; }
      return;
    }
    FN.list = bestLinkPair(focusN); FN.total = FN.list.length;
    for (const e of FN.list) e.o.nb = true;
    solveFocus();
    for (const n of NODES) n.aT = (n === focusN || n.pg) ? 1 : .2;
    for (const l of LINKS) {
      const touch = l.a === focusN || l.b === focusN;
      l.emT = touch ? ((l.a === focusN ? l.b : l.a).pg ? 1 : .14) : .07;
    }
  }

  /* ---------- dragging stars: one star moves, with mass; the others only sway ---------- */
  // ox/oy (+velocity): where the user left a star, kept until "Reorganizar"; qx/qy: same for ring stars of one focus (kept until focus changes)
  // px/py: transient tug from a dragged neighbour (damped spring, comes back to zero). Offsets are a spring toward the finger,
  // then free momentum with friction, soft walls at the map edge; they stay where they stop.
  let dragN: Star | null = null, dragP = { x: 0, y: 0, gx: 0, gy: 0 }, dragW: Array<[Star, number]> = [], dragS = [0, 0], FA = { x: 0, y: 0 };
  const isQ = (n: Star) => !!(focusN && n.pg && n !== focusN);
  const vib = (ms: number) => { try { if (!RM && navigator.vibrate) navigator.vibrate(ms); } catch { /* no haptics here */ } };
  const massOf = (n: Star) => n === SUN ? 3 : 1 + 1.1 * Math.min(1, n.bn);
  function boundsOf(n: Star, o: number[]) {
    if (focusN && (n === focusN || n.pg)) { const hw = (RG.x1 - RG.x0) / 2 - 22, hh = (RG.y1 - RG.y0) / 2 - 22; o[0] = FA.x - hw; o[1] = FA.y - hh; o[2] = FA.x + hw; o[3] = FA.y + hh; }
    else {
      o[0] = BND.x0; o[1] = BND.y0; o[2] = BND.x1; o[3] = BND.y1;
      if (n.keepIn) { // a star that was on screen stays on screen: the walls are the visible region too
        const k = 1 / cam.s, m = 26;
        const x0 = cam.x + (RG.x0 + m - CX) * k, x1 = cam.x + (RG.x1 - m - CX) * k, y0 = cam.y + (RG.y0 + m - CY) * k, y1 = cam.y + (RG.y1 - m - CY) * k;
        if (x1 > x0 && y1 > y0) { o[0] = Math.max(o[0], x0); o[1] = Math.max(o[1], y0); o[2] = Math.min(o[2], x1); o[3] = Math.min(o[3], y1); }
      }
    }
    return o;
  }
  const BB = [0, 0, 0, 0];
  const soft = (v: number, lo: number, hi: number, k: number) => v > hi ? hi + k * (1 - Math.exp(-(v - hi) / k)) : v < lo ? lo - k * (1 - Math.exp(-(lo - v) / k)) : v;
  function dragBegin(n: Star, x: number, y: number, x0: number, y0: number) {
    dragN = n; n.act = 1; n.dq = isQ(n); n.hm = 0; n.pkT = 1; n.ovx = n.ovy = n.qvx = n.qvy = 0;
    n.keepIn = !focusN && n.sx >= RG.x0 && n.sx <= RG.x1 && n.sy >= RG.y0 && n.sy <= RG.y1;
    dragP = { x, y, gx: n.sx - x0, gy: n.sy - y0 }; dragS = [n.dq ? n.qx : n.ox, n.dq ? n.qy : n.oy];
    const mp = new Map<Star, number>();
    for (const l of LINKS) { if (!l.vT) continue; const m = l.a === n ? l.b : l.b === n ? l.a : null; if (m && m !== n && m.vT) { const w = l.t === 'i' ? .7 : 1; const cur = mp.get(m); if (cur === undefined || cur < w) mp.set(m, w); } }
    dragW = [...mp]; hover = null; vib(8); kick(2500);
  }
  function dragEnd() {
    const n = dragN; if (!n) return; dragN = null; n.pkT = 0;
    for (const [m] of dragW) { m.ptx = 0; m.pty = 0; }
    if (RM) { n.act = 0; }
    kick(2500);
  }
  function stopGlides() { for (const n of NODES) { if (n.act && n !== dragN && !n.hm) { n.act = 0; n.ovx = n.ovy = n.qvx = n.qvy = 0; } } }
  function resetOffsets() {
    dragN = null;
    for (const n of NODES) { n.ox = n.oy = n.qx = n.qy = n.ovx = n.ovy = n.qvx = n.qvy = n.ptx = n.pty = 0; n.act = 0; n.hm = 0; }
  }
  // "Reorganizar": every moved star glides back home, a little staggered
  function goHome() {
    dragEnd(); let i = 0;
    for (const n of NODES) { if (Math.abs(n.ox) + Math.abs(n.oy) + Math.abs(n.qx) + Math.abs(n.qy) > .5) { n.hm = 1; n.hd = Math.min(.5, i++ * .012); n.act = 1; n.dq = false; if (RM) { n.ox = n.oy = n.qx = n.qy = 0; n.act = 0; n.hm = 0; } } }
    updReset(); kick(3500);
  }
  function movedCount() { let c = 0; for (const n of NODES) if (Math.abs(n.ox) + Math.abs(n.oy) > 1.5 && !n.hm) c++; return c; }
  function dragStep(dt: number) {
    let act = false;
    const h = Math.min(dt, .25), steps = Math.max(1, Math.ceil(h / .008)), sh = h / steps;
    for (const n of NODES) {
      if (n.act) {
        act = true;
        const q = n.dq, m = massOf(n), w0 = 20 / Math.sqrt(m), isD = n === dragN;
        let tdx = 0, tdy = 0;
        if (isD) {
          const Sx = dragP.x + dragP.gx - n.fdx * n.dm, Sy = dragP.y + dragP.gy - n.fdy * n.dm;
          let ox = q ? n.qx : n.ox, oy = q ? n.qy : n.oy;
          for (let it = 0; it < 3; it++) { // Newton on the projection: the world offset that puts the star under the finger
            const X = n.cx + ox + n.px, Y = n.cy + oy + n.py;
            proj(X, Y, n.dz); const a = PX, b = PY;
            proj(X + 1, Y, n.dz); const ax = PX - a, bx = PY - b;
            proj(X, Y + 1, n.dz); const ay = PX - a, by = PY - b;
            const det = ax * by - ay * bx; if (Math.abs(det) < 1e-6) break;
            const ex = Sx - a, ey = Sy - b;
            ox += (ex * by - ey * ay) / det; oy += (ey * ax - ex * bx) / det;
          }
          boundsOf(n, BB); const bx = n.cx + n.px, by = n.cy + n.py;
          tdx = soft(bx + ox, BB[0], BB[2], 46) - bx; tdy = soft(by + oy, BB[1], BB[3], 46) - by;
        }
        for (let s = 0; s < steps; s++) {
          let x = q ? n.qx : n.ox, y = q ? n.qy : n.oy, vx = q ? n.qvx : n.ovx, vy = q ? n.qvy : n.ovy;
          if (RM) { if (isD) { x = tdx; y = tdy; } vx = vy = 0; }
          else if (isD) {
            const z = .62, c = 2 * z * w0;
            vx += (w0 * w0 * (tdx - x) - c * vx) * sh; vy += (w0 * w0 * (tdy - y) - c * vy) * sh;
            x += vx * sh; y += vy * sh;
          } else if (n.hm) {
            if (n.hd > 0) { n.hd -= sh; } else {
              const w = 9, c = 2 * .8 * w; vx += (w * w * (0 - x) - c * vx) * sh; vy += (w * w * (0 - y) - c * vy) * sh; x += vx * sh; y += vy * sh;
            }
          } else {
            const f = Math.exp(-3.5 * sh); vx *= f; vy *= f;
            boundsOf(n, BB); const px = n.cx + x, py = n.cy + y;
            const exx = px < BB[0] ? px - BB[0] : px > BB[2] ? px - BB[2] : 0, eyy = py < BB[1] ? py - BB[1] : py > BB[3] ? py - BB[3] : 0;
            if (exx || eyy) { vx += -90 * exx * sh; vy += -90 * eyy * sh; const g = Math.exp(-7 * sh); vx *= g; vy *= g; }
            x += vx * sh; y += vy * sh;
          }
          const cap = 2600 / Math.max(MIN_S, cam.s), sp = Math.hypot(vx, vy); if (sp > cap) { vx *= cap / sp; vy *= cap / sp; }
          if (q) { n.qx = x; n.qy = y; n.qvx = vx; n.qvy = vy; } else { n.ox = x; n.oy = y; n.ovx = vx; n.ovy = vy; }
        }
        if (!isD) {
          const x = q ? n.qx : n.ox, y = q ? n.qy : n.oy, vx = q ? n.qvx : n.ovx, vy = q ? n.qvy : n.ovy;
          let still = Math.hypot(vx, vy) < 2;
          if (still && !n.hm) { boundsOf(n, BB); const px = n.cx + x, py = n.cy + y; if (px < BB[0] - .5 || px > BB[2] + .5 || py < BB[1] - .5 || py > BB[3] + .5) still = false; }
          if (n.hm) { if (still && Math.abs(x) + Math.abs(y) < .3 && n.hd <= 0) { n.ox = n.oy = n.ovx = n.ovy = n.qx = n.qy = n.qvx = n.qvy = 0; n.act = 0; n.hm = 0; } }
          else if (still) { if (q) { n.qvx = n.qvy = 0; } else { n.ovx = n.ovy = 0; } n.act = 0; }
        }
      }
    }
    if (dragN) {
      const n = dragN, q = n.dq, dd = Math.hypot((q ? n.qx : n.ox) - dragS[0], (q ? n.qy : n.oy) - dragS[1]);
      const amt = Math.tanh(dd * cam.s / 70) * 4.5 / cam.s;
      for (const [m, w] of dragW) {
        const dx = n.dx - m.dx, dy = n.dy - m.dy, l = Math.hypot(dx, dy) || 1;
        m.ptx = dx / l * amt * w; m.pty = dy / l * amt * w;
      }
    }
    for (const n of NODES) {
      const pk = n.pkT - n.pk; if (pk || n.pkv) { if (RM) { n.pk = n.pkT; n.pkv = 0; } else { n.pkv += (pk * 220 - n.pkv * 17) * h; n.pk += n.pkv * h; if (Math.abs(n.pkT - n.pk) < .002 && Math.abs(n.pkv) < .02) { n.pk = n.pkT; n.pkv = 0; } else act = true; } }
      if (!(n.px || n.py || n.pvx || n.pvy || n.ptx || n.pty)) continue;
      if (RM) { n.px = n.ptx; n.py = n.pty; n.pvx = n.pvy = 0; continue; }
      for (let s = 0; s < steps; s++) { n.pvx += ((n.ptx - n.px) * 150 - n.pvx * 9) * sh; n.pvy += ((n.pty - n.py) * 150 - n.pvy * 9) * sh; n.px += n.pvx * sh; n.py += n.pvy * sh; }
      if (Math.abs(n.px - n.ptx) + Math.abs(n.py - n.pty) < .03 && Math.abs(n.pvx) + Math.abs(n.pvy) < .3) { n.px = n.ptx; n.py = n.pty; n.pvx = n.pvy = 0; }
      else act = true;
    }
    return act;
  }

  /* ---------- frame update (virtual clock T so tests can settle deterministically) ---------- */
  let HOLD = false, rc = 0, ARR = 0, arrSkipped = false, FDT = 1 / 60, focT = 9, LF: LastFocus | null = null, lifeK = 1;
  let uYawT = 0, uPitT = 0, rotating = false, gest: Gesture | null = null;
  const OMEGA = 9.5; // ring stars and neighbours follow their targets like a critically damped spring: they start gently and arrive softly
  function follow(p: number, v: number, t: number, dt: number): [number, number] {
    const d = p - t, c2 = v + OMEGA * d, e = Math.exp(-OMEGA * dt);
    return [t + (d + c2 * dt) * e, (c2 - OMEGA * (d + c2 * dt)) * e];
  }
  function update(dt: number) {
    FDT = dt; ARR += dt;
    if (!frozen) T += dt;
    focT += dt; if (LF) { LF.lt += dt; if (LF.lt > .3) LF = null; }
    const ke = RM ? 1 : 1 - Math.exp(-dt / .13), kl = RM ? 1 : 1 - Math.exp(-dt / .2);
    let moving = false;
    if (dragStep(dt)) moving = true;
    const holding = panning && gest && gest.mode === 'tap';
    if (glide) {
      gt += dt; const u = Math.min(1, gt / glide.d), u2 = u * u, u3 = u2 * u, g = glide;
      const h00 = 2 * u3 - 3 * u2 + 1, h10 = u3 - 2 * u2 + u, h01 = -2 * u3 + 3 * u2;
      const Hm = (f: number, t: number, m: number) => f * h00 + m * h10 + t * h01;
      cam.x = Hm(g.f.x, g.t.x, g.m.x); cam.y = Hm(g.f.y, g.t.y, g.m.y); cam.z = Hm(g.f.z, g.t.z, g.m.z); cam.s = Math.exp(Hm(g.f.l, g.t.l, g.m.l));
      swing = Math.sin(Math.PI * u) * .15 * g.sw; dolly = Math.sin(Math.PI * u) * .1;
      if (u >= 1) { glide = null; }
      moving = true;
    } else {
      const rl = Math.exp(-dt / .18); swing *= Math.exp(-dt / .22); dolly *= Math.exp(-dt / .22); if (Math.abs(swing) < 1e-4) swing = 0; if (Math.abs(dolly) < 1e-4) dolly = 0;
      if ((Math.abs(vx) + Math.abs(vy)) > 3 && (!panning || holding)) {
        cam.x -= vx * dt / cam.s; cam.y -= vy * dt / cam.s; const k = Math.exp(-(holding ? 14 : 4.2) * dt); vx *= k; vy *= k; moving = true;
      } else if (!panning) { vx = vy = 0; }
      if (zc) { // the flight's zoom and depth speed brake too, instead of stopping dead
        cam.s = clamp(cam.s * Math.exp(zc.l * dt), MIN_S, 5); cam.z += zc.z * dt; const k = Math.exp(-(holding ? 14 : 4.2) * dt); zc.l *= k; zc.z *= k; moving = true;
        if (Math.abs(zc.l) < .01 && Math.abs(zc.z) < 1) zc = null;
      }
      if (zmom && !panning) { // pinch momentum
        zoomAt(zmom.x, zmom.y, cam.s * Math.exp(zmom.v * dt)); zmom.v *= Math.exp(-5 * dt); moving = true;
        if (Math.abs(zmom.v) < .03 || cam.s <= MIN_S * 1.01 || cam.s >= 4.99) zmom = null;
      }
      if (!panning) { // soft edges: the camera leans back inside the map
        const ex = camEdge(cam.x, BND.x0 - 60, BND.x1 + 60), ey = camEdge(cam.y, BND.y0 - 60, BND.y1 + 60);
        if (ex || ey) { const k = 1 - rl; cam.x -= ex * k; cam.y -= ey * k; vx *= .9; vy *= .9; moving = true; if (Math.abs(ex) + Math.abs(ey) < .05) { cam.x -= ex; cam.y -= ey; } }
      }
    }
    if (dt > 0) { cv.x = (cam.x - pcx) / dt; cv.y = (cam.y - pcy) / dt; cv.z = (cam.z - pcz) / dt; cv.l = (Math.log(cam.s) - pcl) / dt; }
    pcx = cam.x; pcy = cam.y; pcz = cam.z; pcl = Math.log(cam.s);
    const ttx = panning || moving ? clamp(-vx * .00014, -.12, .12) : 0, tty = panning || moving ? clamp(vy * .00010, -.08, .08) : 0;
    const kt = 1 - Math.exp(-dt / .35); tilx += (ttx - tilx) * kt; tily += (tty - tily) * kt;
    const oaT = RM ? 0 : (focusN ? .1 : 1); oa += (oaT - oa) * (RM ? 1 : 1 - Math.exp(-dt / .6));
    if (!rotating) { uYaw += (uYawT - uYaw) * kl * .5; uPit += (uPitT - uPit) * kl * .5; }
    CX += (tCX - CX) * kl; CY += (tCY - CY) * kl;
    if (Math.abs(tCX - CX) + Math.abs(tCY - CY) > .2) moving = true; else { CX = tCX; CY = tCY; }
    labelTargets();
    let st = false;
    const lk = RM ? 1 : 1 - Math.exp(-dt / .3);
    for (const n of NODES) {
      const gate = ARR >= n.dl;
      if (gate && !n.ig) { n.ig = 1; if (!arrSkipped && n.vT) n.fl = Math.max(n.fl, .85); }
      const vT = gate ? n.vT : 0, dv = vT - n.v; n.v += dv * ke; n.a += (n.aT - n.a) * ke; n.bn += (n.bnT - n.bn) * ke; n.fl *= Math.exp(-dt / .55); n.lab += (n.labT - n.lab) * ke;
      n.hv += ((hover === n ? 1 : 0) - n.hv) * ke;
      n.dm += (((n === dragN || n.act) ? 0 : 1) - n.dm) * lk;
      if (RM) { n.cx = n.tx; n.cy = n.ty; n.dz = n.tz; n.cvx = n.cvy = n.cvz = 0; }
      else { [n.cx, n.cvx] = follow(n.cx, n.cvx, n.tx, dt); [n.cy, n.cvy] = follow(n.cy, n.cvy, n.ty, dt); [n.dz, n.cvz] = follow(n.dz, n.cvz, n.tz, dt); }
      const q = isQ(n), ex = q ? n.qx : n.ox, ey = q ? n.qy : n.oy;
      if (n.act) { n.ax = ex; n.ay = ey; } else { const kp = RM ? 1 : 1 - Math.exp(-dt / .17); n.ax += (ex - n.ax) * kp; n.ay += (ey - n.ay) * kp; }
      n.dx = n.cx + n.ax + n.px; n.dy = n.cy + n.ay + n.py;
      if (Math.abs(dv) > .004 || Math.abs(n.aT - n.a) > .004 || Math.abs(n.tx - n.cx) + Math.abs(n.ty - n.cy) + Math.abs(ex - n.ax) + Math.abs(ey - n.ay) > .15 || Math.abs(n.cvx) + Math.abs(n.cvy) > .5 || Math.abs(n.bnT - n.bn) > .004 || n.fl > .02 || Math.abs(n.labT - n.lab) > .01 || !n.ig) st = true;
    }
    for (let i = 0; i < DUSTN; i++) { const gate = ARR >= 1.4, d = (gate ? DUSTVT[i] : 0) - DUSTV[i]; DUSTV[i] += d * ke; if (Math.abs(d) > .004) st = true; }
    // thread tension: a link whose end is being moved stretches, straightens and lights up; it springs back with a small wobble
    for (const l of LINKS) {
      const gate = ARR >= l.dl, vT = gate ? l.vT : 0, dv = vT - l.v; l.v += dv * ke; l.em += (l.emT - l.em) * ke; l.en += (l.enT - l.en) * ke; l.fl *= Math.exp(-dt / .5);
      if (l.v > .02) {
        const A = l.a, B = l.b, len = Math.hypot(A.dx - B.dx, A.dy - B.dy) + .01;
        const mv = A.act || B.act || A === dragN || B === dragN;
        let tg = 0; if (mv && l.len0 > 0) tg = clamp((len - l.len0) / l.len0 * 1.4, -.6, 1.6); else l.len0 = len;
        if (RM) { l.tn = 0; } else { l.tv += ((tg - l.tn) * 190 - l.tv * 13) * Math.min(dt, .033); l.tn += l.tv * Math.min(dt, .033); }
        if (Math.abs(l.tn) > .004 || Math.abs(l.tv) > .02 || tg) st = true;
      }
      if (Math.abs(dv) > .004 || Math.abs(l.emT - l.em) > .004 || Math.abs(l.enT - l.en) > .004 || l.fl > .02) st = true;
    }
    lifeK += ((focusN ? .55 : 1) - lifeK) * ke;
    if ((++rc & 7) === 0) updReset();
    settling = st || moving;
    setCamMat();
  }

  /* ---------- draw: build instance data, then submit ---------- */
  const GCX = new Float32Array(Math.max(1, GN)), GCY = new Float32Array(Math.max(1, GN));
  let NSTAR = 0, NLINK = 0;
  const gsx = new Float32Array(Math.max(1, GN)), gsy = new Float32Array(Math.max(1, GN)), gsw = new Float32Array(Math.max(1, GN));
  const em0 = (e: number) => e > .3 ? 1 : e / .3;
  let dustCap: { x: number; y: number } | null = null;
  function prepare() {
    const s = cam.s, zf = clamp(Math.pow(s, .28), .82, 1.5);
    for (let g = 0; g < GN; g++) { const G = GINFO[g]; proj(G.cx, G.cy, GZ[g] || 0); GCX[g] = PX; GCY[g] = PY; } // fixed constellation centres: breathing never depends on where a star was dragged
    // nodes
    for (let i = 0; i < MAXN; i++) {
      const n = NODES[i];
      proj(n.dx, n.dy, n.dz);
      let fx = 0, fy = 0;
      if (!RM) { // constant life: each star floats on its own slow, non-repeating path (sum of incommensurate sines), a few px, slower for heavy ones
        const P = n.LP, bn = Math.min(1, n.bn), A = (n === SUN ? 1.8 : 6 - 2.8 * bn) * lifeK * n.dm, w = (.6 + .4 * P[6]) * (1 - .45 * bn) * (n === SUN ? .6 : 1), t = T * w;
        fx = A * (.62 * Math.sin(t + P[0]) + .28 * Math.sin(t * 1.73 + P[1]) + .10 * Math.sin(t * 2.9 + P[2]));
        fy = A * (.62 * Math.sin(t * 1.21 + P[3]) + .28 * Math.sin(t * 2.11 + P[4]) + .10 * Math.sin(t * 3.3 + P[5]));
        const g = n.g; if (g >= 0 && n !== SUN) { const bk = .012 * lifeK * Math.sin(T * .21 + g * 1.9) * n.dm; fx += (PX - GCX[g]) * bk; fy += (PY - GCY[g]) * bk; }
      }
      n.fdx = fx; n.fdy = fy;
      n.tsx = PX + fx * .5; n.tsy = PY + fy * .5; // text anchors follow half of the drift: calm, and the placement test sees almost fixed boxes
      n.sx = PX + fx; n.sy = PY + fy; n.sc = PS;
    }
    let c = 0;
    for (let i = 0; i < MAXN; i++) {
      const n = NODES[i]; if (n.v < .01) { n.cr = 0; continue; }
      const sun = n === SUN, bn = n.bn, br = n.a;
      const shm = RM ? 0 : Math.sin(T * (1.1 + .9 * n.LP[7] * (1 - .5 * bn)) + n.LP[2]) * (.075 - .04 * bn);
      let coreR = (sun ? 6.4 : .95 + 2.5 * bn) * zf * n.sc * (.5 + .5 * n.v) * (1 + .5 * n.fl + .12 * n.hv + .22 * n.pk * (1 - .5 * bn) + shm * .4);
      const half = coreR * (sun ? 14 : 7 + 14 * bn) * (1 - .4 * (1 - br));
      let I = (sun ? 1.15 : .25 + 1.05 * bn) * n.v * (.1 + .9 * br * br) * (1 + 1.4 * n.fl + .25 * n.hv + .38 * n.pk * (1 - .4 * bn) + shm);
      if (sun && !RM) { const b = Math.sin(T * .95); coreR *= 1 + .06 * b; I *= 1 + .07 * b; }
      // 0 facts: a faint warm ember
      let r = n.rgb[0], g = n.rgb[1], b2 = n.rgb[2];
      if (!sun && n.cnt === 0) { const k = .45; r = r * k + .5 * (1 - k); g = g * k + .3 * (1 - k); b2 = b2 * k + .22 * (1 - k); I *= .55; }
      n.cr = coreR + 1;
      const bl = (1 - br) / .8;
      const o = c * 12;
      ND[o] = n.sx; ND[o + 1] = n.sy; ND[o + 2] = half; ND[o + 3] = bl;
      ND[o + 4] = r; ND[o + 5] = g; ND[o + 6] = b2; ND[o + 7] = I;
      ND[o + 8] = coreR / half; ND[o + 9] = sun ? .35 : clamp((bn - .68) / .32, 0, 1) * .85 * (.3 + .7 * br); ND[o + 10] = sun ? 1 : 0; ND[o + 11] = 0;
      c++;
    }
    // unlinked facts: a faint cloud of dust, each grain a tiny ember that floats on its own
    let dsx = 0, dsy = 0, dsw = 0, dsMinY = 1e9, dsMaxY = -1e9;
    for (let i = 0; i < DUSTN; i++) {
      const v = DUSTV[i]; if (v < .02) continue;
      proj(DUSTX[i], DUSTY[i], 0);
      const ph = i * 2.399, A = RM ? 0 : 2.2 * lifeK, t = T * .5;
      const x = PX + A * Math.sin(t + ph), y = PY + A * Math.sin(t * 1.3 + ph * 1.7);
      const coreR = .8 * zf * PS * (.6 + .4 * v), o = c * 12;
      ND[o] = x; ND[o + 1] = y; ND[o + 2] = coreR * 8; ND[o + 3] = 0;
      ND[o + 4] = DUST_COL[0]; ND[o + 5] = DUST_COL[1]; ND[o + 6] = DUST_COL[2]; ND[o + 7] = .34 * v * (focusN ? .55 : 1) * (.7 + .3 * Math.sin(T * .8 + ph * 3.1));
      ND[o + 8] = coreR / (coreR * 8); ND[o + 9] = 0; ND[o + 10] = 0; ND[o + 11] = 0;
      c++; dsx += x * v; dsy += y * v; dsw += v; dsMinY = Math.min(dsMinY, y); dsMaxY = Math.max(dsMaxY, y);
    }
    NSTAR = c;
    dustCap = dsw > 0 ? { x: dsx / dsw, y: dsMaxY } : null;
    if (dustCap) { dustCap.y = dsMaxY; dustTop = dsMinY; }
    // links: quadratic bezier through the projected control point, bowed in depth
    let lc = 0;
    for (let i = 0; i < MAXL; i++) {
      const l = LINKS[i]; if (l.v < .02 || l.a.v < .02 || l.b.v < .02) continue;
      const A = l.a, B = l.b;
      const ax = A.dx, ay = A.dy, az = A.dz, bx = B.dx, by = B.dy, bz = B.dz;
      const dx = bx - ax, dy = by - ay, len = Math.sqrt(dx * dx + dy * dy) + 1e-3, tn = l.tn, bs = tn > 0 ? 1 - .75 * Math.min(1, tn) : 1 - 1.2 * Math.max(-.6, tn); // taut: straight; slack: bows more
      const bend = l.bend * bs;
      const mx = (ax + bx) / 2 - dy / len * bend * len, my = (ay + by) / 2 + dx / len * bend * len, mz = (az + bz) / 2 + l.bz * len * .9;
      proj(mx, my, mz); const cx = PX + (A.fdx + B.fdx) / 2, cy = PY + (A.fdy + B.fdy) / 2;
      const touch = focusN && (A === focusN || B === focusN);
      const em = l.em, v = l.v * Math.min(1, Math.min(A.v, B.v) * 1.2);
      const kind = l.kind;
      let al = [.5, .62, .42, 0, .55][kind], w = [.55, .55, .38, 0, .55][kind];
      const info = Math.max(A.bn, B.bn); al *= .6 + .55 * info;
      if (!focusN && (A === SUN || B === SUN)) al *= .3;
      if (touch) { al *= 1.5; w *= 1.35; }
      al *= em; al += l.fl * .7; w *= 1 + l.fl * .8;
      const tp = Math.max(0, tn); al += tp * .26 * em0(em); w *= 1 + tp * .3;
      const en = l.en; al *= 1 - .7 * en; w *= 1 - .35 * en;
      const o = lc * 16, sax = A.sx, say = A.sy, sbx = B.sx, sby = B.sy;
      LD[o] = sax; LD[o + 1] = say; LD[o + 2] = sbx; LD[o + 3] = sby;
      LD[o + 4] = cx; LD[o + 5] = cy; LD[o + 6] = w; LD[o + 7] = kind;
      const cc = l.col; const cold = en;
      LD[o + 8] = cc[0] * (1 - cold) + .43 * cold; LD[o + 9] = cc[1] * (1 - cold) + .55 * cold; LD[o + 10] = cc[2] * (1 - cold) + .8 * cold; LD[o + 11] = Math.min(1.1, al * v);
      const pulse = (touch || tp > .12) && !RM && em > .5 ? 1 : 0;
      LD[o + 12] = pulse * (touch ? .9 : .4) * em; LD[o + 13] = (A === focusN || A === dragN) ? 1 : -1; LD[o + 14] = l.ph; LD[o + 15] = Math.hypot(sbx - sax, sby - say) * 1.08 + 1;
      lc++;
    }
    NLINK = lc;
    // centres of the captioned constellations (screen space), then the nebula tints: one per tinted constellation and one for the dust
    for (const g of CAPG) {
      let sx = 0, sy = 0, w = 0;
      for (const n of GROUPN[g]) { if (n.v > .05) { const ww = n.v * (.4 + .6 * n.bn + .1); sx += n.sx * ww; sy += n.sy * ww; w += ww; } }
      if (w > 0) { gsx[g] = sx / w; gsy[g] = sy / w; gsw[g] = Math.min(1, w / (Math.max(1, GINFO[g].c) * .5)); } else gsw[g] = 0;
    }
    for (let j = 0; j < NTINT; j++) {
      const dust = j >= TG.length, g = dust ? -1 : TG[j];
      if (dust) {
        proj(DUSTI.cx, DUSTI.cy, 0);
        UG[j * 4] = PX; UG[j * 4 + 1] = PY; UG[j * 4 + 2] = Math.max(90, DUSTI.r * 1.7 * s * clamp(zf, .9, 1.2));
        UG[j * 4 + 3] = DUSTN ? Math.min(1, (DUSTV.reduce((p, q) => p + q, 0) / DUSTN) * 1.4) * .55 : 0;
        UGC[j * 3] = DUST_COL[0]; UGC[j * 3 + 1] = DUST_COL[1]; UGC[j * 3 + 2] = DUST_COL[2];
      } else {
        UG[j * 4] = gsx[g]; UG[j * 4 + 1] = gsy[g]; UG[j * 4 + 2] = Math.max(90, GINFO[g].r * 1.7 * s * clamp(zf, .9, 1.2)); UG[j * 4 + 3] = gsw[g];
        UGC[j * 3] = GCOL[g][0]; UGC[j * 3 + 1] = GCOL[g][1]; UGC[j * 3 + 2] = GCOL[g][2];
      }
    }
    for (let g = NTINT; g < TINTS; g++) UG[g * 4 + 3] = 0;
  }
  let dustTop = 0;

  /* ---------- text layer: crisp 2D labels, collision-free by construction ---------- */
  const FF = '"Noto Sans","Segoe UI",system-ui,-apple-system,sans-serif';
  const F_NAME = '500 12.5px ' + FF, F_NB = '600 13px ' + FF, F_FOC = '600 17.5px ' + FF, F_CHIP = '500 10.5px ' + FF, F_CAP = '600 9.5px ' + FF;
  const ICS = 13, ICW = 19;
  const BX = new Float32Array(4 * 2048); let BC = 0;
  const SBX = new Float32Array(4 * MAXN), SBV = new Uint8Array(MAXN);
  const RBx = new Float32Array(4 * 2048), RBt: string[] = new Array(2048), RBb = new Int32Array(2048); let RBn = 0, blkId = 0;
  const WC = new Map<string, { lines: string[]; w: number }>();
  function mw(str: string, font: string) { tx.font = font; return tx.measureText(str).width; }
  function wrap(str: string, font: string, maxW: number) {
    const key = str + '|' + font + '|' + (maxW | 0), hit = WC.get(key); if (hit) return hit;
    tx.font = font; const words = str.split(' '); let lines: string[] = [], cur = '';
    for (const w of words) { const t = cur ? cur + ' ' + w : w; if (tx.measureText(t).width <= maxW || !cur) cur = t; else { lines.push(cur); cur = w; } }
    lines.push(cur);
    if (lines.length > 2) { let rest = lines.slice(1).join(' '); while (rest.length > 3 && tx.measureText(rest + '…').width > maxW) rest = rest.slice(0, -1); lines = [lines[0], rest.trimEnd() + '…']; }
    const res = { lines, w: Math.max(...lines.map(l => tx.measureText(l).width)) };
    WC.set(key, res); return res;
  }
  function free(x0: number, y0: number, x1: number, y1: number, skip: number, m?: number) {
    if (x0 < RG.x0 + 2 || x1 > RG.x1 - 2 || y0 < RG.y0 || y1 > RG.y1 - 2) return false;
    if (m) { x0 -= m; y0 -= m; x1 += m; y1 += m; } // m>0: stricter (to take a new spot), m<0: tolerant (to keep the current one)
    for (let i = 0; i < BC; i++) { const j = i * 4; if (x0 < BX[j + 2] && x1 > BX[j] && y0 < BX[j + 3] && y1 > BX[j + 1]) return false; }
    for (let i = 0; i < MAXN; i++) { if (!SBV[i] || i === skip) continue; const j = i * 4; if (x0 < SBX[j + 2] && x1 > SBX[j] && y0 < SBX[j + 3] && y1 > SBX[j + 1]) return false; }
    return true;
  }
  function reg(x0: number, y0: number, x1: number, y1: number) { if (BC < 2048) { const j = BC * 4; BX[j] = x0; BX[j + 1] = y0; BX[j + 2] = x1; BX[j + 3] = y1; BC++; } }
  function rec(x0: number, y0: number, x1: number, y1: number, t: string, b: number) { if (RBn < 2048) { const j = RBn * 4; RBx[j] = x0; RBx[j + 1] = y0; RBx[j + 2] = x1; RBx[j + 3] = y1; RBt[RBn] = t; RBb[RBn] = b; RBn++; } }
  function halo(str: string, x: number, y: number, font: string, fill: string, al: number, align?: CanvasTextAlign) {
    tx.font = font; tx.textAlign = align || 'left'; tx.globalAlpha = al; tx.lineJoin = 'round'; tx.lineWidth = 3.4; tx.strokeStyle = 'rgba(5,9,20,.82)';
    tx.strokeText(str, x, y); tx.fillStyle = fill; tx.fillText(str, x, y);
  }
  const snap = (v: number) => Math.round(v * DPR) / DPR;
  const easeO = (u: number) => { u = u < 0 ? 0 : u > 1 ? 1 : u; return 1 - Math.pow(1 - u, 3); };
  let LABK = 1, PAK = 1;
  const tint = (rgb: number[], k: number) => 'rgb(' + ((rgb[0] * (1 - k) + k) * 255 | 0) + ',' + ((rgb[1] * (1 - k) + k) * 255 | 0) + ',' + ((rgb[2] * (1 - k) + k) * 255 | 0) + ')';
  for (const n of NODES) { n.tc = tint(n.rgb, .78); n.ic = tint(n.rgb, .15); }
  function drawIcon(kind: string, x: number, y: number, col: string, al: number) {
    tx.save(); tx.translate(x, y); tx.scale(ICS / 24, ICS / 24); tx.lineWidth = 1.9 * 24 / ICS * .78; tx.lineCap = 'round'; tx.lineJoin = 'round'; tx.strokeStyle = col; tx.globalAlpha = al; tx.stroke(LOOK[kind].p2); tx.restore();
  }
  function chipText(l: Thread, f: Star) {
    const base = l.a === f ? l.r + ' →' : '← ' + l.r;
    const ended = isEnded(l, M);
    return { short: base, long: base + (ended ? ' · terminou' : l.t === 'i' ? ' · incerto' : ''), dashed: l.t === 'i', ended };
  }
  // the group a star belongs to, for the caption of its sheet and of its name in focus
  const kindLine = (o: Star) => { const nm = o === SUN ? 'Pessoa · você' : (o.kindName ?? 'Memória') + (FAMILY(o.g) ? ' · ' + FAMILY(o.g) : ''); return nm; };
  // block = [icon] name lines + optional relation chip
  function mkBlock(o: Star, l: Thread | null, f: Star, maxW: number, big: boolean): Block {
    const font = big ? F_FOC : F_NB, lh = big ? 21 : 16, tw = Math.max(60, maxW - ICW);
    const wn = wrap(o.n, font, tw); const blk: Block = { o, l, lines: wn.lines, nw: wn.w, lh, font, big, chip: null, cw: 0, w: 0, h: 0 };
    let w = ICW + wn.w, h = wn.lines.length * lh + 2;
    if (big) { blk.cap = kindLine(o).toUpperCase(); blk.capw = mw(blk.cap, F_CAP) + blk.cap.length * 1.4; w = Math.max(w, ICW + blk.capw); h += 15; }
    else if (l) {
      const ct = chipText(l, f); let t = ct.long, cw = mw(t, F_CHIP) + 14; if (cw > tw) { t = ct.short; cw = mw(t, F_CHIP) + 14; }
      if (cw > tw) { cw = tw; }
      blk.chip = t; blk.cw = cw; blk.dashed = ct.dashed; blk.ended = ct.ended; w = Math.max(w, ICW + cw); h += 21;
    }
    blk.w = Math.ceil(w); blk.h = h; return blk;
  }
  function drawBlock(blk: Block, x: number, y: number, al: number, ra: boolean) {
    const o = blk.o, id = ++blkId, big = blk.big, lh = blk.lh;
    const col = o.tc;
    let ty = y + (big ? 15 : 12);
    for (let i = 0; i < blk.lines.length; i++) {
      const lw = mw(blk.lines[i], blk.font);
      const lx = ra ? x + blk.w : x + ICW;
      halo(blk.lines[i], lx, ty, blk.font, big ? '#f4f7ff' : col, al, ra ? 'right' : 'left');
      if (i === 0) drawIcon(o === SUN ? 'voce' : o.k, ra ? x + blk.w - lw - ICW + 2 : x, y + (big ? 2 : 1), o.ic, al * .95);
      rec(ra ? x + blk.w - lw : x + ICW, y + i * lh, ra ? x + blk.w : x + ICW + lw, y + (i + 1) * lh, blk.lines[i], id);
      ty += lh;
    }
    if (big) {
      tx.font = F_CAP; tx.globalAlpha = al * .8; tx.fillStyle = tint(o.rgb, .2); tx.textAlign = ra ? 'right' : 'left';
      tx.letterSpacing = '1.3px'; tx.fillText(blk.cap as string, ra ? x + blk.w : x + ICW, ty - 3); tx.letterSpacing = '0px';
      const cw = blk.capw as number;
      rec(ra ? x + blk.w - cw : x + ICW, ty - 12, ra ? x + blk.w : x + ICW + cw, ty + 2, blk.cap as string, id);
    } else if (blk.chip) {
      const cy = y + blk.lines.length * lh + 3, cx = ra ? x + blk.w - blk.cw : x + ICW;
      tx.globalAlpha = al * (blk.ended ? .65 : 1); tx.fillStyle = 'rgba(10,16,32,.62)'; tx.strokeStyle = blk.dashed ? 'rgba(231,214,170,.55)' : 'rgba(190,205,240,.22)';
      tx.lineWidth = 1; if (blk.dashed) tx.setLineDash([2.5, 2.5]);
      tx.beginPath(); tx.roundRect(cx + .5, cy + .5, blk.cw - 1, 16, 8); tx.fill(); tx.stroke(); tx.setLineDash([]);
      tx.font = F_CHIP; tx.textAlign = 'center'; tx.textBaseline = 'middle'; tx.fillStyle = blk.dashed ? '#e7d6aa' : blk.ended ? '#8fa0c4' : '#c6d1ea';
      tx.fillText(blk.chip, cx + blk.cw / 2, cy + 8.5, blk.cw - 8); tx.textBaseline = 'alphabetic';
      rec(cx, cy, cx + blk.cw, cy + 17, blk.chip, id);
    }
  }
  // candidate boxes around a star, preferred side first
  function cands(sx: number, sy: number, R: number, blk: Block, pref: number, out: number[][]) {
    const w = blk.w, h = blk.h, g = 7;
    const C = [[sx + R + g, sy - Math.min(h / 2, 14), 0], [sx - R - g - w, sy - Math.min(h / 2, 14), 1], [sx - w / 2, sy + R + g - 1, 2], [sx - w / 2, sy - R - g - h + 2, 3]];
    const order = pref === 0 ? [0, 1, 2, 3] : pref === 1 ? [1, 0, 2, 3] : pref === 2 ? [2, 3, 0, 1] : [3, 2, 1, 0];
    for (let i = 0; i < 4; i++) out[i] = C[order[i]];
  }
  const CT: number[][] = [[], [], [], []];

  /* ---------- focus: neighbours arrange themselves around the star, with room for names and relations ---------- */
  const FS = 1.0, CAPN = () => desk() ? 9 : 7;
  function solveFocus() {
    const f = focusN as Star, list = FN.list, total = FN.total;
    FN.items = []; FN.N = 0; FN.more = 0; FN.fb = null;
    const cx = (RG.x0 + RG.x1) / 2, cy = (RG.y0 + RG.y1) / 2;
    const aw = (RG.x1 - RG.x0) / 2 - 4, ah = (RG.y1 - RG.y0) / 2 - 4;
    if (total) FN.start = ((FN.start % total) + total) % total;
    const fbk = mkBlock(f, null, f, Math.min(190, aw * 1.3), true);
    for (let N = Math.min(CAPN(), total); N >= 0; N--) {
      const items: Item[] = []; for (let k = 0; k < N; k++) { const e = list[(FN.start + k) % total]; items.push({ o: e.o, l: e.l, e, ang: Math.atan2(e.o.y - f.y, e.o.x - f.x), ox: 0, oy: 0, blk: fbk, bx: 0, by: 0, ra: false }); }
      items.sort((p, q) => p.ang - q.ang);
      const more = total > N, resH = more ? 40 : 0;
      const rxs = [aw * .74, aw - 104, aw - 120, aw - 138, aw - 158, aw - 180, aw * .5], rys = [ah - resH - 36, ah - resH - 54, ah - resH - 22, ah - resH - 70];
      const variants: Array<[number, number, number]> = [];
      for (const ry of rys) for (const rx of rxs) variants.push([clamp(rx, 36, aw * .74), Math.max(60, ry), 0]);
      if (N > 7) for (const ry of rys) for (const rx of rxs) variants.push([clamp(rx, 36, aw * .8), Math.max(60, ry), 1]);
      let ok = N === 0;
      if (N > 0) {
        // best rotation of slots against natural angles
        for (const v of variants) {
          const [rx, ry, stag] = v;
          let bestRot = 0, bc = 1e9;
          for (let rot = 0; rot < N; rot++) { let c = 0; for (let k = 0; k < N; k++) { const a = -Math.PI / 2 + 2 * Math.PI * (k + rot) / N + (Math.PI / N); const d = Math.abs(((a - items[k].ang + Math.PI * 3) % (2 * Math.PI)) - Math.PI); c += d * d; } if (c < bc) { bc = c; bestRot = rot; } }
          // clockwise order of items by atan2 equals slot order
          if (trySolve(items, fbk, cx, cy, rx, ry, stag, bestRot, more)) { ok = true; break; }
        }
      }
      if (ok) { FN.items = items; FN.N = N; FN.more = more ? total - N : 0; FN.fb = fbk; break; }
    }
    // apply targets
    const sF = FS;
    for (const it of FN.items) {
      const o = it.o; o.pg = true;
      const tz = f.z + o.zj * 70, dzr = tz - f.z, k = (D0e - dzr) / (sF * D0e);
      o.tx = FA.x + it.ox * k; o.ty = FA.y + it.oy * k; o.tz = tz;
    }
    updateMore();
  }
  function trySolve(items: Item[], fbk: Block, cx: number, cy: number, rx: number, ry: number, stag: number, rot: number, more: boolean) {
    const N = items.length, boxes: Box4[] = [], stars: Box4[] = [];
    const R = 12;
    // focus star + its block
    stars.push([cx - 14, cy - 14, cx + 14, cy + 14]);
    if (more) boxes.push([cx - 70, RG.y1 - 48, cx + 70, RG.y1]);
    const pos: number[][] = [];
    for (let k = 0; k < N; k++) {
      const a = -Math.PI / 2 + 2 * Math.PI * (k + rot) / N + (Math.PI / N), sc = stag && (k & 1) ? .66 : 1;
      const ox = Math.cos(a) * rx * sc, oy = Math.sin(a) * ry * (stag && (k & 1) ? .7 : 1);
      pos.push([ox, oy]); stars.push([cx + ox - R, cy + oy - R, cx + ox + R, cy + oy + R]);
    }
    const hit = (b: Box4) => {
      if (b[0] < RG.x0 + 4 || b[2] > RG.x1 - 4 || b[1] < RG.y0 + 2 || b[3] > RG.y1 - 4) return true;
      for (const q of boxes) if (b[0] < q[2] && b[2] > q[0] && b[1] < q[3] && b[3] > q[1]) return true;
      for (const q of stars) if (b[0] < q[2] && b[2] > q[0] && b[1] < q[3] && b[3] > q[1]) return true;
      return false;
    };
    // the focus name goes first (below the star, else above)
    // links leave the star along (bowed) curves: sample them so the name can sit on a side no link crosses
    const cur: number[][][] = [];
    for (let k = 0; k < N; k++) {
      const l = items[k].l, ox = pos[k][0], oy = pos[k][1], fa = l.a === focusN; // bend is defined from a to b
      const ex = fa ? ox : -ox, ey = fa ? oy : -oy; // vector a->b relative to a, with a at the origin when a is the star
      const ax = fa ? 0 : ox, ay = fa ? 0 : oy, bx = ax + ex, by = ay + ey;
      const qx = (ax + bx) / 2 - ey * l.bend, qy = (ay + by) / 2 + ex * l.bend, pts: number[][] = [];
      for (let i = 1; i <= 18; i++) { const t = i / 18, u = 1 - t; pts.push([u * u * ax + 2 * u * t * qx + t * t * bx, u * u * ay + 2 * u * t * qy + t * t * by]); }
      cur.push(pts);
    }
    const crossed = (b: Box4) => { for (const pts of cur) for (const q of pts) { const X = cx + q[0], Y = cy + q[1]; if (X > b[0] - 5 && X < b[2] + 5 && Y > b[1] - 5 && Y < b[3] + 5) return true; } return false; };
    const fb = { x: 0, y: 0, side: 0 }; let placed = false, fall: { b: Box4; c: number[] } | null = null;
    for (const side of [2, 3, 0, 1]) {
      cands(cx, cy, 10, fbk, side, CT); const c = CT[0]; const b: Box4 = [c[0] - 3, c[1] - 2, c[0] + fbk.w + 3, c[1] + fbk.h + 2];
      if (hit(b)) continue;
      if (!crossed(b)) { boxes.push(b); fb.x = c[0] - cx; fb.y = c[1] - cy; fb.side = c[2]; placed = true; fbk.veil = false; break; }
      if (!fall) fall = { b, c };
    }
    if (!placed && fall) { boxes.push(fall.b); fb.x = fall.c[0] - cx; fb.y = fall.c[1] - cy; fb.side = fall.c[2]; placed = true; fbk.veil = true; }
    if (!placed) return false;
    fbk.bx = fb.x; fbk.by = fb.y; fbk.ra = fb.side === 1;
    // neighbours: most constrained first is overkill, ring order is fine
    const res: Array<{ blk: Block; c: number[]; b: Box4 }> = [];
    for (let k = 0; k < N; k++) {
      const it = items[k], sx = cx + pos[k][0], sy = cy + pos[k][1];
      const pref = Math.abs(pos[k][0]) > rx * .42 ? (pos[k][0] > 0 ? 0 : 1) : (pos[k][1] > 0 ? 2 : 3);
      let found: { blk: Block; c: number[]; b: Box4 } | null = null, softF: { blk: Block; c: number[]; b: Box4 } | null = null;
      for (const mode of [0, 1]) {
        for (const side of (pref === 0 ? [0, 1, 2, 3] : pref === 1 ? [1, 0, 2, 3] : pref === 2 ? [2, 3, 0, 1] : [3, 2, 1, 0])) {
          const avail = side === 0 ? RG.x1 - 4 - (sx + R + 7) : side === 1 ? sx - R - 7 - (RG.x0 + 4) : 2 * Math.min(sx - RG.x0 - 4, RG.x1 - 4 - sx);
          const mxw = Math.min(side > 1 ? 172 : 156, avail);
          if (mxw < 84) continue;
          const blk = mkBlock(it.o, it.l, focusN as Star, mxw, false);
          cands(sx, sy, R, blk, side, CT); const c = CT[0];
          const b: Box4 = [c[0] - 3, c[1] - 2, c[0] + blk.w + 3, c[1] + blk.h + 2];
          if (!hit(b)) { if (!crossed(b)) { found = { blk, c, b }; break; } else if (!softF) { blk.veil = true; softF = { blk, c, b }; } }
        }
        if (found) break;
        void mode;
      }
      if (!found) found = softF;
      if (!found) return false;
      boxes.push(found.b); res.push(found);
    }
    for (let k = 0; k < N; k++) {
      const it = items[k], f = res[k];
      it.ox = pos[k][0]; it.oy = pos[k][1]; it.blk = f.blk; it.bx = f.c[0] - (cx + pos[k][0]); it.by = f.c[1] - (cy + pos[k][1]); it.ra = f.c[2] === 1;
    }
    return true;
  }
  function updateMore() {
    const b = $('#more');
    if (!focusN || !FN.more) { b.classList.remove('on'); return; }
    (b.firstElementChild as HTMLElement).textContent = '+' + FN.more + ' ligações';
    b.setAttribute('aria-label', 'Mostrar mais ' + FN.more + ' ligações de ' + focusN.n);
    b.style.left = Math.round((RG.x0 + RG.x1) / 2 - b.offsetWidth / 2 || (RG.x0 + RG.x1) / 2 - 50) + 'px'; b.style.top = Math.round(RG.y1 - 46) + 'px';
    b.classList.add('on');
    const w = b.offsetWidth; if (w) b.style.left = Math.round((RG.x0 + RG.x1) / 2 - w / 2) + 'px';
  }

  /* ---------- drawText: names (full view) or relation blocks (focus) ---------- */
  const ALL: Star[] = new Array(MAXN);
  const hintEl = $('#hint');
  function drawText() {
    const cw = Math.round(W * DPR), ch = Math.round(H * DPR);
    if (txc.width !== cw || txc.height !== ch) { txc.width = cw; txc.height = ch; }
    tx.setTransform(DPR, 0, 0, DPR, 0, 0); tx.clearRect(0, 0, W, H); tx.textBaseline = 'alphabetic';
    BC = 0; RBn = 0; blkId = 0;
    for (let i = 0; i < MAXN; i++) {
      const n = NODES[i], j = i * 4;
      if (n.v > .4 && n.a > .6) { const r = n === SUN ? 38 : Math.min(12, Math.max(7, n.cr + 3)); SBX[j] = n.tsx - r; SBX[j + 1] = n.tsy - r; SBX[j + 2] = n.tsx + r; SBX[j + 3] = n.tsy + r; SBV[i] = 1; } else SBV[i] = 0;
    }
    // the hint is a box over the map: names keep out of it
    if (hintEl.classList.contains('on')) { const b = hintEl.getBoundingClientRect(), r = root.getBoundingClientRect(); reg(b.left - r.left, b.top - r.top, b.right - r.left, b.bottom - r.top); }
    LABK = RM ? 1 : 1 - Math.exp(-FDT / .09); PAK = RM ? 1 : 1 - Math.exp(-FDT / .12);
    if (focusN) { for (const g of GCAP) { g.a = 0; g.ok = 0; } DCAP.a = 0; DCAP.ok = 0; }
    if (focusN) drawFocusText(focusN, FN.items, FN.fb as Block, 1, false); else drawFullText();
    if (LF) drawFocusText(LF.f, LF.items, LF.fb, Math.max(0, 1 - LF.lt / .28), true);
    tx.globalAlpha = 1;
  }
  function labelTargets() {
    if (focusN) { for (const n of NODES) n.labT = 0; return; }
    const s = cam.s, N = RANKED.length, b0 = desk() ? 6 : 14, allow = b0 + Math.round((N - b0) * clamp((s - .75) / 1.7, 0, 1)); // phone: offer more names, the collision test keeps only those that fit
    for (const n of NODES) n.labT = (n.vT && ARR >= n.dl + .35 && (n.lead || n.rk < allow || n === hover)) ? 1 : 0;
  }
  // the few biggest constellations carry a caption; more would be noise
  const GCAP: GroupCap[] = GROUPS.map(() => ({ a: 0, x: 0, y: 0, ok: 0, nm: '', w: 0 }));
  const DCAP: GroupCap = { a: 0, x: 0, y: 0, ok: 0, nm: '', w: 0 };
  let dustBox: Box4 | null = null;
  function captionAt(gs: GroupCap, name: string, cs: number[][], alpha: number) {
    // each keeps its own fade and glides instead of popping
    tx.font = F_CAP; tx.letterSpacing = '1.6px'; const w = tx.measureText(name).width; tx.letterSpacing = '0px';
    let b: Box4 | null = null, px = 0, py = 0;
    // the spot used last frame is tried first: with many groups the first free spot flickered between neighbours
    const keep = gs.ok && gs.ci !== undefined && gs.ci < cs.length ? gs.ci : -1;
    for (let k = -1; k < cs.length && !b; k++) {
      const i = k < 0 ? keep : k; if (i < 0 || (k >= 0 && i === keep)) continue;
      const [qx, qy] = cs[i], c: Box4 = [qx - w / 2 - 3, qy - 8, qx + w / 2 + 3, qy + 5];
      if (free(c[0], c[1], c[2], c[3], -1, 2)) { b = c; px = qx; py = qy; gs.ci = i; }
    }
    if (b) { reg(b[0], b[1], b[2], b[3]); gs.nm = name; gs.w = w; if (!gs.ok) { gs.x = px; gs.y = py; gs.ok = 1; } else { gs.x += (px - gs.x) * LABK; gs.y += (py - gs.y) * LABK; } gs.a += (1 - gs.a) * PAK; }
    return !!b && alpha > 0;
  }
  function paintCaption(gs: GroupCap, col: number[], alpha: number, tintK: number) {
    if (gs.a > .03 && gs.nm) {
      const X = snap(gs.x + .8), Y = snap(gs.y + 3);
      tx.font = F_CAP; tx.letterSpacing = '1.6px'; tx.textAlign = 'center'; tx.globalAlpha = alpha * gs.a; tx.fillStyle = tint(col, tintK);
      tx.fillText(gs.nm, X, Y); tx.letterSpacing = '0px'; rec(gs.x - gs.w / 2, gs.y - 6, gs.x + gs.w / 2, gs.y + 5, gs.nm, ++blkId);
      return true;
    } else if (gs.a <= .03) gs.ok = 0;
    return false;
  }
  // a caption that can be tapped: it takes the camera to its group and, when stars are held back (+N), draws them
  function capAt(px: number, py: number): number {
    if (focusN) return -1;
    for (const g of CAPG) { const gs = GCAP[g]; if (gs.a > .3 && gs.nm && Math.abs(px - gs.x) < gs.w / 2 + 10 && Math.abs(py - gs.y) < 14) return g; }
    return -1;
  }
  function drawFullText() {
    const s = cam.s;
    // the one being dragged, then the sun and leaders, then by brightness
    const order = ALL; let c = 0; if (dragN) order[c++] = dragN; if (dragN !== SUN) order[c++] = SUN;
    for (const arr of GROUPN) for (const n of arr) if (n.lead && n !== dragN) order[c++] = n;
    for (const n of RANKED) if (!n.lead && n !== dragN) order[c++] = n;
    for (let i = 0; i < c; i++) {
      const n = order[i]; if (n.lab < .03 || n.v < .2) { n.lok = 0; n.pa = 0; continue; }
      placeName(n);
    }
    // quiet group captions, outside the clusters
    for (const g of CAPG) {
      const gi = GINFO[g], gs = GCAP[g];
      let want = s < 1.6 && gsw[g] >= .5;
      if (want) {
        let ux = gsx[g] - CX, uy = gsy[g] - CY; const ul = Math.hypot(ux, uy) || 1; ux /= ul; uy /= ul;
        const nm = (GROUP(g) + (HIDN[g] > 0 ? ' · +' + HIDN[g] : '')).toUpperCase(); tx.font = F_CAP; tx.letterSpacing = '1.6px'; const w = tx.measureText(nm).width; tx.letterSpacing = '0px';
        const d = gi.r * s * .98 + 14, dd = Math.min(d, Math.max(36, gi.r * s * .55));
        const lo = RG.x0 + w / 2 + 8, hi = RG.x1 - w / 2 - 8;
        const Cs = [[gsx[g] + ux * d * .8, gsy[g] + uy * d], [gsx[g], gsy[g] - d], [gsx[g], gsy[g] + d], [clamp(gsx[g] + ux * d * .8, lo, hi), gsy[g] + uy * d], [clamp(gsx[g], lo, hi), gsy[g] - d], [clamp(gsx[g], lo, hi), gsy[g] + d],
          [clamp(gsx[g] + ux * d, lo, hi), gsy[g] + uy * d * .7], [clamp(gsx[g] - d * .9, lo, hi), gsy[g]], [clamp(gsx[g] + d * .9, lo, hi), gsy[g]], [clamp(gsx[g], lo, hi), gsy[g] - dd], [clamp(gsx[g], lo, hi), gsy[g] + dd], [clamp(gsx[g], lo, hi), gsy[g] + d * 1.25], [clamp(gsx[g], lo, hi), gsy[g] - d * 1.25]];
        want = captionAt(gs, nm, Cs, 1);
      }
      if (!want) gs.a *= 1 - PAK;
      paintCaption(gs, GCOL[g], .55, .35);
    }
    drawDustCaption();
  }
  // "Sem ligação · N": the unlinked facts, a faint cloud with its own name; tapping it opens the list at that section
  function drawDustCaption() {
    let want = false;
    if (dustCap && DUSTN && cam.s < 1.6) {
      let n = 0; for (let i = 0; i < DUSTN; i++) if (DUSTV[i] > .5) n++;
      const nm = ('Sem ligação · ' + n).toUpperCase();
      tx.font = F_CAP; tx.letterSpacing = '1.6px'; const w = tx.measureText(nm).width; tx.letterSpacing = '0px';
      const lo = RG.x0 + w / 2 + 8, hi = RG.x1 - w / 2 - 8, x = clamp(dustCap.x, lo, hi), below = dustCap.y + 20, above = dustTop - 16;
      const Cs = [[x, below], [x, above], [x, below + 16], [x, above - 16], [clamp(dustCap.x + 80, lo, hi), below], [clamp(dustCap.x - 80, lo, hi), below]];
      want = captionAt(DCAP, nm, Cs, 1);
    }
    if (!want) DCAP.a *= 1 - PAK;
    if (paintCaption(DCAP, DUST_COL, .7, .3)) dustBox = [DCAP.x - DCAP.w / 2 - 14, DCAP.y - 20, DCAP.x + DCAP.w / 2 + 14, DCAP.y + 14]; else dustBox = null;
  }
  function cutTo(str: string, lim: number) { tx.font = F_NAME; let t = str; while (t.length > 4 && tx.measureText(t).width > lim) t = t.slice(0, -1).trimEnd(); return t === str ? t : t + '…'; }
  function drawLabel(n: Star, al: number) {
    const x = snap(n.tsx + n.lrx), y = snap(n.tsy + n.lry), w = n.lw;
    halo(n.lstr, x, y + 12, F_NAME, n === SUN ? '#fff3d6' : n.tc, al * (n === hover ? 1 : .94), 'left');
    rec(x, y, x + w, y + 16, n.lstr, ++blkId);
  }
  function placeName(n: Star) {
    // whole name first; only when there is no room anywhere around the star, a shortened one (with an ellipsis)
    const dk = desk() ? 1 : 2; if (!n.nw || n.nk !== dk) { n.nk = dk; n.ln = cutTo(n.n, dk === 1 ? 320 : 176); n.nw = mw(n.ln, F_NAME); n.sl = cutTo(n.n, 120); n.sw = mw(n.sl, F_NAME); }
    const h = 16, r = n.cr + (n === SUN ? 16 : 3), al = n.lab * n.v;
    const sx = n.tsx, sy = n.tsy, first = n === SUN ? 2 : n.lp;
    for (let v = 0; v < 2; v++) {
      const str = v ? n.sl : n.ln, w = v ? n.sw : n.nw; if (v && str === n.ln) break;
      const C = [[sx + r + 5, sy - h / 2, 0], [sx - r - 5 - w, sy - h / 2, 1], [sx - w / 2, sy + r + 4, 2], [sx - w / 2, sy - r - 4 - h, 3],
        [sx + r + 3, sy + 3, 4], [sx + r + 3, sy - h - 3, 5], [sx - r - 3 - w, sy + 3, 6], [sx - r - 3 - w, sy - h - 3, 7],
        [sx + r + 16, sy - h / 2, 8], [sx - r - 16 - w, sy - h / 2, 9], [sx - w / 2, sy + r + 18, 10], [sx - w / 2, sy - r - 18 - h, 11]];
      for (let i = 0; i < 12; i++) {
        const c = C[(first + i) % 12], b0 = c[0] - 3, b1 = c[1], b2 = c[0] + w + 3, b3 = c[1] + h;
        if (free(b0, b1, b2, b3, n.ix, (c[2] === n.lp && n.lok) ? -2.5 : (n.lok || n.pa > .05 ? 2.5 : 0))) {
          const changed = !!n.lok && n.lp !== c[2];
          n.lp = c[2]; reg(b0, b1, b2, b3);
          const rx = c[0] - sx, ry = c[1] - sy; // a name that changes side never glides across other text: it appears on the new side
          if (!n.lok || changed) { n.lrx = rx; n.lry = ry; n.lok = 1; n.pa = 0; } else { n.lrx += (rx - n.lrx) * LABK; n.lry += (ry - n.lry) * LABK; }
          n.lstr = str; n.lw = w; n.pa += (1 - n.pa) * PAK;
          drawLabel(n, al * n.pa);
          return true;
        }
      }
    }
    if (n.pa > .03 && n.lstr) { n.pa *= 1 - PAK; drawLabel(n, al * n.pa); }
    return false;
  }
  function veilRect(x0: number, y0: number, x1: number, y1: number, al: number) {
    const vw = (x1 - x0) / 2 + 18, vh = (y1 - y0) / 2 + 12;
    tx.save(); tx.translate((x0 + x1) / 2, (y0 + y1) / 2); tx.scale(vw, vh);
    const gr = tx.createRadialGradient(0, 0, 0, 0, 0, 1); gr.addColorStop(0, 'rgba(6,10,22,.86)'); gr.addColorStop(.62, 'rgba(6,10,22,.74)'); gr.addColorStop(1, 'rgba(6,10,22,0)');
    tx.globalAlpha = al; tx.fillStyle = gr; tx.fillRect(-1, -1, 2, 2); tx.restore();
  }
  function drawFocusText(f: Star, items: Item[], fb: Block | null, GA: number, ghost: boolean) {
    if (fb) {
      const s0 = ghost ? 1 : easeO((focT - .05) / .3);
      const x = snap(f.tsx + (fb.bx as number)), y = snap(f.tsy + (fb.by as number) + (1 - s0) * 6), bx0 = x - 3, by0 = y - 2, bx1 = x + fb.w + 3, by1 = y + fb.h + 2;
      if (ghost || free(bx0, by0, bx1, by1, f.ix)) {
        if (!ghost) reg(bx0, by0, bx1, by1);
        if (fb.veil) veilRect(bx0, by0, bx1, by1, f.v * GA * s0);
        drawBlock(fb, x, y, f.v * GA * s0, !!fb.ra);
      }
    }
    for (let k = 0; k < items.length; k++) {
      const it = items[k], o = it.o; if (o.v < .3) continue;
      const s0 = ghost ? 1 : easeO((focT - .16 - k * .05) / .3); if (s0 <= 0) continue;
      const blk = it.blk, x = snap(o.tsx + it.bx), y = snap(o.tsy + it.by + (1 - s0) * 7), b0 = x - 3, b1 = y - 2, b2 = x + blk.w + 3, b3 = y + blk.h + 2, al = o.v * Math.min(1, o.a) * GA * s0;
      if (ghost || free(b0, b1, b2, b3, o.ix)) { if (!ghost) reg(b0, b1, b2, b3); if (blk.veil) veilRect(b0, b1, b2, b3, al * .9); drawBlock(blk, x, y, al, it.ra); }
      else {
        // name only
        const nb: Block = Object.assign({}, blk, { chip: null, h: blk.h - 21 }); const nb2 = y + nb.h + 2;
        if (free(b0, b1, b2, nb2, o.ix)) { reg(b0, b1, b2, nb2); drawBlock(nb, x, y, al, it.ra); }
      }
    }
    if (!ghost && hover && hover !== f && hover.v > .3 && !hover.pg) { hover.labT = 1; hover.lab = 1; placeName(hover); }
  }

  /* ---------- focus / fit ---------- */
  const sheetEl = $('#sheet'), sheadEl = $('#shead'), sbodyEl = $('#sbody'), pillEl = $('#pill'), tlEl = $('#tl');
  const resetEl = $('#reset');
  function updReset() { resetEl.classList.toggle('on', !focusN && movedCount() > 0); }
  on(resetEl, 'click', goHome);
  const listBody = $('#listBody'), qEl = $<HTMLInputElement>('#q'), resEl = $('#res'), bTl = $('#bTl'), bList = $('#bList'), bSearch = $('#bSearch'), tlr = $<HTMLInputElement>('#tlr'), tlLbl = $('#tlLbl'), tlInfo = $('#tlInfo'), liveEl = $('#live');
  let prevCam: Prev | null = null;
  const announce = (t: string) => { liveEl.textContent = ''; later(() => { liveEl.textContent = t; }, 30); };
  const peekH2 = () => 112;
  function setSheet(state: 'peek' | 'mid' | 'full') {
    sheetState = state;
    const d = desk();
    if (!sheetOpen) { sheetH = 0; sheetEl.classList.remove('on'); sheetEl.style.height = d ? '' : '0px'; }
    else { sheetH = d ? 1 : (state === 'peek' ? peekH2() : state === 'full' ? fullH() : midH()); sheetEl.classList.add('on'); sheetEl.style.height = d ? '' : sheetH + 'px'; }
    const b = root.classList;
    b.toggle('sheet-open', sheetOpen); b.toggle('sheet-peek', sheetOpen && state === 'peek'); b.toggle('sheet-mid', sheetOpen && state === 'mid'); b.toggle('sheet-full', sheetOpen && state === 'full');
    sheetEl.classList.toggle('peek', sheetOpen && state === 'peek');
    root.style.setProperty('--pillb', (sheetOpen && state === 'peek' && !d) ? (sheetH + 12) + 'px' : '14px');
    kick();
  }
  // Stars beyond the first SHOWN of a group wait out of sight; focusing one, opening its group or tapping +N draws them all.
  function expandGroup(g: number) {
    if (g < 0 || EXPANDED.has(g)) return;
    EXPANDED.add(g);
    const fresh = GROUPN[g].filter(n => n.hid);
    for (const n of fresh) n.hid = false;
    if (layoutAsp) buildLayout(layoutAsp, true);
    for (const n of fresh) { n.dx = n.cx = n.tx = n.x; n.dy = n.cy = n.ty = n.y; n.dz = n.tz = n.z; }
    applyTime();
    if (fresh.length) announce(GROUPS[g].caption + ': ' + fresh.length + ' estrelas a mais.');
  }
  // Flies to a group of the map, drawing all its stars; a group with no place of its own (its stars sit in their families) opens in the list.
  function openGroup(g: number) {
    if (focusN || sheetOpen) clearFocus(true);
    expandGroup(g);
    const G = GINFO[g], bw = G.r * 2 * 1.08 + 60;
    const s = clamp(Math.min((RG.x1 - RG.x0 - (desk() ? 40 : 96)) / bw, (RG.y1 - RG.y0 - 10) / bw) * .97, MIN_S, 1.8);
    flyTo(G.cx, G.cy, GZ[g], s, 700); kick(2500);
  }
  function openGroupRef(ref: number) {
    const r = scene.all[ref]; if (!r) return;
    if (r.g >= 0) openGroup(r.g); else openList('lg-' + ref);
  }
  function focus(n: Star | undefined) {
    if (!n || n.s > M) return;
    if (n.hid) expandGroup(n.g);
    if (!n.vT) return;
    if (!focusN) prevCam = { x: cam.x, y: cam.y, z: cam.z, s: cam.s };
    if (focusN && focusN !== n) snapFocus();
    if (focusN !== n) { stopGlides(); for (const m of NODES) { m.qx = m.qy = m.qvx = m.qvy = 0; } focT = 0; }
    FA = { x: n.x + n.ox, y: n.y + n.oy };
    focusN = n; FN.start = 0; sheetOpen = true; hover = null; hintOff();
    closeSearch();
    setSheet(sheetOpen && sheetState === 'full' ? 'mid' : (sheetState || 'mid'));
    renderSheet(n, true); calcRegion(); retarget();
    flyTo(n.x + n.ox, n.y + n.oy, n.z, FS, 700); vib(6);
    announce(n.n + ': ' + n.cnt + ' fatos e ' + FN.total + ' ligações.');
    bList.blur(); kick(2500);
    options.onFocus?.(n.id);
  }
  function clearFocus(noFly?: boolean) {
    if (!focusN && !sheetOpen) return;
    if (focusN) { snapFocus(); stopGlides(); for (const m of NODES) { m.qx = m.qy = m.qvx = m.qvy = 0; } }
    focusN = null; sheetOpen = false; setSheet(sheetState); calcRegion(); retarget(); updateMore();
    if (!noFly && prevCam) flyTo(prevCam.x, prevCam.y, prevCam.z, prevCam.s, 560);
    prevCam = null; kick(2500);
    options.onFocus?.(null);
  }
  function snapFocus() { if (focusN && FN.fb) LF = { f: focusN, items: FN.items, fb: FN.fb, lt: 0 }; }
  function computeFit() {
    let x0 = 1e9, y0 = 1e9, x1 = -1e9, y1 = -1e9, c = 0;
    for (const n of NODES) { if (!n.vT) continue; c++; const X = n.x + n.ox, Y = n.y + n.oy; x0 = Math.min(x0, X); x1 = Math.max(x1, X); y0 = Math.min(y0, Y); y1 = Math.max(y1, Y); }
    for (let i = 0; i < DUSTN; i++) { if (!DUSTVT[i]) continue; c++; x0 = Math.min(x0, DUSTI.cx - DUSTI.r * .7); x1 = Math.max(x1, DUSTI.cx + DUSTI.r * .7); y0 = Math.min(y0, DUSTI.cy - DUSTI.r * .7); y1 = Math.max(y1, DUSTI.cy + DUSTI.r * .7); break; }
    if (!c) return { x: 0, y: 0, s: 1 };
    const bw = (x1 - x0) * 1.08 + 60, bh = (y1 - y0) * 1.08 + 80; // a little air: depth makes the near stars stand further out
    const s = clamp(Math.min((RG.x1 - RG.x0 - (desk() ? 40 : 96)) / bw, (RG.y1 - RG.y0 - 10) / bh) * .97, MIN_S, 1.8);
    return { x: (x0 + x1) / 2, y: (y0 + y1) / 2, s };
  }
  function fitAll() {
    clearFocus(true); uYawT = 0; uPitT = 0;
    const f = computeFit(); flyTo(f.x, f.y, 0, f.s, 620);
  }

  /* ---------- sheet content ---------- */
  // told: from the first time it was told when the server says so; an older server only has the last time
  const who = (f: SceneFact) => (f.told ? (f.w ? f.w + ' contou em ' : 'Contado em ') + mLabel(f.i) + (f.l !== null ? ' · confirmado em ' + mLabel(f.l) : '') : (f.w ? f.w + ' contou · ' : '') + mLabel(f.i));
  const line = (f: SceneFact): FactLine => ({ t: f.t, who: who(f), u: f.u, happened: f.h, ended: f.x });
  const seen = (l: Thread) => l.s <= M && l.a.s <= M && l.b.s <= M;   // exists at the chosen month, drawn or not
  function relTag(l: Thread) {
    const p: string[] = []; if (l.t === 'i') p.push('incerto');
    if (isEnded(l, M)) p.push(l.e !== null && M >= l.e ? 'terminou em ' + mLabel(l.e) : 'terminou');
    return p.join(' · ') || (l.t === 'f' ? 'certo' : '');
  }
  const yearOf = (i: number) => Math.floor((i + MES0) / 12);
  const EXTRA = new Map<Star, SceneExtra>();
  async function loadRest(n: Star) {
    if (!options.loadEntity || EXTRA.has(n)) return;
    const more = await options.loadEntity(n.id).catch(() => null);
    if (dead || !more) { if (!dead) announce('Não foi possível carregar o resto agora.'); return; }
    EXTRA.set(n, more); n.F = more.F; n.M = more.M; n.tf = Math.max(n.tf, n.F.length);
    applyTime(); if (focusN === n) renderSheet(n);
  }
  function renderSheet(n: Star, anim?: boolean) {
    const facts = n.F.filter(f => f.i <= M);
    const order = new Map<Star, number>(); FN.list.forEach((e, i) => order.set(e.o, i));
    const rels: Array<[Thread, Star]> = [];
    for (const l of LINKS) { if (!seen(l)) continue; if (l.a === n) rels.push([l, l.b]); else if (l.b === n) rels.push([l, l.a]); }
    rels.sort((p, q) => (order.get(p[1]) ?? 999) - (order.get(q[1]) ?? 999));
    const drawnIds = new Set(rels.map(([l]) => l.id));
    const more = (EXTRA.get(n)?.rels ?? []).filter(r => !drawnIds.has(r.id) && BY[r.other] && BY[r.other].s <= M);
    const kk = n === SUN ? 'voce' : n.k;
    sheetEl.style.setProperty('--kc', n.kc);
    const byY = new Map<number, typeof facts>(); for (const f of facts) { const y = yearOf(f.i); byY.set(y, [...(byY.get(y) ?? []), f]); }
    const d: SheetData = {
      name: n.n, tag: kindLine(n), glyph: LOOK[kk].ic, facts: facts.length, links: rels.length, monthNote: M < MAXM ? ' · em ' + mLabel(M) : '',
      years: [...byY].sort((a, b) => b[0] - a[0]).map(([year, arr]) => ({ year, items: arr.sort((a, b) => b.i - a.i).map(line) })),
      rels: [...rels.map(([l, o]) => ({
        id: o.id, name: o.n, kc: o.kc, glyph: LOOK[o === SUN ? 'voce' : o.k].ic,
        sentence: l.sentence ?? (l.a === n ? n.n + ' ' + l.r + ' ' + o.n : o.n + ' ' + l.r + ' ' + n.n), tag: relTag(l), soft: l.t === 'i', ended: isEnded(l, M)
      })), ...more.map(r => ({
        id: r.other, name: BY[r.other].n, kc: BY[r.other].kc, glyph: LOOK[BY[r.other] === SUN ? 'voce' : BY[r.other].k].ic,
        sentence: r.sentence ?? n.n + ' ' + r.phrase + ' ' + BY[r.other].n, tag: r.ended ? 'terminou' : r.soft ? 'incerto' : '', soft: r.soft, ended: r.ended
      }))],
      mentions: n.M.filter(f => f.i <= M).sort((a, b) => b.i - a.i).map(line),
      also: n.gs.filter(i => i !== (n.g >= 0 ? GROUPS[n.g].ref : -1) && scene.all[i] && !scene.all[i].family).map(i => ({ key: scene.all[i].key, label: scene.all[i].caption })),
      totalNote: (n.tf > n.F.length || (n.tl > rels.length + more.length)) && !EXTRA.has(n) ? 'O mapa trouxe só ' + (n.tf > n.F.length ? n.F.length + ' de ' + n.tf + ' fatos' : rels.length + ' de ' + n.tl + ' ligações') + ' desta estrela.' : '',
      canLoad: !!options.loadEntity && !EXTRA.has(n)
    };
    sheadEl.innerHTML = sheetHeadHtml(d);
    sbodyEl.innerHTML = sheetBodyHtml(d);
    sbodyEl.scrollTop = 0;
    sbodyEl.classList.toggle('anim', !!anim); sheetEl.classList.toggle('anim', !!anim);
    if (anim) sbodyEl.querySelectorAll<HTMLElement>('h3,li,.meta2').forEach((el, i) => el.style.setProperty('--i', String(Math.min(i, 14))));
  }
  on(sheetEl, 'click', (e: MouseEvent) => {
    const t = e.target as HTMLElement;
    const chip = t.closest<HTMLElement>('[data-group]'); if (chip) { openGroupRef(GKEY.get(chip.dataset.group as string) ?? -1); return; }
    const rel = t.closest<HTMLElement>('[data-id]'); if (rel) { focus(BY[rel.dataset.id as string]); return; }
    const act = t.closest<HTMLElement>('[data-act]'); if (!act) return;
    if (act.dataset.act === 'close') clearFocus();
    else if (act.dataset.act === 'load' && focusN) void loadRest(focusN);
  });
  // bottom sheet: drag the handle or the header between three heights
  let sdrag: { y: number; h: number; t: number; ly: number; lt: number; v: number; cur?: number } | null = null;
  const gz = $('#gz');
  on(gz, 'pointerdown', (e: PointerEvent) => {
    if (desk() || (e.target as HTMLElement).closest('button')) return;
    sdrag = { y: e.clientY, h: sheetH, t: performance.now(), ly: e.clientY, lt: performance.now(), v: 0 }; gz.setPointerCapture(e.pointerId); sheetEl.classList.add('drag');
  });
  on(gz, 'pointermove', (e: PointerEvent) => {
    if (!sdrag) return; const now = performance.now();
    let h = sdrag.h + (sdrag.y - e.clientY); if (h > fullH()) h = fullH() + (h - fullH()) * .22 / (1 + (h - fullH()) / 60); h = Math.max(50, h); sheetEl.style.height = h + 'px'; // past the top it resists
    const iv = (e.clientY - sdrag.ly) / Math.max(1, now - sdrag.lt); sdrag.v = sdrag.v * .5 + iv * .5; sdrag.ly = e.clientY; sdrag.lt = now; sdrag.cur = h;
  });
  function endSheetDrag() {
    if (!sdrag) return; const d = sdrag; sdrag = null; sheetEl.classList.remove('drag');
    const h = d.cur || d.h, v = (performance.now() - d.lt > 90) ? 0 : d.v; const hs = [peekH2(), midH(), fullH()], names: Array<'peek' | 'mid' | 'full'> = ['peek', 'mid', 'full'];
    let i = 0, bd = 1e9; hs.forEach((x, k) => { const dd = Math.abs(x - (h - v * 220)); if (dd < bd) { bd = dd; i = k; } });
    if (h < peekH2() * .82 && v > -.2 || (v > 1.1 && sheetState === 'peek')) { clearFocus(); return; }
    setSheet(names[i]); calcRegion(); retarget(); kick(2000);
  }
  on(gz, 'pointerup', endSheetDrag); on(gz, 'pointercancel', endSheetDrag);

  /* ---------- timeline ---------- */
  const dLo = $('#dLo'), dHi = $('#dHi'), dHiW = $('#dHiW');
  (function density() {
    const c = new Float32Array(MAXM + 1);
    for (const n of NODES) { if (n.s <= MAXM) c[n.s] += 2; for (const f of n.F) if (f.i <= MAXM) c[f.i] += 1; }
    for (const m of DUSTM) if (m <= MAXM) c[m] += 1;
    const sm = new Float32Array(MAXM + 1); let mx = 0;
    for (let i = 0; i <= MAXM; i++) { let s = 0, w = 0; for (let k = -2; k <= 2; k++) { const j = i + k; if (j >= 0 && j <= MAXM) { const ww = 3 - Math.abs(k); s += c[j] * ww; w += ww; } } sm[i] = s / w; mx = Math.max(mx, sm[i]); }
    let d = 'M0,30'; for (let i = 0; i <= MAXM; i++) d += ' L' + (i / MAXM * 100).toFixed(2) + ',' + (29 - 26 * Math.pow(mx ? sm[i] / mx : 0, .8)).toFixed(2);
    d += ' L100,30 Z'; dLo.setAttribute('d', d); dHi.setAttribute('d', d);
  })();
  tlr.max = String(MAXM);
  function setM(m: number) {
    M = clamp(m | 0, 0, MAXM); applyTime();
    const past = M < MAXM;
    const lt = past ? mLabel(M) : 'Hoje · ' + mLabel(MAXM); if (tlLbl.textContent !== lt) { tlLbl.textContent = lt; tlLbl.classList.remove('tick'); void tlLbl.offsetWidth; tlLbl.classList.add('tick'); } tlEl.classList.toggle('past', past);
    dHiW.style.clipPath = 'inset(0 ' + ((1 - M / MAXM) * 100).toFixed(2) + '% 0 0)';
    let nn = 0, ll = 0, ended = 0; for (const n of NODES) if (n.s <= M) nn++; for (const l of LINKS) if (seen(l)) { ll++; if (isEnded(l, M)) ended++; }
    tlInfo.textContent = nn + (nn === 1 ? ' estrela · ' : ' estrelas · ') + ll + (ll === 1 ? ' ligação' : ' ligações') + (ended ? ' · ' + ended + (ended === 1 ? ' terminada' : ' terminadas') : '');
    if (focusN && !focusN.vT) { clearFocus(); } else if (focusN) { renderSheet(focusN); }
    if (!listEl.hidden) buildList();
    tlr.value = String(M);
  }
  on(tlr, 'input', () => setM(+tlr.value));
  on($('#tlNow'), 'click', () => setM(MAXM));
  function setTl(on_: boolean) {
    tlOpen = on_; tlEl.classList.toggle('on', on_); bTl.setAttribute('aria-pressed', String(on_));
    tlEl.toggleAttribute('inert', !on_);
    if (!on_) setM(MAXM); else setM(M);
    kick();
  }
  on(bTl, 'click', () => { setTl(!tlOpen); });

  /* ---------- list ---------- */
  const PT = new Intl.Collator('pt');
  const LIST_ORDER = ['pessoa', 'animal', 'organizacao', 'projeto', 'lugar', 'jogo', 'coisa', 'evento', 'neutro'];
  const factsAndLinks = (n: Star, counts: Map<Star, number>) => { const nr = counts.get(n) ?? 0; return n.cnt + (n.cnt === 1 ? ' fato' : ' fatos') + ' · ' + nr + (nr === 1 ? ' ligação' : ' ligações'); };
  function buildList() {
    const sections: ListData['sections'] = []; let total = 0;
    const counts = new Map<Star, number>(); for (const l of LINKS) if (seen(l)) { counts.set(l.a, (counts.get(l.a) ?? 0) + 1); counts.set(l.b, (counts.get(l.b) ?? 0) + 1); }
    if (scene.serverGroups) {
      // one section per group (a star is listed in each of its groups); stars with no group of the server come under their family. Totals count each star once.
      const listed = new Set<Star>();
      const row = (n: Star) => ({ id: n.id, name: n.n, kc: n.kc, glyph: LOOK[n.k].ic, meta: factsAndLinks(n, counts), group: '' });
      const order = (a: Star, b: Star) => b.cnt - a.cnt || PT.compare(a.n, b.n);
      const members = (ix: number, skipListed: boolean) => scene.all[ix].members.map(i => NODES[i]).filter(n => n && n.s <= M && n !== SUN && !(skipListed && listed.has(n))).sort(order);
      scene.all.forEach((ref, ix) => { if (ref.family) return; const items = members(ix, false); if (!items.length) return; items.forEach(n => listed.add(n)); sections.push({ id: 'lg-' + ix, title: ref.caption, items: items.map(row) }); });
      scene.all.forEach((ref, ix) => { if (!ref.family) return; const items = members(ix, true); if (!items.length) return; items.forEach(n => listed.add(n)); sections.push({ id: 'lg-' + ix, title: ref.caption, items: items.map(row) }); });
      total = listed.size;
    } else for (const k of LIST_ORDER) {
      const items = NODES.filter(n => n.k === k && n.s <= M && n !== SUN).sort((a, b) => b.cnt - a.cnt || PT.compare(a.n, b.n));
      if (!items.length) continue; total += items.length;
      sections.push({
        title: k === 'neutro' ? 'Outros' : LOOK[k].plural,
        items: items.map(n => ({ id: n.id, name: n.n, kc: n.kc, glyph: LOOK[k].ic, meta: factsAndLinks(n, counts), group: GROUP(n.g) }))
      });
    }
    if (SUN.vT) total++;
    const unlinked: FactLine[] = []; scene.dust.forEach((f, i) => { if (DUSTM[i] <= M) unlinked.push({ t: f.t, who: who(f), u: false }); });
    listBody.innerHTML = listHtml({ sub: '', sections, unlinked });
    $('#listSub').textContent = total + (total === 1 ? ' estrela' : ' estrelas') + (M < MAXM ? ' em ' + mLabel(M) : '') + (unlinked.length ? ' · ' + unlinked.length + ' sem ligação' : '');
  }
  let listT: ReturnType<typeof setTimeout> | 0 = 0;
  // only what is on screen when it opens animates (the first rows): a list of a thousand rows must not start a thousand animations
  const stagger = (r: HTMLElement, sel: string) => { r.querySelectorAll<HTMLElement>(sel).forEach((el, i) => { if (i <= 24) { el.style.setProperty('--i', String(Math.min(i, 16))); el.classList.add('st'); } else el.classList.remove('st'); }); };
  // while the list is open it is the only thing reachable: the rest of the map is inert, for the screen reader and the keyboard
  function setModal(on_: boolean) {
    for (const el of Array.from(root.children) as HTMLElement[]) { if (el === listEl || el.classList.contains('sr')) continue; el.toggleAttribute('inert', on_ || (el === tlEl && !tlOpen)); }
    options.onModal?.(on_);
  }
  function openList(section?: string) {
    if (listT) clearTimeout(listT); closeSearch(); buildList(); listEl.hidden = false; listEl.scrollTop = 0; stagger(listEl, 'h3,li,.lg'); setModal(true);
    requestAnimationFrame(() => requestAnimationFrame(() => { if (!dead) listEl.classList.add('on'); }));
    const target = section ? $('#' + section) : null;
    if (target) later(() => target.scrollIntoView({ block: 'start' }), 60);
    $('#listClose').focus({ preventScroll: true });
  }
  function hideList() { listEl.classList.remove('on'); if (listT) clearTimeout(listT); setModal(false); listT = setTimeout(() => { if (!listEl.classList.contains('on')) { listEl.hidden = true; kick(); } }, 300); kick(); }
  function closeList() { hideList(); bList.focus({ preventScroll: true }); }
  on(bList, 'click', () => openList());
  on($('#listClose'), 'click', closeList);
  on(listBody, 'click', (e: MouseEvent) => { const b = (e.target as HTMLElement).closest<HTMLElement>('[data-id]'); if (!b) return; hideList(); focus(BY[b.dataset.id as string]); });

  /* ---------- search ---------- */
  let resSel = 0, inT: ReturnType<typeof setTimeout> | 0 = 0, morphT: ReturnType<typeof setTimeout> | 0 = 0;
  const GROUP_ICON = 'M7 8.5a2.5 2.5 0 1 0 0 .01M17 6.5a2.5 2.5 0 1 0 0 .01M13 16.5a2.5 2.5 0 1 0 0 .01M9 9l2.8 5.4M14.8 7.8l-1.2 6.6';
  const NAMES_N = scene.nodes.map(n => ({ n: norm(n.n), a: n.al.map(norm) }));
  function showResults() {
    const t = norm(qEl.value.trim());
    if (!t) { resEl.hidden = true; resEl.innerHTML = ''; resEl.classList.remove('in'); return; }
    const wasHidden = resEl.hidden;
    const hits = NODES.filter(n => n.s <= M && (NAMES_N[n.ix].n.includes(t) || NAMES_N[n.ix].a.some(a => a.includes(t)))).sort((a, b) => (NAMES_N[a.ix].n.startsWith(t) ? 0 : 1) - (NAMES_N[b.ix].n.startsWith(t) ? 0 : 1) || b.cnt - a.cnt || a.ix - b.ix).slice(0, 6);
    resSel = 0;
    // groups are found by name too, the featured ones first, so a group that is not drawn can still be opened
    const gh = scene.all.map((r, i) => ({ r, i })).filter(e => norm(e.r.caption).includes(t) && e.r.members.some(i => NODES[i] && NODES[i].s <= M))
      .sort((p, q) => Number(q.r.featured) - Number(p.r.featured) || q.r.members.length - p.r.members.length || p.i - q.i).slice(0, 3);
    const items: ResultItem[] = [
      ...gh.map(({ r }) => ({ id: '', group: r.key, name: r.caption, kc: '#9db4f5', glyph: GROUP_ICON, meta: 'Grupo · ' + r.members.filter(i => NODES[i] && NODES[i].s <= M).length + ' estrelas' })),
      ...hits.map(h => ({ id: h.id, name: h.n, kc: h.kc, glyph: LOOK[h === SUN ? 'voce' : h.k].ic, meta: (h.kindName ?? 'Memória') + (GROUP(h.g) ? ' · ' + GROUP(h.g) : '') }))
    ];
    resEl.innerHTML = resultsHtml(items, M < MAXM); resEl.hidden = false;
    if (wasHidden) { resEl.classList.add('in'); stagger(resEl, 'button,.none'); if (inT) clearTimeout(inT); inT = setTimeout(() => resEl.classList.remove('in'), 600); }
    qEl.setAttribute('aria-expanded', 'true');
  }
  function morphPill(fn: () => void) { // the pill grows into the search field (and shrinks back) instead of swapping
    if (RM) { fn(); return; }
    const w0 = pillEl.offsetWidth; pillEl.style.width = ''; fn(); const w1 = pillEl.offsetWidth;
    if (!w0 || !w1 || w0 === w1) return;
    pillEl.style.transition = 'none'; pillEl.style.width = w0 + 'px'; void pillEl.offsetWidth; pillEl.style.transition = ''; pillEl.style.width = w1 + 'px';
    if (morphT) clearTimeout(morphT); morphT = setTimeout(() => { pillEl.style.width = ''; }, 460);
  }
  function openSearch() { if (!pillEl.classList.contains('searching')) morphPill(() => pillEl.classList.add('searching')); qEl.focus(); hintEl.classList.remove('on'); kick(); }
  function closeSearch() { if (pillEl.classList.contains('searching')) morphPill(() => pillEl.classList.remove('searching')); qEl.value = ''; qEl.blur(); qEl.setAttribute('aria-expanded', 'false'); resEl.hidden = true; resEl.innerHTML = ''; resEl.classList.remove('in'); }
  on(bSearch, 'click', openSearch);
  on($('#qx'), 'click', () => closeSearch());
  on(qEl, 'input', showResults);
  const pick = (i: number, bs: HTMLElement[]) => { bs.forEach((b, k) => { b.classList.toggle('sel', k === i); b.setAttribute('aria-selected', String(k === i)); }); if (bs[i]) qEl.setAttribute('aria-activedescendant', bs[i].id); };
  on(qEl, 'keydown', (e: KeyboardEvent) => {
    const bs = Array.from(resEl.querySelectorAll<HTMLElement>('[data-id],[data-group]'));
    bs.forEach((b, k) => { b.id = 'mm-hit-' + k; });
    if (e.key === 'Enter') { const b = bs[resSel] || bs[0]; if (b) b.click(); e.preventDefault(); }
    else if (e.key === 'ArrowDown' || e.key === 'ArrowUp') { if (bs.length) { resSel = (resSel + (e.key === 'ArrowDown' ? 1 : -1) + bs.length) % bs.length; pick(resSel, bs); } e.preventDefault(); }
    else if (e.key === 'Escape') { closeSearch(); e.stopPropagation(); }
  });
  on(resEl, 'click', (e: MouseEvent) => {
    const b = (e.target as HTMLElement).closest<HTMLElement>('[data-id],[data-group]'); if (!b) return;
    if (b.dataset.group) { const ref = GKEY.get(b.dataset.group) ?? -1; closeSearch(); openGroupRef(ref); return; }
    const n = BY[b.dataset.id as string]; closeSearch(); focus(n);
  });
  on($('#more'), 'click', () => { snapFocus(); focT = 0; for (const m of NODES) { m.qx = m.qy = m.qvx = m.qvy = 0; m.act = m.hm ? m.act : 0; } FN.start += FN.N; retarget(); kick(2000); announce('Mais ligações de ' + (focusN ? focusN.n : '')); });

  /* ---------- pointer: pan, pinch (+twist tilts), tap, wheel ---------- */
  const PTR = new Map<number, { x: number; y: number; tm: number }>(); let lastTap: { t: number; x: number; y: number } | null = null, lastInput = 0;
  const hintOff = () => { root.classList.add('used', 'calm'); hintEl.classList.remove('on'); hintShown = true; };
  function nodeAt(px: number, py: number) {
    let best: Star | null = null, bs = 1e9;
    for (const n of NODES) {
      if (n.v < .4) continue;
      const d = Math.hypot(px - n.sx, py - n.sy), R = Math.max(n === SUN ? 30 : 23, n.cr + 10);
      if (d < R && d < bs) { bs = d; best = n; }
    }
    return best;
  }
  // the dust and its caption: tapping them opens the list at "Sem ligação"
  function dustAt(px: number, py: number) {
    if (focusN || !dustCap) return false;
    if (dustBox && px > dustBox[0] && px < dustBox[2] && py > dustBox[1] && py < dustBox[3]) return true;
    proj(DUSTI.cx, DUSTI.cy, 0); return Math.hypot(px - PX, py - PY) < DUSTI.r * cam.s * .7 && DUSTV[0] > -1 && DUSTN > 0;
  }
  on(txc, 'pointerdown', (e: PointerEvent) => {
    hintOff(); root.classList.remove('kb'); if (e.pointerType === 'mouse') txc.focus({ preventScroll: true }); // touch: no focus ring
    try { txc.setPointerCapture(e.pointerId); } catch { /* the pointer is gone */ }
    PTR.set(e.pointerId, { x: e.clientX, y: e.clientY, tm: performance.now() });
    lastInput = performance.now(); zmom = null; hover = null; txc.style.cursor = 'grabbing';
    let back: Glide | null = null;
    if (glide) { back = glide; vx = -cv.x * cam.s; vy = -cv.y * cam.s; zc = { l: cv.l, z: cv.z }; glide = null; } // a touch catches the flight: it carries on with its speed, then brakes under the finger
    if (PTR.size === 1) {
      const nd = nodeAt(e.clientX, e.clientY);
      gest = { mode: 'tap', down: performance.now(), sx: e.clientX, sy: e.clientY, node: nd, moved: 0, rot: e.button === 2 || e.shiftKey, d: 0, ang: 0, mx: 0, my: 0, zv: 0, t: 0, back }; panning = true;
      if (nd) { nd.pkT = Math.max(nd.pkT, .35); if (nd.act && !nd.hm) nd.ovx = nd.ovy = nd.qvx = nd.qvy = 0; } // a gliding star stops under the finger
    }
    else if (PTR.size === 2) { zc = null; dragEnd(); if (gest && gest.node) gest.node.pkT = 0; const [a, b] = [...PTR.values()]; gest = { mode: 'pinch', down: 0, sx: 0, sy: 0, node: null, moved: 0, rot: false, d: Math.hypot(a.x - b.x, a.y - b.y), ang: Math.atan2(b.y - a.y, b.x - a.x), mx: (a.x + b.x) / 2, my: (a.y + b.y) / 2, zv: 0, t: performance.now(), back: gest ? gest.back : back }; rotating = true; vx = vy = 0; }
    kick(2000);
  });
  on(txc, 'contextmenu', (e: Event) => e.preventDefault());
  on(txc, 'pointermove', (e: PointerEvent) => {
    const p = PTR.get(e.pointerId);
    if (!p) { if (e.pointerType === 'mouse') { const h = nodeAt(e.clientX, e.clientY); if (h !== hover) { hover = h; txc.style.cursor = h ? 'pointer' : 'grab'; kick(); } } return; }
    const ddx = e.clientX - p.x, ddy = e.clientY - p.y, now = performance.now(); p.x = e.clientX; p.y = e.clientY;
    if (!gest) return;
    if (gest.mode === 'tap') { gest.moved += Math.hypot(ddx, ddy); if (gest.moved > 8) { if (gest.node && !gest.rot) { gest.mode = 'drag'; vx = vy = 0; dragBegin(gest.node, e.clientX, e.clientY, gest.sx, gest.sy); txc.style.cursor = 'grabbing'; } else gest.mode = gest.rot ? 'rot' : 'pan'; } }
    if (gest.mode === 'drag') { dragP.x = e.clientX; dragP.y = e.clientY; }
    if (gest.mode === 'pan') {
      const ex = camEdge(cam.x, BND.x0 - 60, BND.x1 + 60), ey = camEdge(cam.y, BND.y0 - 60, BND.y1 + 60); // soft edge: pulling further out gets harder
      const rx = ex * ddx > 0 ? 1 : 1 / (1 + Math.abs(ex) * cam.s / 70), ry = ey * ddy > 0 ? 1 : 1 / (1 + Math.abs(ey) * cam.s / 70);
      cam.x -= ddx / cam.s * rx; cam.y -= ddy / cam.s * ry;
      const dtm = Math.max(4, now - p.tm); vx = .5 * vx + .5 * (ddx * 1000 / dtm); vy = .5 * vy + .5 * (ddy * 1000 / dtm); p.tm = now;
    } else if (gest.mode === 'rot') {
      rotating = true; uYaw = clamp(uYaw + ddx * .004, -.6, .6); uPit = clamp(uPit + ddy * .004, -.35, .35); uYawT = uYaw; uPitT = uPit;
    } else if (gest.mode === 'pinch' && PTR.size >= 2) {
      const [a, b] = [...PTR.values()]; const d = Math.hypot(a.x - b.x, a.y - b.y), ang = Math.atan2(b.y - a.y, b.x - a.x), mx = (a.x + b.x) / 2, my = (a.y + b.y) / 2;
      const nowp = performance.now(), dtp = Math.max(8, nowp - gest.t); gest.zv = .6 * gest.zv + .4 * Math.log(d / gest.d) * 1000 / dtp; gest.t = nowp;
      zoomAt(mx, my, cam.s * (d / gest.d)); cam.x -= (mx - gest.mx) / cam.s; cam.y -= (my - gest.my) / cam.s;
      let da = ang - gest.ang; if (da > Math.PI) da -= 2 * Math.PI; if (da < -Math.PI) da += 2 * Math.PI;
      uYaw = clamp(uYaw + da * .5, -.6, .6); uPit = clamp(uPit + (my - gest.my) * .0016, -.35, .35); uYawT = uYaw; uPitT = uPit;
      gest.d = d; gest.ang = ang; gest.mx = mx; gest.my = my;
    }
    kick(1500);
  });
  function release(e: PointerEvent, cancel: boolean) {
    const had = PTR.get(e.pointerId); PTR.delete(e.pointerId); if (!had) return;
    if (PTR.size === 0) {
      panning = false; rotating = false; if (gest && gest.mode === 'pan' && performance.now() - had.tm > 90) vx = vy = 0; // a finger that rested before lifting does not fling the map
      dragEnd(); if (gest && gest.node && gest.mode !== 'drag') gest.node.pkT = 0; txc.style.cursor = 'grab';
      let acted = false;
      if (gest && gest.mode === 'tap' && !cancel && gest.moved < 8 && performance.now() - gest.down < 500) {
        const now = performance.now(); acted = true;
        if (lastTap && now - lastTap.t < 330 && Math.hypot(e.clientX - lastTap.x, e.clientY - lastTap.y) < 40) { lastTap = null; fitAll(); }
        else { lastTap = { t: now, x: e.clientX, y: e.clientY }; if (gest.node) focus(gest.node); else if (capAt(e.clientX, e.clientY) >= 0) openGroup(capAt(e.clientX, e.clientY)); else if (dustAt(e.clientX, e.clientY)) openList('listUnlinked'); else if (focusN) clearFocus(); }
      }
      // a long press while the camera flew to a star would leave the picture off centre: finish the flight
      if (!acted && gest && gest.mode === 'tap' && gest.back && focusN) flyTo(focusN.x + focusN.ox, focusN.y + focusN.oy, focusN.z, FS, 500);
      gest = null;
    } else if (PTR.size === 1 && gest && gest.mode === 'pinch') { const [q] = [...PTR.values()]; if (!cancel && performance.now() - gest.t < 90 && Math.abs(gest.zv) > .25) zmom = { v: clamp(gest.zv, -3, 3), x: gest.mx, y: gest.my }; gest = { mode: 'pan', down: 0, sx: 0, sy: 0, node: null, moved: 0, rot: false, d: 0, ang: 0, mx: 0, my: 0, zv: 0, t: 0, back: null }; panning = true; vx = vy = 0; q.tm = performance.now(); rotating = false; }
    kick(2000);
  }
  on(txc, 'pointerup', (e: PointerEvent) => release(e, false));
  on(txc, 'pointercancel', (e: PointerEvent) => release(e, true));
  on(txc, 'pointerleave', () => { if (!PTR.size && hover) { hover = null; kick(); } });
  on(txc, 'wheel', (e: WheelEvent) => {
    e.preventDefault(); hintOff(); lastInput = performance.now();
    const dy = e.deltaMode === 1 ? e.deltaY * 16 : e.deltaY; glide = null; vx = vy = 0; zmom = null;
    zoomAt(e.clientX, e.clientY, cam.s * Math.exp(-dy * .0015)); kick(1500);
  }, { passive: false });

  /* ---------- keyboard ---------- */
  const DIRS: Record<string, number[]> = { ArrowLeft: [-1, 0], ArrowRight: [1, 0], ArrowUp: [0, -1], ArrowDown: [0, 1] };
  on(root, 'keydown', (e: KeyboardEvent) => {
    if (e.key === 'Tab') { trapTab(e); return; }
    root.classList.add('kb'); // the focus ring shows after the keyboard, not after a click
    const onMap = e.target === txc;
    if (!onMap || !listEl.hidden || e.ctrlKey || e.metaKey || e.altKey) return;
    if (e.key === '/') { e.preventDefault(); openSearch(); return; }
    if (e.key === 't') { setTl(!tlOpen); return; }
    if (e.key === 'l') { openList(); return; }
    if (e.key === 'f' || e.key === 'Home' || e.key === '0') { fitAll(); return; }
    if (e.key === 'Enter') { if (!focusN) { focus(SUN); e.preventDefault(); } return; }
    if (e.key === '+' || e.key === '=') { glide = null; zoomAt(CX, CY, cam.s * 1.2); kick(); return; }
    if (e.key === '-') { glide = null; zoomAt(CX, CY, cam.s / 1.2); kick(); return; }
    const d = DIRS[e.key]; if (!d) return;
    e.preventDefault();
    if (!focusN) { glide = null; cam.x += d[0] * 60 / cam.s; cam.y += d[1] * 60 / cam.s; kick(); return; }
    let best: Star | null = null, bs = 1e9;
    for (const n of NODES) {
      if (n === focusN || !n.vT) continue;
      const dx = n.sx - focusN.sx, dy = n.sy - focusN.sy, dd = Math.hypot(dx, dy); if (dd < 1) continue;
      const dot = (dx * d[0] + dy * d[1]) / dd; if (dot < .5) continue;
      const sc = dd * (2 - dot) * (n.pg ? .6 : 1); if (sc < bs) { bs = sc; best = n; }
    }
    if (best) focus(best);
  });
  // focus stays inside the map (or inside the list when it is open): Tab and Shift+Tab go round
  const FOCUSABLE = 'button:not([disabled]),input:not([disabled]),[tabindex]:not([tabindex="-1"])';
  function trapTab(e: KeyboardEvent) {
    const scope = listEl.hidden ? root : listEl;
    const items = Array.from(scope.querySelectorAll<HTMLElement>(FOCUSABLE)).filter(el => !el.closest('[inert],[hidden]') && el.getClientRects().length > 0);
    if (!items.length) { e.preventDefault(); return; }
    const first = items[0], last = items[items.length - 1], at = document.activeElement;
    if (e.shiftKey && (at === first || !scope.contains(at))) { e.preventDefault(); last.focus(); }
    else if (!e.shiftKey && (at === last || !scope.contains(at))) { e.preventDefault(); first.focus(); }
  }

  /* ---------- frame loop ---------- */
  let dprMax = Math.min(devicePixelRatio || 1, 2), dprLock = options.dpr ?? 0, slow = 0, fast = 0, accN = 0, accT = 0;
  let drawn = false;
  function render() {
    if (!drawn) { drawn = true; performance.mark('mm-first-draw'); }
    prepare();
    const dim = focusN ? .7 : 1;
    const parx = cam.x * cam.s * .5 + (tilx + uYaw + swing) * 420, pary = cam.y * cam.s * .5 + (tily + uPit) * 420;
    (renderer as Renderer).draw({ W, H, DPR, T, RM, dim, parx, pary, nStar: NSTAR, nLink: NLINK });
    drawText();
  }
  function frame(now: number) {
    raf = 0;
    if (dead || document.hidden) return;
    const real = performance.now();
    if (HOLD || paused()) { lastT = 0; return; }                    // behind the full sheet or the list: nothing to see, nothing to draw
    const act = real < actUntil || settling || glide || panning || Math.abs(vx) + Math.abs(vy) > 3;
    if (!act) {
      if (RM) return;                                     // reduced motion: nothing moves, so nothing is drawn
      const rest = real - lastInput > 30000 ? 15 : 24;    // at rest the slow floating needs few frames; fewer still when nobody touches it
      // the pace is kept on average, whatever the screen's refresh: a frame is skipped only while it is early
      if (nextR === 0 || now - nextR > 250) nextR = now;
      if (now < nextR - 8) { raf = requestAnimationFrame(frame); return; }
      nextR = Math.max(nextR + 1000 / rest, now - 1000 / rest);
    } else nextR = 0;
    const c0 = performance.now();
    const dt = lastT ? Math.min(act ? .05 : .1, (now - lastT) / 1000) : 1 / 60; lastT = now;
    update(dt); render();
    const cpu = performance.now() - c0, itv = lastR ? now - lastR : 16.7; lastR = now;
    PERF.cpu[PERF.i] = cpu; PERF.dt[PERF.i] = itv; PERF.i = (PERF.i + 1) % 240; if (PERF.n < 240) PERF.n++;
    if (act && PERF.auto) {
      accN++; accT += itv;
      if (accN >= 40) {
        const avg = accT / accN; accN = 0; accT = 0;
        if (avg > 24 && DPR > 1) { if (++slow >= 2) { DPR = Math.max(1, DPR - .25); slow = 0; fast = 0; PERF.dpr = DPR; } }
        else if (avg < 18 && DPR < dprMax) { if (++fast >= 4) { DPR = Math.min(dprMax, DPR + .25); fast = 0; slow = 0; PERF.dpr = DPR; } }
        else { slow = 0; }
      }
    } else { accN = 0; accT = 0; }
    raf = requestAnimationFrame(frame);
  }
  function settle(ms?: number) { if (ARR < 99) { ARR = 99; arrSkipped = true; } const n = Math.ceil((ms || 1500) / 16.7); lastT = 0; for (let i = 0; i < n; i++) { update(1 / 60); if (i >= n - 50) { prepare(); drawText(); } } setCamMat(); render(); }

  /* ---------- layout / resize ---------- */
  let lastW = 0;
  function resize() {
    W = root.clientWidth; H = root.clientHeight; if (!W || !H) return;
    dprMax = dprLock || Math.min(devicePixelRatio || 1, 2); DPR = dprLock || (lastW ? Math.min(DPR, dprMax) : dprMax);
    const asp = W / H;
    const first = !lastW;
    if (first || ((asp > 1) !== (layoutAsp > 1)) || Math.abs(asp - layoutAsp) > .45) { buildLayout(asp); if (first) { for (const n of NODES) { n.dx = n.cx = n.tx = n.x; n.dy = n.cy = n.ty = n.y; n.dz = n.tz = n.z; } } }
    lastW = W;
    if (sheetOpen) setSheet(sheetState);
    calcRegion();
    if (first) { CX = tCX; CY = tCY; }
    retarget(); if (focusN) renderSheet(focusN);
    WC.clear();
    kick();
  }
  const ro = new ResizeObserver(() => { if (!dead) resize(); }); ro.observe(root); teardown.push(() => ro.disconnect());
  on(DESK_Q, 'change', () => { setSheet(sheetState); resize(); });
  if (document.fonts && document.fonts.ready) void document.fonts.ready.then(() => { if (dead) return; WC.clear(); for (const n of NODES) n.nw = 0; kick(); });

  /* ---------- boot ---------- */
  W = root.clientWidth || innerWidth; H = root.clientHeight || innerHeight; DPR = dprLock || Math.min(devicePixelRatio || 1, 2); PERF.dpr = DPR;
  applyTime();
  resize();
  { const f = computeFit(); cam.x = f.x; cam.y = f.y; cam.z = 0; cam.s = f.s; }
  setM(MAXM); sheetEl.style.height = '0px'; tlEl.toggleAttribute('inert', true);
  (function arrival() {
    const R = rng(13);
    if (RM) { ARR = 99; arrSkipped = true; return; }
    SUN.dl = .25;
    GROUPS.forEach((_, g) => { const G = GINFO[g]; for (const n of GROUPN[g]) { const d = Math.hypot(n.x - G.cx, n.y - G.cy) / G.r; n.dl = .8 + .18 * (g % 6) + .28 * d + R() * .25; } });
    for (const l of LINKS) l.dl = Math.max(l.a.dl, l.b.dl) + .1;
    const f = computeFit(); cam.s = f.s * .84; flyTo(f.x, f.y, 0, f.s, 2600);
  })();
  setCamMat();
  if (!hintShown) { later(() => hintEl.classList.add('on'), ARR >= 99 ? 900 : 3200); later(() => { hintEl.classList.remove('on'); hintShown = true; }, 9000); }
  later(() => root.classList.add('calm'), 600);
  kick(4000);

  function dispose() {
    if (dead) return;
    dead = true;
    cancelAnimationFrame(raf); raf = 0;
    for (const id of timers) clearTimeout(id); timers.clear();
    if (listT) clearTimeout(listT); if (inT) clearTimeout(inT); if (morphT) clearTimeout(morphT);
    for (const off of teardown) off(); teardown.length = 0;
    renderer?.dispose(); renderer = null;
    glc.width = glc.height = txc.width = txc.height = 0;
    PTR.clear(); WC.clear(); NODES.length = 0; LINKS.length = 0; RANKED = []; FN.list = []; FN.items = []; LF = null; focusN = null; dragN = null; hover = null; gest = null;
    if (import.meta.env.DEV) delete (window as unknown as { __mapa?: unknown }).__mapa;
  }
  // a closed search or a re-rendered sheet drops the focus on the page body, where Escape and Tab no longer reach the dialog
  on(root, 'focusout', (e: FocusEvent) => { if (!e.relatedTarget) later(() => { if (!dead && (!document.activeElement || document.activeElement === document.body)) txc.focus({ preventScroll: true }); }, 0); });
  function back() {
    if (!listEl.hidden) { closeList(); return true; }
    if (pillEl.classList.contains('searching')) { closeSearch(); return true; }
    if (focusN || sheetOpen) { clearFocus(); return true; }
    if (tlOpen) { setTl(false); return true; }
    return false;
  }

  if (import.meta.env.DEV) {
    // test seam of the development server: the same hook the prototype had, so its measuring scripts run unchanged
    (window as unknown as { __mapa?: unknown }).__mapa = {
      mode: MODE, dragging: () => dragN && dragN.id, focus: (id: string) => focus(BY[id]), clear: () => clearFocus(), fit: fitAll, settle, setTime: (m: number) => { if (!tlOpen) setTl(true); setM(m); },
      list: openList, closeList, search: (t: string) => { openSearch(); qEl.value = t; showResults(); }, closeSearch,
      setSheet: (s: 'peek' | 'mid' | 'full') => { setSheet(s); calcRegion(); retarget(); }, freeze: (v: boolean) => { frozen = v; },
      labels: () => { const o = []; for (let i = 0; i < RBn; i++) { const j = i * 4; o.push({ t: RBt[i], x0: RBx[j], y0: RBx[j + 1], x1: RBx[j + 2], y1: RBx[j + 3], b: RBb[i] }); } return o; },
      nodes: () => NODES.map(n => ({ id: n.id, n: n.n, sx: n.sx, sy: n.sy, v: n.v, cnt: n.cnt, a: n.a, pg: n.pg, dx: n.dx, dy: n.dy, ox: n.ox, oy: n.oy, qx: n.qx, qy: n.qy, px: n.px, py: n.py })),
      state: () => ({ focus: focusN && focusN.id, items: FN.items.map(i => i.o.id), more: FN.more, total: FN.total, N: FN.N, M, W, H, DPR, RG, cam: { ...cam }, sheetH, bg: NBG }),
      perf: PERF, cam, step: (n: number, dt?: number) => { for (let i = 0; i < n; i++) update(dt || 1 / 60); render(); }, pos: (id: string) => { const n = BY[id]; return { sx: n.sx, sy: n.sy, fdx: n.fdx, fdy: n.fdy, dx: n.dx, dy: n.dy, ox: n.ox, oy: n.oy, px: n.px, py: n.py, pk: n.pk }; },
      updOnly: (n: number) => { for (let i = 0; i < n; i++) update(1 / 60); }, prepOnly: (n: number) => { for (let i = 0; i < n; i++) prepare(); }, textOnly: (n: number) => { for (let i = 0; i < n; i++) drawText(); },
      hold: (v: boolean) => { HOLD = v; if (!v) { lastT = 0; kick(); } }, arr: () => ARR, T: () => T, page: () => { $('#more').click(); }, layoutMs: () => layoutMs, groups: () => scene.all.map((r, i) => ({ i, key: r.key, caption: r.caption, g: r.g, n: r.members.length, featured: r.featured, hid: r.g >= 0 ? HIDN[r.g] : 0 })), expand: (g: number) => expandGroup(g), openGroup: (ref: number) => openGroupRef(ref), hidden: () => NODES.filter(n => n.hid).length, caps: () => CAPG.map(g => ({ g, nm: GCAP[g].nm, a: GCAP[g].a, x: GCAP[g].x, y: GCAP[g].y, w: GCAP[g].w })),
      dpr: (v: number) => { dprLock = v; resize(); }, links: () => LINKS.length, count: () => NODES.length, render: () => { update(0.0001); render(); }, tilt: (y: number, p: number) => { uYaw = uYawT = y; uPit = uPitT = p; },
      dust: () => ({ n: DUSTN, cap: DCAP.nm, a: DCAP.a }), lost: () => { const g = glc.getContext('webgl2'); g?.getExtension('WEBGL_lose_context')?.loseContext(); },
      cpuRun: (frames: number) => { const t: number[][] = []; lastT = 0; for (let i = 0; i < frames; i++) { const c = performance.now(); update(1 / 60); prepare(); const a = performance.now(); (renderer as Renderer).draw({ W, H, DPR, T, RM, dim: 1, parx: 0, pary: 0, nStar: NSTAR, nLink: NLINK }); const b = performance.now(); drawText(); const d = performance.now(); t.push([a - c, b - a, d - b]); } return t; }
    };
  }
  return { mode: MODE, dispose, back, focusId: id => focus(BY[id]), disposed: () => dead };
}
