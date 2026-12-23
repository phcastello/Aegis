// SPDX-License-Identifier: AGPL-3.0-only
// Copyright (C) 2026 Pedro Hasson Castello
// See ADDITIONAL_TERMS.md for the attribution term.

// Canvas 2D fallback of the approved prototype: same look, simpler. Used when WebGL2 is missing or fails.
import type { FrameBuffers, FrameParams, Renderer } from './memoryMapGl';
import { rng } from './memoryMapMath';

const BGF = (() => { const R = rng(21), a: number[][] = []; for (let i = 0; i < 320; i++) a.push([R(), R(), [.05, .12, .26][i % 3], .6 + R() * 1.2, .2 + R() * .6, R() * 6.3]); return a; })();

export function createFallbackRenderer(canvas: HTMLCanvasElement, buf: FrameBuffers, tintOf: (index: number) => number[], camOf: () => { x: number; y: number; s: number }): Renderer {
  const g = canvas.getContext('2d')!;
  const SPR = new Map<string, HTMLCanvasElement>();
  const sprite = (rgb: number[], key: string) => {
    const hit = SPR.get(key); if (hit) return hit;
    const S = 64, c = document.createElement('canvas'); c.width = c.height = S; const x = c.getContext('2d')!;
    const col = (a: number) => 'rgba(' + (rgb[0] * 255 | 0) + ',' + (rgb[1] * 255 | 0) + ',' + (rgb[2] * 255 | 0) + ',' + a + ')';
    const gr = x.createRadialGradient(S / 2, S / 2, 0, S / 2, S / 2, S / 2);
    gr.addColorStop(0, 'rgba(255,250,240,1)'); gr.addColorStop(.06, 'rgba(255,250,240,.95)'); gr.addColorStop(.12, col(.7)); gr.addColorStop(.3, col(.2)); gr.addColorStop(.62, col(.05)); gr.addColorStop(1, col(0));
    x.fillStyle = gr; x.fillRect(0, 0, S, S); SPR.set(key, c); return c;
  };
  return {
    mode: 'canvas2d',
    canvas: () => canvas,
    draw(p: FrameParams) {
      const { W, H, DPR, T, RM, dim, nStar, nLink } = p, { UG, ND, LD } = buf, cam = camOf();
      const cw = Math.round(W * DPR), ch = Math.round(H * DPR);
      if (canvas.width !== cw || canvas.height !== ch) { canvas.width = cw; canvas.height = ch; }
      g.setTransform(DPR, 0, 0, DPR, 0, 0); g.globalCompositeOperation = 'source-over';
      const bgg = g.createLinearGradient(0, 0, 0, H); bgg.addColorStop(0, '#050a1a'); bgg.addColorStop(1, '#0a1228'); g.fillStyle = bgg; g.fillRect(0, 0, W, H);
      g.globalCompositeOperation = 'lighter';
      for (let i = 0; i < UG.length / 4; i++) {
        if (UG[i * 4 + 3] < .02) continue;
        const x = UG[i * 4], y = UG[i * 4 + 1], r = UG[i * 4 + 2] * 1.5, gr = g.createRadialGradient(x, y, 0, x, y, r), c = tintOf(i);
        const col = (a: number) => 'rgba(' + (c[0] * 255 | 0) + ',' + (c[1] * 255 | 0) + ',' + (c[2] * 255 | 0) + ',' + a + ')';
        gr.addColorStop(0, col(.1 * UG[i * 4 + 3] * dim)); gr.addColorStop(1, col(0)); g.fillStyle = gr; g.fillRect(x - r, y - r, 2 * r, 2 * r);
      }
      for (const s of BGF) { const x = ((s[0] * W - cam.x * cam.s * .5 * s[2]) % W + W) % W, y = ((s[1] * H - cam.y * cam.s * .5 * s[2]) % H + H) % H; g.globalAlpha = s[4] * (RM ? 1 : .75 + .25 * Math.sin(T * 1.1 + s[5])); g.fillStyle = '#dfe8ff'; g.fillRect(x, y, s[3], s[3]); }
      g.globalAlpha = 1; g.lineCap = 'round';
      for (let i = 0; i < nLink; i++) {
        const o = i * 16, kind = LD[o + 7], a = LD[o + 11] * .8; if (a < .02) continue;
        g.strokeStyle = 'rgba(' + (LD[o + 8] * 255 | 0) + ',' + (LD[o + 9] * 255 | 0) + ',' + (LD[o + 10] * 255 | 0) + ',' + Math.min(1, a) + ')';
        g.lineWidth = Math.max(.5, LD[o + 6]); g.setLineDash(kind === 1 ? [1.5, 3.5] : kind === 4 ? [7, 5] : []);
        g.beginPath(); g.moveTo(LD[o], LD[o + 1]); g.quadraticCurveTo(LD[o + 4], LD[o + 5], LD[o + 2], LD[o + 3]); g.stroke();
      }
      g.setLineDash([]);
      for (let i = 0; i < nStar; i++) {
        const o = i * 12, half = ND[o + 2], rgb = [ND[o + 4], ND[o + 5], ND[o + 6]];
        g.globalAlpha = Math.min(1, ND[o + 7]);
        g.drawImage(sprite(rgb, (rgb[0] * 10 | 0) + '.' + (rgb[1] * 10 | 0) + '.' + (rgb[2] * 10 | 0)), ND[o] - half, ND[o + 1] - half, half * 2, half * 2);
      }
      g.globalAlpha = 1; g.globalCompositeOperation = 'source-over';
    },
    dispose() { SPR.clear(); }
  };
}
