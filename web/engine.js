import * as S from './shaders.js';
import { withDefaults } from './defaults.js';

const hex = (h) => [1, 3, 5].map((i) => parseInt(h.slice(i, i + 2), 16) / 255);
const mix = (a, b, t) => a.map((v, i) => v + (b[i] - v) * t);

const THEMES = {
  white:   { lit: hex('#ffffff'), shade: hex('#cfdfec'), deep: hex('#22749f'), light: hex('#b9e3f3'), flake: [1, 1, 1], halo: hex('#7fa3bf'), haloAmt: 0.5, aurora: 0, glint: 0.9, ink: hex('#2a4a60') },
  glacier: { lit: hex('#eef8fc'), shade: hex('#9fc5da'), deep: hex('#0e557f'), light: hex('#93d3ea'), flake: [1, 1, 1], halo: hex('#5c8dab'), haloAmt: 0.45, aurora: 0, glint: 1, ink: hex('#123f5c') },
  dusk:    { lit: hex('#ffe9df'), shade: hex('#ad9ccb'), deep: hex('#3f4a92'), light: hex('#dcc6ec'), flake: [1, 0.97, 0.95], halo: hex('#8674ae'), haloAmt: 0.42, aurora: 0, glint: 0.9, ink: hex('#443a72') },
  night:   { lit: hex('#3f5d85'), shade: hex('#101f38'), deep: hex('#0b2f52'), light: hex('#5cb4d2'), flake: hex('#e6f1ff'), halo: hex('#0d1c33'), haloAmt: 0.2, aurora: 1, glint: 0.8, ink: hex('#dcebff') },
};

function blendTheme(a, b, t) {
  const out = {};
  for (const k of Object.keys(a)) out[k] = Array.isArray(a[k]) ? mix(a[k], b[k], t) : a[k] + (b[k] - a[k]) * t;
  return out;
}

/** White by day, dusk around sunrise and sunset, night after dark. */
function themeFor(settings, now = new Date()) {
  let t = THEMES[settings.theme];
  if (settings.theme === 'auto' || !t) {
    const h = now.getHours() + now.getMinutes() / 60;
    const keys = [[0, 'night'], [6, 'night'], [7.2, 'dusk'], [9, 'white'], [16, 'white'], [18, 'dusk'], [20, 'night'], [24, 'night']];
    const i = Math.max(0, keys.findIndex((k, n) => n > 0 && h < k[0]) - 1);
    t = blendTheme(THEMES[keys[i][1]], THEMES[keys[i + 1][1]], (h - keys[i][0]) / (keys[i + 1][0] - keys[i][0]));
  }
  if (settings.customIce) {
    const c = hex(settings.iceColor);
    // Keep the middle of the ice dark enough for Windows' white icon names.
    const lum = 0.3 * c[0] + 0.59 * c[1] + 0.11 * c[2];
    t = { ...t, deep: c.map((v) => v * Math.min(1, 0.42 / Math.max(lum, 0.01))), light: mix(c, [1, 1, 1], 0.68) };
  }
  return t;
}

const MAX_ICONS = 512;
const ease = (x) => 1 - Math.pow(1 - x, 3);

export class Engine {
  /** scale: rendered pixels per screen pixel (1 on the desktop, less in the small preview). */
  constructor(canvas, { width, height, scale = 1 }) {
    this.canvas = canvas;
    const gl = this.gl = canvas.getContext('webgl2', { alpha: false, antialias: false, depth: false, stencil: false, powerPreference: 'high-performance' });
    if (!gl) throw new Error('WebGL2 is not available on this computer');
    if (!gl.getExtension('EXT_color_buffer_float')) throw new Error('This graphics driver cannot render to float textures');
    this.settings = withDefaults(null);
    this.slabs = new Map();       // key -> { x,y,w,h, g, born, dying, wet, seed }
    this.iconData = new Float32Array(MAX_ICONS * 2 * 4);
    this.drift = [0, 0];
    this.cursor = { x: -9999, y: -9999, px: -9999, py: -9999, on: false, power: 0, moved: false };
    this.trailLeft = 0;
    this.time = 0;
    this.last = 0;
    this.tick = 0;
    this.paused = false;
    this.first = true;
    this.textCanvas = document.createElement('canvas');
    this.vao = gl.createVertexArray();
    gl.bindVertexArray(this.vao);
    this.prog = {
      bake: this.program(S.QUAD_VS, S.BAKE_FS),
      field: this.program(S.QUAD_VS, S.FIELD_FS),
      trail: this.program(S.QUAD_VS, S.TRAIL_FS),
      scene: this.program(S.QUAD_VS, S.SCENE_FS),
      comp: this.program(S.QUAD_VS, S.COMP_FS),
      copy: this.program(S.QUAD_VS, S.COPY_FS),
      aurora: this.program(S.QUAD_VS, S.AURORA_FS),
      shine: this.program(S.QUAD_VS, S.SHINE_FS),
      spark: this.program(S.SPARK_VS, S.SPARK_FS),
      flake: this.program(S.FLAKE_VS, S.FLAKE_FS),
    };
    this.iconTex = this.texture(MAX_ICONS, 2, gl.RGBA32F, gl.RGBA, gl.FLOAT, gl.NEAREST);
    this.resize(width, height, scale);
    this.loop = this.loop.bind(this);
    this.raf = requestAnimationFrame(this.loop);
  }

