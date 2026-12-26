import { Engine } from './engine.js';
import { DEFAULTS, withDefaults } from './defaults.js';

const host = window.chrome && chrome.webview;
const $ = (q) => document.querySelector(q), $$ = (q) => [...document.querySelectorAll(q)];
let settings = withDefaults(null), screenSize = { width: 3440, height: 1440 }, icons = [], engine, undo = null, timer;

const THEMES = [
  ['white', 'White', '#ffffff', '#2f86b5'], ['glacier', 'Glacier', '#cfe5ef', '#0e557f'],
  ['dusk', 'Dusk', '#eccfd8', '#4a5296'], ['night', 'Night', '#1d3354', '#3d93b4'],
  ['auto', 'Auto', 'linear-gradient(110deg,#fff 34%,#eccfd8 34% 66%,#1d3354 66%)', '#2f86b5'],
];

// One-click moods. They change the look and the weather, never your text.
const LOOK = ['theme', 'customIce', 'roughness', 'cracks', 'frost', 'snow', 'snowAmount', 'snowSize', 'snowSpeed', 'wind', 'flakes', 'blizzard', 'textStyle'];
const PRESETS = [
  ['Soft snow', {}],
  ['Blizzard', { theme: 'glacier', blizzard: true, snowAmount: 0.9, wind: 0.6, frost: 0.85, roughness: 0.7 }],
  ['Northern night', { theme: 'night', textStyle: 'ice', snowAmount: 0.3, snowSpeed: 0.25, wind: 0.1, cracks: 0.75 }],
  ['Still and clean', { snowAmount: 0.12, snowSize: 0.3, snowSpeed: 0.2, wind: 0, cracks: 0.25, roughness: 0.3, frost: 0.3 }],
];

// ------------------------------------------------------------------ controls
$('#presets').innerHTML = PRESETS.map(([n], i) => `<button type="button" data-i="${i}">${n}</button>`).join('');
$('#presets').onclick = (e) => {
  const b = e.target.closest('button'); if (!b) return;
  const before = settings, next = { ...settings };
  for (const k of LOOK) next[k] = DEFAULTS[k];
  settings = { ...next, ...PRESETS[b.dataset.i][1] }; undo = before; apply();
};
$('#themes').innerHTML = THEMES.map(([k, n, bg, ice]) =>
  `<button type="button" data-v="${k}"${k === 'auto' ? ' title="White by day, night after dark"' : ''}><i style="background:${bg};--i:${ice}"></i>${n}</button>`).join('');
$('#themes').onclick = (e) => { const b = e.target.closest('button'); if (b) set('theme', b.dataset.v); };

for (const seg of $$('.seg')) {
  seg.setAttribute('role', 'group');
  seg.innerHTML = seg.dataset.o.split(',').map((o) => { const [v, n] = o.split(':'); return `<button type="button" data-v="${v}">${n}</button>`; }).join('');
  seg.onclick = (e) => {
    const b = e.target.closest('button'); if (!b) return;
    const k = seg.dataset.k; set(k, typeof DEFAULTS[k] === 'number' ? Number(b.dataset.v) : b.dataset.v);
  };
}
for (const el of $$('input[data-k], select[data-k]')) {
  el.addEventListener('input', () => set(el.dataset.k, el.type === 'checkbox' ? el.checked : el.type === 'range' ? Number(el.value) : el.value));
}
$('#startup').onchange = (e) => host && host.postMessage({ type: 'startup', value: e.target.checked });
$('#reset').onclick = () => {
  if (undo) { settings = undo; undo = null; } else { undo = settings; settings = withDefaults(null); }
  apply();
};

function setFonts(list) {
  const names = [...new Set([settings.font, ...list])].filter(Boolean).sort((a, b) => a.localeCompare(b));
  $('select[data-k=font]').replaceChildren(...names.map((n) => { const o = new Option(n, n); o.style.fontFamily = `"${n}"`; return o; }));
}

function set(key, value) { settings = { ...settings, [key]: value }; undo = null; apply(); }

