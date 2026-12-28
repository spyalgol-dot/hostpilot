import { island } from './islands.js';
import { P } from './icondata.js';
const ic = (n, s = 16) => `<svg class="ic" width="${s}" height="${s}" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="1.8" stroke-linecap="round" stroke-linejoin="round">${P[n]}</svg>`;
// Chaos: a small ember with a face, on a 12 by 12 grid. o = body, h = hot, . = nothing
const BODY = ['.....h......', '....hh...h..', '...hoh..hh..', '..hooohhoh..', '.hooooooooh.', '.oooooooooo.', '.oooooooooo.', '.oooooooooo.', '.oooooooooo.', '.oooooooooo.', '..oooooooo..', '...oo..oo...'];
const FACE = { calm: { k: [[3, 6], [3, 7], [8, 6], [8, 7], [4, 9], [5, 9], [6, 9], [7, 8]], w: [] }, think: { k: [[4, 5], [4, 6], [9, 5], [9, 6], [5, 9], [6, 9]], w: [] }, glad: { k: [[2, 7], [3, 6], [4, 7], [7, 7], [8, 6], [9, 7], [4, 9], [5, 10], [6, 10], [7, 9]], w: [] }, oops: { k: [[3, 6], [3, 7], [8, 6], [8, 7], [2, 4], [9, 4], [5, 9], [6, 9], [5, 10], [6, 10]], w: [] } };
const chaos = (mood = 'calm', s = 24) => { const px = (x, y, c) => `<path fill="${c}" d="M${x} ${y}h1v1h-1z"/>`; let d = ''; BODY.forEach((r, y) => [...r].forEach((c, x) => { if (c !== '.') d += px(x, y, c === 'h' ? 'var(--accent-hi)' : 'var(--accent)'); })); for (const [x, y] of FACE[mood].k) d += px(x, y, 'var(--accent-ink)'); return `<svg class="chaos" width="${s}" height="${s}" viewBox="0 0 12 12" aria-hidden="true">${d}</svg>`; };
const HUE = { Mia: 330, Rob: 14, Tom: 205, Lina: 140 };
const av = (n, c = '') => `<i class="avatar ${c}" style="--h:${HUE[n]}">${n[0]}</i>`;
const isl = (id, look, o = {}) => `<div class="isle">${island({ id, look, ...o })}</div>`;
const rail = `<nav class="rail"><button class="rail-btn"><img src="icon.png" width="30" height="30"></button><div class="rail-line"></div><div class="rail-list">${[['survival', 'meadow', 1], ['cobble', 'blossom'], ['smp', 'snow']].map(([i, l, on]) => `<button class="rail-btn rail-server"><span class="srv-icon">${island({ id: i, look: l, size: 'small' })}</span></button>`).join('')}</div><button class="rail-btn rail-tool">${ic('search', 19)}</button><button class="rail-btn rail-tool">${chaos('calm', 24)}</button></nav>`;
const nav = on => `<aside class="side"><div class="side-top"><div class="brand">Survival</div></div><nav class="nav">${[['', [['overview', 'Overview'], ['console', 'Console'], ['chat', 'Chat'], ['book', 'Story']]], ['Friends', [['players', 'Players'], ['link', 'Friends joining']]], ['Server', [['mods', 'Plugins'], ['world', 'World'], ['backup', 'Backups'], ['settings', 'Settings']]]].map(([l, a]) => `<div class="nav-group">${l ? `<div class="nav-label">${l}</div>` : ''}${a.map(([i, t]) => `<button class="nav-item ${t === on ? 'on' : ''}">${ic(i, 17)}<span class="grow">${t}</span></button>`).join('')}</div>`).join('')}</nav></aside>`;
const shell = (on, body, over = '') => `<div class="shell"><div class="sides">${rail}${nav(on)}</div><main class="main"><div class="body">${body}</div></main></div>${over}`;