  // ---------------------------------------------------------------- inputs
  setSettings(raw) {
    const s = withDefaults(raw), old = this.settings;
    this.settings = s;
    if (s.detail !== old.detail) this.resize(this.w, this.h, this.baseScale);
    this.textDirty = this.sceneDirty = this.fieldDirty = true;
    this.rects = null;
    if (s.icePad !== old.icePad || s.iceFor !== old.iceFor) this.setIcons(this.icons || [], true);
    if (!s.trail) this.trailLeft = 0;
  }

  /** icons: [{x, y, w, h, folder}] where x,y is the top-left of the icon's grid cell. */
  setIcons(icons, instant = false) {
    this.icons = icons;
    const s = this.settings, seen = new Set();
    const list = s.iceFor === 'folders' ? icons.filter((i) => i.folder) : icons;
    for (const i of list.slice(0, MAX_ICONS / 2)) {
      const key = `${Math.round(i.x)},${Math.round(i.y)}`;
      seen.add(key);
      const box = { x: i.x + i.w / 2, y: i.y + i.h / 2, w: i.w / 2 + s.icePad, h: i.h / 2 + s.icePad };
      const old = this.slabs.get(key);
      if (old) { Object.assign(old, box); if (old.dying) { old.dying = false; old.wet = 0; } }
      else this.slabs.set(key, { ...box, g: instant || this.first ? 1 : 0, fresh: 0, wet: 0, dying: false, seed: Math.random() });
    }
    for (const [key, slab] of this.slabs) {
      if (seen.has(key)) continue;
      if (instant) this.slabs.delete(key); else slab.dying = true;
    }
    if (icons.length) this.first = false;
    this.fieldDirty = this.sceneDirty = true;
    this.rects = null;
  }

  setCursor(x, y, on) {
    const c = this.cursor;
    if (on && (x !== c.x || y !== c.y)) {
      if (!c.on) { c.px = x; c.py = y; }
      c.moved = true;
      c.power = Math.min(1, c.power + Math.hypot(x - c.x, y - c.y) / 260);
    }
    if (on) { c.x = x; c.y = y; }
    c.on = on;
  }

  setPaused(p) {
    if (this.paused === p) return;
    this.paused = p;
    cancelAnimationFrame(this.raf);
    if (!p) { this.last = 0; this.prevRaf = 0; this.raf = requestAnimationFrame(this.loop); }
  }

  // ---------------------------------------------------------------- GL helpers
  program(vs, fs) {
    const gl = this.gl, p = gl.createProgram();
    for (const [type, src] of [[gl.VERTEX_SHADER, vs], [gl.FRAGMENT_SHADER, fs]]) {
      const s = gl.createShader(type);
      gl.shaderSource(s, src); gl.compileShader(s);
      if (!gl.getShaderParameter(s, gl.COMPILE_STATUS) && !gl.isContextLost()) throw new Error(gl.getShaderInfoLog(s));
      gl.attachShader(p, s);
    }
    gl.linkProgram(p);
    if (!gl.getProgramParameter(p, gl.LINK_STATUS) && !gl.isContextLost()) throw new Error(gl.getProgramInfoLog(p));
    const u = {}, n = gl.getProgramParameter(p, gl.ACTIVE_UNIFORMS) || 0;
    for (let i = 0; i < n; i++) { const name = gl.getActiveUniform(p, i).name; u[name] = gl.getUniformLocation(p, name); }
    return { p, u };
  }

