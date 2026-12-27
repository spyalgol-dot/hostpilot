// How much work HostPilot does: at the start, while idle, while lines come in, and with a long chat.
import fs from 'node:fs';
import path from 'node:path';
import { execFileSync } from 'node:child_process';
import { api, bot, log, OUT, seed, start, until, wait, window_, pid } from './lib.mjs';
const V = '1.21.8', out = {};
const ps = code => execFileSync('powershell', ['-NoProfile', '-Command', code], { encoding: 'utf8' }).trim();
const median = a => [...a].sort((x, y) => x - y)[a.length >> 1];
/** Processor seconds and private memory of HostPilot and its window's own processes (never the game server or Node). */
function use() {
  const r = JSON.parse(ps(`$all = Get-CimInstance Win32_Process | Select-Object ProcessId, ParentProcessId, Name
    $ids = @(${pid()}); do { $n = $ids.Count; $ids += @($all | Where-Object { $_.Name -eq 'msedgewebview2.exe' -and $ids -contains $_.ParentProcessId -and $ids -notcontains $_.ProcessId } | ForEach-Object { $_.ProcessId }) } while ($ids.Count -ne $n)
    $p = Get-Process -Id $ids; $w = @{}; Get-CimInstance Win32_PerfRawData_PerfProc_Process | Where-Object { $ids -contains $_.IDProcess } | ForEach-Object { $w[[int]$_.IDProcess] = $_.WorkingSetPrivate }
    @{ cpu = ($p | ForEach-Object { $_.TotalProcessorTime.TotalMilliseconds } | Measure-Object -Sum).Sum; own = (Get-Process -Id ${pid()}).TotalProcessorTime.TotalMilliseconds; mem = ($w.Values | Measure-Object -Sum).Sum; ownMem = $w[${pid()}]; count = $ids.Count } | ConvertTo-Json -Compress`));
  return { ...r, at: Date.now() };
}
async function idle(name, seconds, w) {
  await wait(8000);
  let asked = 0; const names = {};
  const a = use();
  const hear = m => { const d = JSON.parse(m.data); if (d.method === 'Network.requestWillBeSent') { const u = d.params.request.url.replace(/^.*?\/api/, '/api'); asked++; names[u] = (names[u] || 0) + 1; } };
  w.ws.addEventListener('message', hear);
  await wait(seconds * 1000);
  w.ws.removeEventListener('message', hear);
  const b = use(), ms = b.at - a.at;
  out[`idle, ${name}`] = { corePercent: +((b.cpu - a.cpu) / ms * 100).toFixed(2), hostPilotOnly: +((b.own - a.own) / ms * 100).toFixed(2), memoryMb: Math.round(b.mem / 1048576), hostPilotMb: Math.round(b.ownMem / 1048576), asked, names };
  log(name, JSON.stringify(out[`idle, ${name}`]));
}
const minimise = on => ps(`Add-Type -Namespace W -Name U -MemberDefinition '[DllImport("user32.dll")] public static extern bool ShowWindow(IntPtr h, int n);'; [W.U]::ShowWindow((Get-Process -Id ${pid()}).MainWindowHandle, ${on ? 6 : 9})`);
const go = async (w, hash) => { await w.run(`location.hash = ${JSON.stringify(hash)}`); await wait(1800); };
let failed = 0;
try {
  seed('smp-2', { name: 'SMP', loader: 'paper', mcVersion: V, ramMb: 4096 }, { 'server.properties': 'server-port=25571\n' });
  await start();
  await api('POST', '/servers', { name: 'Survival', mcVersion: V, ramMb: 2048, port: 25565, allowCracked: true, acceptEula: true, optimize: false, loader: 'paper' });
  const find = async () => (await api('GET', '/state')).servers.find(s => s.name === 'Survival');
  const s = await until('Survival is made', 240, find);
  await until('Survival runs', 300, async () => { const x = await find(); if (x.state === 'running') return x; if (x.state === 'stopped') await api('POST', `/servers/${x.id}/start`).catch(e => log(e.message)); });
  const w = await window_();
  await w.cdp('Network.enable'); await w.cdp('Performance.enable');
  await w.size(1200, 800);

  // The start: the window loaded five times with nothing kept from before.
  await w.cdp('Network.setCacheDisabled', { cacheDisabled: true });
  const loads = [];
  for (let i = 0; i < 5; i++) {
    await w.run(`location.hash = '#home'`);
    await w.cdp('Page.reload', { ignoreCache: true }); await wait(4000);
    loads.push(await w.run(`const r = performance.getEntriesByType('resource').filter(e => /\\.(js|css|json|html)(\\?|$)/.test(e.name)), n = performance.getEntriesByType('navigation')[0];
      return { files: r.length, sentKb: Math.round((n.transferSize + r.reduce((a, e) => a + e.transferSize, 0)) / 1024), codeKb: Math.round((n.decodedBodySize + r.reduce((a, e) => a + e.decodedBodySize, 0)) / 1024), firstPictureMs: Math.round(performance.getEntriesByName('first-contentful-paint')[0]?.startTime || 0) }`));
  }
  out.start = { ...loads[0], firstPictureMs: median(loads.map(l => l.firstPictureMs)), each: loads.map(l => l.firstPictureMs) };
  await w.cdp('Network.setCacheDisabled', { cacheDisabled: false });
  log('start', JSON.stringify(out.start));

  // Settings asked for while walking through every page twice.
  let config = 0, all = 0;
  const hear = m => { const d = JSON.parse(m.data); if (d.method === 'Network.requestWillBeSent') { all++; if (d.params.request.method === 'GET' && /\/config$/.test(d.params.request.url)) config++; } };
  w.ws.addEventListener('message', hear);
  for (let i = 0; i < 2; i++) for (const t of ['overview', 'console', 'chat', 'players', 'friends', 'world', 'backups', 'files', 'mods', 'scripts', 'community', 'settings']) await go(w, `#${s.id}/${t}`);
  w.ws.removeEventListener('message', hear);
  out.walk = { settingsAsked: config }; log('walk', JSON.stringify(out.walk));

  // Idle, before anybody is on: the window on Home, on a running server's Overview, and minimised.
  await go(w, '#home'); await idle('Home', 60, w);
  await go(w, `#${s.id}/overview`); await idle('Overview', 60, w);
  await go(w, `#${s.id}/scripts`); await idle('Scripts', 30, w);
  await go(w, `#${s.id}/overview`); minimise(true); await wait(1000); log('hidden:', await w.run('return document.hidden'));
  await idle('Overview, minimised', 60, w); minimise(false); await wait(2000);

  // Lines coming in: what 60 lines in a few seconds cost the window on each page.
  const metrics = async () => Object.fromEntries((await w.cdp('Performance.getMetrics')).metrics.map(m => [m.name, m.value]));
  out.lines = {};
  for (const t of ['overview', 'files', 'settings', 'players', 'backups', 'console']) {
    await go(w, `#${s.id}/${t}`); await wait(2500);
    const quiet = await metrics(); await wait(6000); const a = await metrics();
    for (let i = 0; i < 60; i++) { await api('POST', `/servers/${s.id}/command`, { command: 'list' }); await wait(60); }
    await wait(Math.max(0, 6000 - 60 * 65)); const b = await metrics();
    const cost = (x, y) => (y.TaskDuration - x.TaskDuration) * 1000;
    out.lines[t] = { ms: Math.round(cost(a, b)), quietMs: Math.round(cost(quiet, a)) };
    log('lines', t, JSON.stringify(out.lines[t]));
  }

  // A long chat.
  const bots = [];
  for (const n of ['Mia_Builds', 'RedstoneRob', 'Tom']) bots.push(await bot(n, 25565, V));
  await go(w, `#${s.id}/console`);
  for (let i = 0; i < 90; i++) { for (const b of bots) try { b.chat(`line ${i} of a long talk`); } catch (e) { log(e.message); } await wait(1150); }
  const lines = (await api('GET', `/servers/${s.id}/chat`)).length;
  await go(w, '#home'); await w.cdp('HeapProfiler.enable').catch(() => { });
  const a = await metrics(); await go(w, `#${s.id}/chat`); const b = await metrics();
  out.chat = { lines, elements: await w.run(`return document.querySelectorAll('*').length`), openMs: Math.round((b.TaskDuration - a.TaskDuration) * 1000) };
  const c = await metrics(); for (let i = 0; i < 20; i++) { bots[i % 3].chat('more ' + i); await wait(400); } const d = await metrics();
  out.chat.twentyMoreMs = Math.round((d.TaskDuration - c.TaskDuration) * 1000);
  await w.shot('chat-long');
  log('chat', JSON.stringify(out.chat));
  for (const x of bots) x.quit?.();
  await wait(3000); await go(w, '#home'); await idle('Home, at the end', 30, w);
  await api('POST', `/servers/${s.id}/stop`);
} catch (e) { failed = 1; console.log(e.stack); }
fs.mkdirSync(OUT, { recursive: true });
fs.writeFileSync(path.join(OUT, 'speed.json'), JSON.stringify(out, null, 1));
process.exit(failed);