const up = (name, kind, id, look, o, playing, max, note, names) => `<article class="home-server home-up running">${isl(id, look, o)}<div class="home-body"><h3><button class="home-open">${name}</button> <span class="hp-text ${note[1]}">${note[0]}</span></h3><small>${kind}</small><dl class="up-facts"><div><dt>Playing</dt><dd>${playing} <small>of ${max}</small></dd><span class="faces">${names.map(n => av(n)).join('')}</span></div></dl><div class="home-actions"><button class="btn">Open</button><button class="btn">Stop</button></div></div></article>`;
const card = (h, icon, b, extra = '') => `<section class="card"><div class="card-top"><h3>${ic(icon, 18)} ${h}</h3>${extra}</div>${b}</section>`;
const faces = n => `<span class="faces">${n.map(x => av(x)).join('')}</span>`;

// 1. The page a friend opens: no app, no hosting.
const friend = `<div class="fp"><div class="fp-in">
<header class="fp-head"><div class="cover"><div><p>Mia, this is your server with friends</p><h1>Survival</h1><p class="fp-now"><b class="hp-text good">Online</b> Rob and Tom are playing now</p><div class="row tight"><button class="btn primary">${ic('copy', 15)} Copy the address</button><button class="btn">${ic('info', 15)} How to join</button></div></div>${isl('survival', 'meadow')}</div></header>
<div class="fp-cols"><div>
<section class="card night"><div class="night-when"><b>Fri</b><span>20:00</span></div><div class="grow"><h3>Game night</h3><p class="sub">In 4 days. Rob and Tom are coming, Lina hasn't said yet.</p><div class="row tight"><button class="btn primary">${ic('check', 15)} I'm coming</button><button class="btn">Not this time</button></div></div></section>
<section class="card"><div class="card-top"><h3>${ic('book', 18)} Last time on Survival</h3><button class="linkish">All 12 chapters</button></div><div class="fp-story"><small>Sunday 27 December</small><h2>The night of the dragon</h2><p><b>Mia</b> opened the world at 18:40, and <b>Rob</b> and <b>Tom</b> were there within ten minutes. By midnight the End was free.</p></div></section>
</div><div>
<section class="card"><h3>${ic('user', 18)} You</h3><dl class="fp-you"><div><dt>Played</dt><dd>41 hours</dd></div><div><dt>Advancements</dt><dd>38</dd></div><div><dt>Deaths</dt><dd>9</dd></div></dl></section>
<section class="card"><h3>${ic('star', 18)} This week</h3><ol class="fp-board">${[['Rob', '9 h 20 min'], ['Mia', '7 h 5 min'], ['Tom', '6 h 40 min'], ['Lina', '1 h 10 min']].map(([n, t]) => `<li class="${n === 'Mia' ? 'me' : ''}">${av(n, 'small')}<span class="grow">${n}</span><span class="num">${t}</span></li>`).join('')}</ol></section>
</div></div></div></div>`;