  texture(w, h, internal, format, type, filter) {
    const gl = this.gl, t = gl.createTexture();
    gl.bindTexture(gl.TEXTURE_2D, t);
    gl.texImage2D(gl.TEXTURE_2D, 0, internal, w, h, 0, format, type, null);
    gl.texParameteri(gl.TEXTURE_2D, gl.TEXTURE_MIN_FILTER, filter);
    gl.texParameteri(gl.TEXTURE_2D, gl.TEXTURE_MAG_FILTER, filter);
    gl.texParameteri(gl.TEXTURE_2D, gl.TEXTURE_WRAP_S, gl.CLAMP_TO_EDGE);
    gl.texParameteri(gl.TEXTURE_2D, gl.TEXTURE_WRAP_T, gl.CLAMP_TO_EDGE);
    return t;
  }

  target(w, h, half) {
    const gl = this.gl;
    w = Math.max(1, Math.round(w)); h = Math.max(1, Math.round(h));
    const tex = half ? this.texture(w, h, gl.RGBA16F, gl.RGBA, gl.HALF_FLOAT, gl.LINEAR)
      : this.texture(w, h, gl.RGBA8, gl.RGBA, gl.UNSIGNED_BYTE, gl.LINEAR);
    const fb = gl.createFramebuffer();
    gl.bindFramebuffer(gl.FRAMEBUFFER, fb);
    gl.framebufferTexture2D(gl.FRAMEBUFFER, gl.COLOR_ATTACHMENT0, gl.TEXTURE_2D, tex, 0);
    gl.clearColor(0, 0, 0, 1); gl.clear(gl.COLOR_BUFFER_BIT);
    return { tex, fb, w, h };
  }

  resize(width, height, scale) {
    const gl = this.gl;
    this.w = width; this.h = height; this.baseScale = scale;
    const k = this.scale = scale * this.settings.detail;
    this.canvas.width = Math.round(width * k);
    this.canvas.height = Math.round(height * k);
    for (const t of Object.values(this.rt || {})) { gl.deleteTexture(t.tex); gl.deleteFramebuffer(t.fb); }
    if (this.textTex) gl.deleteTexture(this.textTex);
    const cw = this.canvas.width, ch = this.canvas.height;
    this.rt = {
      bake: this.target(cw, ch, true), scene: this.target(cw, ch, false),
      field: this.target(width / 4, height / 4, true),
      trailA: this.target(width / 4, height / 4, true), trailB: this.target(width / 4, height / 4, true),
      aurora: this.target(width / 4, height / 4, false),
    };
    this.textTex = this.texture(1, 1, gl.RGBA8, gl.RGBA, gl.UNSIGNED_BYTE, gl.LINEAR);
    this.pass(this.prog.bake, this.rt.bake, {});
    this.trailLeft = 0;
    this.rects = null;
    this.fieldDirty = this.sceneDirty = this.textDirty = true;
  }

  /** Runs one full-screen pass. Values: number, array, or { tex }. */
  pass(prog, target, uniforms) {
    const gl = this.gl;
    gl.bindFramebuffer(gl.FRAMEBUFFER, target ? target.fb : null);
    gl.viewport(0, 0, target ? target.w : this.canvas.width, target ? target.h : this.canvas.height);
    this.use(prog, uniforms);
    gl.drawArrays(gl.TRIANGLES, 0, 3);
  }

  use(prog, uniforms) {
    const gl = this.gl;
    gl.useProgram(prog.p);
    let unit = 0;
    for (const [name, v] of Object.entries({ uView: [this.w, this.h], ...uniforms })) {
      const loc = prog.u[name];
      if (loc === undefined) continue;
      if (name === 'uCount') gl.uniform1i(loc, v);
      else if (typeof v === 'number') gl.uniform1f(loc, v);
      else if (v.tex) { gl.activeTexture(gl.TEXTURE0 + unit); gl.bindTexture(gl.TEXTURE_2D, v.tex); gl.uniform1i(loc, unit++); }
      else gl[`uniform${v.length}fv`](loc, v);
    }
  }

