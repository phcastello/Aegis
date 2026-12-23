// SPDX-License-Identifier: AGPL-3.0-only
// Copyright (C) 2026 Pedro Hasson Castello
// See ADDITIONAL_TERMS.md for the attribution term.

import { factsAt, linkEnded, linkVisible, starVisible, type MapLink, type MapModel, type MapStar } from './memoryMapModel';
import type { MapLayout } from './memoryMapLayout';
import { kindLook, kindName, linkChipText } from './memoryMapLabels';
import { MemoryMapGl } from './memoryMapGl';
import { MemoryMapCanvas } from './memoryMapCanvas';
import { LINK_STRIDE, MAX_LINKS, MAX_STARS, STAR_STRIDE, type MapFrame, type Renderer } from './memoryMapRender';
import {
  BOLD_FONT, CAPTION_FONT, CHIP_FONT, LabelBoard, NAME_FONT, cut, drawHaloText, placeBlock, placeName, preferredSides,
  wrapLines, type Box
} from './memoryMapText';

export interface EngineCallbacks {
  onSelect: (index: number | null) => void;
  onUnlinked: () => void;
  onMoved: (moved: number) => void;
}

export interface Insets { top: number; right: number; bottom: number; wideMargin: boolean }

interface Body {
  index: number;
  x: number; y: number;           // layout position (targets change with focus)
  tx: number; ty: number;         // target base position
  cx: number; cy: number;         // current base position (eases to target)
  visible: number;                // target 0/1
  v: number;                      // appearance 0..1
  delay: number;                  // arrival delay, seconds
  alpha: number; alphaT: number;  // dims while another memory is in focus
  bright: number; brightT: number;
  ox: number; oy: number; ovx: number; ovy: number; // user offset (dragged), world units
  homing: boolean;
  tugX: number; tugY: number; tvx: number; tvy: number; // pull from a neighbour being dragged
  dragging: boolean;
  driftX: number; driftY: number;
  sx: number; sy: number; coreR: number;
  side: number;                   // last label side
  ring: boolean;
}

interface LinkBody { link: MapLink; bend: number; visible: number; v: number; em: number; emT: number; ended: boolean }
interface Neighbour { index: number; link: number; ring: number }
interface Flight { x0: number; y0: number; l0: number; x1: number; y1: number; l1: number; t: number; dur: number }

const MIN_S = 0.09, MAX_S = 5, FOCUS_S = 1;
const DUST_COUNT = 60;

const clamp = (v: number, lo: number, hi: number) => (v < lo ? lo : v > hi ? hi : v);
const smooth = (u: number) => u * u * (3 - 2 * u);

function seededRandom(seed: number): () => number {
  let s = seed >>> 0;
  return () => {
    s = (s + 0x6d2b79f5) >>> 0;
    let t = Math.imul(s ^ (s >>> 15), 1 | s);
    t = (t + Math.imul(t ^ (t >>> 7), 61 | t)) ^ t;
    return ((t ^ (t >>> 14)) >>> 0) / 4294967296;
  };
}

// Draws the map on the picture canvas (WebGL2 or 2D) and the labels on the text canvas. Owns camera, motion and input.
export class MemoryMapEngine {
  readonly renderer: Renderer;
  private readonly labelCanvas: HTMLCanvasElement;
  private readonly ctx: CanvasRenderingContext2D;
  private readonly bodies: Body[];
  private readonly linkBodies: LinkBody[];
  private readonly model: MapModel;
  private readonly layout: MapLayout;
  private readonly callbacks: EngineCallbacks;
  private readonly rand = seededRandom(13);
  private readonly dust: Array<{ x: number; y: number; r: number }> = [];
  private readonly textWidths = new Map<string, number>();
  private readonly icons = new Map<string, Path2D>();
  private readonly listeners: Array<[EventTarget, string, EventListener, AddEventListenerOptions?]> = [];
  private readonly reduceQuery: MediaQueryList | null;
  private reduced: boolean;
  private camX = 0; private camY = 0; private camS = 1;
  private flight: Flight | null = null;
  private vx = 0; private vy = 0;
  private W = 1; private H = 1; private DPR = 1;
  private region: Box = { x0: 0, y0: 0, x1: 1, y1: 1 };
  private insets: Insets = { top: 46, right: 0, bottom: 88, wideMargin: true };
  private month: number;
  private focus = -1;
  private focusBefore: { x: number; y: number; s: number } | null = null;
  private neighbours: Neighbour[] = [];
  private neighbourStart = 0;
  private more = 0;
  private hover = -1;
  private drag: { index: number; startX: number; startY: number; grabX: number; grabY: number } | null = null;
  private pointers = new Map<number, { x: number; y: number; t: number }>();
  private gesture: { mode: 'tap' | 'drag' | 'pan' | 'pinch'; down: number; sx: number; sy: number; node: number; moved: number; d?: number; mx?: number; my?: number } | null = null;
  private lastTap: { t: number; x: number; y: number } | null = null;
  private raf = 0;
  private lastFrame = 0;
  private activeUntil = 0;
  private lastInput = performance.now();
  private touched = false;
  private time = 0;
  private paused = false;
  private lost = false;
  private disposed = false;
  private readonly frameBuffers = {
    stars: new Float32Array(MAX_STARS * STAR_STRIDE),
    links: new Float32Array(MAX_LINKS * LINK_STRIDE),
    nebula: new Float32Array(24),
    nebulaColors: new Float32Array(18)
  };
  private starCount = 0;
  private linkCount = 0;
  private readonly screen: Array<{ index: number; x: number; y: number; r: number }> = [];
  private placedBoxes: Box[] = [];

  private constructor(labelCanvas: HTMLCanvasElement, renderer: Renderer, model: MapModel, layout: MapLayout, callbacks: EngineCallbacks) {
    this.renderer = renderer;
    this.labelCanvas = labelCanvas;
    const ctx = labelCanvas.getContext('2d');
    if (!ctx) throw new Error('2d context unavailable');
    this.ctx = ctx;
    this.model = model;
    this.layout = layout;
    this.callbacks = callbacks;
    this.reduceQuery = typeof matchMedia === 'function' ? matchMedia('(prefers-reduced-motion: reduce)') : null;
    this.reduced = this.reduceQuery?.matches ?? false;
    this.month = model.monthMax;
    this.bodies = model.stars.map(star => {
      const rand = this.rand;
      const x = layout.x[star.index], y = layout.y[star.index];
      return {
        index: star.index, x, y, tx: x, ty: y, cx: x, cy: y, visible: 0, v: 0, delay: this.reduced ? 0 : 0.3 + (star.group < 0 ? 0 : star.group % 6) * 0.12 + rand() * 0.3,
        alpha: 1, alphaT: 1, bright: 0, brightT: 0, ox: 0, oy: 0, ovx: 0, ovy: 0, homing: false,
        tugX: 0, tugY: 0, tvx: 0, tvy: 0, dragging: false, driftX: 0, driftY: 0,
        sx: 0, sy: 0, coreR: 0, side: 0, ring: star.isOwner
      };
    });
    this.linkBodies = [];
    const pairCount = new Map<string, number>();
    for (const link of model.links) {
      const key = link.a < link.b ? `${link.a}|${link.b}` : `${link.b}|${link.a}`;
      const k = pairCount.get(key) ?? 0;
      pairCount.set(key, k + 1);
      const bend = ((k % 2 ? -1 : 1) * (0.1 + 0.09 * (k >> 1))) * ((link.a + link.b) % 2 ? 1 : -1);
      this.linkBodies.push({ link, bend, visible: 0, v: 0, em: 1, emT: 1, ended: false });
    }
    for (let i = 0; i < DUST_COUNT && layout.dust; i++) {
      const a = this.rand() * Math.PI * 2, d = Math.sqrt(this.rand()) * layout.dust.r * 0.85;
      this.dust.push({ x: layout.dust.x + Math.cos(a) * d, y: layout.dust.y + Math.sin(a) * d, r: 0.7 + this.rand() * 1.3 });
    }
    this.setMonthTargets(true);
    this.bindInput();
    this.bindPage();
  }

