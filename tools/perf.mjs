// Measures graphics-card power for different settings. Needs the app running with the debug port (see apptest.mjs).
import { execFileSync } from 'node:child_process';
import { readFileSync } from 'node:fs';
const wait = (ms) => new Promise((ok) => setTimeout(ok, ms));
const pages = await (await fetch('http://127.0.0.1:9333/json')).json();
const ws = new WebSocket(pages.find((p) => p.url.endsWith('wallpaper.html')).webSocketDebuggerUrl);
await new Promise((ok, no) => { ws.onopen = ok; ws.onerror = no; });
let n = 0; const waiting = new Map();
ws.onmessage = (e) => { const m = JSON.parse(e.data); waiting.get(m.id)?.(m.result); };
const wall = (expression) => new Promise((ok) => { waiting.set(++n, (r) => ok(r.result.value)); ws.send(JSON.stringify({ id: n, method: 'Runtime.evaluate', params: { expression, returnByValue: true } })); });
const gpu = () => execFileSync('nvidia-smi', ['--query-gpu=power.draw,utilization.gpu,clocks.gr', '--format=csv,noheader,nounits']).toString().split(',').map(Number);
const arg = process.argv[2] || '[["as set",{}]]';
const cases = JSON.parse(arg.endsWith('.json') ? readFileSync(arg, 'utf8') : arg);
await wall('window.base = { ...engine.settings }');
for (const [name, patch, code] of cases) {
  await wall(`if (engine.__pass) engine.pass = engine.__pass; engine.setPaused(false); engine.setSettings({ ...base, ...${JSON.stringify(patch)} }); ${code || ''}`);
  await wait(2200);
  const f0 = await wall('engine.frames'), t0 = Date.now(); let w = 0, u = 0, k = 0;
  for (let i = 0; i < 5; i++) { const [a, b, c] = gpu(); w += a / 5; u += b / 5; k += c / 5; await wait(450); }
  const fps = ((await wall('engine.frames')) - f0) / (Date.now() - t0) * 1000;
  console.log(name.padEnd(22), w.toFixed(1).padStart(5), 'W', String(Math.round(u)).padStart(3) + '%', String(Math.round(k)).padStart(4), 'MHz  work', String(Math.round(u * k / 100)).padStart(3), ' ', Math.round(fps), 'fps', await wall('engine.gl.getError()') || '');
}
await wall('if (engine.__pass) engine.pass = engine.__pass; engine.setPaused(false); engine.setSettings(base)');
process.exit(0);
