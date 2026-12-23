// SPDX-License-Identifier: AGPL-3.0-only
// Copyright (C) 2026 Pedro Hasson Castello
// See ADDITIONAL_TERMS.md for the attribution term.

import {
  BG_COUNT, LINK_STRIDE, MAX_LINKS, MAX_STARS, STAR_STRIDE, backgroundField,
  type MapFrame, type Renderer
} from './memoryMapRender';

// WebGL2 path: nebula, background, links and stars as instanced quads. Shaders are the approved prototype's.
const HEAD = '#version 300 es\nprecision highp float;\n';
const VS_NEB = `${HEAD}void main(){vec2 p=vec2(float((gl_VertexID<<1)&2),float(gl_VertexID&2));gl_Position=vec4(p*2.-1.,0.,1.);}`;
const FS_NEB = `${HEAD}
uniform vec2 uRes,uOff; uniform float uDpr,uDim; uniform vec4 uG[6]; uniform vec3 uGC[6]; out vec4 o;
float h21(vec2 p){p=fract(p*vec2(123.34,456.21));p+=dot(p,p+45.32);return fract(p.x*p.y);}
float vn(vec2 p){vec2 i=floor(p),f=fract(p);f=f*f*(3.-2.*f);return mix(mix(h21(i),h21(i+vec2(1,0)),f.x),mix(h21(i+vec2(0,1)),h21(i+vec2(1,1)),f.x),f.y);}
float fbm(vec2 p){float a=.5,s=0.;for(int i=0;i<4;i++){s+=a*vn(p);p=p*2.03+vec2(11.7,3.1);a*=.5;}return s;}
void main(){
  vec2 px=gl_FragCoord.xy/uDpr; px.y=uRes.y-px.y; vec2 uv=px/uRes;
  vec3 col=mix(vec3(.018,.032,.070),vec3(.036,.054,.108),uv.y);
  vec2 q=(px+uOff)*.0046;
  float big=fbm(q*.55+3.1);
  float st=fbm(q*1.5+vec2(7.,2.)+big*1.8);
  vec3 tint=vec3(0.); float ws=0.;
  for(int i=0;i<6;i++){float d=length(px-uG[i].xy)/uG[i].z;float w=exp(-d*d*1.1)*uG[i].w;tint+=uGC[i]*w;ws+=w;}
  float cloud=smoothstep(.30,.80,st);
  col+=tint*(.035+.20*cloud)*uDim;
  col+=vec3(.012,.020,.045)*big*1.4;
  float dust=smoothstep(.52,.78,fbm(q*2.4+vec2(1.,9.)));
  col*=1.-.45*dust*clamp(ws,0.,1.);
  float vg=length(uv-.5); col*=1.-.42*smoothstep(.3,.95,vg);
  col+=(h21(gl_FragCoord.xy)+h21(gl_FragCoord.xy*1.7+3.1)-1.)/255.;
  o=vec4(col,1.);
}`;
const VS_BG = `${HEAD}
layout(location=0) in vec4 a_p; layout(location=1) in vec4 a_c; layout(location=2) in vec2 a_t;
uniform vec2 uRes,uPar; uniform float uDpr,uT; out vec4 v_c;
void main(){
  vec2 p=fract(a_p.xy-uPar*a_p.z/uRes);
  gl_Position=vec4(p.x*2.-1.,1.-p.y*2.,0.,1.);
  float tw=a_t.y>0.?.55+.45*sin(uT*a_t.y+a_t.x):1.;
  gl_PointSize=a_p.w*uDpr*(.92+.16*tw);
  v_c=vec4(a_c.rgb,a_c.a*tw);
}`;
const FS_BG = `${HEAD}in vec4 v_c; out vec4 o; void main(){vec2 d=gl_PointCoord-.5;float r=length(d)*2.;float a=exp(-r*r*2.6)*(1.-smoothstep(.75,1.,r));o=vec4(v_c.rgb*v_c.a*a,1.);}`;
const VS_ST = `${HEAD}
layout(location=0) in vec2 a_q; layout(location=1) in vec4 i_pos; layout(location=2) in vec4 i_col; layout(location=3) in vec4 i_p;
uniform vec2 uRes; out vec2 v_q; out vec4 v_col; out vec4 v_p;
void main(){
  vec2 px=i_pos.xy+a_q*i_pos.z;
  gl_Position=vec4(px.x/uRes.x*2.-1.,1.-px.y/uRes.y*2.,0.,1.);
  v_q=a_q; v_col=i_col; v_p=vec4(i_p.xyz,i_pos.w);
}`;
const FS_ST = `${HEAD}
in vec2 v_q; in vec4 v_col; in vec4 v_p; out vec4 o;
void main(){
  float r=length(v_q); if(r>=1.) discard;
  float cf=v_p.x, bl=v_p.w;
  float rh=cf*(2.3+3.2*bl), x=r/rh;
  float win=1.-smoothstep(.4,1.,r);
  float halo=pow(1./(1.+x*x),1.55)*win;
  float core=exp(-pow(r/(cf*(1.+.8*bl)),2.)*1.3);
  float hot=exp(-pow(r/(cf*.5*(1.+bl)),2.)*1.6);
  vec3 col=v_col.rgb; float I=v_col.a;
  vec3 c=col*halo*I*1.25;
  c+=mix(col,vec3(1.),.5)*core*.8*(1.-.5*bl)*min(1.,.45+I);
  c+=vec3(1.,.97,.92)*hot*(1.-.75*bl)*min(1.,.35+I);
  if(v_p.y>0.){
    vec2 a=abs(v_q); float th=.0055+.004*v_p.y;
    float sp=exp(-a.y/th)*exp(-a.x*4.5)+exp(-a.x/th)*exp(-a.y*4.5);
    vec2 d=vec2(v_q.x+v_q.y,v_q.x-v_q.y)*.7071; vec2 ad=abs(d);
    float sd=(exp(-ad.y/(th*1.3))*exp(-ad.x*7.)+exp(-ad.x/(th*1.3))*exp(-ad.y*7.))*.35;
    c+=mix(col,vec3(1.),.6)*(sp+sd)*v_p.y*.55*win;
  }
  if(v_p.z>.5){
    float ring=exp(-pow((r-.36)/.0065,2.)); float ring2=exp(-pow((r-.52)/.005,2.))*.35;
    c+=vec3(.9,.93,1.)*(ring*.6+ring2)*(1.-.5*smoothstep(.3,1.,r));
  }
  o=vec4(1.-exp(-c*1.25),1.);
}`;
const VS_LK = `${HEAD}
layout(location=0) in vec2 a_ts; layout(location=1) in vec4 i_ab; layout(location=2) in vec4 i_c; layout(location=3) in vec4 i_col; layout(location=4) in vec4 i_x;
uniform vec2 uRes; out float v_t; out float v_s; out float v_d; out vec4 v_col; out vec4 v_c; out vec4 v_x; out float v_w;
void main(){
  vec2 A=i_ab.xy,B=i_ab.zw,C=i_c.xy; float t=a_ts.x;
  vec2 P=mix(mix(A,C,t),mix(C,B,t),t);
  vec2 Tn=2.*((1.-t)*(C-A)+t*(B-C)); Tn/=max(length(Tn),1e-4); vec2 N=vec2(-Tn.y,Tn.x);
  float w=i_c.z; float ext=w+1.;
  P+=N*a_ts.y*ext;
  gl_Position=vec4(P.x/uRes.x*2.-1.,1.-P.y/uRes.y*2.,0.,1.);
  v_t=t; v_s=t*i_x.w; v_d=a_ts.y*ext; v_w=w; v_col=i_col; v_c=i_c; v_x=i_x;
}`;
const FS_LK = `${HEAD}
in float v_t; in float v_s; in float v_d; in float v_w; in vec4 v_col; in vec4 v_c; in vec4 v_x; out vec4 o; uniform float uT,uDpr;
float h11(float p){p=fract(p*.1031);p*=p+33.33;p*=p+p;return fract(p);}
void main(){
  float t=v_t, kind=v_c.w;
  float cov=clamp((v_w-abs(v_d))*uDpr+.5,0.,1.);
  float fade=.2+.8*pow(abs(2.*t-1.),1.25);
  float a=v_col.a*fade;
  if(kind>.5&&kind<1.5){ float cell=floor(v_s/2.1); float m=step(.46,h11(cell+v_x.z*57.)); a*=m*(.6+.4*h11(cell*3.7)); }
  if(kind>2.5){ a*=1.-smoothstep(.5,.62,t); a+=exp(-pow((t-.6)/.016,2.))*.9*v_col.a; }
  float g=0.;
  if(v_x.x>0.){ float tt=v_x.y>0.?t:1.-t; float tp=fract(uT*.26+v_x.z); g=exp(-pow((tt-tp)/.05,2.))*v_x.x; }
  vec3 c=v_col.rgb*(a+g*.9)+vec3(g*.75);
  o=vec4(c*cov,1.);
}`;

