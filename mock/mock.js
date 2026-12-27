import { island, lookOf, shapes } from './islands.js';
import { P } from './icondata.js';
const $ = (s, e = document) => e.querySelector(s);
const ic = (n, s = 16) => `<svg class="ic" width="${s}" height="${s}" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="1.8" stroke-linecap="round" stroke-linejoin="round" aria-hidden="true">${P[n]}</svg>`;
const tok = n => getComputedStyle(document.documentElement).getPropertyValue(n).trim();

const S = [
  { id: 'survival', name: 'Survival', kind: 'Paper 1.21.8', look: 'meadow', state: 'running', players: ['Mia_Builds', 'RedstoneRob', 'Tom'], max: 20, mem: 1.1, cap: 2, addr: 'survival.playit.gg', speed: 'Smooth' },
  { id: 'cobble-club', name: 'Cobble Club', kind: 'NeoForge 1.21.1, 84 mods', look: 'blossom', state: 'running', players: ['Lina'], max: 10, mem: 4.8, cap: 6, addr: '100.88.14.3:25573', speed: 'Smooth' },
  { id: 'smp', name: 'SMP', kind: 'Fabric 1.21.8', look: 'snow', state: 'crashed', note: 'Stopped by itself 12 minutes ago', mark: 'smp' },
  { id: 'smp-2', name: 'SMP', kind: 'Paper 1.21.8', look: 'desert', state: 'stopped', note: 'Last played yesterday', mark: 'smp-2' },
  { id: 'smp-backup', name: 'SMP', kind: 'Fabric 1.21.8', look: 'autumn', state: 'stopped', note: 'Never started', mark: 'smp-backup', copy: true },
  { id: 'valheim', name: 'Viking nights', kind: 'Valheim', look: 'fjord', state: 'stopped', note: 'Last played on Friday' },
  { id: 'mine', name: 'Deep dig', kind: 'Terraria', look: 'cave', state: 'stopped', note: 'Last played on 14 December' },
];
const isl = (s, size = 'big') => island({ id: s.id, look: s.look, state: s.state, size, ground: tok(size === 'big' && s.state === 'running' ? '--surface' : '--bg') });
const WORD = { running: 'Online', stopped: 'Offline', crashed: 'Crashed' };
const face = n => { let h = 0; for (const c of n) h = (h * 31 + c.charCodeAt(0)) % 360; return `<span class="face" title="${n}" style="background:hsl(${h} 38% var(--av-bg));color:hsl(${h} 70% var(--av-fg))">${n[0]}</span>`; };
const state = s => `<span class="state ${s.state}"><i class="dot ${s.state}"></i>${WORD[s.state]}</span>`;

const rail = on => `<nav class="rail" aria-label="Servers"><button class="${on ? '' : 'on'}" title="Home" data-go="home">${ic('home', 22)}</button><hr>
  ${S.map(s => `<button class="${s.id === on ? 'on' : ''}" title="${s.name}" data-go="overview">${isl(s, 'small')}<i class="dot ${s.state}"></i></button>`).join('')}
  <button title="New server">${ic('plus', 20)}</button><button class="last" title="Search">${ic('search', 20)}</button><button title="Helper">${ic('sparkle', 20)}</button></nav>`;
const nav = (list, on) => `<div class="nav">${list.map(x => x ? `<button class="${x[1] === on ? 'on' : ''}">${ic(x[0], 17)}${x[1]}${x[2] ? `<span class="count">${x[2]}</span>` : ''}</button>` : '<hr>').join('')}</div>`;
const sideHome = `<aside class="side"><div class="name">HostPilot</div><button class="btn" style="justify-content:flex-start;color:var(--muted);font-weight:400">${ic('search')} Search or jump…</button>
  ${nav([['home', 'Home'], ['phone', 'Phone and helpers'], ['bot', 'Bot player'], ['toolbox', 'Setup & extras', 2], ['palette', 'Appearance'], ['info', 'About & updates'], 0, ['plus', 'New server'], ['download', 'Move a server in'], ['community', "Get a friend's world"]], 'Home')}</aside>`;
