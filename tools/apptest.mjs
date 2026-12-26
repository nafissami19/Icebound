// Drives the real app through its own settings window. Start Icebound first with
// WEBVIEW2_ADDITIONAL_BROWSER_ARGUMENTS=--remote-debugging-port=9333 and the settings window open.
import { execFileSync, spawn } from 'node:child_process';
import { readFileSync } from 'node:fs';
import { join } from 'node:path';

const file = join(process.env.LOCALAPPDATA, 'Icebound', 'settings.json');
const saved = () => JSON.parse(readFileSync(file, 'utf8'));
const wait = (ms) => new Promise((ok) => setTimeout(ok, ms));
const RUN = 'HKCU\\Software\\Microsoft\\Windows\\CurrentVersion\\Run';
// The startup command, or '' when Icebound does not start with Windows.
const startup = () => { try { return execFileSync('reg', ['query', RUN, '/v', 'Icebound'], { stdio: ['ignore', 'pipe', 'ignore'] }).toString().split('REG_SZ')[1].trim(); } catch { return ''; } };
const pages = await (await fetch('http://127.0.0.1:9333/json')).json();
async function attach(name) {
  const ws = new WebSocket(pages.find((p) => p.url.endsWith(name)).webSocketDebuggerUrl);
  await new Promise((ok, no) => { ws.onopen = ok; ws.onerror = no; });
  let n = 0; const waiting = new Map();
  ws.onmessage = (e) => { const m = JSON.parse(e.data); waiting.get(m.id)?.(m.result); };
  return async (expression) => {
    const r = await new Promise((ok) => { waiting.set(++n, ok); ws.send(JSON.stringify({ id: n, method: 'Runtime.evaluate', params: { expression, awaitPromise: true, returnByValue: true } })); });
    if (r.exceptionDetails) throw new Error(r.exceptionDetails.exception?.description);
    return r.result.value;
  };
}
const ui = await attach('settings.html'), wall = await attach('wallpaper.html');
let bad = 0;
const check = (name, ok, extra = '') => { if (!ok) bad++; console.log(ok ? 'ok  ' : 'FAIL', name, extra); };
const type = (k, v) => ui(`(()=>{const e=document.querySelector('[data-k=${k}]');${typeof v === 'boolean' ? `if(e.checked!==${v})e.click()` : `e.value=${JSON.stringify(v)};e.dispatchEvent(new Event('input',{bubbles:true}))`}})()`);

await type('text', 'Hello "winter" ❄'); await type('textSize', '240'); await type('clock', true);
await ui(`document.querySelector('.seg[data-k=textStyle] [data-v=ice]').click()`);
await ui(`document.querySelector('#themes [data-v=night]').click()`);
await wait(700);
let s = await wall('JSON.stringify(engine.settings)').then(JSON.parse);
check('text, style, size and theme reach the desktop', s.text === 'Hello "winter" ❄' && s.textStyle === 'ice' && s.textSize === 240 && s.theme === 'night' && s.clock === true);
check('settings are saved to disk', saved().text === 'Hello "winter" ❄' && saved().theme === 'night');

await ui(`(()=>{const h=document.querySelector('#handle'),r=h.getBoundingClientRect(),x=r.x+r.width/2,y=r.y+r.height/2;h.setPointerCapture=()=>{};
  const f=(t,X,Y)=>h.dispatchEvent(new PointerEvent(t,{clientX:X,clientY:Y,pointerId:1,bubbles:true}));f('pointerdown',x,y);f('pointermove',x+90,y+40);f('pointerup',x+90,y+40)})()`);
await wait(500);
check('dragging moves the text', saved().textX > 0.55 && saved().textY > 0.5, `x ${saved().textX.toFixed(2)} y ${saved().textY.toFixed(2)}`);

const first = await wall('[Math.min(...engine.icons.map(i=>i.x)), Math.min(...engine.icons.map(i=>i.y)), engine.icons[0].w, engine.icons[0].h]');
check('ice lines up with the icon grid', first[0] === 0 && first[1] === 0 && first[2] === 76 && first[3] === 98, first.join(','));

const day = new Date(Date.now() + 3 * 864e5), iso = `${day.getFullYear()}-${String(day.getMonth() + 1).padStart(2, '0')}-${String(day.getDate()).padStart(2, '0')}`;
await type('countdown', true); await type('countdownDate', iso); await type('countdownName', 'Test Day'); await wait(500);
check('countdown line shows on the desktop', await wall(`engine.textLines().some(l => l[0] === '3 days until Test Day')`));

await ui(`document.querySelector('#presets [data-i="1"]').click()`); await wait(500);
s = await wall('JSON.stringify(engine.settings)').then(JSON.parse);
const storm = s.blizzard === true && s.theme === 'glacier' && s.text === 'Hello "winter" ❄';
await ui(`document.querySelector('#reset').click()`); await wait(500);
s = await wall('JSON.stringify(engine.settings)').then(JSON.parse);
check('a quick look applies, keeps the text, and can be undone', storm && s.blizzard === false && s.theme === 'night');

await ui(`document.querySelector('.seg[data-k=iceFor] [data-v=folders]').click()`); await wait(500);
const [all, folders, slabs] = await wall('[engine.icons.length, engine.icons.filter(i=>i.folder).length, engine.slabs.size]');
check('"Folders only" keeps ice under folders', slabs === folders && folders < all, `${slabs} of ${all}`);

const was = startup();
await ui(`document.querySelector('#startup').click()`); await wait(400); const flipped = startup();
await ui(`document.querySelector('#startup').click()`); await wait(400);
const back = startup();
// Put the entry back exactly: it may belong to the installed copy, not the one being tested.
if (was) execFileSync('reg', ['add', RUN, '/v', 'Icebound', '/t', 'REG_SZ', '/d', was, '/f'], { stdio: 'ignore' });
check('"Start with Windows" switches both ways', !!flipped === !was && !!back === !!was && startup() === was, `now ${was ? 'on' : 'off'}, as before`);

const rate = async (ms) => { const a = await wall('engine.frames'); await wait(ms); return ((await wall('engine.frames')) - a) / ms * 1000; };
await type('pauseCovered', false); await wait(900);
check('animation runs', (await rate(2000)) > 20, `${Math.round(await rate(2000))} fps`);
// A plain window placed under all other windows, so it covers the desktop without getting in the way.
const cover = spawn('powershell', ['-NoProfile', '-Command', `Add-Type -AssemblyName System.Windows.Forms;$f=New-Object Windows.Forms.Form;$f.FormBorderStyle='None';$f.ShowInTaskbar=$false;$f.StartPosition='Manual';$f.Bounds=[Windows.Forms.Screen]::PrimaryScreen.Bounds;$f.Add_Shown({$f.SendToBack()});$t=New-Object Windows.Forms.Timer;$t.Interval=5000;$t.Add_Tick({$f.Close()});$t.Start();[void]$f.ShowDialog()`]);
await type('pauseCovered', true); await wait(3000);
check('rests while covered', (await rate(1000)) === 0 && await wall('engine.paused'));
await new Promise((ok) => cover.on('exit', ok)); await type('pauseCovered', false); await wait(1200);
check('wakes up again', (await rate(1000)) > 20);
console.log(bad ? `${bad} failed` : 'all passed'); process.exit(bad ? 1 : 0);