const SEG = 22;

type Program = { program: WebGLProgram; uniforms: Map<string, WebGLUniformLocation | null> };

export class MemoryMapGl implements Renderer {
  readonly kind = 'webgl' as const;
  private gl: WebGL2RenderingContext | null;
  private programs = new Map<string, Program>();
  private buffers: WebGLBuffer[] = [];
  private arrays: WebGLVertexArrayObject[] = [];
  private starBuffer: WebGLBuffer | null = null;
  private linkBuffer: WebGLBuffer | null = null;
  private vaos = new Map<string, WebGLVertexArrayObject>();
  private lost = false;
  private readonly onLost = (event: Event) => { event.preventDefault(); this.lost = true; this.onContextLost?.(); };
  private readonly onRestored = () => { this.lost = false; this.build(); this.onRestore?.(); };
  onContextLost: (() => void) | null = null;
  onRestore: (() => void) | null = null;

  private constructor(private readonly canvas: HTMLCanvasElement, gl: WebGL2RenderingContext) {
    this.gl = gl;
    canvas.addEventListener('webglcontextlost', this.onLost);
    canvas.addEventListener('webglcontextrestored', this.onRestored);
    this.build();
  }

  static create(canvas: HTMLCanvasElement): MemoryMapGl | null {
    let gl: WebGL2RenderingContext | null = null;
    try {
      gl = canvas.getContext('webgl2', { antialias: false, alpha: false, powerPreference: 'high-performance', preserveDrawingBuffer: false }) as WebGL2RenderingContext | null;
    } catch {
      gl = null;
    }
    if (!gl) return null;
    try {
      return new MemoryMapGl(canvas, gl);
    } catch {
      return null;
    }
  }