// 2. Game night: a strip on Home, and the window behind its button.
const strip = `<section class="card night"><div class="night-when"><b>Fri</b><span>20:00</span></div><div class="grow"><h3>Game night on Survival</h3><p class="sub">3 friends are coming. HostPilot makes a backup and starts the server at 19:50.</p></div>${faces(['Mia', 'Rob', 'Tom'])}<button class="btn">Change</button><button class="btn primary">${ic('play', 14)} Start it now</button></section>`;
const homeBody = `<header class="page-head"><div class="grow"><h1>Good evening</h1><p>Two servers are online, with 4 people playing.</p></div><div class="page-actions"><button class="btn">${ic('moon', 15)} Game night</button><button class="btn primary">${ic('plus', 15)} New server</button></div></header>`;
const homeCards = `<div class="title"><h2>Running</h2></div><div class="live">${up('Survival', 'Paper 1.21.8', 'survival', 'meadow', {}, 3, 20, ['', 'good'], ['Mia', 'Rob', 'Tom'])}${up('Cobble Club', 'NeoForge 1.21.1, 84 mods', 'cobble', 'blossom', {}, 1, 10, ['', 'good'], ['Lina'])}</div>`;
const night = shell('', homeBody + strip + homeCards, `<div class="backdrop"><div class="modal"><h2>Plan a game night</h2>
<label class="field"><span>What are you playing?</span></label><div class="picks">${[['Survival', 'survival', 'meadow', 1], ['Cobble Club', 'cobble', 'blossom'], ['Valheim', 'smp', 'snow']].map(([n, i, l, on]) => `<button class="${on ? 'on' : ''}">${isl(i, l)}<b>${n}</b></button>`).join('')}</div>
<label class="field"><span>When?</span></label><div class="row"><div class="seg flat"><button>Tonight</button><button class="on">Friday</button><button>Saturday</button><button>Every Friday</button></div><input type="text" value="20:00" style="width:90px"></div>
<ol class="ready">${[['19:45', 'Make a backup'], ['19:50', 'Start Survival, and keep it from falling asleep'], ['20:00', 'Tell everyone it has started, in the game and on Discord']].map(([t, x]) => `<li><span class="num">${t}</span><span>${x}</span></li>`).join('')}</ol>
<p class="sub">Friends can say whether they're coming, on their own page.</p>
<div class="foot"><button class="btn ghost">Cancel</button><button class="btn primary">Plan it</button></div></div></div>`);

// 3. Seasons: old worlds stay, a new one starts.
const season = shell('World', `<header class="page-head"><div class="grow"><h1>World</h1><p>Survival, 1.2 GB</p></div></header>
<section class="card"><div class="card-top"><h3>${ic('book', 18)} Seasons</h3><button class="btn primary">${ic('plus', 14)} Start a new season</button></div>
<ol class="seasons">${[['3', 'The long winter', 'Since 3 December. 12 chapters so far, 4 friends.', 'meadow', 1], ['2', 'Skyblock summer', 'June to September. 31 chapters, 6 friends. Rob played the most.', 'blossom'], ['1', 'Where it all began', 'March to May. 22 chapters, 3 friends. Mia freed the End.', 'snow']].map(([n, t, x, l, on]) => `<li class="${on ? 'on' : ''}">${isl('s' + n, l)}<div class="grow"><small>Season ${n}</small><h3>${t}</h3><p class="sub">${x}</p></div>${on ? '<span class="badge ok">Now</span>' : `<button class="btn">Visit the world</button><button class="btn ghost">Read the story</button>`}</li>`).join('')}</ol></section>`,
`<div class="backdrop"><div class="modal"><h2>Start season 4?</h2><p class="sub">Everyone starts fresh in a new world. Season 3 is backed up first and stays here, with its story.</p>
<label class="field"><span>A name for season 4</span><input type="text" value="Back to the islands"></label>
<label class="field"><span>Seed, if you have one</span><input type="text" placeholder="Leave empty for a surprise"></label>
<div class="keeps"><div><b>Comes along</b><span>Settings and add-ons</span><span>Who may join</span><span>Titles and trophies</span></div><div><b>Starts fresh</b><span>The world</span><span>Items and homes</span><span>The boards</span></div></div>
<div class="foot"><button class="btn ghost">Not yet</button><button class="btn primary">Back up and start season 4</button></div></div></div>`);

// 4. The welcome tour: Chaos shows the way, four stops, at any time to the end.
const tour = shell('', homeBody + homeCards, `<div class="spot"></div><div class="tour" role="dialog"><div class="tour-face">${chaos('glad', 44)}</div><div><h2>Hi, I'm Chaos. This is home.</h2><p>Every server you make gets its own island. Press Start on one and your friends can join.</p><div class="row tight"><span class="dots"><i class="on"></i><i></i><i></i><i></i></span><span class="grow"></span><button class="btn ghost">Skip</button><button class="btn primary">Next: invite a friend</button></div></div></div>`);

const VIEWS = { friend, night, season, tour };
window.mock = (v, t) => { document.documentElement.dataset.theme = t; document.getElementById('app').innerHTML = VIEWS[v]; };
window.mock((location.hash || '#friend').slice(1), 'ember');
