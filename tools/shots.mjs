// Renders the wallpaper in a hidden Edge window and saves screenshots. Usage: node tools/shots.mjs [name ...]
import { spawn } from 'node:child_process';
import { createServer } from 'node:http';
import { mkdirSync, mkdtempSync, readFileSync, rmSync, writeFileSync } from 'node:fs';
import { tmpdir } from 'node:os';
import { dirname, join, normalize } from 'node:path';
import { fileURLToPath } from 'node:url';

const root = join(dirname(fileURLToPath(import.meta.url)), '..');
const out = join(root, 'build', 'shots'); mkdirSync(out, { recursive: true });
const types = { html: 'text/html', js: 'text/javascript', css: 'text/css' };
const server = createServer((q, r) => {
  try {
    const f = normalize(join(root, 'web', decodeURIComponent(q.url.split('?')[0])));
    if (!f.startsWith(join(root, 'web'))) throw 0;
    r.setHeader('content-type', types[f.split('.').pop()] || 'application/octet-stream'); r.end(readFileSync(f));
  } catch { r.statusCode = 404; r.end(); }
}).listen(0, '127.0.0.1');
await new Promise((ok) => server.once('listening', ok));
const base = `http://127.0.0.1:${server.address().port}`;

const W = 1720, H = 900, wait = (ms) => new Promise((ok) => setTimeout(ok, ms));
const move = `(()=>{const i=demoIcons[4];i.x=420;i.y=560;i.place();engine.setIcons(demoIcons.map(({x,y,w,h,folder})=>({x,y,w,h,folder})))})()`;
const cases = {
  white: { s: {} },
  icetext: { s: { textStyle: 'ice', clock: true, date: true, text: '', textSize: 220 } },
  night: { s: { theme: 'night' } },
  dusk: { s: { theme: 'dusk', textStyle: 'plain' } },
  glacier: { s: { theme: 'glacier', blizzard: true } },
  countdown: { s: { countdown: true, countdownName: 'New Year', clock: true, textStyle: 'ice', theme: 'dusk' } },
  trail: { s: {}, js: `(async()=>{for(let i=0;i<90;i++){engine.setCursor(300+i*11,650+Math.sin(i/9)*110,true);await new Promise(r=>setTimeout(r,16))}})()` },
  move: { s: { text: '' }, steps: [['before', 0], ['moving', 1300, move], ['later', 2200], ['after', 6500]] },
  settings: { page: 'settings.html', s: {} },
  // Pictures for the README, with sample folders only.
  'readme-white': { s: {}, js: `const at=[[14,0],[14,98],[14,196],[14,392],[1330,110],[1406,110],[1180,640]];demoIcons.forEach((i,n)=>{[i.x,i.y]=at[n];i.place()});engine.setIcons(demoIcons.map(({x,y,w,h,folder})=>({x,y,w,h,folder})),true);` },
  'readme-night': { s: { theme: 'night', textStyle: 'ice' }, js: `const at=[[14,0],[14,98],[14,196],[14,392],[1330,110],[1406,110],[1180,640]];demoIcons.forEach((i,n)=>{[i.x,i.y]=at[n];i.place()});engine.setIcons(demoIcons.map(({x,y,w,h,folder})=>({x,y,w,h,folder})),true);` },
  'readme-move': { s: {}, js: `(async()=>{const at=[[14,0],[14,98],[14,196],[14,392],[1330,110],[1406,110],[1180,640]];demoIcons.forEach((i,n)=>{[i.x,i.y]=at[n];i.place()});engine.setIcons(demoIcons.map(({x,y,w,h,folder})=>({x,y,w,h,folder})),true);const i=demoIcons[6];i.x=520;i.y=600;i.place();engine.setIcons(demoIcons.map(({x,y,w,h,folder})=>({x,y,w,h,folder})));await new Promise(r=>setTimeout(r,1500))})()` },
  // Picture for the installer window, cropped to host/banner.png by hand when the look changes.
  banner: { s: { text: 'Icebound', textStyle: 'ice', textSize: 200, snowAmount: 0.6 }, js: `document.querySelectorAll('.demo').forEach(e=>e.remove());engine.setIcons([],true)` },
};
const wanted = process.argv.slice(2).length ? process.argv.slice(2) : Object.keys(cases);

