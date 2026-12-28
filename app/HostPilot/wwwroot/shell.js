import { html, useState, useEffect, useRef, useCallback } from './words.js';
import { api } from './api.js';
import { Icon } from './icons.js';
import { memo, say, copy } from './ui.js';
import { SrvIcon, iconOf, SrvMarks, StateText, STATE_TEXT, copyText, health, isMc, kindName, isUp } from './lib.js';
import { every } from './live.js';

// The frame around every page: a rail with the servers, a side menu for what is open, and the page itself.

/** The app's own pages: [key, label, icon, what it's for]. */
export const PAGES = [
  ['home', 'Home', 'home'],
  ['people', 'Phone and helpers', 'phone'],
  ['bot', 'Bot player', 'bot'],
  ['setup', 'Setup & extras', 'toolbox'],
  ['look', 'Appearance', 'palette'],
  ['about', 'About & updates', 'info'],
];

/** A server's pages, in groups: [group, [[key, label, icon, what it's for], …]]. */
export function navFor(server) {
  const mc = isMc(server);
  const addons = server.addons === 'plugins' ? 'Plugins' : server.addons ? 'Mods' : 'Packs';
  const top = [
    ['overview', 'Overview', 'overview', "How it's running and who's on"],
    ['console', 'Console', 'console', 'What the server prints, and a place to type commands'],
  ];
  if (!mc) return [
    ['', [...top, ['friends', 'Friends', 'link', 'How friends get in']]],
    ['Saves', [['backups', 'Backups', 'backup', 'Copies of the save, and what happens every day'], ['files', 'Files', 'files', "Everything in the server's folder"]]],
    ['More', [['settings', 'Settings', 'settings', `What ${server.gameName} is told on every start`]]],
  ];
  return [
    ['', [...top, ['chat', 'Chat', 'chat', 'Talk to everyone who is playing'], ['players', 'Players', 'players', 'Everyone who has been on, and what they may do'],
      ['friends', 'Friends', 'link', 'How friends get in, and who may'], ['story', 'Story', 'book', 'Your days together, as chapters']]],
    ['World', [['world', 'World', 'world', 'Share it, send it, or play on another one'], ['backups', 'Backups', 'backup', 'Copies of the world, and what happens every day'],
      ['files', 'Files', 'files', "Everything in the server's folder"]]],
    ['Add-ons', [['mods', addons, 'mods', { Plugins: 'Add and update plugins, data packs and resource packs', Mods: 'Add and update mods, data packs and resource packs', Packs: 'Data packs and resource packs' }[addons]],
      ['scripts', 'Scripts', 'code', 'Small programs that make the server do new things']]],
    ['More', [['community', 'Community', 'community', 'For bigger groups: history, ranks, land and leaderboards'], ['settings', 'Settings', 'settings', 'How the game plays, looks and runs']]],
  ];
}
export const pagesOf = server => navFor(server).flatMap(([, items]) => items);

/** Something about this server is waiting for the person: a crash, a friend at the door, a shared world with a question. */
export const waiting = s => s.state === 'crashed' || s.asks?.length > 0 || s.sending?.state === 'asking'
  || !!(s.shared && !s.shared.busy && (s.shared.conflict || s.shared.problem));

/** Starts, stops or restarts a server; a failure shows in the corner. */
export const act = (server, what) => api('POST', `/servers/${server.id}/${what}`).catch(e => say(e.message, 'error'));

const RailItem = memo(function RailItem({ s, active, unread, alike, onPick }) {
  const which = [copyText(s), s.twin && s.id].filter(Boolean).join(', ');
  const tip = `${s.name}${which && ` (${which})`}: ${STATE_TEXT[s.state] || s.state}${s.state === 'running' ? `, ${s.players.length} playing` : ''}`;
  return html`<button class=${`rail-btn rail-server ${active ? 'on' : ''}`} aria-label=${tip} data-tip=${tip} aria-current=${active ? 'page' : undefined} onClick=${() => onPick(s.id)}>
    <${SrvIcon} server=${s} /><span class=${`dot ${s.state}`}></span>
    ${s.copy ? html`<span class="rail-which"><${Icon} name="copy" size=${10} /></span>` : (s.twin || alike) && html`<span class="rail-which" aria-hidden="true">${s.twin || [...s.name.trim()][0]?.toUpperCase()}</span>`}
    ${waiting(s) ? html`<span class="rail-badge urgent" aria-label="Needs you">!</span>` : unread > 0 && html`<span class="rail-badge" aria-label=${`${unread} unread messages`}>${unread > 9 ? '9+' : unread}</span>`}
  </button>`;
});

