// SPDX-License-Identifier: AGPL-3.0-only
// Copyright (C) 2026 Pedro Hasson Castello
// See ADDITIONAL_TERMS.md for the attribution term.

import { BG_COUNT, LINK_STRIDE, STAR_STRIDE, backgroundField, type MapFrame, type Renderer } from './memoryMapRender';

// Canvas 2D fallback for devices without WebGL2: same arrangement, simpler light.
const GROUP_COLOURS = [[0.72, 0.62, 1], [0.45, 0.72, 1], [0.45, 0.55, 0.95], [0.35, 0.9, 0.7], [1, 0.74, 0.4], [1, 0.45, 0.62]];

export class MemoryMapCanvas implements Renderer {
  readonly kind = 'canvas2d' as const;
  private ctx: CanvasRenderingContext2D | null;
  private readonly background = backgroundField();
  private readonly sprites = new Map<string, HTMLCanvasElement>();

  private constructor(private readonly canvas: HTMLCanvasElement, ctx: CanvasRenderingContext2D) {
    this.ctx = ctx;
  }

  static create(canvas: HTMLCanvasElement): MemoryMapCanvas | null {
    const ctx = canvas.getContext('2d');
    return ctx ? new MemoryMapCanvas(canvas, ctx) : null;
  }

  resize(width: number, height: number, dpr: number): void {
    const cw = Math.round(width * dpr), ch = Math.round(height * dpr);
    if (this.canvas.width !== cw || this.canvas.height !== ch) { this.canvas.width = cw; this.canvas.height = ch; }
  }

  private sprite(r: number, g: number, b: number): HTMLCanvasElement {
    const key = `${Math.round(r * 10)}.${Math.round(g * 10)}.${Math.round(b * 10)}`;
    const cached = this.sprites.get(key);
    if (cached) return cached;
    const size = 64, c = document.createElement('canvas');
    c.width = c.height = size;
    const ctx = c.getContext('2d');
    if (!ctx) return c;
    const col = (a: number) => `rgba(${Math.round(r * 255)},${Math.round(g * 255)},${Math.round(b * 255)},${a})`;
    const grad = ctx.createRadialGradient(size / 2, size / 2, 0, size / 2, size / 2, size / 2);
    grad.addColorStop(0, 'rgba(255,250,240,1)'); grad.addColorStop(0.06, 'rgba(255,250,240,.95)');
    grad.addColorStop(0.12, col(0.7)); grad.addColorStop(0.3, col(0.2)); grad.addColorStop(0.62, col(0.05)); grad.addColorStop(1, col(0));
    ctx.fillStyle = grad; ctx.fillRect(0, 0, size, size);
    this.sprites.set(key, c);
    return c;
  }

  draw(frame: MapFrame): void {
    const ctx = this.ctx;
    if (!ctx) return;
    const { width: W, height: H, dpr } = frame;
    ctx.setTransform(dpr, 0, 0, dpr, 0, 0);
    ctx.globalCompositeOperation = 'source-over';
    const sky = ctx.createLinearGradient(0, 0, 0, H);
    sky.addColorStop(0, '#050a1a'); sky.addColorStop(1, '#0a1228');
    ctx.fillStyle = sky; ctx.fillRect(0, 0, W, H);
    ctx.globalCompositeOperation = 'lighter';
    for (let g = 0; g < 6; g++) {
      const weight = frame.nebula[g * 4 + 3];
      if (weight < 0.02) continue;
      const x = frame.nebula[g * 4], y = frame.nebula[g * 4 + 1], r = frame.nebula[g * 4 + 2] * 1.5;
      const c = GROUP_COLOURS[g];
      const grad = ctx.createRadialGradient(x, y, 0, x, y, r);
      grad.addColorStop(0, `rgba(${Math.round(c[0] * 255)},${Math.round(c[1] * 255)},${Math.round(c[2] * 255)},${0.1 * weight * frame.dim})`);
      grad.addColorStop(1, 'rgba(0,0,0,0)');
      ctx.fillStyle = grad; ctx.fillRect(x - r, y - r, 2 * r, 2 * r);
    }
    for (let i = 0; i < BG_COUNT; i++) {
      const o = i * 10, depth = this.background[o + 2];
      const x = (((this.background[o] * W - (frame.parallaxX * depth)) % W) + W) % W;
      const y = (((this.background[o + 1] * H - frame.parallaxY * depth) % H) + H) % H;
      ctx.globalAlpha = this.background[o + 7] * (frame.reduced ? 1 : 0.75 + 0.25 * Math.sin(frame.time * 1.1 + this.background[o + 8]));
      ctx.fillStyle = '#dfe8ff';
      ctx.fillRect(x, y, this.background[o + 3], this.background[o + 3]);
    }
    ctx.globalAlpha = 1; ctx.lineCap = 'round';
    for (let i = 0; i < frame.linkCount; i++) {
      const o = i * LINK_STRIDE, alpha = Math.min(1, frame.links[o + 11] * 0.8);
      if (alpha < 0.02) continue;
      ctx.strokeStyle = `rgba(${Math.round(frame.links[o + 8] * 255)},${Math.round(frame.links[o + 9] * 255)},${Math.round(frame.links[o + 10] * 255)},${alpha})`;
      ctx.lineWidth = Math.max(0.5, frame.links[o + 6]);
      const kind = frame.links[o + 7];
      ctx.setLineDash(kind === 1 ? [1.5, 3.5] : kind === 4 ? [7, 5] : []);
      ctx.beginPath(); ctx.moveTo(frame.links[o], frame.links[o + 1]);
      ctx.quadraticCurveTo(frame.links[o + 4], frame.links[o + 5], frame.links[o + 2], frame.links[o + 3]);
      ctx.stroke();
    }
    ctx.setLineDash([]);
    for (let i = 0; i < frame.starCount; i++) {
      const o = i * STAR_STRIDE, half = frame.stars[o + 2];
      ctx.globalAlpha = Math.min(1, frame.stars[o + 7]);
      ctx.drawImage(this.sprite(frame.stars[o + 4], frame.stars[o + 5], frame.stars[o + 6]), frame.stars[o] - half, frame.stars[o + 1] - half, half * 2, half * 2);
    }
    ctx.globalAlpha = 1; ctx.globalCompositeOperation = 'source-over';
  }

  dispose(): void {
    this.sprites.clear();
    this.ctx = null;
    this.canvas.width = 0; this.canvas.height = 0;
  }
}