  // Creates the renderer: WebGL2 when a probe context compiles, otherwise the 2D fallback on the same canvas.
  static create(glCanvas: HTMLCanvasElement, labelCanvas: HTMLCanvasElement, model: MapModel, layout: MapLayout, callbacks: EngineCallbacks): MemoryMapEngine {
    const probe = document.createElement('canvas');
    const probeGl = MemoryMapGl.create(probe);
    const useGl = probeGl !== null;
    probeGl?.dispose();
    const renderer = (useGl ? MemoryMapGl.create(glCanvas) : null) ?? MemoryMapCanvas.create(glCanvas);
    if (!renderer) throw new Error('Sem recurso gráfico disponível.');
    return new MemoryMapEngine(labelCanvas, renderer, model, layout, callbacks);
  }

  get mode(): 'webgl' | 'canvas2d' { return this.renderer.kind; }
  get selected(): number { return this.focus; }
  get neighbourTotal(): number { return this.neighbours.length + this.more; }
  get shownNeighbours(): number { return this.neighbours.length; }
  get hiddenNeighbours(): number { return this.more; }

  // ---- setup and state ----------------------------------------------------

  resize(width: number, height: number, dpr: number): void {
    this.W = Math.max(1, width); this.H = Math.max(1, height); this.DPR = Math.max(1, Math.min(dpr, 2));
    const cw = Math.round(this.W * this.DPR), ch = Math.round(this.H * this.DPR);
    if (this.labelCanvas.width !== cw || this.labelCanvas.height !== ch) { this.labelCanvas.width = cw; this.labelCanvas.height = ch; }
    this.renderer.resize(this.W, this.H, this.DPR);
    this.computeRegion();
    // Until the owner touches the map, every size change frames the whole sky again (first open, rotation).
    if (!this.touched && this.focus < 0) {
      const fit = this.fitCamera();
      this.camX = fit.x; this.camY = fit.y; this.camS = fit.s; this.flight = null;
    }
    this.kick();
  }

  setInsets(insets: Insets): void {
    this.insets = insets;
    this.computeRegion();
    if (!this.touched && this.focus < 0) {
      const fit = this.fitCamera();
      this.camX = fit.x; this.camY = fit.y; this.camS = fit.s; this.flight = null;
    }
    this.kick();
  }

  setMonth(month: number): void {
    this.month = month;
    this.setMonthTargets(false);
    this.kick();
  }

  setPaused(paused: boolean): void {
    this.paused = paused;
    if (!paused) this.kick();
  }

  // Focus, flights and reorganising

  focusStar(index: number): void {
    if (index < 0 || !this.bodies[index]?.visible) return;
    if (this.focus === index) return;
    if (this.focus < 0) this.focusBefore = { x: this.camX, y: this.camY, s: this.camS };
    this.focus = index;
    this.neighbourStart = 0;
    this.solveNeighbours();
    this.flyTo(this.bodies[index].x, this.bodies[index].y, FOCUS_S, 700);
    this.callbacks.onSelect(index);
    this.kick();
  }

  // Next page of neighbours when more links than fit around the focus.
  pageNeighbours(): void {
    if (this.focus < 0 || !this.more) return;
    this.neighbourStart = (this.neighbourStart + this.cap()) % Math.max(1, this.neighbourTotal);
    this.solveNeighbours();
    this.kick();
  }

  clearFocus(silent = false): void {
    if (this.focus < 0) return;
    this.focus = -1;
    this.neighbours = [];
    this.more = 0;
    for (const body of this.bodies) { body.tx = body.x; body.ty = body.y; }
    const before = this.focusBefore;
    this.focusBefore = null;
    if (!silent && before) this.flyTo(before.x, before.y, before.s, 560);
    this.callbacks.onSelect(null);
    this.kick();
  }

  fitAll(): void {
    this.clearFocus(true);
    const fit = this.fitCamera();
    this.flyTo(fit.x, fit.y, fit.s, 620);
  }

  zoomBy(factor: number): void {
    this.flight = null;
    this.zoomAt(this.region.x0 + (this.region.x1 - this.region.x0) / 2, this.region.y0 + (this.region.y1 - this.region.y0) / 2, this.camS * factor);
    this.kick();
  }

  // Arrow keys: the nearest neighbour in that direction, else a small pan.
  moveFocus(dx: number, dy: number): void {
    if (this.focus < 0) { this.flight = null; this.camX += (dx * 60) / this.camS; this.camY += (dy * 60) / this.camS; this.kick(); return; }
    let best = -1, bestScore = Infinity;
    const from = this.bodies[this.focus];
    for (const body of this.bodies) {
      if (body.index === this.focus || !body.visible || body.v < 0.3) continue;
      const ex = body.sx - from.sx, ey = body.sy - from.sy, d = Math.hypot(ex, ey);
      if (d < 1) continue;
      const dot = (ex * dx + ey * dy) / d;
      if (dot < 0.5) continue;
      const score = d * (2 - dot);
      if (score < bestScore) { bestScore = score; best = body.index; }
    }
    if (best >= 0) this.focusStar(best);
  }

  reorganize(): void {
    this.endDrag();
    for (const body of this.bodies) {
      if (Math.abs(body.ox) + Math.abs(body.oy) > 0.5) { body.homing = true; body.dragging = false; }
    }
    this.kick(3500);
    this.emitMoved();
  }

  movedCount(): number {
    return this.bodies.filter(body => Math.abs(body.ox) + Math.abs(body.oy) > 1.5 && !body.homing).length;
  }

  // Frames run only while something moves; the rest is slow drift, nothing at all in reduced motion or when paused.
  kick(ms = 1400): void {
    this.activeUntil = Math.max(this.activeUntil, performance.now() + ms);
    if (!this.raf && !this.disposed && !this.paused && !this.lost && !document.hidden) this.raf = requestAnimationFrame(this.frame);
  }

