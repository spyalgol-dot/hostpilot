import { html, useState, useEffect } from './words.js';
import { api } from './api.js';
import { Icon } from './icons.js';
import { memo } from './ui.js';
import { SrvIcon, SrvMarks, STATE_TEXT, isMc, isUp, kindName, fmtGb } from './lib.js';
import { health } from './overview.js';
import { Power} from './shell.js';

const plural = (n, one, many = `${one}s`) => `${n} ${n === 1 ? one : many}`;

/** What the person has to look at, across all servers, most pressing first: [{server, icon, bad, text, go, label}]. */
function todo(servers) {
  const out = [];
  for (const s of servers) {
    if (s.state === 'crashed') out.push({ s, icon: 'alert', bad: true, text: s.error || 'It stopped unexpectedly.', tab: 'overview', label: 'See what happened' });
    for (const a of s.asks || []) out.push({ s, icon: 'user', text: `${a.name} would like to join.`, tab: 'friends', label: 'Answer' });
    if (s.sending?.state === 'asking') out.push({ s, icon: 'link', text: `${s.sending.who || 'A friend'} wants to get this world.`, tab: 'world', label: 'Answer' });
    if (s.shared && !s.shared.busy && (s.shared.conflict || s.shared.problem)) out.push({ s, icon: 'community', text: s.shared.problem || 'The shared world was played in two places.', tab: 'world', label: 'Sort it out' });
    if (s.needs) out.push({ s, icon: 'download', text: s.needs.why, tab: 'overview', label: 'Have a look' });
  }
  return out.sort((a, b) => !!b.bad - !!a.bad);
}

const ServerCard = memo(function ServerCard({ s, perf, unread, onOpen, onInvite }) {
  const h = s.state === 'running' && isMc(s) && health(perf || s.perf);
  const up = isUp(s);
  return html`<article class=${`home-server ${s.state}`}>
    <button class="home-open" aria-label=${`Open ${s.name}`} onClick=${() => onOpen(s.id)}>
      <${SrvIcon} server=${s} big />
      <span class="grow"><b translate="no">${s.name}</b><small>${kindName(s)}</small><${SrvMarks} s=${s} /></span>
      <span class=${`status ${s.state}`}><span class="status-dot"></span>${STATE_TEXT[s.state] || s.state}</span>
    </button>
    <div class="home-facts">
      ${up ? html`${isMc(s) && html`<span title="Players online"><${Icon} name="players" size=${14} /> ${s.players.length} / ${s.maxPlayers}</span>`}
          <span title="Memory in use"><${Icon} name="memory" size=${14} /> ${fmtGb(s.ramMb)}</span><span title="Processor"><${Icon} name="cpu" size=${14} /> ${s.cpu}%</span>
          ${h && h.level !== 'good' && html`<span class=${`hp-text ${h.level}`}>${h.label}</span>`}`
        : html`<span>${s.state === 'sleeping' ? 'Starts by itself when a friend joins' : s.state === 'crashed' ? 'Stopped unexpectedly' : s.takesRam === false ? 'Not running' : `Uses up to ${fmtGb(s.ramLimitMb)} when it runs`}</span>`}
    </div>
    <div class="home-actions"><${Power} server=${s} /><span class="spacer"></span>
      <button class="btn ghost" title="Invite a friend" aria-label=${`Invite a friend to ${s.name}`} onClick=${() => onInvite(s.id)}><${Icon} name="user" size=${15} /></button>
      <button class="btn ghost" title="Console" aria-label=${`Console of ${s.name}`} onClick=${() => onOpen(s.id, 'console')}><${Icon} name="console" size=${15} /></button>
      ${isMc(s) && html`<button class="btn ghost" title="Chat" aria-label=${`Chat of ${s.name}`} onClick=${() => onOpen(s.id, 'chat')}><${Icon} name="chat" size=${15} />${unread > 0 && html`<span class="nav-badge">${unread > 99 ? '99+' : unread}</span>`}</button>`}</div>
  </article>`;
});

