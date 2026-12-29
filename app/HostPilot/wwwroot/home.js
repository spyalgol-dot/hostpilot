import { html, useState, useEffect } from './words.js';
import { api } from './api.js';
import { Icon } from './icons.js';
import { memo } from './ui.js';
import { Island, SrvIcon, SrvMarks, StateText, health, hue, isMc, isUp, kindName, fmtGb } from './lib.js';
import { every } from './live.js';
import { Power, act } from './shell.js';
import { NightStrip } from './night.js';

const plural = (n, one, many = `${one}s`) => `${n} ${n === 1 ? one : many}`;

/** What the person has to look at, across all servers, most pressing first: [{server, icon, bad, text, go, label}]. */
function todo(servers) {
  const out = [];
  for (const s of servers) {
    if (s.state === 'crashed') out.push({ s, icon: 'alert', bad: true, text: s.error || 'It stopped unexpectedly.', tab: 'overview', label: 'See what happened' });
    for (const a of s.asks || []) out.push({ s, icon: 'user', text: `${a.name} would like to join.`, tab: 'friends', label: 'Answer' });
    if (s.sending?.state === 'asking') out.push({ s, icon: 'link', text: s.sending.turns ? `${s.sending.who || 'A friend'} wants to host this world next.` : `${s.sending.who || 'A friend'} wants to get this world.`, tab: 'world', label: 'Answer' });
    if (s.shared && !s.shared.busy && (s.shared.conflict || s.shared.problem)) out.push({ s, icon: 'community', text: s.shared.problem || 'The shared world was played in two places.', tab: 'world', label: 'Sort it out' });
    if (s.needs) out.push({ s, icon: 'download', text: s.needs.why, tab: 'overview', label: 'Have a look' });
  }
  return out.sort((a, b) => !!b.bad - !!a.bad);
}

/** What to know about a server that's off. */
const Note = ({ s }) => s.state === 'crashed' ? 'Stopped unexpectedly' : s.turn?.mine === false ? `It's ${s.turn.friend}'s turn to host it` : s.state === 'sleeping' ? 'Starts by itself when a friend joins' : s.takesRam === false ? 'Not running' : `Uses up to ${fmtGb(s.ramLimitMb)} when it runs`;

/** Who is on, as small faces; the names are in the tooltip and read out. */
const Faces = ({ names }) => names.length > 0 && html`<span class="faces" role="img" aria-label=${names.join(', ')} title=${names.join(', ')} translate="no">
  ${names.slice(0, 5).map(n => html`<i class="avatar" key=${n} style=${`--h:${hue(n)}`}>${n[0]?.toUpperCase()}</i>`)}${names.length > 5 && html`<small>+${names.length - 5}</small>`}</span>`;

const share = s => s.ramLimitMb > 0 ? Math.min(100, Math.round(s.ramMb / s.ramLimitMb * 100)) : null;
const memoryOf = s => s.ramLimitMb > 0 ? html`${fmtGb(s.ramMb)} <small>of ${fmtGb(s.ramLimitMb)}</small>` : fmtGb(s.ramMb);
const Meter = ({ used, label }) => html`<span class="meter" role="img" aria-label=${label || `${used}% in use`}><i class=${used > 95 ? 'bad' : used > 85 ? 'warn' : ''} style=${`width:${used}%`}></i></span>`;

/** The small ways into a server: a friend's invite, the console and the chat. */
const Ways = ({ s, unread, onOpen, onInvite }) => html`<button class="btn ghost" title="Invite a friend" aria-label=${`Invite a friend to ${s.name}`} onClick=${() => onInvite(s.id)}><${Icon} name="user" size=${16} /></button>
  <button class="btn ghost" title="Console" aria-label=${`Console of ${s.name}`} onClick=${() => onOpen(s.id, 'console')}><${Icon} name="console" size=${16} /></button>
  ${isMc(s) && html`<button class="btn ghost" title="Chat" aria-label=${`Chat of ${s.name}`} onClick=${() => onOpen(s.id, 'chat')}><${Icon} name="chat" size=${16} />${unread > 0 && html`<span class="nav-badge">${unread > 99 ? '99+' : unread}</span>`}</button>`}`;