  dispose(): void {
    if (this.disposed) return;
    this.disposed = true;
    cancelAnimationFrame(this.raf); this.raf = 0;
    for (const [target, type, listener, options] of this.listeners) target.removeEventListener(type, listener, options);
    this.listeners.length = 0;
    this.renderer.dispose();
    this.textWidths.clear(); this.icons.clear();
    this.ctx.clearRect(0, 0, this.labelCanvas.width, this.labelCanvas.height);
    this.labelCanvas.width = 0; this.labelCanvas.height = 0;
    this.pointers.clear(); this.drag = null; this.gesture = null;
    this.dust.length = 0; this.screen.length = 0;
  }

  // ---- camera --------------------------------------------------------------

  private computeRegion(): void {
    const { top, right, bottom } = this.insets;
    this.region = { x0: 0, y0: top, x1: Math.max(1, this.W - right), y1: Math.max(top + 200, this.H - bottom) };
    if (this.region.y1 <= this.region.y0) this.region.y1 = this.H;
  }

  private cap(): number { return this.insets.wideMargin ? 9 : 7; }

  private zoomAt(sx: number, sy: number, scale: number): void {
    const s = clamp(scale, MIN_S, MAX_S);
    const k0 = this.camS;
    const cxScreen = this.region.x0 + (this.region.x1 - this.region.x0) / 2;
    const cyScreen = this.region.y0 + (this.region.y1 - this.region.y0) / 2;
    this.camX += ((sx - cxScreen) / k0) * (1 - k0 / s);
    this.camY += ((sy - cyScreen) / k0) * (1 - k0 / s);
    this.camS = s;
  }

  private flyTo(x: number, y: number, s: number, dur: number): void {
    const target = clamp(s, MIN_S, MAX_S);
    if (this.reduced || !dur) { this.camX = x; this.camY = y; this.camS = target; this.flight = null; this.vx = this.vy = 0; this.kick(); return; }
    this.flight = { x0: this.camX, y0: this.camY, l0: Math.log(this.camS), x1: x, y1: y, l1: Math.log(target), t: 0, dur: dur / 1000 };
    this.vx = this.vy = 0;
    this.kick(dur + 400);
  }

  private fitCamera(): { x: number; y: number; s: number } {
    let x0 = Infinity, y0 = Infinity, x1 = -Infinity, y1 = -Infinity;
    for (const body of this.bodies) {
      if (!body.visible) continue;
      x0 = Math.min(x0, body.x); x1 = Math.max(x1, body.x); y0 = Math.min(y0, body.y); y1 = Math.max(y1, body.y);
    }
    if (!Number.isFinite(x0)) return { x: 0, y: 0, s: 1 };
    const bw = x1 - x0 + 50, bh = y1 - y0 + 50;
    const width = this.region.x1 - this.region.x0 - (this.insets.wideMargin ? 40 : 96);
    const height = this.region.y1 - this.region.y0 - 10;
    return { x: (x0 + x1) / 2, y: (y0 + y1) / 2, s: clamp(Math.min(width / bw, height / bh) * 0.97, MIN_S, 1.8) };
  }

  // ---- data-dependent state -------------------------------------------------

  private setMonthTargets(initial: boolean): void {
    const { model, month } = this;
    model.stars.forEach((star, i) => {
      const body = this.bodies[i];
      const visible = starVisible(star, month) ? 1 : 0;
      if (!initial && visible && !body.visible) body.v = Math.min(body.v, 0.2);
      body.visible = visible;
      const count = factsAt(star, month).length;
      body.brightT = visible ? Math.log(1 + count) / Math.log(15) : 0;
    });
    this.linkBodies.forEach((lb, i) => {
      lb.visible = linkVisible(lb.link, model, month) ? 1 : 0;
      lb.ended = linkEnded(lb.link, month, model.monthMax);
      lb.emT = lb.ended ? 0.5 : 1;
      void i;
    });
    if (this.focus >= 0 && !this.bodies[this.focus].visible) this.clearFocus(true);
    if (this.focus >= 0) this.solveNeighbours();
    this.emitMoved();
  }

  // Neighbours of the focused memory, one entry per neighbour, most relevant first, placed on a ring.
  private solveNeighbours(): void {
    const f = this.focus;
    if (f < 0) return;
    const best = new Map<number, { link: number; score: number }>();
    this.linkBodies.forEach((lb, i) => {
      if (!lb.visible || (lb.link.a !== f && lb.link.b !== f)) return;
      const other = lb.link.a === f ? lb.link.b : lb.link.a;
      if (!this.bodies[other].visible) return;
      const score = (lb.ended ? -8 : 0) + (lb.link.certainty === 'firm' ? 2 : 1) + factsAt(this.model.stars[other], this.month).length * 1.2;
      const cur = best.get(other);
      if (!cur || score > cur.score) best.set(other, { link: i, score });
    });
    const ordered = [...best.entries()].sort((p, q) => q[1].score - p[1].score || p[0] - q[0]).map(([index, value]) => ({ index, link: value.link }));
    const total = ordered.length;
    const cap = Math.min(this.cap(), total);
    const start = total ? this.neighbourStart % total : 0;
    const chosen = Array.from({ length: cap }, (_, k) => ordered[(start + k) % Math.max(1, total)]).filter(Boolean);
    const focusBody = this.bodies[f];
    const ring = clamp(Math.min(this.region.x1 - this.region.x0, this.region.y1 - this.region.y0) * 0.34, 120, 300) / FOCUS_S;
    const withAngle = chosen.map(entry => ({ ...entry, angle: Math.atan2(this.bodies[entry.index].y - focusBody.y, this.bodies[entry.index].x - focusBody.x) }));
    withAngle.sort((p, q) => p.angle - q.angle);
    this.neighbours = withAngle.map((entry, k) => {
      const angle = -Math.PI / 2 + (2 * Math.PI * k) / Math.max(1, withAngle.length);
      const body = this.bodies[entry.index];
      body.tx = focusBody.x + Math.cos(angle) * ring; body.ty = focusBody.y + Math.sin(angle) * ring;
      return { index: entry.index, link: entry.link, ring: k };
    });
    this.more = total - this.neighbours.length;
    for (const body of this.bodies) {
      if (body.index === f) { body.tx = focusBody.x; body.ty = focusBody.y; continue; }
      if (!this.neighbours.some(n => n.index === body.index)) { body.tx = body.x; body.ty = body.y; }
    }
    for (const body of this.bodies) body.alphaT = body.index === f || this.neighbours.some(n => n.index === body.index) ? 1 : 0.2;
  }

  neighbourLabels(): Array<{ index: number; chip: string }> {
    const focusId = this.model.stars[this.focus].id;
    return this.neighbours.map(n => ({ index: n.index, chip: linkChipText(this.linkBodies[n.link].link, this.model.factTextById, focusId) }));
  }