  // ---------------------------------------------------------------- text
  textLines(now = new Date()) {
    const s = this.settings, lines = [];
    if (!s.textOn) return lines;
    if (s.clock) lines.push([now.toLocaleTimeString([], { hour: 'numeric', minute: '2-digit', hour12: !s.hour24 }), 1]);
    if (s.date) lines.push([now.toLocaleDateString([], { weekday: 'long', day: 'numeric', month: 'long' }), 0.36]);
    if (s.text.trim()) lines.push([s.text.trim(), s.clock ? 0.55 : 1]);
    if (s.countdown && /^\d{4}-\d\d-\d\d$/.test(s.countdownDate)) {
      const [y, m, d] = s.countdownDate.split('-').map(Number);
      const days = Math.round((new Date(y, m - 1, d) - new Date(now.getFullYear(), now.getMonth(), now.getDate())) / 864e5);
      const name = s.countdownName.trim() || 'the big day';
      if (days >= 0) lines.push([days ? `${days} day${days === 1 ? '' : 's'} until ${name}` : `${name} is today`, lines.length ? 0.36 : 0.6]);
    }
    if (s.subText.trim()) lines.push([s.subText.trim(), 0.32]);
    return lines;
  }

  drawText() {
    const gl = this.gl, s = this.settings, k = this.scale, c = this.textCanvas;
    const lines = this.textLines();
    this.textKey = JSON.stringify(lines);
    this.hasText = lines.length > 0;
    this.textBox = null;
    this.rects = null;
    if (!this.hasText) return;
    c.width = this.canvas.width; c.height = this.canvas.height;
    const x = c.getContext('2d');
    x.fillStyle = '#000'; x.fillRect(0, 0, c.width, c.height);
    const font = (z) => `${s.bold ? 700 : 400} ${z}px "${s.font.replace(/["\\]/g, '')}", "Segoe UI", sans-serif`;
    x.textAlign = 'center'; x.textBaseline = 'alphabetic';
    // Shrink long text so it always fits on the screen.
    let size = s.textSize, widest = 0;
    for (const [t, r] of lines) { x.font = font(size * r * k); widest = Math.max(widest, x.measureText(t).width / k); }
    if (widest > this.w * 0.94) { size *= (this.w * 0.94) / widest; widest = this.w * 0.94; }
    const lead = 1.16, total = lines.reduce((a, l) => a + l[1] * size * lead, 0);
    const cx = Math.min(Math.max(s.textX * this.w, widest / 2 + 12), this.w - widest / 2 - 12);
    const top = Math.min(Math.max(s.textY * this.h - total / 2, 8), Math.max(8, this.h - total - 8));
    this.textBox = { x: cx - widest / 2, y: top, w: widest, h: total };
    // red = soft copy (height), green = sharp copy
    x.globalCompositeOperation = 'lighter';
    for (const [colour, blur] of [['#f00', Math.min(3.2, size / 40)], ['#0f0', 0]]) {
      x.filter = blur ? `blur(${blur * k}px)` : 'none';
      x.fillStyle = colour;
      let y = top;
      for (const [t, r] of lines) {
        const lh = r * size * lead;
        x.font = font(size * r * k);
        x.fillText(t, cx * k, (y + lh / 2 + 0.28 * size * r) * k); // same position as in Renderer.cs
        y += lh;
      }
    }
    x.filter = 'none'; x.globalCompositeOperation = 'source-over';
    gl.bindTexture(gl.TEXTURE_2D, this.textTex);
    gl.pixelStorei(gl.UNPACK_FLIP_Y_WEBGL, true);
    gl.texImage2D(gl.TEXTURE_2D, 0, gl.RGBA8, gl.RGBA, gl.UNSIGNED_BYTE, c);
    gl.pixelStorei(gl.UNPACK_FLIP_Y_WEBGL, false);
  }