/** A server that's on: its island floats out of the card, with who's playing and how much memory it takes. */
const UpCard = memo(function UpCard({ s, perf, unread, onOpen, onInvite }) {
  const h = s.state === 'running' && isMc(s) && health(perf || s.perf), used = share(s);
  return html`<article class=${`home-server home-up ${s.state}`}>
    <${Island} server=${s} />
    <div class="home-body">
      <h3><button class="home-open" aria-label=${`Open ${s.name}`} onClick=${() => onOpen(s.id)} translate="no">${s.name}</button> <${StateText} s=${s} />
        ${h && h.level !== 'good' && html`<span class=${`hp-text ${h.level}`}>${h.label}</span>`}</h3>
      <small>${kindName(s)}</small><${SrvMarks} s=${s} />
      <dl class="up-facts">
        ${isMc(s) && html`<div><dt>Playing</dt><dd>${s.players.length} <small>of ${s.maxPlayers}</small></dd><${Faces} names=${s.players} /></div>`}
        <div><dt>Memory</dt><dd>${memoryOf(s)}</dd>${used != null && html`<${Meter} used=${used} />`}<small class="up-cpu">Processor ${s.cpu}%</small></div>
      </dl>
      <div class="home-actions"><button class="btn" onClick=${() => onOpen(s.id)}>Open</button><${Power} server=${s} calm short /><span class="spacer"></span>
        <span class="ways">${isUp(s) && html`<button class="btn ghost" title="Restart" aria-label=${`Restart ${s.name}`} onClick=${() => act(s, 'restart')}><${Icon} name="restart" size=${16} /></button>`}<${Ways} s=${s} unread=${unread} onOpen=${onOpen} onInvite=${onInvite} /></span></div>
    </div>
  </article>`;
});

/** A server that's off: smaller, its island dim, with the button that starts it. */
const DownCard = memo(function DownCard({ s, onOpen, onInvite }) {
  return html`<article class=${`home-server home-down ${s.state}`}>
    <${Island} server=${s} />
    <div class="home-body off">
      <h3><button class="home-open" aria-label=${`Open ${s.name}`} onClick=${() => onOpen(s.id)} translate="no">${s.name}</button></h3>
      <small>${kindName(s)}</small><${SrvMarks} s=${s} />
      <small class="down-note"><${Note} s=${s} /></small>
      <div class="home-actions"><${Power} server=${s} calm />
        ${s.state === 'crashed' ? html`<button class="btn ghost" onClick=${() => onOpen(s.id, 'overview')}>See why</button>`
          : html`<span class="ways"><${Ways} s=${s} unread=${0} onOpen=${onOpen} onInvite=${onInvite} /></span>`}</div>
    </div>
  </article>`;
});

/** Every server as one row, for when there are many. */
const Row = memo(function Row({ s, unread, onOpen, onInvite }) {
  const up = isUp(s);
  return html`<tr class=${s.state}>
    <td class="list-icon"><${SrvIcon} server=${s} /></td>
    <td class="list-name"><button class="home-open" aria-label=${`Open ${s.name}`} onClick=${() => onOpen(s.id)} translate="no">${s.name}</button><small>${kindName(s)}</small><${SrvMarks} s=${s} /></td>
    <td><${StateText} s=${s} /></td>
    <td class="list-more">${up && isMc(s) ? html`${s.players.length} <small>of ${s.maxPlayers}</small>` : ''}</td>
    <td class="list-more">${up ? memoryOf(s) : s.state === 'crashed' || s.takesRam === false ? '' : html`<small><${Note} s=${s} /></small>`}</td>
    <td class="list-act"><span class="ways"><${Ways} s=${s} unread=${unread} onOpen=${onOpen} onInvite=${onInvite} /></span><${Power} server=${s} calm short /></td></tr>`;
});