  // ---- input ------------------------------------------------------------------

  private bindInput(): void {
    const c = this.labelCanvas;
    this.on(c, 'pointerdown', ((e: PointerEvent) => this.pointerDown(e)) as EventListener);
    this.on(c, 'pointermove', ((e: PointerEvent) => this.pointerMove(e)) as EventListener);
    this.on(c, 'pointerup', ((e: PointerEvent) => this.pointerUp(e, false)) as EventListener);
    this.on(c, 'pointercancel', ((e: PointerEvent) => this.pointerUp(e, true)) as EventListener);
    this.on(c, 'pointerleave', (() => { if (!this.pointers.size && this.hover >= 0) { this.hover = -1; this.kick(); } }) as EventListener);
    this.on(c, 'contextmenu', ((e: Event) => e.preventDefault()) as EventListener);
    this.on(c, 'wheel', ((e: WheelEvent) => {
      e.preventDefault();
      this.flight = null; this.vx = this.vy = 0; this.lastInput = performance.now(); this.touched = true;
      const dy = e.deltaMode === 1 ? e.deltaY * 16 : e.deltaY;
      this.zoomAt(e.offsetX, e.offsetY, this.camS * Math.exp(-dy * 0.0015));
      this.kick(1500);
    }) as EventListener, { passive: false });
    this.on(document, 'visibilitychange', (() => { if (document.hidden) { cancelAnimationFrame(this.raf); this.raf = 0; } else { this.lastFrame = 0; this.kick(); } }) as EventListener);
    this.on(window, 'resize', (() => this.kick()) as EventListener);
    if (this.reduceQuery) this.on(this.reduceQuery, 'change', ((e: MediaQueryListEvent) => { this.reduced = e.matches; this.kick(); }) as EventListener);
  }

  private bindPage(): void {
    this.renderer.onContextLost = () => { this.lost = true; cancelAnimationFrame(this.raf); this.raf = 0; };
    this.renderer.onRestore = () => { this.lost = false; this.kick(); };
  }

  private on(target: EventTarget, type: string, listener: EventListener, options?: AddEventListenerOptions): void {
    target.addEventListener(type, listener, options);
    this.listeners.push([target, type, listener, options]);
  }

  private nodeAt(px: number, py: number): number {
    let best = -1, bestDistance = Infinity;
    for (const s of this.screen) {
      const d = Math.hypot(px - s.x, py - s.y);
      if (d < s.r && d < bestDistance) { bestDistance = d; best = s.index; }
    }
    return best;
  }

  private isDust(px: number, py: number): boolean {
    const dust = this.layout.dust;
    return !!dust && Math.hypot(px - this.toScreenX(dust.x), py - this.toScreenY(dust.y)) < dust.r * this.camS + 12;
  }

  private toScreenX(x: number): number { return this.region.x0 + (this.region.x1 - this.region.x0) / 2 + (x - this.camX) * this.camS; }
  private toScreenY(y: number): number { return this.region.y0 + (this.region.y1 - this.region.y0) / 2 + (y - this.camY) * this.camS; }

  private pointerDown(e: PointerEvent): void {
    try { this.labelCanvas.setPointerCapture(e.pointerId); } catch { /* not supported */ }
    this.pointers.set(e.pointerId, { x: e.clientX, y: e.clientY, t: performance.now() });
    this.lastInput = performance.now(); this.touched = true;
    this.flight = null;
    this.vx = this.vy = 0;
    if (this.pointers.size === 1) {
      const node = this.nodeAt(e.offsetX, e.offsetY);
      const dust = node < 0 && this.isDust(e.offsetX, e.offsetY);
      this.gesture = { mode: 'tap', down: performance.now(), sx: e.clientX, sy: e.clientY, node: dust ? -2 : node, moved: 0 };
    } else if (this.pointers.size === 2) {
      const [a, b] = [...this.pointers.values()];
      this.gesture = { mode: 'pinch', down: performance.now(), sx: 0, sy: 0, node: -1, moved: 0, d: Math.hypot(a.x - b.x, a.y - b.y), mx: (a.x + b.x) / 2, my: (a.y + b.y) / 2 };
      this.endDrag();
    }
    this.kick(2000);
  }

  private pointerMove(e: PointerEvent): void {
    const p = this.pointers.get(e.pointerId);
    if (!p) {
      if (e.pointerType === 'mouse') {
        const h = this.nodeAt(e.offsetX, e.offsetY);
        if (h !== this.hover) { this.hover = h; this.kick(); }
      }
      return;
    }
    const dx = e.clientX - p.x, dy = e.clientY - p.y, now = performance.now();
    p.x = e.clientX; p.y = e.clientY;
    const g = this.gesture;
    if (!g) return;
    if (g.mode === 'tap') {
      g.moved += Math.hypot(dx, dy);
      if (g.moved > 8) {
        if (g.node >= 0) { g.mode = 'drag'; this.beginDrag(g.node, e.offsetX, e.offsetY); } else g.mode = 'pan';
      }
    }
    if (g.mode === 'drag' && this.drag) {
      this.drag.grabX = e.offsetX; this.drag.grabY = e.offsetY;
    } else if (g.mode === 'pan') {
      this.camX -= dx / this.camS; this.camY -= dy / this.camS;
      const dtm = Math.max(4, now - p.t);
      this.vx = 0.5 * this.vx + 0.5 * ((dx * 1000) / dtm); this.vy = 0.5 * this.vy + 0.5 * ((dy * 1000) / dtm);
      p.t = now;
    } else if (g.mode === 'pinch' && this.pointers.size >= 2) {
      const [a, b] = [...this.pointers.values()];
      const d = Math.hypot(a.x - b.x, a.y - b.y), mx = (a.x + b.x) / 2, my = (a.y + b.y) / 2;
      this.zoomAt(mx, my, this.camS * (d / (g.d ?? d)));
      this.camX -= (mx - (g.mx ?? mx)) / this.camS; this.camY -= (my - (g.my ?? my)) / this.camS;
      g.d = d; g.mx = mx; g.my = my;
    }
    this.kick(1500);
  }

  private pointerUp(e: PointerEvent, cancel: boolean): void {
    const last = this.pointers.get(e.pointerId);
    if (!this.pointers.delete(e.pointerId)) return;
    if (this.pointers.size === 0) {
      const g = this.gesture;
      // A finger that rested before lifting must not fling the map.
      if (g?.mode === 'pan' && last && performance.now() - last.t > 90) this.vx = this.vy = 0;
      this.endDrag();
      if (g && g.mode === 'tap' && !cancel && g.moved < 8 && performance.now() - g.down < 500) {
        const now = performance.now();
        if (g.node === -2) this.callbacks.onUnlinked();
        else if (this.lastTap && now - this.lastTap.t < 330 && Math.hypot(e.clientX - this.lastTap.x, e.clientY - this.lastTap.y) < 40) { this.lastTap = null; this.fitAll(); }
        else {
          this.lastTap = { t: now, x: e.clientX, y: e.clientY };
          if (g.node >= 0) this.focusStar(g.node); else if (this.focus >= 0) this.clearFocus();
        }
      }
      this.gesture = null;
    }
    this.kick(2000);
  }

