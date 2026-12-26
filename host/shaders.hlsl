// The wallpaper's drawing code. web\shaders.js holds the same code for the settings preview: change both together.
// All positions ("p") are in screen pixels with y pointing down, whatever the picture size is.
cbuffer Constants : register(b0) {
  float2 uView; float uTime, uScale;
  float3 uLit; float uRough;
  float3 uShade; float uCracks;
  float3 uDeep; float uFrost;
  float3 uLight; float uMode;      // text: 0 none, 1 carved, 2 ice, 3 plain
  float3 uInk; float uHasTrail;
  float3 uFlake; float uAmount;    // strength of the northern lights
  float3 uHalo; float uHaloAmt;
  float4 uTextRect;                // where the text picture lies: x, y, width, height
  float4 uSeg;                     // newest piece of the mouse trail: from, to
  float uR, uFade, uOn, uKind;
  float2 uDrift; float uSize, uGlint;
  float3 uCur; float uCount;
};
Texture2D tA : register(t0);
Texture2D tB : register(t1);
Texture2D tC : register(t2);
Texture2D tD : register(t3);
SamplerState smp : register(s0);

float4 tex(Texture2D t, float2 p) { return t.SampleLevel(smp, p / uView, 0); }
float h21(float2 p) { float3 q = frac(p.xyx * .1031); q += dot(q, q.yzx + 33.33); return frac((q.x + q.y) * q.z); }
float2 h22(float2 p) { float3 q = frac(p.xyx * float3(.1031, .1030, .0973)); q += dot(q, q.yzx + 33.33); return frac((q.xx + q.yz) * q.zy); }
float2 wrap(float2 x, float2 y) { return x - y * floor(x / y); }
float sq(float x) { return x * x; }
// Speeds are rounded to 1/256 so that time and drift can start over without a visible jump.
float step256(float x) { return floor(x * 256. + .5) / 256.; }

struct Quad { float4 pos : SV_Position; float2 p : P; };
Quad QuadVS(uint id : SV_VertexID) {
  Quad o; float2 q = float2((id << 1) & 2, id & 2);
  o.p = q * uView; o.pos = float4(q.x * 2. - 1., 1. - q.y * 2., 0., 1.); return o;
}

// ---------------------------------------------------------------- static noise
// r: snow height  g: crack distance  b: edge noise  a: cloudiness inside the ice
float vn(float2 p) {
  float2 i = floor(p), f = frac(p); f = f * f * f * (f * (f * 6. - 15.) + 10.);
  return lerp(lerp(h21(i), h21(i + float2(1, 0)), f.x), lerp(h21(i + float2(0, 1)), h21(i + float2(1, 1)), f.x), f.y);
}
float fbm(float2 p, int n) {
  float a = .5, s = 0., t = 0.;
  for (int i = 0; i < n; i++) { s += a * vn(p); t += a; p = float2(.8 * p.x - .6 * p.y, .6 * p.x + .8 * p.y) * 2.03 + 17.1; a *= .5; }
  return s / t;
}
float cellEdge(float2 p) {
  float2 n = floor(p), f = frac(p), mg = 0., mr = 0.; float md = 8.; int i, j;
  for (j = -1; j <= 1; j++) for (i = -1; i <= 1; i++) { float2 g = float2(i, j), r = g + h22(n + g) - f; float d = dot(r, r); if (d < md) { md = d; mr = r; mg = g; } }
  md = 8.;
  for (j = -2; j <= 2; j++) for (i = -2; i <= 2; i++) {
    float2 g = mg + float2(i, j), r = g + h22(n + g) - f, e = r - mr;
    if (dot(e, e) > 1e-5) md = min(md, dot(.5 * (mr + r), e / max(length(e), 1e-4)));
  }
  return md;
}
float facet(float2 p) {
  float2 n = floor(p), f = frac(p); float d = 8., v = 0.;
  for (int j = -1; j <= 1; j++) for (int i = -1; i <= 1; i++) { float2 g = float2(i, j), r = g + h22(n + g) - f; float e = dot(r, r); if (e < d) { d = e; v = h21(n + g + 7.3); } }
  return v;
}
float4 BakePS(Quad v) : SV_Target {
  float2 p = v.p, w = float2(fbm(p / 310., 3), fbm(p / 310. + 9.7, 3)) - .5;
  float dunes = fbm(p / float2(900., 520.) + w * .55, 3);
  float ripple = fbm(p / float2(210., 120.) + w * .8 + 31., 3);
  float powder = fbm(p / 9. + 70., 3);
  float crack = cellEdge(p / 128. + w * 1.1);
  float edge = .62 * fbm(p / 30. + 3., 3) + .38 * facet(p / 17.);
  float cloud = fbm(p / 92. + w * 2. + 50., 4);
  return float4(dunes * .93 + ripple * .07 + powder * .0035, crack, edge, cloud);
}