const sideServer = on => `<aside class="side"><div class="name">${isl(S[0], 'small')}<span>Survival<small>Paper 1.21.8</small></span></div>
  <div class="row" style="justify-content:space-between">${state(S[0])}<small>3 of 20 playing</small></div>
  <div class="row"><button class="btn grow">${ic('restart')} Restart</button><button class="btn stop grow">${ic('stop')} Stop</button></div>
  <button class="btn main-btn">${ic('user')} Invite a friend</button>
  ${nav([['overview', 'Overview'], ['console', 'Console'], ['chat', 'Chat', 4], ['players', 'Players'], ['link', 'Friends'], 0, ['world', 'World'], ['backup', 'Backups'], ['files', 'Files'], 0, ['mods', 'Plugins'], ['code', 'Scripts'], 0, ['community', 'Community'], ['settings', 'Settings']], on)}</aside>`;

const upCard = s => `<article class="up">${isl(s)}<div><h2>${s.name} ${state(s)}</h2><small>${s.kind}</small>
  <dl><dt>Playing</dt><dt>Memory</dt><dd>${s.players.length} of ${s.max}<span class="faces">${s.players.map(face).join('')}</span></dd><dd>${s.mem} of ${s.cap} GB<span class="meter" style="margin-top:11px"><i style="width:${s.mem / s.cap * 100}%"></i></span></dd></dl>
  <div class="row"><button class="btn" data-go="overview">Open</button><button class="btn stop">${ic('stop')} Stop</button><span class="grow"></span><button class="btn quiet" title="Invite a friend">${ic('user')}</button><button class="btn quiet" title="Console">${ic('console')}</button><button class="btn quiet" title="Chat">${ic('chat')}</button></div></div></article>`;
const marks = s => (s.copy ? '<span class="mark copy">Backup copy</span> ' : '') + (s.mark ? `<span class="mark">${s.mark}</span>` : '');
const downCard = s => `<article class="down ${s.state}">${isl(s)}<div><h3>${s.name} ${marks(s)}</h3><small>${s.kind}</small></div>
  <div><small ${s.state === 'crashed' ? 'style="color:var(--danger);font-weight:600"' : ''}>${s.note}</small><div class="row"><button class="btn">${ic('play')} Start</button>${s.state === 'crashed' ? '<button class="btn quiet">See why</button>' : ''}</div></div></article>`;
const toggle = v => `<span class="seg" role="group" aria-label="How to show them"><button aria-pressed="${v === 'cards'}" data-go="home">${ic('mods', 15)} Islands</button><button aria-pressed="${v === 'list'}" data-go="list">${ic('menu', 15)} List</button></span>`;

function home(v) {
  const on = S.filter(s => s.state === 'running'), off = S.filter(s => s.state !== 'running');
  return `${rail('')}${sideHome}<main class="main"><div class="page">
    <header class="head"><div class="grow"><h1>Good morning</h1><p class="sub">Two servers are online, with 4 people playing.</p></div>
      <button class="btn">${ic('download')} Move a server in</button><button class="btn main-btn">${ic('plus')} New server</button></header>
    <div class="need">${ic('alert', 18)}<span class="grow"><b>SMP</b> stopped by itself 12 minutes ago. A mod is missing something it needs.</span><button class="btn">See what happened</button></div>
    ${v === 'cards' ? `<section><div class="title"><h2>Running</h2><small>2 of 7</small><span class="grow"></span>${toggle(v)}</div><div class="live">${on.map(upCard).join('')}</div></section>
    <section><div class="title"><h2>Not running</h2></div><div class="off">${off.map(downCard).join('')}</div></section>`
    : `<section><div class="title"><h2>Your servers</h2><small>7</small><span class="grow"></span>${toggle(v)}</div>
      <table class="list"><thead><tr><th colspan="2">Server</th><th>State</th><th class="hide">Playing</th><th class="hide">Memory</th><th></th></tr></thead><tbody>
      ${S.map(s => `<tr><td style="width:56px">${isl(s, 'small')}</td><td><b>${s.name}</b> ${marks(s)}<br><small>${s.kind}</small></td><td>${state(s)}</td><td class="hide">${s.players ? `${s.players.length} of ${s.max}` : ''}</td>
        <td class="hide">${s.mem ? `${s.mem} of ${s.cap} GB` : `<small>${s.note}</small>`}</td><td>${s.mem ? `<button class="btn stop">${ic('stop')} Stop</button>` : `<button class="btn">${ic('play')} Start</button>`}</td></tr>`).join('')}</tbody></table></section>`}
    <p class="sub row" style="gap:12px">${ic('memory')} This computer has 10.8 of 16 GB of memory free. <span class="meter" style="width:160px"><i style="width:33%"></i></span></p>
  </div></main>`;
}