  // ---------------------------------------------------------------- frame
  updateSlabs(dt) {
    const s = this.settings;
    let busy = false, n = 0;
    for (const [key, a] of this.slabs) {
      if (a.dying) {
        busy = true;
        if (a.g > 0) { a.g = Math.max(0, a.g - dt / s.meltSeconds); a.wet = Math.min(1, a.wet + dt * 1.5); }
        else { a.wet -= dt / 3; if (a.wet <= 0) { this.slabs.delete(key); continue; } }
      } else if (a.g < 1) {
        busy = true; a.fresh = 1; a.g = Math.min(1, a.g + dt / s.growSeconds);
      } else if (a.fresh > 0) { busy = true; a.fresh = Math.max(0, a.fresh - dt / 2.5); }
      if (n >= MAX_ICONS) continue;
      const g = a.dying ? Math.pow(a.g, 0.7) : ease(a.g);
      this.iconData.set([a.x, a.y, a.w, a.h], n * 4);
      this.iconData.set([g, a.fresh, a.wet, a.seed], (MAX_ICONS + n) * 4);
      n++;
    }
    if (busy || this.fieldDirty) {
      const gl = this.gl;
      gl.bindTexture(gl.TEXTURE_2D, this.iconTex);
      gl.texSubImage2D(gl.TEXTURE_2D, 0, 0, 0, MAX_ICONS, 2, gl.RGBA, gl.FLOAT, this.iconData);
      this.pass(this.prog.field, this.rt.field, { uIcons: { tex: this.iconTex }, uCount: n });
      this.fieldDirty = false; this.sceneDirty = true;
    }
  }

  updateTrail(dt) {
    const s = this.settings, c = this.cursor;
    const stamp = s.trail && c.moved;
    if (stamp) this.trailLeft = s.trailSeconds;
    if (this.trailLeft > 0) {
      this.trailLeft -= dt;
      // While the trail only fades, a third of the frames is plenty.
      this.trailWait = (this.trailWait || 0) + dt;
      if (stamp || this.trailWait > 0.05 || this.trailLeft <= 0) {
        const fade = this.trailLeft <= 0 ? 1 : this.trailWait / s.trailSeconds;
        this.pass(this.prog.trail, this.rt.trailB, { uPrev: this.rt.trailA, uSeg: [c.px, c.py, c.x, c.y], uR: s.trailSize, uFade: fade, uOn: stamp ? 1 : 0 });
        [this.rt.trailA, this.rt.trailB] = [this.rt.trailB, this.rt.trailA];
        this.trailWait = 0; this.sceneDirty = true;
      }
    }
    if (c.moved) { c.px = c.x; c.py = c.y; c.moved = false; }
    c.power *= Math.exp(-dt * 2.2);
  }

  /** Parts of the screen that hold ice, as rectangles that never overlap. */
  iceRects() {
    if (this.rects) return this.rects;
    const C = 128, M = 36, cols = Math.ceil(this.w / C), rows = Math.ceil(this.h / C), on = new Uint8Array(cols * rows);
    const boxes = [...this.slabs.values()].map((a) => [a.x - a.w, a.y - a.h, a.x + a.w, a.y + a.h]);
    const t = this.textBox;
    if (t && this.settings.textStyle === 'ice') boxes.push([t.x, t.y, t.x + t.w, t.y + t.h]);
    for (const [x0, y0, x1, y1] of boxes) {
      for (let r = Math.max(0, Math.floor((y0 - M) / C)); r <= Math.min(rows - 1, Math.floor((y1 + M) / C)); r++) {
        for (let c = Math.max(0, Math.floor((x0 - M) / C)); c <= Math.min(cols - 1, Math.floor((x1 + M) / C)); c++) on[r * cols + c] = 1;
      }
    }
    const out = [];
    for (let r = 0; r < rows; r++) {
      for (let c = 0; c < cols; c++) {
        if (!on[r * cols + c]) continue;
        let e = c;
        while (e + 1 < cols && on[r * cols + e + 1]) e++;
        out.push([c * C, r * C, (e + 1) * C, (r + 1) * C]);
        c = e;
      }
    }
    return this.rects = out;
  }

  loop(ms) {
    this.raf = requestAnimationFrame(this.loop);
    // Learn how fast the screen refreshes, then draw every nth refresh so frames are evenly spaced.
    const gap = ms - (this.prevRaf || ms);
    this.prevRaf = ms;
    if (gap > 2 && gap < 50) this.refreshMs = this.refreshMs ? this.refreshMs + (gap - this.refreshMs) * 0.05 : gap;
    const every = Math.max(1, Math.round(1000 / (this.refreshMs || 16.7) / this.settings.fps));
    // If the PC is busy and refreshes arrive late, draw anyway so the snow never slows to a crawl.
    if (++this.tick % every && ms - this.last < 1500 / this.settings.fps) return;
    const dt = this.last ? Math.min((ms - this.last) / 1000, 0.1) : 0;
    this.last = ms;
    this.render(dt);
  }