// ---------------------------------------------------------------- where the ice is
// Signed distance to the ice (negative = inside), plus how fresh or how wet the spot is. tA: icons
float box(float2 p, float2 b, float r) { float2 q = abs(p) - b + r; return length(max(q, 0.)) + min(max(q.x, q.y), 0.) - r; }
float smin(float a, float b, float k) { float h = max(k - abs(a - b), 0.) / k; return min(a, b) - h * h * k * .25; }
float4 FieldPS(Quad v) : SV_Target {
  float d = 200., fresh = 0., wet = 0.;
  [loop] for (int i = 0; i < (int)uCount; i++) {
    float4 a = tA.Load(int3(i, 0, 0)), b = tA.Load(int3(i, 1, 0));
    float2 q = v.p - a.xy; float g = b.x, full = box(q, a.zw, 20.);
    if (g > .001) {
      // The ice front spreads outward in six soft arms, like a real frost crystal.
      float ang = atan2(q.y, q.x + (abs(q.x) < 1e-4 ? 1e-4 : 0.)), arms = (.5 + .5 * cos(ang * 6. + b.w * 6.28)) * (1. - g) * 26.;
      float di = box(q, a.zw * lerp(.12, 1., g), lerp(6., 20., g)) + (1. - g) * 18. - arms * g;
      d = smin(d, di, 22.);
      fresh = max(fresh, b.y * smoothstep(12., -20., di));
    }
    wet = max(wet, b.z * smoothstep(10., -16., full));
  }
  return float4(clamp(d, -200., 200.), fresh, wet, 1.);
}

// Mouse trail: old value fades, new stroke is stamped on top. tA: previous trail
float4 TrailPS(Quad v) : SV_Target {
  float t = max(tex(tA, v.p).r - uFade, 0.);
  if (uOn > .5) {
    float2 ab = uSeg.zw - uSeg.xy, ap = v.p - uSeg.xy; float h = saturate(dot(ap, ab) / max(dot(ab, ab), 1e-3));
    t = max(t, smoothstep(1.5, .25, length(ap - ab * h) / uR));
  }
  return float4(t, 0., 0., 1.);
}