/** Far left: home, one picture per server, and the two things that are always at hand. */
const Rail = memo(function Rail({ servers, selected, page, unread, onPage, onPick, onOpen, onPalette }) {
  const [tip, setTip] = useState(null);
  // One label for the whole rail, placed by hand: the list scrolls, so a label inside it would be cut off.
  const show = e => {
    const b = e.target.closest?.('[data-tip]');
    if (!b) return setTip(null);
    const r = b.getBoundingClientRect();
    setTip({ text: b.dataset.tip, y: r.top + r.height / 2, x: r.right + 8 });
  };
  const hide = () => setTip(null);
  // Servers of one game share its icon, so each of them also shows its first letter.
  const alike = s => !s.icon && servers.some(o => o !== s && !o.icon && iconOf(o) === iconOf(s));
  return html`<nav class="rail" aria-label="Servers" onMouseOver=${show} onMouseLeave=${hide} onFocusIn=${show} onFocusOut=${hide} onClick=${hide}>
    <button class=${`rail-btn ${page ? 'on' : ''}`} aria-label="Home" data-tip="Home" onClick=${() => onPage('home')}><img src="icon.png" alt="" width="30" height="30" /></button>
    <span class="rail-line"></span>
    <div class="rail-list" onScroll=${hide}>
      ${servers.map(s => html`<${RailItem} key=${s.id} s=${s} active=${!page && s.id === selected} unread=${unread[s.id] || 0} alike=${alike(s)} onPick=${onPick} />`)}
      <button class="rail-btn rail-add" aria-label="New server" data-tip="New server" onClick=${() => onOpen('new')}><${Icon} name="plus" size=${20} /></button>
    </div>
    <button class="rail-btn rail-tool" aria-label="Search" data-tip="Search (Ctrl K)" onClick=${onPalette}><${Icon} name="search" size=${19} /></button>
    <button class="rail-btn rail-tool" aria-label="Assistant" data-tip="Ask the assistant" onClick=${() => onOpen('assist')}><${Icon} name="sparkle" size=${19} /></button>
    ${tip && html`<span class="rail-tip" role="presentation" style=${`top:${tip.y}px;left:${tip.x}px`}>${tip.text}</span>`}
  </nav>`;
});

const NavItem = ({ id, label, icon, on, badge, urgent, onGo }) => html`<button class=${`nav-item ${on ? 'on' : ''}`} aria-current=${on ? 'page' : undefined} onClick=${() => onGo(id)}>
  <${Icon} name=${icon} size=${17} /><span class="grow">${label}</span>${badge > 0 && html`<span class=${`nav-badge ${urgent ? 'urgent' : ''}`}>${badge > 99 ? '99+' : badge}</span>`}</button>`;

/** "Update to v1.2.3", one row at the bottom of the side menu until it's installed. */
export function UpdateCard({ update }) {
  if (!update.info?.available) return null;
  return html`<div class="update-card">
    <button class="btn block" disabled=${update.busy} title="Servers keep running while HostPilot updates and restarts." onClick=${update.install}>
      <${Icon} name="download" size=${15} /> <span>${update.busy ? 'Updating…' : `Update to v${update.info.available.version}`}</span></button>
    ${update.err && html`<div class="err" key="err">${update.err}</div>`}
  </div>`;
}

const HomeMenu = memo(function HomeMenu({ page, missing, update, onPage, onOpen, onPalette }) {
  return html`
    <div class="side-top"><div class="brand">HostPilot</div>
      <button class="jump" title="Search or jump…" onClick=${onPalette}><${Icon} name="search" /><span class="grow">Search</span><kbd>Ctrl K</kbd></button></div>
    <nav class="nav" aria-label="HostPilot">
      <div class="nav-group">${PAGES.map(([k, label, icon]) => html`<${NavItem} key=${k} id=${k} label=${label} icon=${icon} on=${page === k} badge=${k === 'setup' ? missing : k === 'about' && update.info?.available ? 1 : 0} onGo=${onPage} />`)}</div>
      <div class="nav-group"><div class="nav-label">Add a server</div>
        <button class="nav-item" onClick=${() => onOpen('new')}><${Icon} name="plus" size=${17} /><span class="grow">New server</span></button>
        <button class="nav-item" onClick=${() => onOpen('import')}><${Icon} name="download" size=${17} /><span class="grow">Move a server in</span></button>
        <button class="nav-item" onClick=${() => onOpen('shared')}><${Icon} name="community" size=${17} /><span class="grow">Get a friend's world</span></button></div>
    </nav>
    <div class="side-foot"><${UpdateCard} update=${update} />
      <div class="side-ver"><span>v${update.info?.current || '…'}</span><button class="linkish" onClick=${() => onOpen('report')}>Report a problem</button></div></div>`;
});

