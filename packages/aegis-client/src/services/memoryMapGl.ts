// SPDX-License-Identifier: AGPL-3.0-only
// Copyright (C) 2026 Pedro Hasson Castello
// See ADDITIONAL_TERMS.md for the attribution term.

// WebGL2 drawing of the approved prototype: nebula, background stars, links, stars. The engine fills the buffers.
import { rng } from './memoryMapMath';
import { FS_BG, FS_LK, FS_NEB, FS_ST, SEG, VS_BG, VS_LK, VS_NEB, VS_ST } from './memoryMapShaders';

export interface FrameBuffers { ND: Float32Array; LD: Float32Array; UG: Float32Array; UGC: Float32Array }
export interface FrameParams {
  W: number; H: number; DPR: number; T: number; RM: boolean; dim: number;
  parx: number; pary: number; nStar: number; nLink: number;
}
export interface Renderer { mode: 'webgl' | 'canvas2d'; draw(p: FrameParams): void; dispose(): void; canvas(): HTMLCanvasElement }

type Prog = WebGLProgram & { u?: Record<string, WebGLUniformLocation | null> };

export function createGlRenderer(canvas: HTMLCanvasElement, buf: FrameBuffers, bgCount: number, onRestore: () => void): Renderer | null {
  let gl: WebGL2RenderingContext | null = null;
  try { gl = canvas.getContext('webgl2', { antialias: false, alpha: false, powerPreference: 'high-performance', preserveDrawingBuffer: false }); } catch { gl = null; }
  if (!gl) return null;
  const g = gl;
  let P: Record<string, Prog> = {};
  let VAO: Record<string, WebGLVertexArrayObject | null> = {};
  let BUF: Record<string, WebGLBuffer | null> = {};
  let lost = false;
  const compile = (type: number, src: string) => {
    const s = g.createShader(type)!; g.shaderSource(s, src); g.compileShader(s);
    if (!g.getShaderParameter(s, g.COMPILE_STATUS)) throw new Error(g.getShaderInfoLog(s) ?? 'shader');
    return s;
  };
  const prog = (vs: string, fs: string): Prog => {
    const p = g.createProgram()! as Prog;
    g.attachShader(p, compile(g.VERTEX_SHADER, vs)); g.attachShader(p, compile(g.FRAGMENT_SHADER, fs)); g.linkProgram(p);
    if (!g.getProgramParameter(p, g.LINK_STATUS)) throw new Error(g.getProgramInfoLog(p) ?? 'program');
    p.u = {}; return p;
  };
  const uf = (p: Prog, n: string) => p.u![n] ?? (p.u![n] = g.getUniformLocation(p, n));

  function init(): void {
    P = { neb: prog(VS_NEB, FS_NEB), bg: prog(VS_BG, FS_BG), st: prog(VS_ST, FS_ST), lk: prog(VS_LK, FS_LK) };
    VAO = { neb: g.createVertexArray() };
    // background stars (static; positions wrap with parallax in the shader)
    const R = rng(21); const bg = new Float32Array(bgCount * 10);
    for (let i = 0; i < bgCount; i++) {
      const L = i < bgCount * .55 ? 0 : i < bgCount * .85 ? 1 : 2, sz = [1.1, 1.5, 2.1][L] * (.7 + R() * .7), tw = R() < .22;
      const warm = R(), cr = warm < .2 ? [1, .86, .74] : warm < .5 ? [.78, .86, 1] : [.92, .95, 1];
      bg.set([R(), R(), [.05, .12, .26][L], sz, cr[0], cr[1], cr[2], (.25 + R() * .55) * [.8, 1, 1.15][L], R() * 6.28, tw ? .8 + R() * 1.8 : 0], i * 10);
    }
    VAO.bg = g.createVertexArray(); g.bindVertexArray(VAO.bg);
    BUF.bg = g.createBuffer(); g.bindBuffer(g.ARRAY_BUFFER, BUF.bg); g.bufferData(g.ARRAY_BUFFER, bg, g.STATIC_DRAW);
    [[0, 4, 0], [1, 4, 16], [2, 2, 32]].forEach(([l, n, o]) => { g.enableVertexAttribArray(l); g.vertexAttribPointer(l, n, g.FLOAT, false, 40, o); });
    // stars
    VAO.st = g.createVertexArray(); g.bindVertexArray(VAO.st);
    BUF.q = g.createBuffer(); g.bindBuffer(g.ARRAY_BUFFER, BUF.q); g.bufferData(g.ARRAY_BUFFER, new Float32Array([-1, -1, 1, -1, -1, 1, 1, 1]), g.STATIC_DRAW);
    g.enableVertexAttribArray(0); g.vertexAttribPointer(0, 2, g.FLOAT, false, 0, 0);
    BUF.st = g.createBuffer(); g.bindBuffer(g.ARRAY_BUFFER, BUF.st); g.bufferData(g.ARRAY_BUFFER, buf.ND.byteLength, g.DYNAMIC_DRAW);
    for (let l = 1; l <= 3; l++) { g.enableVertexAttribArray(l); g.vertexAttribPointer(l, 4, g.FLOAT, false, 48, (l - 1) * 16); g.vertexAttribDivisor(l, 1); }
    // links
    VAO.lk = g.createVertexArray(); g.bindVertexArray(VAO.lk);
    const ts = new Float32Array((SEG + 1) * 4); for (let i = 0; i <= SEG; i++) ts.set([i / SEG, -1, i / SEG, 1], i * 4);
    BUF.ts = g.createBuffer(); g.bindBuffer(g.ARRAY_BUFFER, BUF.ts); g.bufferData(g.ARRAY_BUFFER, ts, g.STATIC_DRAW);
    g.enableVertexAttribArray(0); g.vertexAttribPointer(0, 2, g.FLOAT, false, 0, 0);
    BUF.lk = g.createBuffer(); g.bindBuffer(g.ARRAY_BUFFER, BUF.lk); g.bufferData(g.ARRAY_BUFFER, buf.LD.byteLength, g.DYNAMIC_DRAW);
    for (let l = 1; l <= 4; l++) { g.enableVertexAttribArray(l); g.vertexAttribPointer(l, 4, g.FLOAT, false, 64, (l - 1) * 16); g.vertexAttribDivisor(l, 1); }
    g.bindVertexArray(null);
  }
  try { init(); } catch (error) { console.warn('WebGL indisponível, usando Canvas 2D:', error); return null; }

  const onLost = (event: Event) => { event.preventDefault(); lost = true; };
  const onRestored = () => { try { init(); lost = false; onRestore(); } catch { lost = true; } };
  canvas.addEventListener('webglcontextlost', onLost);
  canvas.addEventListener('webglcontextrestored', onRestored);

  return {
    mode: 'webgl',
    canvas: () => canvas,
    draw(p) {
      if (lost || g.isContextLost()) return;
      const { W, H, DPR, T, RM, dim, parx, pary, nStar, nLink } = p;
      const cw = Math.round(W * DPR), ch = Math.round(H * DPR);
      if (canvas.width !== cw || canvas.height !== ch) { canvas.width = cw; canvas.height = ch; }
      g.viewport(0, 0, cw, ch);
      // nebula
      g.disable(g.BLEND); g.useProgram(P.neb); g.bindVertexArray(VAO.neb);
      g.uniform2f(uf(P.neb, 'uRes'), W, H); g.uniform2f(uf(P.neb, 'uOff'), parx * .35, pary * .35); g.uniform1f(uf(P.neb, 'uDpr'), DPR); g.uniform1f(uf(P.neb, 'uDim'), dim);
      g.uniform4fv(uf(P.neb, 'uG'), buf.UG); g.uniform3fv(uf(P.neb, 'uGC'), buf.UGC);
      g.drawArrays(g.TRIANGLES, 0, 3);
      g.enable(g.BLEND); g.blendFunc(g.ONE, g.ONE);
      // background stars
      g.useProgram(P.bg); g.bindVertexArray(VAO.bg);
      g.uniform2f(uf(P.bg, 'uRes'), W, H); g.uniform2f(uf(P.bg, 'uPar'), parx, pary); g.uniform1f(uf(P.bg, 'uDpr'), DPR); g.uniform1f(uf(P.bg, 'uT'), RM ? 0 : T);
      g.drawArrays(g.POINTS, 0, bgCount);
      // links
      if (nLink) {
        g.useProgram(P.lk); g.bindVertexArray(VAO.lk);
        g.bindBuffer(g.ARRAY_BUFFER, BUF.lk); g.bufferSubData(g.ARRAY_BUFFER, 0, buf.LD, 0, nLink * 16);
        g.uniform2f(uf(P.lk, 'uRes'), W, H); g.uniform1f(uf(P.lk, 'uT'), T); g.uniform1f(uf(P.lk, 'uDpr'), DPR);
        g.drawArraysInstanced(g.TRIANGLE_STRIP, 0, (SEG + 1) * 2, nLink);
      }
      // stars
      if (nStar) {
        g.useProgram(P.st); g.bindVertexArray(VAO.st);
        g.bindBuffer(g.ARRAY_BUFFER, BUF.st); g.bufferSubData(g.ARRAY_BUFFER, 0, buf.ND, 0, nStar * 12);
        g.uniform2f(uf(P.st, 'uRes'), W, H);
        g.drawArraysInstanced(g.TRIANGLE_STRIP, 0, 4, nStar);
      }
      g.bindVertexArray(null);
    },
    dispose() {
      canvas.removeEventListener('webglcontextlost', onLost);
      canvas.removeEventListener('webglcontextrestored', onRestored);
      for (const p of Object.values(P)) g.deleteProgram(p);
      for (const b of Object.values(BUF)) g.deleteBuffer(b);
      for (const v of Object.values(VAO)) g.deleteVertexArray(v);
      P = {}; BUF = {}; VAO = {};
      g.getExtension('WEBGL_lose_context')?.loseContext();
    }
  };
}