/** Memory of the whole PC, looked up while Home is open. */
function PcMemory({ first }) {
  const [pc, setPc] = useState(first);
  useEffect(() => {
    const load = () => document.hidden || api('GET', '/system').then(setPc).catch(() => {});
    load();
    const t = setInterval(load, 15000);
    return () => clearInterval(t);
  }, []);
  if (!pc) return null;
  const used = Math.min(100, Math.round((1 - pc.freeMb / pc.totalMb) * 100));
  return html`<div class="sum"><span class="sum-label"><${Icon} name="memory" size=${15} /> This computer's memory</span>
    <b>${fmtGb(pc.freeMb)}<small> free of ${fmtGb(pc.totalMb)}</small></b>
    <span class="meter" role="img" aria-label=${`${used}% in use`}><i class=${used > 90 ? 'bad' : used > 75 ? 'warn' : ''} style=${`width:${used}%`}></i></span></div>`;
}

const hello = () => { const h = new Date().getHours(); return h < 5 ? 'Good evening' : h < 12 ? 'Good morning' : h < 18 ? 'Good afternoon' : 'Good evening'; };

/** Every server at a glance, what needs an answer, and the way in for someone new. */
export function Home({ servers, live, unread, system, missing, onOpen, onInvite, onDialog, onPage }) {
  if (!servers.length) return html`<${Welcome} onDialog=${onDialog} onPage=${onPage} />`;
  const on = servers.filter(s => s.state === 'running'), playing = on.reduce((n, s) => n + s.players.length, 0);
  const need = todo(servers);
  const names = on.flatMap(s => s.players);
  return html`<header class="page-head home-head"><div class="grow"><h1>${hello()}</h1>
      <p>${need.length ? (need.length === 1 ? 'One thing needs you.' : `${need.length} things need you.`) : on.length ? (on.length === 1 ? 'One server is online and nothing needs you.' : `${on.length} servers are online and nothing needs you.`) : 'Nothing is running right now.'}</p></div>
      <div class="page-actions"><button class="btn" onClick=${() => onDialog('import')}><${Icon} name="download" size=${15} /> Move a server in</button>
        <button class="btn primary" onClick=${() => onDialog('new')}><${Icon} name="plus" size=${15} /> New server</button></div></header>
    ${need.length > 0 && html`<ul class="todo" aria-label="Needs you">${need.map((t, i) => html`<li key=${`${t.s.id}-${i}`} class=${t.bad ? 'bad' : ''}>
      <${Icon} name=${t.icon} size=${17} /><span class="grow"><b translate="no">${t.s.name}</b>${t.s.twin && html` <span class="sub" translate="no">(${t.s.id})</span>`} ${t.text}</span>
      <button class="btn small" onClick=${() => onOpen(t.s.id, t.tab)}>${t.label}</button></li>`)}</ul>`}
    <div class="sums">
      <div class="sum"><span class="sum-label"><${Icon} name="overview" size=${15} /> Servers online</span><b>${on.length}<small> of ${servers.length}</small></b>
        <span class="sub">${on.map(s => s.name).join(', ') || 'Start one below'}</span></div>
      <div class="sum"><span class="sum-label"><${Icon} name="players" size=${15} /> Playing now</span><b>${playing}</b>
        <span class="sub">${names.slice(0, 5).join(', ') || 'Nobody yet'}${names.length > 5 ? ` and ${names.length - 5} more` : ''}</span></div>
      <${PcMemory} first=${system} />
    </div>
    <h2 class="home-title">Your servers</h2>
    <div class="home-servers">${servers.map(s => html`<${ServerCard} key=${s.id} s=${s} perf=${live[s.id]?.perf} unread=${unread[s.id] || 0} onOpen=${onOpen} onInvite=${onInvite} />`)}
      <button class="home-add" onClick=${() => onDialog('new')}><${Icon} name="plus" size=${22} /><b>New server</b><small>Minecraft, Valheim, Terraria, Rust and more</small></button></div>
    <h2 class="home-title">More to do with HostPilot</h2>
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
    <img src="icon.png" alt="" width="84" height="84" />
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