  private beginDrag(index: number, x: number, y: number): void {
    const body = this.bodies[index];
    body.dragging = true; body.homing = false;
    this.drag = { index, startX: x, startY: y, grabX: x, grabY: y };
    this.hover = -1;
    try { if (!this.reduced && navigator.vibrate) navigator.vibrate(8); } catch { /* not supported */ }
    this.kick(2500);
  }

  private endDrag(): void {
    if (!this.drag) return;
    this.bodies[this.drag.index].dragging = false;
    this.drag = null;
  }

  private emitMoved(): void { this.callbacks.onMoved(this.movedCount()); }

  // ---- frame loop -------------------------------------------------------------

  private readonly frame = (now: number): void => {
    this.raf = 0;
    if (this.disposed || this.lost || document.hidden) return;
    const real = performance.now();
    if (this.paused) { this.lastFrame = 0; return; }
    const active = real < this.activeUntil || this.flight !== null || this.pointers.size > 0 || this.drag !== null || Math.abs(this.vx) + Math.abs(this.vy) > 3;
    if (!active) {
      if (this.reduced) return;
      const idle = real - this.lastInput > 30000 ? 8 : 14;
      if (this.lastFrame && now - this.lastFrame < 1000 / idle - 4) { this.raf = requestAnimationFrame(this.frame); return; }
    }
    const dt = this.lastFrame ? Math.min(active ? 0.05 : 0.1, (now - this.lastFrame) / 1000) : 1 / 60;
    this.lastFrame = now;
    this.time += dt;
    this.update(dt);
    this.render();
    this.raf = requestAnimationFrame(this.frame);
  };

  // Advances the physics one step: appearance, motion of dragged stars, homing, tugs, camera.
  update(dt: number): void {
    const ke = this.reduced ? 1 : 1 - Math.exp(-dt / 0.13);
    if (this.flight) {
      const f = this.flight;
      f.t += dt;
      const u = smooth(Math.min(1, f.t / f.dur));
      this.camX = f.x0 + (f.x1 - f.x0) * u; this.camY = f.y0 + (f.y1 - f.y0) * u;
      this.camS = Math.exp(f.l0 + (f.l1 - f.l0) * u);
      if (f.t >= f.dur) this.flight = null;
    } else if (Math.abs(this.vx) + Math.abs(this.vy) > 3 && !this.pointers.size) {
      this.camX -= (this.vx * dt) / this.camS; this.camY -= (this.vy * dt) / this.camS;
      const k = Math.exp(-4.2 * dt); this.vx *= k; this.vy *= k;
    } else if (!this.pointers.size) { this.vx = this.vy = 0; }
    if (!this.pointers.size) this.softEdges();
    const kc = this.reduced ? 1 : 1 - Math.exp(-dt / 0.2);
    for (const body of this.bodies) {
      const gate = this.time >= body.delay;
      const vT = gate ? body.visible : 0;
      body.v += (vT - body.v) * ke;
      body.bright += (body.brightT - body.bright) * ke;
      body.alpha += (body.alphaT - body.alpha) * ke;
      body.cx += (body.tx - body.cx) * kc; body.cy += (body.ty - body.cy) * kc;
      this.stepOffset(body, dt);
    }
    for (const lb of this.linkBodies) {
      lb.v += ((lb.visible ? 1 : 0) - lb.v) * ke;
      lb.em += (lb.emT - lb.em) * ke;
    }
  }

  // A dragged star follows the finger with weight: heavier stars (more facts) lag more. Others sway toward it, and homing ends at rest.
  private stepOffset(body: Body, dt: number): void {
    const mass = body.index === this.model.owner ? 3 : 1 + 1.1 * Math.min(1, body.bright);
    const w0 = 20 / Math.sqrt(mass);
    if (body.dragging && this.drag && this.drag.index === body.index) {
      const tx = this.screenToWorldX(this.drag.grabX) - body.cx, ty = this.screenToWorldY(this.drag.grabY) - body.cy;
      // Heavier stars lag behind the finger for longer.
      const k = 1 - Math.exp(-dt * w0 * 0.25);
      body.ox += (tx - body.ox) * k; body.oy += (ty - body.oy) * k;
      this.tugNeighbours(body);
    } else if (body.homing) {
      const k = 1 - Math.exp(-dt * 9);
      body.ox += -body.ox * k; body.oy += -body.oy * k;
      if (Math.abs(body.ox) + Math.abs(body.oy) < 0.3) { body.ox = body.oy = 0; body.homing = false; }
    } else if (body.ox || body.oy) {
      const f = Math.exp(-3.5 * dt);
      body.ovx *= f; body.ovy *= f;
      body.ox += body.ovx * dt; body.oy += body.ovy * dt;
      if (Math.abs(body.ovx) + Math.abs(body.ovy) < 2) { body.ovx = body.ovy = 0; }
    }
    body.tugX += body.tvx * dt; body.tugY += body.tvy * dt;
    body.tvx += (-body.tugX * 150 - body.tvx * 9) * dt; body.tvy += (-body.tugY * 150 - body.tvy * 9) * dt;
    if (!body.dragging && Math.abs(body.tugX) + Math.abs(body.tugY) < 0.03 && Math.abs(body.tvx) + Math.abs(body.tvy) < 0.3) { body.tugX = body.tugY = body.tvx = body.tvy = 0; }
  }

  private tugNeighbours(body: Body): void {
    for (const link of this.model.links) {
      if (link.a !== body.index && link.b !== body.index) continue;
      const other = this.bodies[link.a === body.index ? link.b : link.a];
      const dx = body.cx + body.ox - other.cx, dy = body.cy + body.oy - other.cy, len = Math.hypot(dx, dy) || 1;
      const amount = clamp(len / 300, 0, 1) * 4;
      other.tvx += (dx / len) * amount * 0.02;
      other.tvy += (dy / len) * amount * 0.02;
    }
  }

  private screenToWorldX(px: number): number { return this.camX + (px - (this.region.x0 + (this.region.x1 - this.region.x0) / 2)) / this.camS; }
  private screenToWorldY(py: number): number { return this.camY + (py - (this.region.y0 + (this.region.y1 - this.region.y0) / 2)) / this.camS; }

  private softEdges(): void {
    const b = this.layout.bounds, margin = 60;
    const ex = this.camX < b.x0 - margin ? this.camX - (b.x0 - margin) : this.camX > b.x1 + margin ? this.camX - (b.x1 + margin) : 0;
    const ey = this.camY < b.y0 - margin ? this.camY - (b.y0 - margin) : this.camY > b.y1 + margin ? this.camY - (b.y1 + margin) : 0;
    if (ex || ey) { this.camX -= ex * 0.12; this.camY -= ey * 0.12; this.vx *= 0.9; this.vy *= 0.9; }
  }