/** Memory of the whole PC, looked up while Home is open. */
function PcMemory({ first }) {
  const [pc, setPc] = useState(first);
  useEffect(() => {
    const load = () => api('GET', '/system').then(setPc).catch(() => {});
    load();
    return every(15000, load);
  }, []);
  if (!pc) return null;
  const used = Math.min(100, Math.round((1 - pc.freeMb / pc.totalMb) * 100));
  return html`<p class="pc-memory"><${Icon} name="memory" size=${16} /><span>This computer has ${fmtGb(pc.freeMb)} of ${fmtGb(pc.totalMb)} of memory free.</span><${Meter} used=${used} /></p>`;
}

/** Islands or a list: the choice is kept on this computer. */
const KEY = 'hostpilot-home';
const saved = () => { try { return localStorage.getItem(KEY) === 'list' ? 'list' : 'islands'; } catch { return 'islands'; } };

/** One sentence on how things are: how many servers are on, and how many people play. Other games don't say who's on. */
function now(on) {
  const n = on.length, playing = on.reduce((k, s) => k + s.players.length, 0);
  if (!n) return 'Nothing is running right now.';
  if (!playing && !on.every(isMc)) return n === 1 ? 'One server is online.' : `${n} servers are online.`;
  if (!playing) return n === 1 ? 'One server is online, and nobody is playing yet.' : `${n} servers are online, and nobody is playing yet.`;
  if (playing === 1) return n === 1 ? 'One server is online, with one person playing.' : `${n} servers are online, with one person playing.`;
  return n === 1 ? `One server is online, with ${playing} people playing.` : `${n} servers are online, with ${playing} people playing.`;
}

const hello = () => { const h = new Date().getHours(); return h < 5 ? 'Good evening' : h < 12 ? 'Good morning' : h < 18 ? 'Good afternoon' : 'Good evening'; };