// ---------------------------------------------------------------- snow, ice and text
// tA: noise  tB: ice field  tC: trail  tD: text (r soft, g sharp). Alpha stores where the ice is.
static const float3 L = normalize(float3(-.5, -.62, .72));
float2 textAt(float2 p) { return tD.SampleLevel(smp, (p - uTextRect.xy) / uTextRect.zw, 0).rg; }
float iceD(float2 p, out float isText) {
  float n = tex(tA, p).b - .5, d = tex(tB, p).r + n * uRough;
  isText = 0.;
  if (uMode == 2.) { float t = (.5 - textAt(p).r) * 30. + n * min(uRough, 6.); if (t < d) { d = t; isText = 1.; } }
  return d;
}
float iceD(float2 p) { float t; return iceD(p, t); }
float height(float2 p) {
  float h = tex(tA, p).r * 230.;
  if (uMode == 1.) h -= textAt(p).r * 13.;
  if (uHasTrail > .5) { float t = tex(tC, p).r; h += -8. * smoothstep(.3, .95, t) + 3. * smoothstep(0., .2, t) * smoothstep(.5, .25, t); }
  return h;
}
float4 ScenePS(Quad v) : SV_Target {
  float2 p = v.p; float4 b = tex(tA, p), f = tex(tB, p);
  // ---- snow
  float e = 1.6;
  float2 g = float2(height(p + float2(e, 0)) - height(p - float2(e, 0)), height(p + float2(0, e)) - height(p - float2(0, e))) / (2. * e);
  float3 n = normalize(float3(-g, 1.));
  float lit = saturate(.80 + (dot(n, L) - L.z) * 1.25);
  float3 snow = lerp(uShade, uLit, lit);
  snow = lerp(snow, uShade, .30 * (1. - smoothstep(.28, .58, b.r)));
  snow += (h21(floor(p)) - .5) * .016;
  if (uMode == 1.) snow = lerp(snow, lerp(uShade, uDeep, .22), textAt(p).g * .55);
  if (uHasTrail > .5) snow = lerp(snow, uShade, smoothstep(.35, 1., tex(tC, p).r) * .35);
  // melted spot: damp snow that dries out
  snow = lerp(snow, lerp(uShade, uLight, .35) * .96, f.b * (.45 + .3 * b.a));
  // ---- ice
  float isText; float d = iceD(p, isText);
  float T = lerp(9., 6., isText);
  float sh = min(iceD(p - float2(7., 17.)), iceD(p - float2(3., T)));
  float shadow = smoothstep(20., -14., sh);
  snow = lerp(snow, lerp(uShade * .80, uDeep, .18), shadow * .62);
  float dSide = min(iceD(p - float2(0., T)), iceD(p - float2(0., T * .5)));
  float side = smoothstep(.8, -.8, dSide);
  float3 c = lerp(snow, lerp(uDeep * .72, uLight, .22 + .22 * b.b), side);
  float m = smoothstep(.9, -.9, d);
  [branch] if (m > 0.) {
    float dep = smoothstep(0., lerp(26., 12., isText), -d);
    float3 ice = lerp(uLight, uDeep, dep * (.70 + .35 * b.a));
    ice = lerp(ice, uLight, smoothstep(.52, .8, b.a) * .30);
    // cracks, with a dimmer copy lower down to give the ice depth
    float mask = smoothstep(.38, .62, b.a);
    float under = smoothstep(.055, 0., tex(tA, p + float2(6., 9.)).g) * mask;
    float line_ = smoothstep(.022, .002, b.g) * mask;
    ice = lerp(ice, uLight, under * .38 * uCracks * dep);
    ice = lerp(ice, 1., line_ * .75 * uCracks * dep);
    // trapped air bubbles
    float2 cell = floor(p / 23.), r = h22(cell); float keep = step(.80, h21(cell + 4.));
    float rad = 1.2 + 2.6 * r.x, bd = length(p - (cell + .25 + .5 * r) * 23.);
    ice = lerp(ice, 1., keep * (smoothstep(rad + .8, rad, bd) * .18 + smoothstep(1., 0., abs(bd - rad)) * .28) * dep * (1. - isText));
    // bevelled rim
    float2 gd = float2(iceD(p + float2(2., 0.)) - iceD(p - float2(2., 0.)), iceD(p + float2(0., 2.)) - iceD(p - float2(0., 2.)));
    gd /= max(length(gd), 1e-3); float face = dot(gd, normalize(L.xy)), rim = smoothstep(6., 0., -d);
    ice = lerp(ice, 1., rim * max(face, 0.) * .80);
    ice *= 1. - rim * max(-face, 0.) * .20;
    // soft window-like reflection
    ice += smoothstep(.55, .95, sin((p.x + p.y * .62) / 118. + b.a * 2.4)) * .075;
    // white frost creeping in from the edge, and all over while the ice is still forming
    float fr = smoothstep(uFrost * 30. + .01, 0., -d + (b.b - .5) * 22.) * step(.01, uFrost) * (1. - .5 * isText);
    ice = lerp(ice, lerp(uLit, 1., .4), clamp(fr * .62 + f.g * .6 * smoothstep(.25, .7, b.b), 0., .92));
    c = lerp(c, ice, m);
  }
  if (uMode == 3.) c = lerp(c, uInk, textAt(p).g * .92);
  return float4(c, m);
}

// ---------------------------------------------------------------- every frame
// Northern lights, drawn small and stretched (they are soft anyway).
float4 AuroraPS(Quad v) : SV_Target {
  float2 q = v.p / uView.y; float t = uTime * (13. / 256.);
  float a = sin(q.x * 2.3 + t * 2. + sin(q.x * 1.1 - t) * 1.6) * .12 + .24;
  float cur = exp(-sq((q.y - a) * 4.2)) * (.6 + .4 * sin(q.x * 9. + t * 6. + sin(q.x * 4.)));
  float cur2 = exp(-sq((q.y - a - .2 - .06 * sin(q.x * 3. - t * 3.)) * 5.)) * (.5 + .5 * sin(q.x * 6. - t * 4.));
  return float4(float3(.10, .62, .44) * max(cur, 0.) + float3(.30, .22, .66) * max(cur2, 0.), 1.);
}
// tA: finished picture  tB: northern lights
float4 CopyPS(Quad v) : SV_Target { return float4(tex(tA, v.p).rgb, 1.); }
float4 CompPS(Quad v) : SV_Target { return float4(tex(tA, v.p).rgb + tex(tB, v.p).rgb * uAmount * .42, 1.); }
// A band of light that slides over the ice. Added on top, only in areas that hold ice.
float4 ShinePS(Quad v) : SV_Target {
  float band = sin((v.p.x * .8 + v.p.y) / 430. - uTime * (82. / 256.));
  return float4((tex(tA, v.p).a * smoothstep(.90, 1., band) * .13).xxx, 0.);
}