  // ---- drawing -----------------------------------------------------------------

  render(): void {
    this.prepare();
    const frame: MapFrame = {
      width: this.W, height: this.H, dpr: this.DPR, time: this.time, reduced: this.reduced,
      dim: this.focus >= 0 ? 0.7 : 1,
      parallaxX: this.camX * this.camS * 0.5, parallaxY: this.camY * this.camS * 0.5,
      stars: this.frameBuffers.stars, starCount: this.starCount,
      links: this.frameBuffers.links, linkCount: this.linkCount,
      nebula: this.frameBuffers.nebula, nebulaColors: this.frameBuffers.nebulaColors
    };
    this.renderer.draw(frame);
    this.drawLabels();
  }

  private prepare(): void {
    const s = this.camS, zf = clamp(Math.pow(s, 0.28), 0.82, 1.5);
    const st = this.frameBuffers.stars, lk = this.frameBuffers.links;
    this.screen.length = 0;
    let c = 0;
    const cxS = this.region.x0 + (this.region.x1 - this.region.x0) / 2, cyS = this.region.y0 + (this.region.y1 - this.region.y0) / 2;
    for (const body of this.bodies) {
      const wx = body.cx + body.ox + body.tugX;
      const wy = body.cy + body.oy + body.tugY;
      let fx = 0, fy = 0;
      if (!this.reduced) {
        const star = this.model.stars[body.index];
        const bn = Math.min(1, body.bright), amp = (star.isOwner ? 1.8 : 6 - 2.8 * bn) * (body.dragging ? 0.5 : 1);
        const P = phases(body.index), w = (0.6 + 0.4 * P[6]) * (1 - 0.45 * bn) * (star.isOwner ? 0.6 : 1), t = this.time * w;
        fx = amp * (0.62 * Math.sin(t + P[0]) + 0.28 * Math.sin(t * 1.73 + P[1]) + 0.1 * Math.sin(t * 2.9 + P[2]));
        fy = amp * (0.62 * Math.sin(t * 1.21 + P[3]) + 0.28 * Math.sin(t * 2.11 + P[4]) + 0.1 * Math.sin(t * 3.3 + P[5]));
      }
      body.driftX = fx; body.driftY = fy;
      body.sx = cxS + (wx + fx - this.camX) * s;
      body.sy = cyS + (wy + fy - this.camY) * s;
      body.coreR = 0;
    }
    for (const body of this.bodies) {
      if (body.v < 0.01) continue;
      const star = this.model.stars[body.index];
      const sun = star.isOwner, bn = body.bright, br = body.alpha;
      const shimmer = this.reduced ? 0 : Math.sin(this.time * (1.1 + 0.9 * phases(body.index)[7] * (1 - 0.5 * bn)) + phases(body.index)[2]) * (0.075 - 0.04 * bn);
      let coreR = (sun ? 6.4 : 0.95 + 2.5 * bn) * zf * s * (0.5 + 0.5 * body.v) * (1 + shimmer * 0.4);
      const half = coreR * (sun ? 14 : 7 + 14 * bn) * (1 - 0.4 * (1 - br));
      let intensity = (sun ? 1.15 : 0.25 + 1.05 * bn) * body.v * (0.1 + 0.9 * br * br) * (1 + shimmer);
      let [r, g, b] = hexRgb(kindLook(star.kind).hue);
      if (sun) [r, g, b] = [1, 0.94, 0.81];
      if (!sun && star.facts.length === 0) { const k = 0.45; r = r * k + 0.5 * (1 - k); g = g * k + 0.3 * (1 - k); b = b * k + 0.22 * (1 - k); intensity *= 0.55; }
      if (sun && !this.reduced) { const beat = Math.sin(this.time * 0.95); coreR *= 1 + 0.06 * beat; intensity *= 1 + 0.07 * beat; }
      body.coreR = coreR;
      const o = c * STAR_STRIDE;
      st[o] = body.sx; st[o + 1] = body.sy; st[o + 2] = half; st[o + 3] = (1 - br) / 0.8;
      st[o + 4] = r; st[o + 5] = g; st[o + 6] = b; st[o + 7] = intensity;
      st[o + 8] = coreR / half;
      st[o + 9] = sun ? 0.35 : clamp((bn - 0.68) / 0.32, 0, 1) * 0.85 * (0.3 + 0.7 * br);
      st[o + 10] = sun ? 1 : 0; st[o + 11] = 0;
      this.screen.push({ index: body.index, x: body.sx, y: body.sy, r: Math.max(sun ? 30 : 23, coreR + 10) });
      c++;
      if (c >= MAX_STARS - DUST_COUNT) break;
    }
    if (this.layout.dust && this.model.unlinked.length) {
      const dustAlpha = 0.14 + 0.06 * Math.sin(this.time * 0.7);
      for (const d of this.dust) {
        if (c >= MAX_STARS) break;
        const sx = cxS + (d.x - this.camX) * s, sy = cyS + (d.y - this.camY) * s;
        const o = c * STAR_STRIDE, half = Math.max(1.2, d.r * s * 1.4);
        st.set([sx, sy, half, 0.9, 0.72, 0.78, 0.9, dustAlpha, 0.4, 0, 0, 0], o);
        c++;
      }
    }
    this.starCount = c;
    // links
    let lc = 0;
    for (const lb of this.linkBodies) {
      if (lb.v < 0.02) continue;
      const a = this.bodies[lb.link.a], b = this.bodies[lb.link.b];
      if (a.v < 0.02 || b.v < 0.02 || lc >= MAX_LINKS) continue;
      const ax = a.sx, ay = a.sy, bx = b.sx, by = b.sy;
      const dx = bx - ax, dy = by - ay, len = Math.hypot(dx, dy) + 1e-3;
      const mx = (ax + bx) / 2 - (dy / len) * lb.bend * len, my = (ay + by) / 2 + (dx / len) * lb.bend * len;
      const touch = this.focus >= 0 && (lb.link.a === this.focus || lb.link.b === this.focus);
      const kind = lb.link.certainty === 'tentative' ? 1 : 0;
      let alpha = [0.5, 0.62][kind] * (0.6 + 0.55 * Math.max(body2bright(a), body2bright(b)));
      let width = [0.55, 0.55][kind];
      if (touch) { alpha *= 1.5; width *= 1.35; }
      alpha *= lb.em * Math.min(1, Math.min(a.v, b.v) * 1.2) * lb.v;
      const cold = lb.ended ? 1 : 0;
      const col = linkColour(this.model.stars[lb.link.a], this.model.stars[lb.link.b]);
      const o = lc * LINK_STRIDE;
      lk.set([ax, ay, bx, by, mx, my, width, kind,
        col[0] * (1 - cold) + 0.43 * cold, col[1] * (1 - cold) + 0.55 * cold, col[2] * (1 - cold) + 0.8 * cold, Math.min(1.1, alpha) * (cold ? 0.6 : 1),
        touch && !this.reduced ? 0.8 : 0, a.index === this.focus ? 1 : -1, lb.link.index * 0.37 % 1, len * 1.08 + 1], o);
      lc++;
    }
    this.linkCount = lc;
    // nebula tints per group, weighted by visible stars
    const nb = this.frameBuffers.nebula, nc = this.frameBuffers.nebulaColors;
    const groupColours = [[0.72, 0.62, 1], [0.45, 0.72, 1], [0.45, 0.55, 0.95], [0.35, 0.9, 0.7], [1, 0.74, 0.4], [1, 0.45, 0.62]];
    for (let g = 0; g < 6; g++) {
      nb[g * 4] = cxS; nb[g * 4 + 1] = cyS; nb[g * 4 + 2] = 90; nb[g * 4 + 3] = 0;
      nc[g * 3] = groupColours[g][0]; nc[g * 3 + 1] = groupColours[g][1]; nc[g * 3 + 2] = groupColours[g][2];
    }
    this.model.groups.forEach((group, gi) => {
      const slot = gi % 6;
      let sx = 0, sy = 0, w = 0;
      for (const member of group.members) {
        const body = this.bodies[member];
        if (body.v > 0.05) { const ww = body.v * (0.4 + 0.6 * body.bright + 0.1); sx += body.sx * ww; sy += body.sy * ww; w += ww; }
      }
      if (!w) return;
      nb[slot * 4] = sx / w; nb[slot * 4 + 1] = sy / w;
      nb[slot * 4 + 2] = Math.max(90, this.layout.groupR[gi] * 1.7 * s * clamp(zf, 0.9, 1.2));
      nb[slot * 4 + 3] = Math.min(1, w / (group.members.length * 0.5));
    });
  }

