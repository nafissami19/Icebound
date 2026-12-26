// The settings preview's drawing code. host\shaders.hlsl holds the same code for the wallpaper: change both together.
// All positions ("p") are in screen pixels with y pointing down, whatever the render scale is.
const HEAD = `#version 300 es
precision highp float;
precision highp sampler2D;
uniform vec2 uView;
float h21(vec2 p){vec3 q=fract(vec3(p.xyx)*.1031);q+=dot(q,q.yzx+33.33);return fract((q.x+q.y)*q.z);}
vec2 h22(vec2 p){vec3 q=fract(vec3(p.xyx)*vec3(.1031,.1030,.0973));q+=dot(q,q.yzx+33.33);return fract((q.xx+q.yz)*q.zy);}
// Speeds are rounded to 1/256 so that time and drift can start over without a visible jump.
float step256(float x){return floor(x*256.+.5)/256.;}
vec2 U(vec2 p){return vec2(p.x/uView.x,1.-p.y/uView.y);}
`;

export const QUAD_VS = `#version 300 es
out vec2 vUv;
void main(){vec2 q=vec2((gl_VertexID<<1)&2,gl_VertexID&2);vUv=q;gl_Position=vec4(q*2.-1.,0.,1.);}`;

const FRAG = HEAD + `in vec2 vUv; out vec4 o;
#define P vec2(vUv.x*uView.x,(1.-vUv.y)*uView.y)
`;

// Static noise, computed once per screen size.
// r: snow height  g: crack distance  b: edge noise  a: cloudiness inside the ice
export const BAKE_FS = FRAG + `
float vn(vec2 p){vec2 i=floor(p),f=fract(p);f=f*f*f*(f*(f*6.-15.)+10.);
 return mix(mix(h21(i),h21(i+vec2(1,0)),f.x),mix(h21(i+vec2(0,1)),h21(i+vec2(1,1)),f.x),f.y);}
float fbm(vec2 p,int n){float a=.5,s=0.,t=0.;mat2 r=mat2(.8,.6,-.6,.8);
 for(int i=0;i<n;i++){s+=a*vn(p);t+=a;p=r*p*2.03+17.1;a*=.5;}return s/t;}
float cellEdge(vec2 p){vec2 n=floor(p),f=fract(p),mg,mr;float md=8.;
 for(int j=-1;j<=1;j++)for(int i=-1;i<=1;i++){vec2 g=vec2(i,j),r=g+h22(n+g)-f;float d=dot(r,r);if(d<md){md=d;mr=r;mg=g;}}
 md=8.;for(int j=-2;j<=2;j++)for(int i=-2;i<=2;i++){vec2 g=mg+vec2(i,j),r=g+h22(n+g)-f;
  if(dot(mr-r,mr-r)>1e-5)md=min(md,dot(.5*(mr+r),normalize(r-mr)));}return md;}
float facet(vec2 p){vec2 n=floor(p),f=fract(p);float d=8.,v=0.;
 for(int j=-1;j<=1;j++)for(int i=-1;i<=1;i++){vec2 g=vec2(i,j),r=g+h22(n+g)-f;float e=dot(r,r);if(e<d){d=e;v=h21(n+g+7.3);}}return v;}
void main(){vec2 p=P;
 vec2 w=vec2(fbm(p/310.,3),fbm(p/310.+9.7,3))-.5;
 float dunes=fbm(p/vec2(900.,520.)+w*.55,3);
 float ripple=fbm(p/vec2(210.,120.)+w*.8+31.,3);
 float powder=fbm(p/9.+70.,3);
 float crack=cellEdge(p/128.+w*1.1);
 float edge=.62*fbm(p/30.+3.,3)+.38*facet(p/17.);
 float cloud=fbm(p/92.+w*2.+50.,4);
 o=vec4(dunes*.93+ripple*.07+powder*.0035,crack,edge,cloud);}`;