/** Every server at a glance, what needs an answer, and the way in for someone new. */
export function Home({ servers, night, live, unread, system, missing, onOpen, onInvite, onDialog, onPage }) {
  if (!servers.length) return html`<${Welcome} onDialog=${onDialog} onPage=${onPage} />`;
  const [view, setView] = useState(saved);
  const show = v => { setView(v); try { localStorage.setItem(KEY, v); } catch { } };
  const up = servers.filter(s => isUp(s) || s.state === 'stopping');
  const off = servers.filter(s => !up.includes(s)).sort((a, b) => (b.state === 'crashed') - (a.state === 'crashed'));
  const need = todo(servers), tonight = night && servers.find(s => s.id === night.server);
  const toggle = html`<span class="seg" role="group" aria-label="How to show them">
    ${[['islands', 'mods', 'Islands'], ['list', 'menu', 'List']].map(([k, icon, label]) => html`<button key=${k} class=${view === k ? 'on' : ''} aria-pressed=${view === k} onClick=${() => show(k)}><${Icon} name=${icon} size=${15} /> ${label}</button>`)}</span>`;
  return html`<header class="page-head"><div class="grow"><h1>${hello()}</h1><p>${now(servers.filter(s => s.state === 'running'))}</p></div>
      <div class="page-actions"><button class="btn" onClick=${() => onDialog('night')}><${Icon} name="moon" size=${15} /> Game night</button>
        <button class="btn" onClick=${() => onDialog('import')}><${Icon} name="download" size=${15} /> Move a server in</button>
        <button class="btn primary" onClick=${() => onDialog('new')}><${Icon} name="plus" size=${15} /> New server</button></div></header>
    ${need.length > 0 && html`<ul class="todo" aria-label="Needs you">${need.map((t, i) => html`<li key=${`${t.s.id}-${i}`} class=${t.bad ? 'bad' : ''}>
      <${Icon} name=${t.icon} size=${18} /><span class="grow"><b translate="no">${t.s.name}</b>${t.s.twin && html` <span class="sub" translate="no">(${t.s.id})</span>`} ${t.text}</span>
      <button class="btn" onClick=${() => onOpen(t.s.id, t.tab)}>${t.label}</button></li>`)}</ul>`}
    ${tonight && html`<${NightStrip} night=${night} server=${tonight} faces=${html`<${Faces} names=${night.coming} />`} onChange=${() => onDialog('night')} onStart=${() => act(tonight, 'start')} onOpen=${() => onOpen(tonight.id)} />`}
    ${view === 'list' ? html`<div class="title"><h2>Your servers</h2><small>${servers.length}</small><span class="spacer"></span>${toggle}</div>
      <table class="list"><thead><tr><th colspan="2">Server</th><th>State</th><th class="list-more">Playing</th><th class="list-more">Memory</th><th></th></tr></thead>
        <tbody>${[...up, ...off].map(s => html`<${Row} key=${s.id} s=${s} unread=${unread[s.id] || 0} onOpen=${onOpen} onInvite=${onInvite} />`)}</tbody></table>`
    : html`${up.length > 0 && html`<div class="title"><h2>Running</h2><small>${up.length} of ${servers.length}</small><span class="spacer"></span>${toggle}</div>
      <div class="live">${up.map(s => html`<${UpCard} key=${s.id} s=${s} perf=${live[s.id]?.perf} unread=${unread[s.id] || 0} onOpen=${onOpen} onInvite=${onInvite} />`)}</div>`}
      ${off.length > 0 && html`<div class="title"><h2>${up.length ? 'Not running' : 'Your servers'}</h2>${!up.length && html`<small>${servers.length}</small><span class="spacer"></span>${toggle}`}</div>
      <div class="offs">${off.map(s => html`<${DownCard} key=${s.id} s=${s} onOpen=${onOpen} onInvite=${onInvite} />`)}</div>`}`}
    <${PcMemory} first=${system} />
    <div class="title"><h2>More to do with HostPilot</h2></div>
    <div class="home-more">
      <${More} icon="phone" title="Use it from your phone" text="Start servers and chat from the sofa. Friends can help too." onGo=${() => onPage('people')} />
      <${More} icon="community" title="Get a friend's world" text="Host the world you share when they're not around." onGo=${() => onDialog('shared')} />
      <${More} icon="toolbox" title="Setup & extras" text=${missing ? `${plural(missing, 'thing')} left to set up, all free.` : 'A free AI helper, a Discord bot and more.'} onGo=${() => onPage('setup')} />
      <${More} icon="palette" title="Make it yours" text="Eight looks, dark and light." onGo=${() => onPage('look')} />
    </div>`;
}

const More = ({ icon, title, text, onGo }) => html`<button class="more-card" onClick=${onGo}><${Icon} name=${icon} size=${18} /><span class="grow"><b>${title}</b><small>${text}</small></span></button>`;

function Welcome({ onDialog, onPage }) {
  return html`<div class="welcome">
    <${Island} look="meadow" />
    <h1>Host your first server</h1>
    <p>It runs on this computer, it's free, and friends can be playing on it in a few minutes.</p>
    <div class="welcome-ways">
      <button class="way first" onClick=${() => onDialog('new')}><${Icon} name="plus" size=${22} /><b>New server</b><span>Minecraft with or without mods, Valheim, Palworld, Terraria, Rust, or any other game.</span></button>
      <button class="way" onClick=${() => onDialog('import')}><${Icon} name="download" size=${22} /><b>Move a server in</b><span>From Aternos, Realms, another host, or a folder. World, players and settings come along.</span></button>
      <button class="way" onClick=${() => onDialog('shared')}><${Icon} name="community" size=${22} /><b>Get a friend's world</b><span>With the code or invite they sent you.</span></button>
    </div>
    <button class="linkish" onClick=${() => onPage('setup')}>See the free extras first</button>
  </div>`;
}