  // Labels: the focused memory and its neighbours, or the leading names when nothing is focused. Collision tested on screen.
  private drawLabels(): void {
    const ctx = this.ctx;
    ctx.setTransform(this.DPR, 0, 0, this.DPR, 0, 0);
    ctx.clearRect(0, 0, this.W, this.H);
    ctx.textBaseline = 'alphabetic';
    const board = new LabelBoard(this.region);
    const measure = (text: string, font: string) => this.measure(text, font);
    for (const s of this.screen) board.add({ x0: s.x - 6, y0: s.y - 6, x1: s.x + 6, y1: s.y + 6 });
    if (this.focus >= 0) this.drawFocusLabels(board, measure);
    else this.drawOverviewLabels(board, measure);
    if (this.layout.dust && this.model.unlinked.length) this.drawDustLabel(board, measure);
    ctx.globalAlpha = 1;
    // The first boxes are the star squares; the rest are the labels actually drawn.
    this.placedBoxes = board.all().slice(this.screen.length);
  }

  // Read-only view of the state, for the browser tests and for debugging. Plain data only.
  snapshot(): {
    mode: 'webgl' | 'canvas2d'; disposed: boolean; selected: number; neighbours: number[]; neighbourTotal: number;
    moved: number; labels: Box[]; offsets: Array<{ index: number; x: number; y: number }>; dust: { x: number; y: number; r: number } | null;
  } {
    const dust = this.layout.dust;
    return {
      mode: this.mode, disposed: this.disposed, selected: this.focus,
      neighbours: this.neighbours.map(n => n.index), neighbourTotal: this.neighbourTotal, moved: this.movedCount(),
      labels: this.placedBoxes.map(box => ({ ...box })),
      offsets: this.bodies.filter(b => Math.abs(b.ox) + Math.abs(b.oy) > 0.01).map(b => ({ index: b.index, x: b.ox, y: b.oy })),
      dust: dust ? { x: this.toScreenX(dust.x), y: this.toScreenY(dust.y), r: dust.r * this.camS } : null
    };
  }

  // Screen position of a visible star, or null.
  screenOf(index: number): { x: number; y: number } | null {
    const body = this.bodies[index];
    return body && body.visible && body.v > 0.5 ? { x: body.sx, y: body.sy } : null;
  }

  private drawFocusLabels(board: LabelBoard, measure: (t: string, f: string) => number): void {
    const f = this.bodies[this.focus];
    const star = this.model.stars[this.focus];
    const width = Math.min(190, (this.region.x1 - this.region.x0) * 0.45);
    const cap = (star.isOwner ? 'Pessoa · você' : kindName(star.kind) ?? 'Memória').toUpperCase();
    const nameLines = wrapLines(star.name, width, measure, BOLD_FONT, 2);
    const blockHeight = nameLines.length * 21 + 18;
    const blockWidth = Math.max(...nameLines.map(line => measure(line, BOLD_FONT)), measure(cap, CAPTION_FONT) + 10, 60) + 19;
    const sides = preferredSides(0, -1);
    const at = placeBlock(board, f.sx, f.sy, f.coreR, blockWidth, blockHeight, sides);
    if (at) {
      drawHaloText(this.ctx, nameLines[0], at.x + 19, at.y + 15, BOLD_FONT, '#f4f7ff', 1);
      nameLines.slice(1).forEach((line, i) => drawHaloText(this.ctx, line, at.x + 19, at.y + 36 + i * 21, BOLD_FONT, '#f4f7ff', 1));
      this.ctx.font = CAPTION_FONT; this.ctx.textAlign = 'left';
      this.ctx.globalAlpha = 0.8; this.ctx.fillStyle = 'rgba(190,205,240,.9)';
      this.ctx.fillText(cap, at.x + 19, at.y + blockHeight - 8);
      this.ctx.globalAlpha = 1;
      this.drawIcon(star.kind, star.isOwner, at.x, at.y + 2, '#fff');
    }
    const labels = this.neighbourLabels();
    for (const n of this.neighbours) {
      const body = this.bodies[n.index];
      if (body.v < 0.3) continue;
      const neighbour = this.model.stars[n.index];
      const chip = labels.find(l => l.index === n.index)?.chip ?? '';
      const nameW = Math.min(170, Math.max(60, measure(neighbour.name, BOLD_FONT) + 19));
      const chipW = measure(chip, CHIP_FONT) + 14;
      const w = Math.max(nameW, chipW + 19);
      const dx = body.sx - f.sx, dy = body.sy - f.sy;
      const sides = preferredSides(dx, dy);
      const blockPlace = placeBlock(board, body.sx, body.sy, body.coreR, w, 16 + 21 + 2, sides) ?? placeBlock(board, body.sx, body.sy, body.coreR, Math.max(60, measure(neighbour.name, BOLD_FONT) + 19), 18, sides);
      if (!blockPlace) continue;
      drawHaloText(this.ctx, neighbour.name, blockPlace.x + 19, blockPlace.y + 13, BOLD_FONT, kindLook(neighbour.kind).hue, 1);
      this.drawChip(blockPlace.x + 19, blockPlace.y + 19, chip, measure);
      this.drawIcon(neighbour.kind, neighbour.isOwner, blockPlace.x, blockPlace.y + 1, kindLook(neighbour.kind).hue);
    }
  }