  get isLost(): boolean { return this.lost; }

  private compile(type: number, source: string): WebGLShader {
    const gl = this.requireGl();
    const shader = gl.createShader(type);
    if (!shader) throw new Error('shader');
    gl.shaderSource(shader, source); gl.compileShader(shader);
    if (!gl.getShaderParameter(shader, gl.COMPILE_STATUS)) throw new Error(gl.getShaderInfoLog(shader) ?? 'compile');
    return shader;
  }

  private program(name: string, vs: string, fs: string): void {
    const gl = this.requireGl();
    const program = gl.createProgram();
    if (!program) throw new Error('program');
    gl.attachShader(program, this.compile(gl.VERTEX_SHADER, vs));
    gl.attachShader(program, this.compile(gl.FRAGMENT_SHADER, fs));
    gl.linkProgram(program);
    if (!gl.getProgramParameter(program, gl.LINK_STATUS)) throw new Error(gl.getProgramInfoLog(program) ?? 'link');
    this.programs.set(name, { program, uniforms: new Map() });
  }

  private buffer(data: Float32Array | null, size: number, usage: number): WebGLBuffer {
    const gl = this.requireGl();
    const buffer = gl.createBuffer();
    if (!buffer) throw new Error('buffer');
    gl.bindBuffer(gl.ARRAY_BUFFER, buffer);
    gl.bufferData(gl.ARRAY_BUFFER, data ?? new Float32Array(size), usage);
    this.buffers.push(buffer);
    return buffer;
  }