/** The address friends type: undefined while it's being looked up, null when there is none yet. */
export function useAddress(server) {
  const [address, setAddress] = useState();
  const over = server.connection && server.connection !== 'tailscale'; // playit, ZeroTier, Radmin VPN or the router
  useEffect(() => {
    let gone;
    const load = over || !isMc(server) ? api('GET', `/servers/${server.id}/connection`).then(c => c.address)
      : api('GET', '/tailscale').then(t => t.running && t.dnsName ? `${t.dnsName}${server.port === 25565 ? '' : `:${server.port}`}` : null);
    load.catch(() => null).then(a => { if (!gone) setAddress(a || null); });
    return () => { gone = true; };
  }, [server.id, server.connection, server.publicAddress, server.routerPortsOpen, server.port]);
  return address;
}

/** The address as one button that copies it, or a button to set one up. */
function Address({ server, onSetUp }) {
  const address = useAddress(server);
  if (server.lobby || address === undefined) return null;
  if (!address) return html`<button class="btn" onClick=${onSetUp}><${Icon} name="link" size=${15} /> Set up how friends join</button>`;
  return html`<button class="btn address" title="Copy the address friends join with" onClick=${() => copy(address, () => say('Address copied. Send it to your friends.'))}>
    <${Icon} name="copy" size=${15} /><code>${address}</code></button>`;
}

/** How long ago, or since when, as a whole sentence each, so every language can say it its own way. */
export function onFor(since, now = Date.now()) {
  const min = Math.round((now - since) / 60000), h = Math.round(min / 60);
  return min < 2 ? 'Just started.' : min < 90 ? `On for ${min} minutes.` : h < 48 ? `On for ${h} hours.` : `On for ${Math.round(h / 24)} days.`;
}
export function backedUp(at, now = Date.now()) {
  if (!at) return 'No backup yet.';
  const min = Math.round((now - at) / 60000), h = Math.round(min / 60);
  return min < 2 ? 'Backed up just now.' : min < 90 ? `Last backup ${min} minutes ago.` : h < 48 ? `Last backup ${h} hours ago.` : `Last backup ${Math.round(h / 24)} days ago.`;
}

/** How a server is doing, in a few words: [the level that colours it, the words, a line more]. */
export function howIsIt(s, hp) {
  if (s.state === 'crashed') return ['bad', 'It stopped by itself', ''];
  if (s.state === 'sleeping') return ['info', 'Asleep', 'It starts by itself when a friend joins.'];
  if (s.state === 'starting') return ['warn', 'Starting…', ''];
  if (s.state === 'stopping') return ['warn', 'Stopping…', ''];
  if (s.state !== 'running') return ['', 'Not running', ''];
  if (!hp) return ['good', 'Running', ''];
  if (hp.level === 'good') return ['good', 'Running smoothly', 'The world runs at full speed.'];
  if (hp.level === 'idle') return ['good', 'Waiting for players', hp.note];
  return [hp.level, hp.label, hp.note];
}

/** The top of a server's Overview: how it's doing, and the address friends join with. */
export function ServerHead({ server, perf, onSetUp }) {
  const hp = server.linked && server.state === 'running' ? health(perf || server.perf) : null;
  const [level, title, text] = howIsIt(server, hp);
  return html`<header class="page-head calm">
    <i class=${`dot ${level}`}></i>
    <div class="grow"><h1>${title}</h1><p>${text && html`<span>${text} </span>`}${server.onSince && isUp(server) && html`<span>${onFor(server.onSince)} </span>`}${server.canBackup && html`<span>${backedUp(server.backupAt)}</span>`}</p></div>
    <div class="page-actions"><${Address} server=${server} onSetUp=${onSetUp} /></div>
  </header>`;
}