// Signed distance to the ice (negative = inside), plus how fresh or how wet the spot is.
export const FIELD_FS = FRAG + `
uniform sampler2D uIcons; uniform int uCount;
float box(vec2 p,vec2 b,float r){vec2 q=abs(p)-b+r;return length(max(q,0.))+min(max(q.x,q.y),0.)-r;}
float smin(float a,float b,float k){float h=max(k-abs(a-b),0.)/k;return min(a,b)-h*h*k*.25;}
void main(){vec2 p=P;float d=200.,fresh=0.,wet=0.;
 for(int i=0;i<uCount;i++){
  vec4 a=texelFetch(uIcons,ivec2(i,0),0),b=texelFetch(uIcons,ivec2(i,1),0);
  vec2 q=p-a.xy;float g=b.x;
  float full=box(q,a.zw,20.);
  if(g>.001){
   // The ice front spreads outward in six soft arms, like a real frost crystal.
   float ang=atan(q.y,q.x),arms=(.5+.5*cos(ang*6.+b.w*6.28))*(1.-g)*26.;
   float di=box(q,a.zw*mix(.12,1.,g),mix(6.,20.,g))+(1.-g)*18.-arms*g;
   d=smin(d,di,22.);
   fresh=max(fresh,b.y*smoothstep(12.,-20.,di));
  }
  wet=max(wet,b.z*smoothstep(10.,-16.,full));
 }
 o=vec4(clamp(d,-200.,200.),fresh,wet,1.);}`;

// Mouse trail: old value fades, new stroke is stamped on top.
export const TRAIL_FS = FRAG + `
uniform sampler2D uPrev; uniform vec4 uSeg; uniform float uR,uFade,uOn;
void main(){vec2 p=P;float t=max(texture(uPrev,vUv).r-uFade,0.);
 if(uOn>.5){vec2 ab=uSeg.zw-uSeg.xy,ap=p-uSeg.xy;float h=clamp(dot(ap,ab)/max(dot(ab,ab),1e-3),0.,1.);
  float d=length(ap-ab*h)/uR;t=max(t,smoothstep(1.5,.25,d));}
 o=vec4(t,0.,0.,1.);}`;

// Snow, ice and text. Alpha stores where the ice is.
export const SCENE_FS = FRAG + `
uniform sampler2D uBake,uField,uTrail,uText;
uniform vec3 uLit,uShade,uDeep,uLight; uniform float uRough,uCracks,uFrost,uCarve,uIceText,uPlain,uHasTrail;
uniform vec3 uInk;
const vec3 L=normalize(vec3(-.5,-.62,.72));
float iceD(vec2 p,out float isText){
 float n=texture(uBake,U(p)).b-.5;
 float d=texture(uField,U(p)).r+n*uRough;
 isText=0.;
 if(uIceText>.5){float t=(.5-texture(uText,U(p)).r)*30.+n*min(uRough,6.);if(t<d){d=t;isText=1.;}}
 return d;}
float iceD(vec2 p){float t;return iceD(p,t);}
float height(vec2 p){
 float h=texture(uBake,U(p)).r*230.;
 if(uCarve>.5)h-=texture(uText,U(p)).r*13.;
 if(uHasTrail>.5){float t=texture(uTrail,U(p)).r;h+=-8.*smoothstep(.3,.95,t)+3.*smoothstep(0.,.2,t)*smoothstep(.5,.25,t);}
 return h;}
void main(){vec2 p=P;vec4 b=texture(uBake,U(p));vec4 f=texture(uField,U(p));
 // ---- snow
 float e=1.6;
 vec2 g=vec2(height(p+vec2(e,0))-height(p-vec2(e,0)),height(p+vec2(0,e))-height(p-vec2(0,e)))/(2.*e);
 vec3 n=normalize(vec3(-g,1.));
 float lit=clamp(.80+(dot(n,L)-L.z)*1.25,0.,1.);
 vec3 snow=mix(uShade,uLit,lit);
 snow=mix(snow,uShade,.30*(1.-smoothstep(.28,.58,b.r)));
 snow+=(h21(floor(p))-.5)*.016;
 if(uCarve>.5){vec4 t=texture(uText,U(p));snow=mix(snow,mix(uShade,uDeep,.22),t.g*.55);}
 if(uHasTrail>.5){float t=texture(uTrail,U(p)).r;snow=mix(snow,uShade,smoothstep(.35,1.,t)*.35);}
 // melted spot: damp snow that dries out
 snow=mix(snow,mix(uShade,uLight,.35)*.96,f.b*(.45+.3*b.a));
 // ---- ice
 float isText;float d=iceD(p,isText);
 float T=mix(9.,6.,isText);
 float sh=min(iceD(p-vec2(7.,17.)),iceD(p-vec2(3.,T)));
 float shadow=smoothstep(20.,-14.,sh);
 snow=mix(snow,mix(uShade*.80,uDeep,.18),shadow*.62);
 float dSide=min(iceD(p-vec2(0.,T)),iceD(p-vec2(0.,T*.5)));
 float side=smoothstep(.8,-.8,dSide);
 vec3 sideC=mix(uDeep*.72,uLight,.22+.22*b.b);
 vec3 c=mix(snow,sideC,side);
 float m=smoothstep(.9,-.9,d);
 if(m>0.){
  float dep=smoothstep(0.,mix(26.,12.,isText),-d);
  vec3 ice=mix(uLight,uDeep,dep*(.70+.35*b.a));
  ice=mix(ice,uLight,smoothstep(.52,.8,b.a)*.30);
  // cracks, with a dimmer copy lower down to give the ice depth
  float mask=smoothstep(.38,.62,b.a);
  vec4 b2=texture(uBake,U(p+vec2(6.,9.)));
  float under=smoothstep(.055,0.,b2.g)*mask;
  float line=smoothstep(.022,.002,b.g)*mask;
  ice=mix(ice,uLight,under*.38*uCracks*dep);
  ice=mix(ice,vec3(1.),line*.75*uCracks*dep);
  // trapped air bubbles
  vec2 cell=floor(p/23.),r=h22(cell);float keep=step(.80,h21(cell+4.));
  float rad=1.2+2.6*r.x,bd=length(p-(cell+.25+.5*r)*23.);
  ice=mix(ice,vec3(1.),keep*(smoothstep(rad+.8,rad,bd)*.18+smoothstep(1.,.0,abs(bd-rad))*.28)*dep*(1.-isText));
  // bevelled rim
  vec2 gd=vec2(iceD(p+vec2(2.,0.))-iceD(p-vec2(2.,0.)),iceD(p+vec2(0.,2.))-iceD(p-vec2(0.,2.)));
  gd/=max(length(gd),1e-3);float face=dot(gd,normalize(L.xy)),rim=smoothstep(6.,0.,-d);
  ice=mix(ice,vec3(1.),rim*max(face,0.)*.80);
  ice*=1.-rim*max(-face,0.)*.20;
  // soft window-like reflection
  ice+=smoothstep(.55,.95,sin((p.x+p.y*.62)/118.+b.a*2.4))*.075;
  // white frost creeping in from the edge, and all over while the ice is still forming
  float fr=smoothstep(uFrost*30.+.01,0.,-d+(b.b-.5)*22.)*step(.01,uFrost)*(1.-.5*isText);
  ice=mix(ice,mix(uLit,vec3(1.),.4),clamp(fr*.62+f.g*.6*smoothstep(.25,.7,b.b),0.,.92));
  c=mix(c,ice,m);
 }
 if(uPlain>.5)c=mix(c,uInk,texture(uText,U(p)).g*.92);
 o=vec4(c,m);}`;

