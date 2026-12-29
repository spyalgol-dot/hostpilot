// Step 13 in the real window: Home with a game night, its dialog, seasons, the tour and a friend's page.
import fs from 'node:fs';
import path from 'node:path';
import { api, log, MEASURE, OUT, seed, start, stop, wait, window_ } from './lib.mjs';
const V = '1.21.8', mc = (name, loader) => ({ name, loader, mcVersion: V, ramMb: 4096 });
const props = p => ({ 'server.properties': `server-port=${p}\nmotd=A Minecraft Server\nmax-players=20\nonline-mode=true\n` });
seed('survival', mc('Survival', 'fabric'), props(25570)); seed('cobble-club', mc('Cobble Club', 'neoforge'), props(25573));
seed('valheim', { name: 'Viking nights', game: 'valheim', gamePort: 2456, gamePassword: 'secret1', maxPlayers: 10 });
let failed = 0; const found = {};
try {
  await start();
  const w = await window_(), d = new Date(Date.now() + 2 * 864e5), two = n => String(n).padStart(2, '0');
  const at = `${d.getFullYear()}-${two(d.getMonth() + 1)}-${two(d.getDate())}T20:00`;
  const press = t => w.run(`[...document.querySelectorAll('button')].find(b => b.textContent.trim() === ${JSON.stringify(t)})?.click()`);
  const look = async (name, code = MEASURE) => { found[name] = await w.run(code); await w.shot(name); };
  await w.size(1280, 860); await wait(2500);
  await press('Game night'); await wait(900); await look('night-dialog'); await press('Cancel');
  await api('PUT', '/night', { server: 'survival', at, weekly: false }); await wait(1200); await look('home-night');
  await w.size(500, 860); await wait(500); await look('home-night-500'); await press('Game night'); await wait(700); await look('night-dialog-500'); await press('Cancel'); await w.size(1280, 860);
  await w.run(`document.dispatchEvent(new KeyboardEvent('keydown', { key: 'k', ctrlKey: true, bubbles: true }))`); await wait(700);
  await w.run(`const i = document.querySelector('.palette input, [role=dialog] input'); i.value = 'show me around'; i.dispatchEvent(new Event('input', { bubbles: true }))`); await wait(400);
  await w.run(`document.activeElement.dispatchEvent(new KeyboardEvent('keydown', { key: 'Enter', bubbles: true }))`); await wait(900); await look('tour');
  await w.size(500, 860); await wait(400); await look('tour-500'); await w.size(1280, 860);
  const seasons = [{ n: 3, name: 'Sky and sea', from: '2026-12-03T10:00:00', to: null, now: true, chapters: 12, day: '2026-12-04', players: 4, most: 'Rob', world: false },
    { n: 2, name: 'The big desert', from: '2026-09-02T10:00:00', to: '2026-12-03T10:00:00', now: false, chapters: 31, day: '2026-09-04', players: 6, most: 'Rob', world: true },
    { n: 1, name: '', from: '2026-06-03T10:00:00', to: '2026-09-02T10:00:00', now: false, chapters: 28, day: '2026-06-04', players: 5, most: 'Mia', world: true }];
  await w.run(`const real = window.fetch; window.fetch = (u, o) => String(u).endsWith('/seasons') ? Promise.resolve(new Response(${JSON.stringify(JSON.stringify({ seasons }))}, { headers: { 'Content-Type': 'application/json' } })) : real(u, o); location.hash = '#survival/world'`); await wait(1800); await look('seasons');
  await press('Start a new season'); await wait(700); await look('season-dialog'); await press('Not yet');
  await w.size(500, 860); await wait(500); await look('seasons-500');
  const T = h => `2026-12-27T${h}:00Z`, b = (h, k, who, o = {}) => ({ t: T(h), k, who: [who].flat(), count: 1, first: false, ...o });
  const chap = { n: 12, day: '2026-12-27', title: 'goal', a: 'Mia', b: 'Free the End', beats: [b('16:40', 'arrive', ['Mia']), b('16:45', 'arrive', ['Rob']), b('17:05', 'death', 'Rob', { what: 'fall', count: 2, first: true }), b('19:52', 'goal', ['Mia', 'Rob'], { what: 'Free the End', first: true }), b('20:50', 'end', 'Mia')] };
  const page = { address: 'survival.example.net', steps: [{ title: 'Start Minecraft 1.21.8', text: 'Java Edition, exactly this version.' }, { title: 'Join the server', text: 'Multiplayer, Add Server, and paste this as the address.', copy: 'survival.example.net' }], last: chap, chapters: [{ n: 11, day: '2026-12-20', title: 'start', a: 'Rob' }, chap], player: 'Mia', you: { minutes: 1240, goals: 31, deaths: 9 }, week: [{ name: 'Rob', minutes: 400, me: false }, { name: 'Mia', minutes: 250, me: true }, { name: 'Tom', minutes: 90, me: false }] };
  const state = { me: { name: 'Mia' }, servers: [{ id: 'survival', name: 'Survival', minecraft: true, game: 'minecraft', state: 'running', players: ['Rob', 'Tom'] }, { id: 'valheim', name: 'Viking nights', minecraft: false, game: 'valheim', state: 'sleeping', players: [] }],
    night: { server: 'survival', name: 'Survival', at: +d, coming: ['Rob'], away: [], open: ['Mia', 'Tom'], mine: null } };
  const wide = `const o = document.documentElement, small = [...document.querySelectorAll('button, a.btn')].filter(e => e.getBoundingClientRect().height < 40).map(e => e.className + ' ' + e.textContent.trim().slice(0, 30)); return { over: o.scrollWidth - innerWidth, wide: [...document.querySelectorAll('#phone *')].filter(e => !e.closest('.isle') && e.getBoundingClientRect().right > innerWidth + 1).slice(0, 5).map(e => e.tagName + '.' + e.className), small }`;
  await w.run(`const css = document.createElement('link'); css.rel = 'stylesheet'; css.href = '/phone.css'; document.head.append(css); await new Promise(ok => css.onload = ok);
    document.body.innerHTML = '<div id="phone"></div>'; const { html, render } = await import('/words.js').then(async m => m.render ? m : { ...m, ...(await import('/vendor/preact-htm.js')) }); const { FriendPage } = await import('/friend.js');
    window.friend = state => render(html\`<\${FriendPage} key=\${Math.random()} state=\${state} api=\${async () => (${JSON.stringify(page)})} lost="" failed=\${console.log} refresh=\${() => {}} />\`, document.getElementById('phone')); window.friend(${JSON.stringify(state)})`);
  for (const [width, height] of [[390, 844], [320, 640], [1280, 860]]) for (const how of [false, true]) {
    await w.size(width, how ? 2300 : height); await wait(500); if (how) { await press('How to join'); await wait(300); }
    await look(`friend-${width}${how ? '-all' : ''}`, wide); if (how) await press('How to join');
  }
  await w.run(`document.documentElement.dataset.theme = 'linen'`); await w.size(390, 1900); await wait(400); await look('friend-390-linen', wide);
} catch (e) { failed = 1; console.log(e.stack); }
console.log(JSON.stringify(found, null, 1)); fs.writeFileSync(path.join(OUT, 'measure.json'), JSON.stringify(found, null, 1));
await stop().catch(() => {}); process.exit(failed);