const line = (pts, h, fill, col) => { const n = pts.length - 1, d = pts.map((v, i) => `${(i / n * 100).toFixed(2)} ${(h - 2 - v * (h - 4)).toFixed(2)}`); return `<svg viewBox="0 0 100 ${h}" preserveAspectRatio="none" aria-hidden="true">${fill ? `<path d="M0 ${h}L${d.join('L')}L100 ${h}z" fill="${col}" opacity=".14"/>` : ''}<path d="M${d.join('L')}" fill="none" stroke="${col}" stroke-width="2" vector-effect="non-scaling-stroke" stroke-linejoin="round"/></svg>`; };
const wave = (n, f) => Array.from({ length: n }, (_, i) => Math.max(0, Math.min(1, f(i))));
const overview = () => `${rail('survival')}${sideServer('Overview')}<main class="main"><div class="page">
  <header class="head calm"><i class="dot running"></i><div class="grow"><h1>Running smoothly</h1><p class="sub">The world runs at full speed. On for 3 hours, last backup 40 minutes ago.</p></div>
    <button class="btn">${ic('copy')} <span class="addr">survival.playit.gg</span></button></header>
  <section class="panel strip">
    <div><span class="lab">Playing <em>Most today 5</em></span><b>3 <small>of 20</small></b>${line(wave(40, i => [0, .2, .2, .4, .4, .6, 1, 1, .8, .6][Math.floor(i / 4)]), 40, 1, 'var(--info)')}</div>
    <div><span class="lab">Speed <em>Smooth</em></span><b>20 <small>of 20 a second</small></b>${line(wave(40, i => i === 17 ? .75 : .97), 40, 1, 'var(--good)')}</div>
    <div><span class="lab">Memory</span><b>1.1 <small>of 2 GB</small></b>${line(wave(40, i => .3 + .25 * i / 40 + .06 * Math.sin(i)), 40, 1, 'var(--violet)')}</div>
    <div><span class="lab">Processor</span><b>6 <small>% of this PC</small></b>${line(wave(40, i => .22 + .14 * Math.sin(i * 1.7) + .1 * Math.sin(i * .6)), 40, 1, 'var(--warn)')}</div></section>
  <div class="two"><div class="stack">
    <section><div class="title"><h2>Online now</h2></div><ul class="rows">${[['Mia_Builds', 'Overworld', '20', 'here for 2 hours'], ['RedstoneRob', 'The Nether', '14', 'here for 50 minutes'], ['Tom', 'Overworld', '20', 'here for 5 minutes']].map(p => `<li>${face(p[0])}<span><b>${p[0]}</b><br><small>${p[1]}, ${p[3]}</small></span><span class="grow"></span><span class="hearts">${p[2]} of 20 health</span><button class="btn" data-go="give">Give items</button></li>`).join('')}</ul></section>
    <section><div class="title"><h2>What happened</h2></div><ul class="rows">${[['enter', 'Tom joined', '5 min ago'], ['skull', 'RedstoneRob was slain by a Blaze', '22 min ago'], ['backup', 'Backup made, 214 MB', '40 min ago'], ['chat', 'Mia_Builds: who wants to raid the fortress?', '48 min ago']].map(x => `<li>${ic(x[0], 17)}<span>${x[1]}</span><time>${x[2]}</time></li>`).join('')}</ul>
      <div class="say"><input class="field" placeholder="Say something to everyone online…" aria-label="Say something"><button class="btn">${ic('send')} Send</button></div></section></div>
    <div class="stack"><section><div class="title"><h2>Do something</h2></div><div class="acts">${[['backup', 'Back up now', ''], ['clock', 'Bring back a backup', '12 kept'], ['mods', 'Add plugins', '9 installed'], ['world', 'Play another world', '2 worlds'], ['settings', 'Change the settings', '']].map(a => `<button>${ic(a[0], 18)}${a[1]}<small>${a[2]}</small></button>`).join('')}</div></section>
      <section><div class="title"><h2>Performance check</h2></div><p style="color:var(--text-2)">Nothing heavy found. View distance, memory and plugins all look right for a friends' server.</p></section></div></div>
  <section><div class="title"><h2>Over time</h2><span class="grow"></span><span class="seg">${['Hour', 'Day', 'Week', 'Month'].map((d, i) => `<button aria-pressed="${i === 1}">${d}</button>`).join('')}</span></div>
    <div class="panel chart"><div class="row" style="gap:20px;margin-bottom:8px"><small class="row"><i class="dot" style="background:var(--info)"></i>Players, most 5</small><small class="row"><i class="dot" style="background:var(--good)"></i>Speed, never slow for a whole minute</small></div>
      <div style="position:relative">${line(wave(96, i => .16 * Math.max(0, Math.round(3.4 * Math.sin((i - 20) / 14) + 1.6))), 170, 1, 'var(--info)')}<div style="position:absolute;inset:0">${line(wave(96, i => i === 61 ? .88 : .965), 170, 0, 'var(--good)')}</div></div>
      <div class="row" style="justify-content:space-between;margin-top:6px">${['12 PM', '4 PM', '8 PM', 'Midnight', '4 AM', '8 AM', 'Now'].map(t => `<small>${t}</small>`).join('')}</div></div></section>
</div></main>`;