// Each frame is the finished picture copied as it is, plus small moving parts drawn on top.
// Doing less per frame keeps the graphics card in its low-power state.

// Northern lights, drawn small and stretched (they are soft anyway).
export const AURORA_FS = FRAG + `
uniform float uTime;
void main(){vec2 q=P/uView.y;float t=uTime*(13./256.);
 float a=sin(q.x*2.3+t*2.+sin(q.x*1.1-t)*1.6)*.12+.24;
 float cur=exp(-pow((q.y-a)*4.2,2.))*(.6+.4*sin(q.x*9.+t*6.+sin(q.x*4.)));
 float cur2=exp(-pow((q.y-a-.2-.06*sin(q.x*3.-t*3.))*5.,2.))*(.5+.5*sin(q.x*6.-t*4.));
 o=vec4(vec3(.10,.62,.44)*max(cur,0.)+vec3(.30,.22,.66)*max(cur2,0.),1.);}`;

// The plain copy: one texture read per pixel.
export const COPY_FS = FRAG + `
uniform sampler2D uScene;
void main(){o=vec4(texture(uScene,vUv).rgb,1.);}`;

// Only used while the northern lights are on: picture + lights.
export const COMP_FS = FRAG + `
uniform sampler2D uScene,uAurora; uniform float uAmount;
void main(){o=vec4(texture(uScene,vUv).rgb+texture(uAurora,vUv).rgb*uAmount*.42,1.);}`;

// A band of light that slides over the ice. Added on top, only in areas that hold ice.
export const SHINE_FS = FRAG + `
uniform sampler2D uScene; uniform float uTime;
void main(){vec2 p=P;float band=sin((p.x*.8+p.y)/430.-uTime*(82./256.));
 o=vec4(vec3(texture(uScene,vUv).a*smoothstep(.90,1.,band)*.13),0.);}`;

