// Starts HostPilot on a throwaway folder and looks at its own window through WebView2's debugging port.
import { spawn } from 'node:child_process';
import fs from 'node:fs';
import path from 'node:path';
import { createRequire } from 'node:module';
export const wait = ms => new Promise(r => setTimeout(r, ms));
export const HOME = path.join(process.env.RUNNER_TEMP, 'hp-home'), OUT = path.resolve('out');
export const log = (...a) => console.log(new Date().toISOString().slice(11, 19), ...a);
export async function api(method, url, body) {
  const r = await fetch('http://127.0.0.1:8765/api' + url, { method, headers: { 'X-HostPilot': '1', 'Content-Type': 'application/json' }, body: body && JSON.stringify(body) });
  const t = await r.text();
  if (!r.ok) throw new Error(`${method} ${url}: ${r.status} ${t.slice(0, 300)}`);
  return t ? JSON.parse(t) : null;
}
export async function until(what, seconds, test) {
  let last;
  for (const end = Date.now() + seconds * 1000; Date.now() < end; await wait(1000)) {
    try { const v = await test(); if (v) { log('ok', what); return v; } } catch (e) { last = e; }
  }
  throw new Error(`Waited too long: ${what} ${last || ''}`);
}
export function seed(folder, config, files = {}) {
  const dir = path.join(HOME, 'servers', folder);
  fs.mkdirSync(dir, { recursive: true });
  fs.writeFileSync(path.join(dir, 'hostpilot.json'), JSON.stringify(config));
  for (const [f, text] of Object.entries(files)) { fs.mkdirSync(path.dirname(path.join(dir, f)), { recursive: true }); fs.writeFileSync(path.join(dir, f), text); }
}
let app;
export async function stop() {
  spawn('taskkill', ['/pid', String(app.pid), '/T', '/F'], { stdio: 'ignore' });
  await until('HostPilot is gone', 30, async () => { try { await fetch('http://127.0.0.1:9333/json'); return false; } catch { return true; } });
  await wait(2000);
}
export async function start(home = HOME) {
  fs.mkdirSync(OUT, { recursive: true });
  app = spawn(path.resolve('app/HostPilot.exe'), [], { stdio: 'ignore', env: { ...process.env, HOSTPILOT_HOME: home } });
  app.on('exit', c => log('HostPilot ended with', c));
  await until('HostPilot answers', 60, () => api('GET', '/system'));
  await until('its window can be reached', 90, async () => (await fetch('http://127.0.0.1:9333/json')).ok);
}
export const pid = () => app.pid;
export async function window_() {
  const page = await until('its window can be looked at', 60, async () => (await (await fetch('http://127.0.0.1:9333/json')).json()).find(p => p.type === 'page' && p.url.includes('8765')));
  const ws = new WebSocket(page.webSocketDebuggerUrl);
  await new Promise((ok, no) => { ws.onopen = ok; ws.onerror = no; });
  let n = 0; const waiting = new Map();
  ws.onmessage = m => { const d = JSON.parse(m.data); if (d.id) { waiting.get(d.id)?.(d); waiting.delete(d.id); } else if (d.method === 'Runtime.exceptionThrown') log('PAGE ERROR', JSON.stringify(d.params.exceptionDetails).slice(0, 600)); };
  const cdp = (method, params = {}) => new Promise((ok, no) => { const id = ++n; waiting.set(id, d => d.error ? no(new Error(method + ' ' + d.error.message)) : ok(d.result)); ws.send(JSON.stringify({ id, method, params })); setTimeout(() => no(new Error('no answer: ' + method)), 30000); });
  await cdp('Runtime.enable'); await cdp('Page.enable');
  const run = async code => { const r = await cdp('Runtime.evaluate', { expression: `(async()=>{${code}})()`, awaitPromise: true, returnByValue: true }); if (r.exceptionDetails) throw new Error(JSON.stringify(r.exceptionDetails).slice(0, 500)); return r.result.value; };
  return {
    cdp, run, ws,
    size: (width, height) => cdp('Emulation.setDeviceMetricsOverride', { width, height, deviceScaleFactor: 1, mobile: false }),
    shot: async name => { const r = await cdp('Page.captureScreenshot', { format: 'jpeg', quality: 86 }); fs.writeFileSync(path.join(OUT, name + '.jpg'), Buffer.from(r.data, 'base64')); },
  };
}
export function bot(name, port, version) {
  const mineflayer = createRequire(path.resolve('bot/package.json'))('mineflayer');
  const b = mineflayer.createBot({ host: '127.0.0.1', port, username: name, auth: 'offline', version });
  b.on('error', e => log('bot', name, e.message)); b.on('kicked', r => log('bot', name, 'kicked', JSON.stringify(r).slice(0, 300)));
  return new Promise(ok => { b.once('spawn', () => { log('bot', name, 'is in'); ok(b); }); setTimeout(() => ok(b), 40000); });
}
/** What's wrong with the page as it stands: too wide, menu items out of reach, small buttons. */
export const MEASURE = `
  const vis = e => { const r = e.getBoundingClientRect(); return r.width > 0 && r.height > 0; };
  const body = document.querySelector('.main .body') || document.querySelector('.main'), nav = document.querySelector('.side .nav');
  const right = body ? body.getBoundingClientRect().right : innerWidth;
  const inScroller = e => { for (let p = e.parentElement; p && p !== body; p = p.parentElement) if (/auto|scroll|hidden/.test(getComputedStyle(p).overflowX)) return true; return false; };
  const wide = body ? [...body.querySelectorAll('*')].filter(e => vis(e) && e.getBoundingClientRect().right > right + 1 && !inScroller(e)).slice(0, 4).map(e => e.tagName + '.' + e.className) : [];
  const small = [...document.querySelectorAll('button, a.btn, [role=button], input[type=checkbox], select')].filter(e => { const r = e.getBoundingClientRect(); return vis(e) && (r.width < 23.9 || r.height < 23.9) && !(e.matches('input') && e.closest('label')); });
  const kinds = {}; small.forEach(e => { const k = e.tagName + '.' + e.className; kinds[k] = (kinds[k] || 0) + 1; });
  const items = nav ? [...nav.querySelectorAll('.nav-item')] : [], nb = nav?.getBoundingClientRect();
  const kids = body ? [...body.children].filter(vis).map(e => e.getBoundingClientRect().right) : [];
  return { over: body ? body.scrollWidth - body.clientWidth : 0, wide, small: kinds, nav: items.filter(i => i.getBoundingClientRect().bottom <= nb.bottom + 1).length + ' of ' + items.length,
    gap: kids.length ? Math.round(right - Math.max(...kids)) : null, elements: document.querySelectorAll('*').length };`;