/** The buttons that start and stop a server. `calm`: not the page's main button; `short`: no Restart beside Stop. */
export function Power({ server, calm, short }) {
  const s = server.state;
  if (isUp(server)) return html`${!short && html`<button class="btn" onClick=${() => act(server, 'restart')}><${Icon} name="restart" size=${15} /> Restart</button>`}
    <button class="btn danger" onClick=${() => act(server, 'stop')}><${Icon} name="stop" size=${13} /> Stop</button>`;
  if (s === 'stopping') return html`<button class="btn" disabled><span class="spin"></span> Stopping…</button>`;
  return html`<button class=${`btn ${calm ? '' : 'primary'}`} onClick=${() => act(server, 'start')}><${Icon} name="play" size=${13} /> ${s === 'sleeping' ? 'Wake up' : 'Start'}</button>
    ${s === 'sleeping' && !short && html`<button class="btn" title="Turn it off, so nobody can wake it by joining" onClick=${() => act(server, 'stop')}><${Icon} name="moon" size=${14} /> Turn off</button>`}`;
}

function ServerMenu({ server, tab, unread, update, onTab, onOpen }) {
  return html`
    <div class="side-top">
      <div class="side-server"><${SrvIcon} server=${server} big /><div class="grow"><b title=${server.name} translate="no">${server.name}</b><small>${kindName(server)}</small></div></div>
      <${SrvMarks} s=${server} />
      <div class="side-state"><${StateText} s=${server} />
        ${isMc(server) && server.state === 'running' && html`<span class="sub">${server.players.length} of ${server.maxPlayers} playing</span>`}</div>
      <div class="side-power"><${Power} server=${server} /></div>
      <button class=${`btn block ${isUp(server) ? 'primary' : ''}`} onClick=${() => onOpen('invite')}><${Icon} name="user" size=${15} /> Invite a friend</button>
    </div>
    <nav class="nav" aria-label=${server.name}>
      ${navFor(server).map(([group, items]) => html`<div class="nav-group" key=${group}>${group && html`<div class="nav-label">${group}</div>`}
        ${items.map(([k, label, icon]) => html`<${NavItem} key=${k} id=${k} label=${label} icon=${icon} on=${tab === k} onGo=${onTab}
          badge=${k === 'chat' && tab !== 'chat' ? unread : k === 'friends' ? server.asks?.length : 0} urgent=${k === 'friends'} />`)}</div>`)}
    </nav>
    ${update.info?.available && html`<div class="side-foot"><${UpdateCard} update=${update} /></div>`}`;
}

/**
 * Rail and side menu. The rail and Home's menu get only what they show, and every handler keeps the same identity
 * between draws, so a busy server's console lines (many draws a second) leave them alone.
 */
export function Side({ open, servers, server, selected, page, tab, unread, missing, update, onPage, onPick, onTab, onOpen, onPalette, onClose }) {
  return html`<div class=${`sides ${open ? 'open' : ''}`} onClick=${e => e.target === e.currentTarget && onClose()}>
    <${Rail} servers=${servers} selected=${selected} page=${page} unread=${unread} onPage=${onPage} onPick=${onPick} onOpen=${onOpen} onPalette=${onPalette} />
    <aside class="side">${page
      ? html`<${HomeMenu} page=${page} missing=${missing} update=${update} onPage=${onPage} onOpen=${onOpen} onPalette=${onPalette} />`
      : server && html`<${ServerMenu} key=${server.id} server=${server} tab=${tab} unread=${unread[server.id] || 0} update=${update} onTab=${onTab} onOpen=${onOpen} />`}</aside>
  </div>`;
}

/** Whether a newer version is out, looked up at the start and every 6 hours, and the button that installs it. */
export function useUpdate(onJob) {
  const [u, setU] = useState({ info: null, busy: false, err: '', status: '' }); // status: '' | 'checking' | 'latest' | 'offline'
  const put = x => setU(o => ({ ...o, ...x }));
  const check = useCallback(force => {
    if (force) put({ status: 'checking' });
    return api('GET', `/update${force ? '?force=true' : ''}`)
      .then(info => put({ info, ...(force ? { status: info.available ? '' : 'latest' } : {}) }))
      .catch(() => force && put({ status: 'offline' }));
  }, []);
  const install = useCallback(async () => {
    put({ busy: true, err: '' });
    try { onJob(await api('POST', '/update/install'), null, null, j => { if (j.error) put({ err: j.error, busy: false }); }); } catch (e) { put({ err: e.message, busy: false }); }
  }, []);
  useEffect(() => {
    check();
    return every(6 * 3600 * 1000, () => check());
  }, []);
  // One object per change, so the menus that show it can tell.
  const out = useRef({});
  if (out.current.u !== u) out.current = { u, all: { ...u, check, install } };
  return out.current.all;
}