  private drawChip(x: number, y: number, text: string, measure: (t: string, f: string) => number): void {
    const w = measure(text, CHIP_FONT) + 14;
    const ctx = this.ctx;
    ctx.globalAlpha = 1;
    ctx.fillStyle = 'rgba(10,16,32,.62)'; ctx.strokeStyle = 'rgba(190,205,240,.22)'; ctx.lineWidth = 1;
    ctx.beginPath(); ctx.roundRect(x + 0.5, y + 0.5, w - 1, 16, 8); ctx.fill(); ctx.stroke();
    ctx.font = CHIP_FONT; ctx.textAlign = 'center'; ctx.textBaseline = 'middle'; ctx.fillStyle = '#c6d1ea';
    ctx.fillText(text, x + w / 2, y + 8.5, w - 8);
    ctx.textBaseline = 'alphabetic';
  }

  private drawOverviewLabels(board: LabelBoard, measure: (t: string, f: string) => number): void {
    const order = [...this.bodies].filter(b => b.visible && b.v > 0.2).sort((p, q) => this.rank(q) - this.rank(p));
    const leaders = this.model.groups.map(group => group.members.reduce<number>((best, m) => (best < 0 || this.bodies[m].bright > this.bodies[best].bright ? m : best), -1));
    const names = new Set<number>(leaders.filter(index => index >= 0));
    const sun = this.model.owner;
    const limit = this.insets.wideMargin ? 6 + Math.round((this.model.stars.length - 6) * clamp((this.camS - 0.75) / 1.7, 0, 1)) : 14 + Math.round((this.model.stars.length - 14) * clamp((this.camS - 0.75) / 1.7, 0, 1));
    const picked: Body[] = [];
    if (sun >= 0 && this.bodies[sun].visible) picked.push(this.bodies[sun]);
    for (const body of order) { if (picked.length >= limit + 1) break; if (body.index !== sun && (names.has(body.index) || picked.length < limit)) picked.push(body); }
    for (const body of picked) {
      const star = this.model.stars[body.index];
      if (body.v < 0.5) continue;
      const name = cut(star.name, this.insets.wideMargin ? 320 : 176, measure, NAME_FONT);
      const width = measure(name, NAME_FONT);
      const at = placeName(board, body.sx, body.sy, body.coreR, width, body.side);
      if (!at) continue;
      body.side = at.side;
      drawHaloText(this.ctx, name, at.x, at.y + 12, NAME_FONT, body.index === sun ? '#fff3d6' : kindLook(star.kind).hue, body.alpha * body.v);
    }
    this.drawGroupCaptions(board, measure);
  }

  private rank(body: Body): number {
    const star = this.model.stars[body.index];
    return (body.dragging ? 1e7 : 0) + (star.isOwner ? 1e6 : 0) + factsAt(star, this.month).length * 10 + body.bright;
  }

  private drawGroupCaptions(board: LabelBoard, measure: (t: string, f: string) => number): void {
    if (this.camS >= 1.6) return;
    this.model.groups.forEach((group, gi) => {
      if (!group.caption) return;
      const text = group.caption.toUpperCase();
      const cx = this.toScreenX(this.layout.groupX[gi]), cy = this.toScreenY(this.layout.groupY[gi]) - this.layout.groupR[gi] * this.camS - 10;
      const w = measure(text, CAPTION_FONT) + 4;
      const box = { x0: cx - w / 2 - 3, y0: cy - 9, x1: cx + w / 2 + 3, y1: cy + 5 };
      if (!board.free(box)) return;
      board.add(box);
      this.ctx.font = CAPTION_FONT; this.ctx.textAlign = 'center';
      this.ctx.globalAlpha = 0.55; this.ctx.fillStyle = 'rgba(190,205,240,.9)';
      this.ctx.fillText(text, cx, cy);
      this.ctx.globalAlpha = 1;
    });
  }

  private drawDustLabel(board: LabelBoard, measure: (t: string, f: string) => number): void {
    const dust = this.layout.dust;
    if (!dust) return;
    const x = this.toScreenX(dust.x), cy = this.toScreenY(dust.y), reach = dust.r * this.camS + 14;
    const text = `Sem ligação · ${this.model.unlinked.length}`;
    const w = measure(text, CHIP_FONT) + 14;
    // Below the dust, else above it, so the count is never lost at the edge of the sky.
    for (const y of [cy + reach, cy - reach - 2]) {
      const box = { x0: x - w / 2, y0: y - 12, x1: x + w / 2, y1: y + 6 };
      if (!board.free(box)) continue;
      board.add(box);
      this.drawChip(x - w / 2, y - 12, text, measure);
      return;
    }
  }

  private drawIcon(kind: string | null, owner: boolean, x: number, y: number, colour: string): void {
    const look = owner ? kindLook('pessoa') : kindLook(kind);
    const path = this.icons.get(look.icon) ?? new Path2D(look.icon);
    this.icons.set(look.icon, path);
    this.ctx.save();
    this.ctx.translate(x, y); this.ctx.scale(13 / 24, 13 / 24);
    this.ctx.lineWidth = 1.9 * 24 / 13 * 0.78; this.ctx.lineCap = 'round'; this.ctx.lineJoin = 'round';
    this.ctx.strokeStyle = colour; this.ctx.globalAlpha = 0.95;
    this.ctx.stroke(path);
    this.ctx.restore();
  }

  private measure(text: string, font: string): number {
    const key = `${font}|${text}`;
    const cached = this.textWidths.get(key);
    if (cached !== undefined) return cached;
    this.ctx.font = font;
    const width = this.ctx.measureText(text).width;
    if (this.textWidths.size > 2000) this.textWidths.clear();
    this.textWidths.set(key, width);
    return width;
  }
}

function body2bright(body: Body): number { return Math.min(1, body.bright); }

function linkColour(a: MapStar, b: MapStar): [number, number, number] {
  const ca = hexRgb(kindLook(a.kind).hue), cb = hexRgb(kindLook(b.kind).hue);
  return [0, 1, 2].map(i => ((ca[i] + cb[i]) / 2) * 0.62 + [0.78, 0.86, 1][i] * 0.38) as [number, number, number];
}

function hexRgb(hex: string): [number, number, number] {
  const n = parseInt(hex.slice(1), 16);
  return [((n >> 16) & 255) / 255, ((n >> 8) & 255) / 255, (n & 255) / 255];
}

const PHASES = new Map<number, number[]>();
function phases(index: number): number[] {
  const cached = PHASES.get(index);
  if (cached) return cached;
  const rand = seededRandom(index * 7919 + 17);
  const value = [rand() * 6.28, rand() * 6.28, rand() * 6.28, rand() * 6.28, rand() * 6.28, rand() * 6.28, rand(), rand()];
  PHASES.set(index, value);
  return value;
}
