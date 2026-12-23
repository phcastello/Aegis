// SPDX-License-Identifier: AGPL-3.0-only
// Copyright (C) 2026 Pedro Hasson Castello
// See ADDITIONAL_TERMS.md for the attribution term.

// Shaders of the approved prototype, unchanged except for the number of nebula tints (one per constellation).
export const TINTS = 12;
export const SEG = 22;
const GLSL_HEAD ='#version 300 es\nprecision highp float;\n#define TINTS '+TINTS+'\n';
export const VS_NEB = GLSL_HEAD+'void main(){vec2 p=vec2(float((gl_VertexID<<1)&2),float(gl_VertexID&2));gl_Position=vec4(p*2.-1.,0.,1.);}';
export const FS_NEB = GLSL_HEAD+`
uniform vec2 uRes,uOff; uniform float uDpr,uDim; uniform vec4 uG[TINTS]; uniform vec3 uGC[TINTS]; out vec4 o;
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
  for(int i=0;i<TINTS;i++){float d=length(px-uG[i].xy)/uG[i].z;float w=exp(-d*d*1.1)*uG[i].w;tint+=uGC[i]*w;ws+=w;}
  float cloud=smoothstep(.30,.80,st);
  col+=tint*(.035+.20*cloud)*uDim;
  col+=vec3(.012,.020,.045)*big*1.4;
  float dust=smoothstep(.52,.78,fbm(q*2.4+vec2(1.,9.)));
  col*=1.-.45*dust*clamp(ws,0.,1.);
  float vg=length(uv-.5); col*=1.-.42*smoothstep(.3,.95,vg);
  col+=(h21(gl_FragCoord.xy)+h21(gl_FragCoord.xy*1.7+3.1)-1.)/255.;
  o=vec4(col,1.);
}`;
export const VS_BG = GLSL_HEAD+`
layout(location=0) in vec4 a_p; layout(location=1) in vec4 a_c; layout(location=2) in vec2 a_t;
uniform vec2 uRes,uPar; uniform float uDpr,uT; out vec4 v_c;
void main(){
  vec2 p=fract(a_p.xy-uPar*a_p.z/uRes);
  gl_Position=vec4(p.x*2.-1.,1.-p.y*2.,0.,1.);
  float tw=a_t.y>0.?.55+.45*sin(uT*a_t.y+a_t.x):1.;
  gl_PointSize=a_p.w*uDpr*(.92+.16*tw);
  v_c=vec4(a_c.rgb,a_c.a*tw);
}`;
export const FS_BG = GLSL_HEAD+'in vec4 v_c; out vec4 o; void main(){vec2 d=gl_PointCoord-.5;float r=length(d)*2.;float a=exp(-r*r*2.6)*(1.-smoothstep(.75,1.,r));o=vec4(v_c.rgb*v_c.a*a,1.);}';
export const VS_ST = GLSL_HEAD+`
layout(location=0) in vec2 a_q; layout(location=1) in vec4 i_pos; layout(location=2) in vec4 i_col; layout(location=3) in vec4 i_p;
uniform vec2 uRes; out vec2 v_q; out vec4 v_col; out vec4 v_p;
void main(){
  vec2 px=i_pos.xy+a_q*i_pos.z;
  gl_Position=vec4(px.x/uRes.x*2.-1.,1.-px.y/uRes.y*2.,0.,1.);
  v_q=a_q; v_col=i_col; v_p=vec4(i_p.xyz,i_pos.w);
}`;
export const FS_ST = GLSL_HEAD+`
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
export const VS_LK = GLSL_HEAD+`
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
export const FS_LK = GLSL_HEAD+`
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