  render(dt) {
    const gl = this.gl, s = this.settings;
    this.time += dt;
    const loopTime = this.time % (512 * Math.PI); // see step256 in shaders.js
    this.frames = (this.frames || 0) + 1;
    const now = new Date();
    if (now.getMinutes() !== this.minute) {
      this.minute = now.getMinutes();
      if (JSON.stringify(this.textLines(now)) !== this.textKey) this.textDirty = true;
      if (s.theme === 'auto') this.sceneDirty = true;
    }
    const th = themeFor(s, now);
    gl.disable(gl.BLEND);
    if (this.textDirty) { this.drawText(); this.textDirty = false; this.sceneDirty = true; }
    this.updateSlabs(dt);
    this.updateTrail(dt);
    if (this.sceneDirty) {
      const t = this.hasText ? s.textStyle : '';
      this.pass(this.prog.scene, this.rt.scene, {
        uBake: this.rt.bake, uField: this.rt.field, uTrail: this.rt.trailA, uText: { tex: this.textTex },
        uLit: th.lit, uShade: th.shade, uDeep: th.deep, uLight: th.light, uInk: th.ink,
        uRough: s.roughness * 30, uCracks: s.cracks * 1.3, uFrost: s.frost,
        uCarve: +(t === 'carved'), uIceText: +(t === 'ice'), uPlain: +(t === 'plain'), uHasTrail: +(this.trailLeft > 0),
      });
      this.sceneDirty = false;
    }
    // Copy the finished picture as it is...
    const cw = this.canvas.width, ch = this.canvas.height, k = this.scale;
    if (th.aurora > 0.001) {
      this.pass(this.prog.aurora, this.rt.aurora, { uTime: loopTime });
      this.pass(this.prog.comp, null, { uScene: this.rt.scene, uAurora: this.rt.aurora, uAmount: th.aurora });
    } else this.pass(this.prog.copy, null, { uScene: this.rt.scene });
    // ...then add the moving light on the ice, only where there is ice, and the sparkles.
    gl.enable(gl.BLEND); gl.blendFunc(gl.ONE, gl.ONE);
    this.use(this.prog.shine, { uScene: this.rt.scene, uTime: loopTime });
    gl.enable(gl.SCISSOR_TEST);
    for (const [x0, y0, x1, y1] of this.iceRects()) {
      const left = Math.round(x0 * k), bottom = Math.round(ch - y1 * k);
      gl.scissor(left, bottom, Math.round(x1 * k) - left, Math.round(ch - y0 * k) - bottom);
      gl.drawArrays(gl.TRIANGLES, 0, 3);
    }
    gl.disable(gl.SCISSOR_TEST);
    this.use(this.prog.spark, { uScene: this.rt.scene, uTime: loopTime, uScale: k, uGlint: th.glint });
    gl.drawArrays(gl.POINTS, 0, Math.round(this.w * this.h / 8250));

    if (s.snow || s.blizzard) {
      const storm = s.blizzard;
      const gust = 1 + 0.35 * Math.sin(this.time * 0.31) * Math.sin(this.time * 0.13 + 1);
      const speed = (30 + s.snowSpeed * 260) * (storm ? 2.2 : 1);
      const wind = storm ? (s.wind < 0 ? -1 : 1) * (520 + Math.abs(s.wind) * 500) : s.wind * 360;
      this.drift[0] += wind * gust * dt; this.drift[1] += speed * dt;
      const amount = storm ? Math.max(0.85, s.snowAmount) : s.snowAmount;
      const count = Math.round(amount * amount * 4200 * (this.w * this.h) / (3440 * 1440)) + (amount > 0 ? 30 : 0);
      gl.enable(gl.BLEND); gl.blendFunc(gl.ONE, gl.ONE_MINUS_SRC_ALPHA);
      this.use(this.prog.flake, {
        uDrift: [this.drift[0] % ((this.w + 160) * 256), this.drift[1] % ((this.h + 160) * 256)], uTime: loopTime, uSize: s.snowSize, uScale: this.scale,
        uKind: { mixed: 0, soft: 1, crystal: 2 }[s.flakes] ?? 0, uCur: [this.cursor.x, this.cursor.y, this.cursor.power],
        uFlake: th.flake, uHalo: th.halo, uHaloAmt: th.haloAmt,
      });
      gl.drawArrays(gl.POINTS, 0, count);
    }
  }
}