const profile = mkdtempSync(join(tmpdir(), 'icebound-shots-'));
const edge = spawn('C:/Program Files (x86)/Microsoft/Edge/Application/msedge.exe',
  ['--headless=new', '--remote-debugging-port=0', `--user-data-dir=${profile}`, '--no-first-run', '--hide-scrollbars', '--force-device-scale-factor=1', 'about:blank'], { stdio: ['ignore', 'ignore', 'pipe'] });
const wsUrl = await new Promise((ok, no) => { let b = ''; edge.stderr.on('data', (d) => { b += d; const m = b.match(/ws:\/\/\S+/); if (m) ok(m[0]); }); setTimeout(() => no(new Error('Edge did not start: ' + b)), 15000); });
const ws = new WebSocket(wsUrl); await new Promise((ok) => ws.onopen = ok);
let id = 0; const pending = new Map(), logs = {};
ws.onmessage = ({ data }) => {
  const m = JSON.parse(data);
  if (m.id) { const p = pending.get(m.id); pending.delete(m.id); m.error ? p.no(new Error(m.error.message)) : p.ok(m.result); }
  else if (m.method === 'Runtime.exceptionThrown') (logs[m.sessionId] ||= []).push(m.params.exceptionDetails.exception?.description || m.params.exceptionDetails.text);
  else if (m.method === 'Runtime.consoleAPICalled') (logs[m.sessionId] ||= []).push(m.params.args.map((a) => a.value).join(' '));
};
const send = (method, params = {}, sessionId) => new Promise((ok, no) => { pending.set(++id, { ok, no }); ws.send(JSON.stringify({ id, method, params, sessionId })); });

let failed = 0;
async function run(name) {
  const c = cases[name];
  const { targetId } = await send('Target.createTarget', { url: 'about:blank', width: W, height: H, newWindow: true });
  const { sessionId: s } = await send('Target.attachToTarget', { targetId, flatten: true });
  await send('Runtime.enable', {}, s); await send('Page.enable', {}, s);
  await send('Emulation.setDeviceMetricsOverride', { width: c.page ? 1180 : W, height: c.page ? 800 : H, deviceScaleFactor: 1, mobile: false }, s);
  await send('Page.navigate', { url: `${base}/${c.page || 'wallpaper.html'}?s=${encodeURIComponent(JSON.stringify(c.s))}` }, s);
  await wait(2500);
  const shot = async (n) => writeFileSync(join(out, n + '.png'), Buffer.from((await send('Page.captureScreenshot', { format: 'png' }, s)).data, 'base64'));
  const js = (e) => send('Runtime.evaluate', { expression: e, awaitPromise: true, returnByValue: true }, s);
  if (c.js) await js(c.js);
  if (c.steps) for (const [n, ms, code] of c.steps) { if (code) await js(code); await wait(ms); await shot(`${name}-${n}`); }
  else await shot(name);
  const st = (await js(`(()=>{const e=window.engine;if(!e)return document.getElementById('err')?.textContent||'no engine';const x=e.gl.getExtension('WEBGL_debug_renderer_info');return 'frames='+e.frames+' glError='+e.gl.getError()+' '+(x?e.gl.getParameter(x.UNMASKED_RENDERER_WEBGL):'')})()`)).result.value;
  console.log(name.padEnd(9), st, logs[s] ? '\n  ' + logs[s].join('\n  ') : ''); if (logs[s] || (!c.page && /could not|no engine|glError=[1-9]/.test(st))) failed++;
  await send('Target.closeTarget', { targetId });
}
try { await Promise.all(wanted.map((n) => run(n).catch((e) => { failed++; console.log(n, 'FAILED', e.message); }))); }
finally {
  await send('Browser.close').catch(() => {}); server.close(); await wait(600);
  try { rmSync(profile, { recursive: true, force: true, maxRetries: 5, retryDelay: 200 }); } catch { console.log('left temp profile', profile); }
}
process.exit(failed ? 1 : 0);