function apply(save = true) {
  for (const el of $$('input[data-k], select[data-k]')) {
    const v = settings[el.dataset.k];
    if (el.type === 'checkbox') el.checked = v; else if (el.value !== String(v)) el.value = v;
    if (el.type === 'range') {
      const out = el.parentElement.querySelector('output');
      out.textContent = el.dataset.u ? v + el.dataset.u : Number(el.max) <= 1 ? Math.round(v * 100) + '%' : v;
    }
  }
  for (const seg of [...$$('.seg'), $('#themes')]) {
    const v = String(settings[seg.dataset.k || 'theme']);
    for (const b of seg.querySelectorAll('button')) b.setAttribute('aria-pressed', b.dataset.v === v);
  }
  for (const el of $$('[data-needs]')) el.hidden = !settings[el.dataset.needs];
  $('#reset').textContent = undo ? 'Undo last change' : 'Reset all settings';
  // The small preview is always drawn at its own detail level.
  if (engine) engine.setSettings({ ...settings, detail: 1, fps: 30 });
  if (save) { clearTimeout(timer); timer = setTimeout(() => host && host.postMessage({ type: 'save', settings }), 90); }
}

// ------------------------------------------------------------------ preview
function layout() {
  const box = $('#preview'), k = box.clientWidth / screenSize.width;
  box.style.height = Math.round(screenSize.height * k) + 'px';
  const scale = Math.min(1, k * devicePixelRatio);
  if (engine && (Math.abs(engine.baseScale - scale) > 0.002 || engine.w !== screenSize.width || engine.h !== screenSize.height)) engine.resize(screenSize.width, screenSize.height, scale);
  $('#icons').innerHTML = icons.map((i) => `<i class="${i.folder ? '' : 'file'}" style="left:${(i.x + i.w * 0.24) * k}px;top:${(i.y + i.h * 0.1) * k}px;width:${i.w * 0.52 * k}px;height:${i.h * 0.38 * k}px"></i>`).join('');
}
function placeHandle() {
  requestAnimationFrame(placeHandle);
  const b = engine && engine.textBox, h = $('#handle'), k = $('#preview').clientWidth / screenSize.width;
  h.hidden = !b;
  if (b) Object.assign(h.style, { left: b.x * k - 5 + 'px', top: b.y * k - 3 + 'px', width: b.w * k + 10 + 'px', height: b.h * k + 6 + 'px' });
}
$('#handle').onpointerdown = (e) => {
  const h = $('#handle'), r = $('#preview').getBoundingClientRect(), b = engine.textBox;
  const k = r.width / screenSize.width;
  const ox = e.clientX - r.left - (b.x + b.w / 2) * k, oy = e.clientY - r.top - (b.y + b.h / 2) * k;
  h.setPointerCapture(e.pointerId); h.classList.add('on');
  const clamp = (v) => Math.min(1, Math.max(0, v));
  h.onpointermove = (m) => {
    settings = { ...settings, textX: clamp((m.clientX - r.left - ox) / r.width), textY: clamp((m.clientY - r.top - oy) / r.height) };
    undo = null; apply();
  };
  h.onpointerup = h.onpointercancel = () => { h.onpointermove = null; h.classList.remove('on'); };
};

function setIcons(list) { icons = list; if (engine) engine.setIcons(list); layout(); }

try {
  engine = new Engine($('#c'), { width: screenSize.width, height: screenSize.height, scale: 0.2 });
  window.engine = engine;
} catch (e) { $('#hint').textContent = 'The preview could not start: ' + e.message; }
new ResizeObserver(layout).observe($('#preview'));
document.addEventListener('visibilitychange', () => engine && engine.setPaused(document.hidden));
placeHandle();

if (host) {
  host.addEventListener('message', ({ data: m }) => {
    if (m.type === 'init') {
      settings = withDefaults(m.settings); screenSize = { width: m.width, height: m.height };
      $('#startup').checked = m.startup; setFonts(m.fonts); layout(); apply(false);
    } else if (m.type === 'icons') setIcons(m.icons);
    else if (m.type === 'startup') $('#startup').checked = m.value;
  });
  host.postMessage({ type: 'ready' });
} else {
  setFonts(['Segoe UI', 'Arial', 'Georgia', 'Impact', 'Comic Sans MS']);
  setIcons([0, 1, 2, 3, 4, 7, 8].map((n) => ({ x: 0, y: n * 98, w: 76, h: 98, folder: n < 4 })));
  layout(); apply(false);
}
