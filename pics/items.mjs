import { execFileSync } from 'node:child_process';
import { readdirSync } from 'node:fs';
import { join } from 'node:path';
// Item pictures with real games and mods: how many can be drawn, sheets of them, and giving a mod's item.
import { HOME, api, bot, log, start, until, wait, window_ } from './lib.mjs';
const only = process.argv[2], V = '1.21.8';
const made = async title => { // waits for a job by its title
  const j = await until(title, 420, async () => (await api('GET', '/state')).jobs.findLast(j => j.title === title && j.done));
  if (j.error) log('JOB SAYS', title, j.error); return j;
};
const find = async name => (await api('GET', '/state')).servers.find(s => s.name === name);
const make = async (name, loader, mcVersion, port, more = {}) => {
  await api('POST', '/servers', { name, mcVersion, ramMb: 3072, port, allowCracked: true, acceptEula: true, optimize: false, loader, ...more });
  await made('Create ' + name); return find(name);
};
const add = async (s, project) => { try { await api('POST', `/servers/${s.id}/mods/install`, { project }); await made('Install ' + project); } catch (e) { log('ADD', project, e.message); } };
const pack = async (name, loader, wanted, port) => {
  let hit = wanted;
  const r = await api('GET', `/modrinth/search?q=${encodeURIComponent(wanted)}&type=modpack&loader=${loader}`);
  const list = r.hits ?? r; log('packs', list.slice(0, 5).map(h => h.slug + ' ' + (h.versions ?? []).slice(-1)).join(', '));
  const h = list.find(x => x.slug === wanted) ?? list[0]; hit = h.slug ?? h.project_id;
  await api('POST', '/modpacks/install', { project: hit, mcVersion: '1.21.1', name, ramMb: 4096, port, allowCracked: true, acceptEula: true });
  await made('Install modpack ' + name); return find(name);
};
let w;
// What the files say about an item that couldn't be drawn: its models, as they are in the jars.
const TAR = 'C:/Windows/System32/tar.exe';
function why(s, id) {
  const home = HOME, [ns, name] = id.split(':');
  const mods = join(home, 'servers', s.id, 'mods'), jars = [];
  const walk = d => { try { for (const f of readdirSync(d, { withFileTypes: true })) f.isDirectory() ? walk(join(d, f.name)) : /\.(jar|zip)$/.test(f.name) && jars.push(join(d, f.name)); } catch { } };
  walk(mods); walk(home);
  if (name === 'barrier') for (const j of jars) { try { const t = execFileSync(TAR, ['-xOf', j, 'assets/minecraft/textures/item/barrier.png'], { stdio: ['ignore', 'pipe', 'ignore'] }); if (t.length) log('    BARRIER', j.slice(-40), t.length, t.subarray(0, 120).toString('hex')); } catch { } }
  const read = path => { for (const j of jars) { try { const t = execFileSync(TAR, ['-xOf', j, path], { stdio: ['ignore', 'pipe', 'ignore'], maxBuffer: 1 << 26 }); if (t.length) return t; } catch { } } };
  let next = `assets/${ns}/items/${name}.json`, out = [], first = read(next)?.toString();
  if (first) { out.push(next + ' ' + first.replace(/\s+/g, ' ').slice(0, 500)); next = null; const m = /"(?:base|model)"\s*:\s*"([^"]+)"/.exec(first); if (m) next = m[1]; } else next = `${ns}:item/${name}`;
  for (let i = 0; i < 4 && next; i++) { const [a, b] = next.includes(':') ? next.split(':') : ['minecraft', next], t = read(`assets/${a}/models/${b}.json`)?.toString(); out.push(next + ' ' + (t ?? 'NO FILE').replace(/\s+/g, ' ').slice(0, 600)); next = t && /"parent"\s*:\s*"([^"]+)"/.exec(t)?.[1]; if (/^(minecraft:)?(block\/block|builtin|item\/generated)/.test(next ?? '')) next = null; }
  for (const l of out) log('    WHY', id, l);
}
async function sheet(s, name) {
  if (!s) return log('NO SERVER', name);
  const t = Date.now(), r = await api('GET', `/servers/${s.id}/items?lang=en`), took = Date.now() - t;
  const by = {}, no = {};
  let i = 0; const good = [];
  const t2 = Date.now();
  await Promise.all(Array.from({ length: 8 }, async () => { while (i < r.items.length) { const [id] = r.items[i++], space = id.split(':')[0];
    by[space] = (by[space] ?? 0) + 1;
    const x = await fetch(`http://127.0.0.1:8765/api/servers/${s.id}/item-picture?v=${r.key}&item=${encodeURIComponent(id)}`); const b = (await x.arrayBuffer()).byteLength;
    if (x.ok && b > 90) good.push(id); else (no[space] ??= []).push(id.split(':')[1] + (x.ok ? '(empty)' : ''));
  } }));
  log('ITEMS', name, s.loader, s.mcVersion, r.items.length, 'items,', good.length, 'drawn; list', took, 'ms, all pictures', Date.now() - t2, 'ms;', r.note ?? '');
  log('  by mod', JSON.stringify(by).slice(0, 1200)); for (const [k, v] of Object.entries(no)) log('  not drawn', k, v.length, v.slice(0, 90).join(' ')), v.filter((_, n) => n % Math.ceil(v.length / 14) === 0).forEach(x => why(s, k + ':' + x.replace('(empty)', '')));
  log('  names', r.items.filter((_, n) => n % Math.ceil(r.items.length / 12) === 0).map(x => x[1]).join(' | '));
  // One big sheet: everything when it fits, else evenly from every mod.
  const per = 1260, spaces = Object.keys(by), pick = r.items.length <= per ? r.items : spaces.flatMap(sp => { const l = r.items.filter(x => x[0].startsWith(sp + ':')), n = Math.max(8, Math.floor(per * l.length / r.items.length)); return l.filter((_, k) => k % Math.max(1, Math.ceil(l.length / n)) === 0); }).slice(0, per);
  await w.run(`document.getElementById('sheet')?.remove(); const d = document.createElement('div'); d.id = 'sheet'; d.style.cssText = 'position:fixed;inset:0;background:#8b8b8b;z-index:99999;display:flex;flex-wrap:wrap;align-content:flex-start;overflow:hidden';
    d.innerHTML = ${JSON.stringify(pick.map(x => x[0]))}.map(i => '<img width=40 height=40 style="margin:1px" src="/api/servers/${s.id}/item-picture?v=${r.key}&item=' + encodeURIComponent(i) + '">').join(''); document.body.append(d);
    await Promise.all([...d.querySelectorAll('img')].map(i => i.complete || new Promise(r => { i.onload = i.onerror = r; })))`);
  await w.shot('sheet-' + name); await w.run(`document.getElementById('sheet').remove()`);
}
const cases = {
  async plain() {
    await sheet(await make('Plain', 'vanilla', V, 25570), 'plain-1.21.8');
    await sheet(await make('Old', 'paper', '1.16.5', 25571), 'plain-1.16.5');
    await sheet(await make('Oldest', 'paper', '1.12.2', 25572), 'plain-1.12.2');
    await sheet(await make('Newest', 'vanilla', '26.3', 25573), 'plain-26.3');
    const p = await make('Paper', 'paper', V, 25574);
    await api('POST', `/servers/${p.id}/resource-pack`, { project: 'faithful-32x', url: null, required: false, prompt: null }); await made('Resource pack for Paper');
    await sheet(p, 'paper-with-pack');
  },
  async fabric() {
    await sheet(await pack('Fabric pack', 'fabric', 'cobblemon-fabric', 25570), 'fabric-pack');
    const s = await make('Fabric mods', 'fabric', V, 25565);
    for (const m of ['fabric-api', 'polydecorations']) await add(s, m);
    await sheet(s, 'fabric-mods-off');
    const off = await api('GET', `/servers/${s.id}/items?lang=en`), mine = off.items.filter(x => x[0].startsWith('polydecorations:'));
    log('mod items while off', mine.length, mine.slice(0, 5).map(x => x.join('=')).join(', '));
    await api('POST', `/servers/${s.id}/start`); await until('Fabric runs', 300, async () => (await find('Fabric mods')).state === 'running'); await wait(3000);
    const b = await bot('Mia_Builds', 25565, V); await wait(3000);
    const uuid = await until('Mia is in the list', 30, async () => { const l = await api('GET', `/servers/${s.id}/players`); return (l.players ?? l).find(p => p.name === 'Mia_Builds')?.uuid; });
    const id = mine.find(x => /bench|sign|lamp|shelf/.test(x[0]))?.[0] ?? mine[0][0], other = mine.at(-1)[0];
    const inv = async () => JSON.stringify(await api('GET', `/servers/${s.id}/players/${uuid}`));
    log('give online', id, JSON.stringify(await api('POST', `/servers/${s.id}/players/${uuid}/do`, { op: 'give', item: { id, count: 3 } }).catch(e => e.message)).slice(0, 200)); await wait(2000);
    log('GAVE ONLINE:', (await inv()).includes(id) ? 'they have it' : 'NOT THERE');
    await w.run(`location.hash = '#${s.id}/players'`); await wait(2500); await w.run(`document.querySelector('.prow')?.click()`); await wait(2500); await w.shot('give-online');
    b.quit(); await wait(1500); await api('POST', `/servers/${s.id}/stop`); await until('Fabric is off', 90, async () => (await find('Fabric mods')).state === 'stopped');
    log('give offline', other, JSON.stringify(await api('POST', `/servers/${s.id}/players/${uuid}/do`, { op: 'setSlot', where: 'inv', slot: 5, item: { id: other, count: 2 } }).catch(e => e.message)).slice(0, 200));
    log('GAVE OFFLINE:', (await inv()).includes(other) ? 'saved' : 'NOT THERE');
    await w.run(`location.hash = '#home'`); await wait(500); await w.run(`location.hash = '#${s.id}/players'`); await wait(2500); await w.run(`document.querySelector('.prow')?.click()`); await wait(2500); await w.shot('give-offline');
    await api('POST', `/servers/${s.id}/start`); await until('Fabric runs again', 300, async () => (await find('Fabric mods')).state === 'running'); await wait(2000);
    const again = await bot('Mia_Builds', 25565, V); await wait(3000);
    log('AFTER A RESTART:', (await inv()).includes(other) ? 'still there in the game' : 'NOT THERE'); again.quit(); await api('POST', `/servers/${s.id}/stop`);
  },
  async forge() {
    await sheet(await pack('Neo pack', 'neoforge', 'cobblemon-neoforge', 25570), 'neoforge-pack');
    const n = await make('Neo mods', 'neoforge', '1.21.1', 25571); for (const m of ['create', 'farmers-delight', 'supplementaries', 'ae2']) await add(n, m); await sheet(n, 'neoforge-mods');
    const f = await make('Forge mods', 'forge', '1.20.1', 25572); for (const m of ['create', 'mekanism', 'botania']) await add(f, m); await sheet(f, 'forge-mods');
  },
};
let failed = 0;
await start(); w = await window_(); await w.size(1920, 1080);
try { await cases[only](); } catch (e) { failed = 1; console.log(e.stack); }
process.exit(failed);