/* Stand-ins drawn for this mock-up. In HostPilot these are the pictures from your own game and mods. */
const COL = { a: '#8f8a94', b: '#7b5a41', c: '#79b86a', d: '#c98a4b', e: '#5cc3d6', f: '#d2694c', g: '#e9cb8b', h: '#6d5cae', i: '#eaf1f6', j: '#f0a3bf', k: '#4f9a5c', l: '#ffd36e', m: '#3f4a5c', n: '#a8415a' };
const cube = (c, form = 'full', top) => { const b = [], n = 4; for (let x = 0; x < n; x++) for (let y = 0; y < n; y++) for (let z = 0; z < n; z++) { const on = form === 'full' || form === 'slab' && z < 2 || form === 'stairs' && (z < 2 || x < 2) || form === 'pillar' && x > 0 && x < 3 && y > 0 && y < 3 || form === 'lamp' && (z === 3 ? x > 0 && x < 3 && y > 0 && y < 3 : true) || form === 'chest' && z < 3; if (on) b.push({ x: x - 2, y: y - 2, z: z - 2, c: top && z >= (form === 'chest' ? 2 : 3) ? 't' : 'm' }); }
  return `<svg viewBox="-4.6 -4.6 9.2 9.2" aria-hidden="true"><g stroke-width=".05">${shapes(b, { m: COL[c], t: COL[top || c] }, 'running', [0, 0, 0], c + form).map(([f, d]) => `<path fill="${f}" stroke="${f}" d="${d}"/>`).join('')}</g></svg>`; };