  private requireGl(): WebGL2RenderingContext {
    if (!this.gl) throw new Error('context released');
    return this.gl;
  }

  private build(): void {
    const gl = this.requireGl();
    this.programs.clear();
    this.program('neb', VS_NEB, FS_NEB);
    this.program('bg', VS_BG, FS_BG);
    this.program('st', VS_ST, FS_ST);
    this.program('lk', VS_LK, FS_LK);
    this.buffers = []; this.arrays = []; this.vaos.clear();
    const bg = this.vao('bg');
    gl.bindVertexArray(bg);
    this.buffer(backgroundField(), 0, gl.STATIC_DRAW);
    [[0, 4, 0], [1, 4, 16], [2, 2, 32]].forEach(([l, n, o]) => { gl.enableVertexAttribArray(l); gl.vertexAttribPointer(l, n, gl.FLOAT, false, 40, o); });
    const st = this.vao('st');
    gl.bindVertexArray(st);
    const quad = this.buffer(new Float32Array([-1, -1, 1, -1, -1, 1, 1, 1]), 0, gl.STATIC_DRAW);
    gl.bindBuffer(gl.ARRAY_BUFFER, quad); gl.enableVertexAttribArray(0); gl.vertexAttribPointer(0, 2, gl.FLOAT, false, 0, 0);
    this.starBuffer = this.buffer(null, MAX_STARS * STAR_STRIDE, gl.DYNAMIC_DRAW);
    for (let l = 1; l <= 3; l++) { gl.enableVertexAttribArray(l); gl.vertexAttribPointer(l, 4, gl.FLOAT, false, STAR_STRIDE * 4, (l - 1) * 16); gl.vertexAttribDivisor(l, 1); }
    const lk = this.vao('lk');
    gl.bindVertexArray(lk);
    const ts = new Float32Array((SEG + 1) * 4);
    for (let i = 0; i <= SEG; i++) ts.set([i / SEG, -1, i / SEG, 1], i * 4);
    const tsBuffer = this.buffer(ts, 0, gl.STATIC_DRAW);
    gl.bindBuffer(gl.ARRAY_BUFFER, tsBuffer); gl.enableVertexAttribArray(0); gl.vertexAttribPointer(0, 2, gl.FLOAT, false, 0, 0);
    this.linkBuffer = this.buffer(null, MAX_LINKS * LINK_STRIDE, gl.DYNAMIC_DRAW);
    for (let l = 1; l <= 4; l++) { gl.enableVertexAttribArray(l); gl.vertexAttribPointer(l, 4, gl.FLOAT, false, LINK_STRIDE * 4, (l - 1) * 16); gl.vertexAttribDivisor(l, 1); }
    this.vao('neb');
    gl.bindVertexArray(null);
  }

  private vao(name: string): WebGLVertexArrayObject {
    const gl = this.requireGl();
    const array = gl.createVertexArray();
    if (!array) throw new Error('vao');
    this.arrays.push(array);
    this.vaos.set(name, array);
    return array;
  }

  private uniform(name: string, uniform: string): WebGLUniformLocation | null {
    const entry = this.programs.get(name);
    if (!entry) return null;
    if (!entry.uniforms.has(uniform)) entry.uniforms.set(uniform, this.requireGl().getUniformLocation(entry.program, uniform));
    return entry.uniforms.get(uniform) ?? null;
  }

  resize(width: number, height: number, dpr: number): void {
    const cw = Math.round(width * dpr), ch = Math.round(height * dpr);
    if (this.canvas.width !== cw || this.canvas.height !== ch) { this.canvas.width = cw; this.canvas.height = ch; }
  }