// Sparkles and snowflakes are small squares: 6 corners each, numbered by the vertex id.
static const float2 Corner[6] = { float2(0, 0), float2(1, 0), float2(0, 1), float2(0, 1), float2(1, 0), float2(1, 1) };
float4 place(float2 p, float size, float2 corner) {
  float2 s = (p * uScale + (corner - .5) * size) / (uView * uScale); return float4(s.x * 2. - 1., 1. - s.y * 2., 0., 1.);
}
struct Spark { float4 pos : SV_Position; float2 c : C; nointerpolation float a : A; };
Spark SparkVS(uint v : SV_VertexID) {
  Spark o; float id = v / 6; float2 r = h22(float2(id, 5.3)); float k = h21(float2(id, 17.9)); float2 p = h22(float2(id, 41.7)) * uView;
  float tw = pow(max(sin(uTime * step256(.5 + r.x) + k * 400.), 0.), 14.);
  o.a = tw * uGlint * (.35 + .65 * tex(tA, p).a); o.c = Corner[v % 6];
  // Stars that are dark right now are not drawn at all.
  o.pos = o.a < .01 ? float4(2., 2., 0., 1.) : place(p, 20. * uScale, o.c);
  return o;
}
float4 SparkPS(Spark v) : SV_Target {
  float2 q = (v.c - .5) * 20.;
  float st = max(0., 1. - length(q) / 3.2) + .7 * max(0., 1. - abs(q.x) / 9.) * max(0., 1. - abs(q.y) / 1.1) + .7 * max(0., 1. - abs(q.y) / 9.) * max(0., 1. - abs(q.x) / 1.1);
  return float4((st * v.a).xxx, 0.);
}

// Snowflakes: no per-flake state, each one is a function of its number and the time.
struct Flake { float4 pos : SV_Position; float2 c : C; nointerpolation float4 k : K; }; // k: turn, crystal, opacity, size
Flake FlakeVS(uint v : SV_VertexID) {
  Flake o; float id = v / 6; float2 a = h22(float2(id, 3.7)), b = h22(float2(id, 91.3));
  float z = b.x * b.x * b.x, near_ = lerp(.35, 1., z); // most flakes are far away and small
  float2 span = uView + 160.;
  float2 p = a * span + uDrift * float2(step256(near_ * (1. + .3 * (b.y - .5))), step256(near_)) + float2(sin(uTime * step256(.4 + b.y) + id) * 22. * near_, 0.);
  p = wrap(p, span) - 80.;
  float2 away = p - uCur.xy; float dist = length(away);
  p += away / max(dist, 1.) * uCur.z * 70. * exp(-dist * dist / 16000.);
  float size = lerp(4., 30., z) * lerp(.45, 1.7, uSize) * (.8 + .4 * b.y);
  float crystal = uKind < .5 ? step(17., size) * step(.35, frac(a.x * 7.)) : (uKind < 1.5 ? 0. : step(9., size));
  if (crystal > .5) size *= 1.25;
  o.k = float4(id + uTime * step256((b.y - .5) * 1.1), crystal, lerp(.62, .95, near_), size);
  o.c = Corner[v % 6]; o.pos = place(p, size * uScale + 2., o.c);
  return o;
}
float seg(float2 p, float2 a, float2 b) { float2 q = p - a, r = b - a; return length(q - r * saturate(dot(q, r) / dot(r, r))); }
float4 FlakePS(Flake v) : SV_Target {
  float2 q = v.c * 2. - 1.; float core, halo, r = length(q);
  if (r > 1.) discard;
  if (v.k.y > .5) {
    float s = 1.0471976, a = atan2(q.y, q.x + (abs(q.x) < 1e-5 ? 1e-5 : 0.)) + v.k.x; a = abs(a - s * floor(a / s) - s * .5);
    float2 k = float2(r * cos(a - s * .5), abs(r * sin(a - s * .5))); // fold so every arm lies along +x
    float d = seg(k, float2(0., 0.), float2(.80, 0.));
    d = min(d, seg(k, float2(.34, 0.), float2(.52, .20)));
    d = min(d, seg(k, float2(.56, 0.), float2(.70, .15)));
    float w = max(.055, 1.1 / v.k.w);
    core = smoothstep(w + 1.6 / v.k.w, w, d); halo = smoothstep(w + .26, w, d) * smoothstep(1., .8, r);
  } else { core = smoothstep(.60, .10, length(q + float2(.12, .16))); halo = smoothstep(.80, 0., length(q - float2(.14, .20))); }
  float ha = halo * uHaloAmt * (1. - core);
  return float4((uFlake * core + uHalo * ha) * v.k.z, (core + ha) * v.k.z);
}