const ART = {
  sword: ['.......ee', '......eie', '.....eie.', '.m..eie..', '.mmeie...', '..mme....', '..bmm....', '.b..mm...', 'b........'], pick: ['..aaaa...', '.a...maa.', '......baa', '.....b.ma', '....b...a', '...b....a', '..b.....a', '.b.......', 'b........'],
  apple: ['....b....', '....bkk..', '.ffffff..', 'ffffffff.', 'fifffffff', 'ffffffff.', 'ffffffff.', '.ffffff..', '..ff.ff..'], potion: ['...bbb...', '...iii...', '...i.i...', '..ii.ii..', '.ihhhhhi.', '.ihhhhhi.', '.ihjhhhi.', '.ihhhhhi.', '..iiiii..'],
  gem: ['.........', '..eeeee..', '.eiieeee.', 'eieeeeeee', '.eieeeee.', '..eeeee..', '...eee...', '....e....', '.........'], bow: ['..bbbb...', '.b...ib..', 'b...i.b..', '...i..b..', '..i...b..', '.i....b..', 'i....b...', 'bb..b....', '..bb.....'],
  book: ['.........', '.nnnnnnn.', '.nlllnnn.', '.nnnnnnn.', '.nnlnnnn.', '.nnnnnnn.', '.iiiiiin.', '.nnnnnnn.', '.........'], helm: ['.........', '..aaaaa..', '.aaaaaaa.', 'aaaiaaaaa', 'aaaaaaaaa', 'aam...maa', 'aa.....aa', 'aa.....aa', '.........'],
};
const flat = n => `<svg viewBox="0 0 9 9" shape-rendering="crispEdges" aria-hidden="true">${ART[n].flatMap((r, y) => [...r].map((c, x) => c === '.' ? '' : `<path fill="${COL[c]}" d="M${x} ${y}h1v1h-1z"/>`)).join('')}</svg>`;
const ITEMS = [['Diamond sword', flat('sword')], ['Oak planks', cube('d')], ['Golden apple', flat('apple')], ['Lantern', cube('m', 'lamp', 'l')], ['Iron pickaxe', flat('pick')], ['Storage crate', cube('b', 'chest', 'd'), 'Cobble Extras'], ['Grass block', cube('b', 'full', 'c')], ['Potion of speed', flat('potion')], ['Diamond', flat('gem')], ['Stone stairs', cube('a', 'stairs')], ['Brick slab', cube('f', 'slab')], ['Bow', flat('bow')], ['Cherry planks', cube('j')], ['Iron helmet', flat('helm')], ['Ice', cube('e')], ['Enchanted book', flat('book')], ['Marble pillar', cube('i', 'pillar'), 'Cobble Extras'], ['Sandstone', cube('g')], ['Amethyst stairs', cube('h', 'stairs'), 'Cobble Extras'], ['Moss block', cube('k')], ['Snow slab', cube('i', 'slab')], ['Crimson chest', cube('n', 'chest', 'f'), 'Cobble Extras'], ['Gold block', cube('l')], ['Stone', cube('a')], ['Dark oak stairs', cube('b', 'stairs')], ['Sea lamp', cube('e', 'lamp', 'i')], ['Pink slab', cube('j', 'slab')], ['Slate', cube('m')], ['Clay', cube('a', 'slab')], ['Copper pillar', cube('f', 'pillar')]];
const picked = new Map([[0, 1], [2, 16], [5, 8]]);
let given = false;
const giveBox = () => `<div class="veil"><section class="give" role="dialog" aria-label="Give items"><header><h2>Give items</h2><span class="grow"></span><button class="btn quiet" title="Close" data-go="overview">${ic('x', 18)}</button></header>
  <div class="pickside"><div class="finds"><input class="field" placeholder="Search by name, id or mod" aria-label="Search items"><select class="field" aria-label="Kind"><option>Every kind</option><option>Blocks</option><option>Tools</option><option>Combat</option></select><select class="field" aria-label="Mod"><option>Every mod</option><option>Minecraft</option><option>Cobble Extras</option></select></div>
    <div class="tabs"><button aria-pressed="true">All 2,039</button><button>Recent</button><button>Favourites</button></div>
    <div class="items">${ITEMS.map((x, i) => `<button class="item ${picked.has(i) ? 'on' : ''}" data-pick="${i}" title="${x[2] || 'Minecraft'}">${x[1]}<span>${x[0]}</span>${picked.has(i) ? `<i class="tick">${ic('check', 12)}</i>` : ''}</button>`).join('')}</div></div>
  <div class="cart"><div class="scroll">${picked.size ? [...picked].map(([i, n]) => { const x = ITEMS[i], one = /sword|pickaxe|Bow|helmet|Potion|book/.test(x[0]); return `<div class="line">${x[1]}<span><b>${x[0]}</b><br><small>${x[2] || 'Minecraft'}</small></span><button class="btn quiet" title="Remove" data-pick="${i}">${ic('x', 15)}</button>
      <div class="wide">${one ? `<input class="chip num" value="1" aria-label="Amount"><button class="chip">${ic('plus', 12)} Enchantment</button><button class="chip">Name</button>` : [1, 16, 32, 64].map(a => `<button class="chip" aria-pressed="${a === n}" data-amount="${i},${a}">${a}</button>`).join('') + `<input class="chip num" value="${n}" aria-label="Amount">`}</div></div>`; }).join('') : `<p class="sub">Pick one or more items. They line up here.</p>`}</div>
    <footer><label><small>Who gets it</small><select class="field"><option>Mia_Builds</option><option>RedstoneRob</option><option>Tom</option><option>Everyone online (3)</option></select></label>
      ${given ? `<span class="done">${ic('check', 18)} Gave ${picked.size} different items to Mia_Builds.</span>` : ''}
      <button class="btn main-btn" ${picked.size ? '' : 'disabled'} data-give>${picked.size > 1 ? `Give ${picked.size} items` : 'Give'}</button></footer></div></section></div>`;