  draw(frame: MapFrame): void {
    if (!this.gl || this.lost) return;
    const gl = this.gl;
    const cw = Math.round(frame.width * frame.dpr), ch = Math.round(frame.height * frame.dpr);
    gl.viewport(0, 0, cw, ch);
    const { width: W, height: H, dpr } = frame;
    // nebula
    gl.disable(gl.BLEND);
    gl.useProgram(this.programs.get('neb')!.program); gl.bindVertexArray(this.vaos.get('neb')!);
    gl.uniform2f(this.uniform('neb', 'uRes'), W, H); gl.uniform2f(this.uniform('neb', 'uOff'), frame.parallaxX * 0.35, frame.parallaxY * 0.35);
    gl.uniform1f(this.uniform('neb', 'uDpr'), dpr); gl.uniform1f(this.uniform('neb', 'uDim'), frame.dim);
    gl.uniform4fv(this.uniform('neb', 'uG[0]'), frame.nebula); gl.uniform3fv(this.uniform('neb', 'uGC[0]'), frame.nebulaColors);
    gl.drawArrays(gl.TRIANGLES, 0, 3);
    // background stars and links, additive
    gl.enable(gl.BLEND); gl.blendFunc(gl.ONE, gl.ONE);
    gl.useProgram(this.programs.get('bg')!.program); gl.bindVertexArray(this.vaos.get('bg')!);
    gl.uniform2f(this.uniform('bg', 'uRes'), W, H); gl.uniform2f(this.uniform('bg', 'uPar'), frame.parallaxX, frame.parallaxY);
    gl.uniform1f(this.uniform('bg', 'uDpr'), dpr); gl.uniform1f(this.uniform('bg', 'uT'), frame.reduced ? 0 : frame.time);
    gl.drawArrays(gl.POINTS, 0, BG_COUNT);
    if (frame.linkCount) {
      gl.useProgram(this.programs.get('lk')!.program); gl.bindVertexArray(this.vaos.get('lk')!);
      gl.bindBuffer(gl.ARRAY_BUFFER, this.linkBuffer); gl.bufferSubData(gl.ARRAY_BUFFER, 0, frame.links, 0, frame.linkCount * LINK_STRIDE);
      gl.uniform2f(this.uniform('lk', 'uRes'), W, H); gl.uniform1f(this.uniform('lk', 'uT'), frame.time); gl.uniform1f(this.uniform('lk', 'uDpr'), dpr);
      gl.drawArraysInstanced(gl.TRIANGLE_STRIP, 0, (SEG + 1) * 2, frame.linkCount);
    }
    if (frame.starCount) {
      gl.useProgram(this.programs.get('st')!.program); gl.bindVertexArray(this.vaos.get('st')!);
      gl.bindBuffer(gl.ARRAY_BUFFER, this.starBuffer); gl.bufferSubData(gl.ARRAY_BUFFER, 0, frame.stars, 0, frame.starCount * STAR_STRIDE);
      gl.uniform2f(this.uniform('st', 'uRes'), W, H);
      gl.drawArraysInstanced(gl.TRIANGLE_STRIP, 0, 4, frame.starCount);
    }
    gl.bindVertexArray(null);
  }

  // Frees the context, its buffers and programs, and the listeners. Safe to call twice.
  dispose(): void {
    this.canvas.removeEventListener('webglcontextlost', this.onLost);
    this.canvas.removeEventListener('webglcontextrestored', this.onRestored);
    this.onContextLost = null; this.onRestore = null;
    const gl = this.gl;
    if (!gl) return;
    if (!this.lost) {
      for (const buffer of this.buffers) gl.deleteBuffer(buffer);
      for (const array of this.arrays) gl.deleteVertexArray(array);
      for (const entry of this.programs.values()) gl.deleteProgram(entry.program);
    }
    this.buffers = []; this.arrays = []; this.programs.clear(); this.vaos.clear();
    gl.getExtension('WEBGL_lose_context')?.loseContext();
    this.gl = null;
    this.canvas.width = 0; this.canvas.height = 0;
  }
}