// Twinkling sparkles, one small star each. Stars that are dark right now are not drawn at all.
export const SPARK_VS = HEAD + `
uniform sampler2D uScene; uniform float uTime,uScale,uGlint; out float vA;
void main(){float id=float(gl_VertexID);
 vec2 r=h22(vec2(id,5.3));float k=h21(vec2(id,17.9));vec2 p=h22(vec2(id,41.7))*uView;
 float tw=pow(max(sin(uTime*step256(.5+r.x)+k*400.),0.),14.);
 vA=tw*uGlint*(.35+.65*textureLod(uScene,U(p),0.).a);
 gl_PointSize=20.*uScale;
 gl_Position=vA<.01?vec4(2.,2.,0.,1.):vec4(U(p)*2.-1.,0.,1.);}`;

export const SPARK_FS = `#version 300 es
precision highp float;
in float vA; out vec4 o;
void main(){vec2 q=(gl_PointCoord-.5)*20.;
 float st=max(0.,1.-length(q)/3.2)+.7*max(0.,1.-abs(q.x)/9.)*max(0.,1.-abs(q.y)/1.1)+.7*max(0.,1.-abs(q.y)/9.)*max(0.,1.-abs(q.x)/1.1);
 o=vec4(vec3(st*vA),0.);}`;

// Snowflakes: no per-flake state, each one is a function of its number and the time.
export const FLAKE_VS = HEAD + `
uniform vec2 uDrift; uniform float uTime,uSize,uScale,uKind; uniform vec3 uCur;
out float vRot,vCrystal,vAlpha,vPx;
void main(){float id=float(gl_VertexID);
 vec2 a=h22(vec2(id,3.7)),b=h22(vec2(id,91.3));
 float z=b.x*b.x*b.x;                       // most flakes are far away and small
 float near=mix(.35,1.,z);
 vec2 span=uView+160.;
 vec2 p=a*span+uDrift*vec2(step256(near*(1.+.3*(b.y-.5))),step256(near))+vec2(sin(uTime*step256(.4+b.y)+id)*22.*near,0.);
 p=mod(p,span)-80.;
 vec2 away=p-uCur.xy;float dist=length(away);
 p+=away/max(dist,1.)*uCur.z*70.*exp(-dist*dist/16000.);
 float size=mix(4.,30.,z)*mix(.45,1.7,uSize)*(.8+.4*b.y);
 vCrystal=uKind<.5?step(17.,size)*step(.35,a.x*7.-floor(a.x*7.)):(uKind<1.5?0.:step(9.,size));
 if(vCrystal>.5)size*=1.25;
 vPx=size;vRot=id+uTime*step256((b.y-.5)*1.1);vAlpha=mix(.62,.95,near);
 gl_PointSize=size*uScale+2.;
 vec2 ndc=U(p)*2.-1.;gl_Position=vec4(ndc,0.,1.);}`;

export const FLAKE_FS = `#version 300 es
precision highp float;
in float vRot,vCrystal,vAlpha,vPx; out vec4 o; uniform vec3 uFlake,uHalo; uniform float uHaloAmt;
float seg(vec2 p,vec2 a,vec2 b){vec2 q=p-a,r=b-a;return length(q-r*clamp(dot(q,r)/dot(r,r),0.,1.));}
void main(){vec2 q=gl_PointCoord*2.-1.;float core,halo;
 float r=length(q);if(r>1.)discard;
 if(vCrystal>.5){
  float a=atan(q.y,q.x)+vRot;float s=1.0471976;a=abs(mod(a,s)-s*.5);vec2 k=vec2(cos(s*.5-a),sin(s*.5-a))*r;
  // fold so every arm lies along +x
  k=vec2(r*cos(a-s*.5),abs(r*sin(a-s*.5)));
  float d=seg(k,vec2(0.),vec2(.80,0.));
  d=min(d,seg(k,vec2(.34,0.),vec2(.52,.20)));
  d=min(d,seg(k,vec2(.56,0.),vec2(.70,.15)));
  float w=max(.055,1.1/vPx);
  core=smoothstep(w+1.6/vPx,w,d);halo=smoothstep(w+.26,w,d)*smoothstep(1.,.8,r);
 }else{core=smoothstep(.60,.10,length(q+vec2(.12,.16)));halo=smoothstep(.80,.0,length(q-vec2(.14,.20)));}
 float ha=halo*uHaloAmt*(1.-core);
 float al=vAlpha;
 o=vec4((uFlake*core+uHalo*ha)*al,(core+ha)*al);}`;