const other = () => `${rail('')}${sideHome}<main class="main"><div class="page">
  <section class="empty">${island({ id: 'first', look: 'meadow', ground: tok('--bg') })}<h1>Host your first server</h1><p class="sub">It runs on this computer, it's free, and friends can be playing in a few minutes.</p>
    <div class="ways">${[['plus', 'New server', 'Minecraft with or without mods, Valheim, Terraria, Rust and more.'], ['download', 'Move a server in', 'From Aternos, Realms, another host or a folder.'], ['community', "Get a friend's world", 'With the code or invite they sent you.']].map(w => `<button class="way">${ic(w[0], 20)}<b>${w[1]}</b><small>${w[2]}</small></button>`).join('')}</div></section>
  <section class="states"><div><div class="title"><h3>Loading</h3></div><div class="down" style="border-color:var(--line)"><span class="bone" style="height:76px;border-radius:12px;margin:4px;grid-row:span 2"></span><span class="bone" style="width:60%"></span><span class="bone" style="width:40%"></span></div></div>
    <div><div class="title"><h3>Something went wrong</h3></div><div class="need">${ic('alert', 18)}<span class="grow">HostPilot couldn't read this folder.</span><button class="btn">Try again</button></div></div>
    <div><div class="title"><h3>Buttons</h3></div><div class="row" style="flex-wrap:wrap"><button class="btn main-btn">Main</button><button class="btn">Normal</button><button class="btn is-hover">Hover</button><button class="btn is-focus">Focus</button><button class="btn" disabled>Not now</button></div></div></section>
</div></main>`;

const VIEWS = { home: () => home('cards'), list: () => home('list'), overview, give: () => overview() + giveBox(), states: other };
const go = (v, keep) => {
  const at = keep && $('.items')?.scrollTop; $('.app').innerHTML = (VIEWS[v] || VIEWS.home)(); $('.app').dataset.view = v;
  if (at) $('.items').scrollTop = at;
  document.querySelectorAll('.show button').forEach(b => b.setAttribute('aria-pressed', b.dataset.go === v));
};
document.addEventListener('click', e => {
  const b = e.target.closest('button'); if (!b) return;
  if (b.dataset.go) { given = false; go(b.dataset.go); }
  else if (b.dataset.pick) { const i = +b.dataset.pick; given = false; picked.has(i) ? picked.delete(i) : picked.set(i, 1); go('give', 1); }
  else if (b.dataset.amount) { const [i, a] = b.dataset.amount.split(',').map(Number); picked.set(i, a); go('give', 1); }
  else if ('give' in b.dataset) { given = true; go('give', 1); }
});
$('#theme').addEventListener('change', e => { document.documentElement.dataset.theme = e.target.value; go($('.app').dataset.view, 1); });
window.mock = (v, theme) => { if (theme) { document.documentElement.dataset.theme = theme; $('#theme').value = theme; } go(v); };
go('home');
