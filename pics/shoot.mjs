import fs from 'node:fs';
import path from 'node:path';
import { api, bot, log, MEASURE, OUT, seed, start, until, wait, window_ } from './lib.mjs';
const V = '1.21.8', mc = (name, loader, more = {}) => ({ name, loader, mcVersion: V, ramMb: 4096, ...more });
const props = p => ({ 'server.properties': `server-port=${p}\nmotd=A Minecraft Server\nmax-players=20\nonline-mode=true\n` });
seed('smp', mc('SMP', 'fabric'), props(25570)); seed('smp-2', mc('SMP', 'paper'), props(25571)); seed('smp-backup', mc('SMP', 'fabric'), props(25572));
seed('cobble-club', mc('Cobble Club', 'neoforge'), props(25573)); seed('valheim', { name: 'Viking nights', game: 'valheim', gamePort: 2456, gamePassword: 'secret1', maxPlayers: 10 });
let failed = 0;
try {
  await start();
  await api('POST', '/servers', { name: 'Survival', mcVersion: V, ramMb: 2048, port: 25565, allowCracked: true, acceptEula: true, optimize: false, loader: 'paper' });
  const find = async () => (await api('GET', '/state')).servers.find(s => s.name === 'Survival');
  const s = await until('Survival is made', 240, find);
  await until('Survival runs', 300, async () => { const x = await find(); if (x.state === 'running') return x; if (x.state === 'stopped') await api('POST', `/servers/${x.id}/start`).catch(e => log(e.message)); });
  const bots = [];
  for (const n of ['Mia_Builds', 'RedstoneRob', 'Tom']) bots.push(await bot(n, 25565, V));
  const talk = ['anyone near spawn?', 'found diamonds at -58', 'coming over', 'can someone bring food', 'the farm is finished', 'nice!', 'who took my boat'];
  for (let i = 0; i < 40; i++) { try { bots[i % 3].chat(talk[i % 7] + (i > 6 ? ' ' + i : '')); } catch (e) { log(e.message); } await wait(1100); }
  const w = await window_(), found = {};
  const pages = [['home', '#home'], ['people', '#people'], ['bot', '#bot'], ['setup', '#setup'], ['look', '#look'], ['about', '#about'],
    ...['overview', 'console', 'chat', 'players', 'friends', 'world', 'backups', 'files', 'mods', 'scripts', 'community', 'settings'].map(t => ['on-' + t, `#${s.id}/${t}`]),
    ...['overview', 'players', 'settings', 'friends'].map(t => ['off-' + t, `#smp-2/${t}`]), ['game-overview', '#valheim/overview'], ['game-settings', '#valheim/settings']];
  for (const [width, height] of [[1000, 700], [1200, 800], [1920, 1080]]) {
    await w.size(width, height); await wait(500);
    for (const [name, hash] of pages) {
      await w.run(`location.hash = ${JSON.stringify(hash)}`); await wait(name === 'home' || name.includes('overview') || name === 'on-players' ? 1600 : 900);
      if (name === 'on-players') { await w.run(`document.querySelector('.prow')?.click()`); await wait(1200); }
      found[`${name} ${width}`] = await w.run(MEASURE);
      await w.shot(`${name}-${width}`);
      if (name === 'on-players') {
        await w.run(`[...document.querySelectorAll('button')].find(b => /Give item/.test(b.textContent))?.click()`); await wait(4500);
        await w.run(`[...document.querySelectorAll('.give-item')].slice(3, 6).forEach(b => b.click())`); await wait(600);
        await w.shot(`give-${width}`);
        await w.run(`document.dispatchEvent(new KeyboardEvent('keydown', { key: 'Escape', bubbles: true })); document.querySelector('.give-title button, .modal .foot button')?.click()`); await wait(500);
      }
    }
  }
  fs.writeFileSync(path.join(OUT, 'measure.json'), JSON.stringify(found, null, 1));
  for (const b of bots) b.quit?.();
  await api('POST', `/servers/${s.id}/stop`);
} catch (e) { failed = 1; console.log(e.stack); }
process.exit(failed);
