import { html, render, useState, useEffect, useRef, useReducer, useMemo, useCallback, locale } from './words.js';
import { api } from './api.js';
import { loadPc } from './pc.js';
import { Icon } from './icons.js';
import { Asker, THEMES, setTheme, getTheme, mayLeave, readingTime, say, unsay, useNotes } from './ui.js';
import { inOrder } from './order.js';
import { SECTIONS, STATE_TEXT, PageGuard, PageHead, RamSlider, isMc, isNew, isUp, openBackup, openSection } from './lib.js';
import { SPOTS } from './chaos.js';
import { addLines, startOver } from './live.js';
import { page as part } from './page.js';
import { PAGES, ServerHead, Side, act, navFor, pagesOf, useUpdate } from './shell.js';
import { Home } from './home.js';
import { Palette } from './palette.js';

// Everything below is fetched when it's first opened.
const AppearancePage = part(() => import('./appearance.js'), 'AppearancePage');
const AboutPage = part(() => import('./appearance.js'), 'AboutPage');
const PeoplePage = part(() => import('./people.js'), 'PeoplePage');
const BotPage = part(() => import('./bot.js'), 'BotPage');
const SetupPage = part(() => import('./setup.js'), 'SetupPage');
const Overview = part(() => import('./overview.js'), 'Overview');
const GameOverview = part(() => import('./overview.js'), 'GameOverview');
const Console = part(() => import('./console.js'), 'Console');
const ChatTab = part(() => import('./chat.js'), 'ChatTab');
const Players = part(() => import('./players.js'), 'Players');
const FriendsPage = part(() => import('./friendspage.js'), 'FriendsPage');
const JoinAsks = part(() => import('./friends.js'), 'JoinAsks');
const WorldTab = part(() => import('./world.js'), 'WorldTab');
const CrashBox = part(() => import('./crash.js'), 'CrashBox');
const SharedAlert = part(() => import('./shared.js'), 'SharedAlert');
const GetSharedWorld = part(() => import('./shared.js'), 'GetSharedWorld');
const BackupsPage = part(() => import('./backuppage.js'), 'BackupsPage');
const FilesTab = part(() => import('./files.js'), 'FilesTab');
const ModsTab = part(() => import('./mods.js'), 'ModsTab');
const ScriptsTab = part(() => import('./scripts.js'), 'ScriptsTab');
const StoryTab = part(() => import('./story.js'), 'StoryTab');
const CommunityTab = part(() => import('./community.js'), 'CommunityTab');
const Settings = part(() => import('./settings.js'), 'Settings');
const GameSettings = part(() => import('./settings.js'), 'GameSettings');
const NewServer = part(() => import('./new.js'), 'NewServer');
const MoveIn = part(() => import('./movein.js'), 'MoveIn');
const InviteDialog = part(() => import('./invite.js'), 'InviteDialog');
const ReportDialog = part(() => import('./report.js'), 'ReportDialog');
const PlanNight = part(() => import('./plannight.js'), 'PlanNight');
const Tour = part(() => import('./tour.js'), 'Tour');
const Assistant = part(() => import('./assistant.js'), 'Assistant');

const CHAT_MAX = 300;
const keep = (list, line) => [...(list || []), line].slice(-CHAT_MAX);
const HIST_MAX = 150; // stats arrive every 2 s: 5 minutes of graph

const live = (s, id, f) => ({ ...s, live: { ...s.live, [id]: f(s.live[id] || {}) } });
function applyDiff(base, diff) {
  const out = { ...base };
  for (const [k, v] of Object.entries(diff || {})) { if (v == null) delete out[k]; else out[k] = v; }
  return out;
}

function reducer(s, a) {
  switch (a.t) {
    case 'batch': // everything that arrived during one frame, applied in order, then drawn once
      return a.list.reduce(reducer, s);
    case 'hello':
      // What was said while HostPilot was out of reach isn't in these lists, so they are fetched again.
      return { ...s, online: true, night: a.night ?? null, chat: {}, pcmds: {}, hist: {}, servers: Object.fromEntries(a.servers.map(x => [x.id, x])), jobs: Object.fromEntries(a.jobs.map(j => [j.id, j])) };
    case 'night':
      return { ...s, night: a.night };
    case 'server':
      return { ...s, servers: { ...s.servers, [a.server.id]: a.server } };
    case 'deleted': {
      const servers = { ...s.servers };
      delete servers[a.id];
      return { ...s, servers, selected: s.selected === a.id ? null : s.selected };
    }
    case 'stats': { // copies only what changed, and returns the same state (no redraw) when nothing did
      let servers = s.servers, hist = s.hist;
      for (const st of a.stats) {
        const sv = servers[st.id];
        if (!sv) continue;
        if (sv.cpu !== st.cpu || sv.ramMb !== st.ramMb) {
          if (servers === s.servers) servers = { ...servers };
          servers[st.id] = { ...sv, cpu: st.cpu, ramMb: st.ramMb };
        }
        if (sv.state !== 'running' && sv.state !== 'starting') continue;
        if (hist === s.hist) hist = { ...hist };
        const point = { cpu: st.cpu, ram: st.ramMb, players: sv.players.length, tps: s.live[st.id]?.perf?.tps };
        hist[st.id] = [...(hist[st.id] || []), point].slice(-HIST_MAX);
      }
      return servers === s.servers && hist === s.hist ? s : { ...s, servers, hist };
    }
    case 'hist':
      return { ...s, hist: { ...s.hist, [a.id]: a.points } };
    case 'chatset':
      return { ...s, chat: { ...s.chat, [a.id]: a.lines } };
    case 'chat': { // before the history is loaded, the load brings this line too
      const unread = a.line.kind === 'chat' || a.line.kind === 'whisper' ? { ...s.unread, [a.id]: (s.unread[a.id] || 0) + 1 } : s.unread;
      return { ...s, unread, chat: s.chat[a.id] ? { ...s.chat, [a.id]: keep(s.chat[a.id], a.line) } : s.chat };
    }
    case 'seen':
      return s.unread[a.id] ? { ...s, unread: { ...s.unread, [a.id]: 0 } } : s;
    case 'pcmdset':
      return { ...s, pcmds: { ...s.pcmds, [a.id]: a.lines } };
    case 'pcommand':
      return s.pcmds[a.id] ? { ...s, pcmds: { ...s.pcmds, [a.id]: keep(s.pcmds[a.id], a.line) } } : s;
    case 'job':
      return { ...s, jobs: { ...s.jobs, [a.job.id]: a.job } };
    case 'dismiss': {
      const jobs = { ...s.jobs };
      delete jobs[a.id];
      return { ...s, jobs };
    }
    case 'offline':
      return { ...s, online: false };
    case 'select':
      return { ...s, selected: a.id };
    case 'players':
      return live(s, a.id, L => ({ ...L, players: a.players }));
    case 'inv':
    case 'invset':
      return live(s, a.id, L => {
        const base = a.t === 'invset' || a.full ? { inv: {}, ender: {} } : L.invs?.[a.uuid];
        if (!base) return L; // no full copy yet; opening the player fetches one
        return { ...L, invs: { ...L.invs, [a.uuid]: { inv: applyDiff(base.inv, a.inv), ender: applyDiff(base.ender, a.ender) } } };
      });
    case 'pstats':
      return live(s, a.id, L => ({ ...L, stats: { ...L.stats, [a.uuid]: a.stats } }));
    case 'perf':
      return live(s, a.id, L => ({ ...L, perf: a.perf }));
    case 'event':
      return live(s, a.id, L => ({ ...L, events: [{ ...a.ev, time: Date.now() }, ...(L.events || [])].slice(0, 50) }));
    default:
      return s;
  }
}

function useLive() {
  const [state, dispatch] = useReducer(reducer, { online: false, night: null, servers: {}, jobs: {}, live: {}, hist: {}, chat: {}, pcmds: {}, unread: {}, selected: null });
  useEffect(() => {
    let ws, stop = false, retry;
    // Messages are queued and applied once per frame: a busy server sends logs, stats and perf in bursts,
    // and drawing once for the whole burst costs far less than once per message. While the window is hidden
    // (minimised) nothing is on screen, so bursts are gathered for a few seconds and drawn once; showing the
    // window again draws straight away.
    let queue = [], pending = false;
    const flush = () => {
      pending = false;
      // Console lines go to the page that shows them, if there is one; nothing else has to draw for them.
      const list = queue.filter(m => m.t !== 'log'), lines = {};
      for (const m of queue) if (m.t === 'log') (lines[m.id] ??= []).push(...m.lines);
      queue = [];
      if (list.some(m => m.t === 'hello')) startOver();
      for (const id in lines) addLines(id, lines[id]);
      if (list.length) dispatch(list.length === 1 ? list[0] : { t: 'batch', list });
    };
    const push = m => {
      queue.push(m);
      if (pending) return;
      pending = true;
      if (document.hidden) setTimeout(flush, 5000);
      else { requestAnimationFrame(flush); setTimeout(flush, 100); }
    };
    const shown = () => { if (!document.hidden) flush(); };
    document.addEventListener('visibilitychange', shown);
    const connect = () => {
      ws = new WebSocket(`${location.protocol === 'https:' ? 'wss' : 'ws'}://${location.host}/ws`);
      ws.onmessage = e => { let m; try { m = JSON.parse(e.data); } catch { return; } push(m); }; // one bad message mustn't stop the rest
      ws.onclose = () => { if (!stop) { push({ t: 'offline' }); flush(); retry = setTimeout(connect, 1500); } };
    };
    connect();
    return () => { stop = true; clearTimeout(retry); ws?.close(); document.removeEventListener('visibilitychange', shown); };
  }, []);
  return [state, dispatch];
}

// ---------- a server's pages ----------

const NONE = {}; // one empty object, so a page without anything live isn't drawn again for a new one each time
const FILL = ['console', 'chat', 'scripts']; // these fill the window and scroll inside

function ServerPage({ server, tab, setTab, system, live, hist, chat, pcmds, unread, dispatch, onJob }) {
  useEffect(() => { if (tab === 'chat' && unread) dispatch({ t: 'seen', id: server.id }); }, [tab, unread]);
  const mc = isMc(server);
  const [, title, , text] = pagesOf(server).find(([k]) => k === tab);
  return html`<main class="main"><div class=${`body ${FILL.includes(tab) ? 'fill' : ''}`} key=${tab}>
    ${tab === 'overview' ? html`<${ServerHead} server=${server} perf=${live.perf} onSetUp=${() => setTab('friends')} />` : tab !== 'story' && html`<${PageHead} title=${title} text=${text} />`}
    <div class="alerts">
      ${server.needs && html`<div class="alert soft"><span class="grow">${server.needs.why}</span>
        <a class="btn" href=${server.needs.url} target="_blank" rel="noopener">Get ${server.needs.name}</a></div>`}
      ${server.error && server.error !== server.needs?.why && html`<div class="alert"><${Icon} name="alert" size=${17} /><span class="grow">${server.error}</span>${server.state === 'crashed' && tab !== 'console' && html`<button class="btn" onClick=${() => setTab('console')}>Console</button>`}</div>`}
      ${server.asks?.length > 0 && html`<${JoinAsks} server=${server} />`}
      ${(server.shared || server.turn?.mine === false || server.sending?.state === 'asking') && html`<${SharedAlert} server=${server} goto=${setTab} />`}
      ${server.state === 'crashed' && html`<${CrashBox} server=${server} onJob=${onJob} />`}
    </div>
    <${PageGuard}>
      ${tab === 'overview' && (mc ? html`<${Overview} server=${server} live=${live} hist=${hist} onJob=${onJob} goto=${setTab} />`
        : html`<${GameOverview} server=${server} hist=${hist} onJob=${onJob} goto=${setTab} />`)}
      ${tab === 'console' && html`<${Console} server=${server} />`}
      ${tab === 'chat' && html`<${ChatTab} server=${server} chat=${chat} commands=${pcmds} dispatch=${dispatch} />`}
      ${tab === 'players' && html`<${Players} server=${server} live=${live} dispatch=${dispatch} />`}
      ${tab === 'friends' && html`<${FriendsPage} server=${server} onJob=${onJob} />`}
      ${tab === 'world' && html`<${WorldTab} server=${server} onJob=${onJob} goto=${setTab} />`}
      ${tab === 'backups' && html`<${BackupsPage} server=${server} onJob=${onJob} />`}
      ${tab === 'files' && html`<${FilesTab} server=${server} />`}
      ${tab === 'mods' && html`<${ModsTab} server=${server} onJob=${onJob} />`}
      ${tab === 'scripts' && html`<${ScriptsTab} server=${server} />`}
      ${tab === 'story' && html`<${StoryTab} server=${server} goto=${setTab} />`}
      ${tab === 'community' && html`<${CommunityTab} server=${server} onJob=${onJob} />`}
      ${tab === 'settings' && (mc ? html`<${Settings} server=${server} system=${system} onJob=${onJob} />` : html`<${GameSettings} server=${server} onJob=${onJob} />`)}
    <//></div></main>`;
}

// ---------- the corner: work in progress and short messages ----------

/** One piece of work. Once it's done it goes away by itself; one that failed stays until it's closed. */
function JobToast({ job: j, dispatch }) {
  const [open, setOpen] = useState(false);
  const last = j.error || j.lines.at(-1) || 'Working…';
  const close = () => dispatch({ t: 'dismiss', id: j.id });
  useEffect(() => {
    if (!j.done || j.error || open) return;
    const t = setTimeout(close, readingTime(j.title + last));
    return () => clearTimeout(t);
  }, [j.done, open]);
  return html`<div class=${`toast ${j.error ? 'error' : j.done ? 'done' : ''}`}>
    <div class="t">${!j.done ? html`<span class="spin"></span>` : html`<${Icon} name=${j.error ? 'alert' : 'check'} />`}<span class="grow">${j.title}</span>
      ${j.lines.length > 1 && html`<button class="linkish" aria-expanded=${open} onClick=${() => setOpen(!open)}>${open ? 'Less' : 'Details'}</button>`}
      ${j.done && html`<button class="icon-btn" aria-label="Dismiss" onClick=${close}><${Icon} name="x" size=${14} /></button>`}</div>
    ${open && html`<ol class="toast-lines">${j.lines.map(l => html`<li>${l}</li>`)}</ol>`}
    ${(!open || j.error) && html`<div class="d">${last}</div>`}
    ${!j.done && html`<div class="toast-bar"><i></i></div>`}
  </div>`;
}

function Corner({ jobs, dispatch }) {
  const notes = useNotes();
  const list = Object.values(jobs);
  return html`<div class="toasts" role="status" aria-live="polite">
    ${list.map(j => html`<${JobToast} key=${`j${j.id}`} job=${j} dispatch=${dispatch} />`)}
    ${notes.map(n => html`<div key=${`n${n.id}`} class=${`toast note ${n.kind}`}><div class="t"><${Icon} name=${n.kind === 'error' ? 'alert' : 'check'} /><span class="grow">${n.text}</span>
      <button class="icon-btn" aria-label="Dismiss" onClick=${() => unsay(n.id)}><${Icon} name="x" size=${14} /></button></div></div>`)}</div>`;
}

// ---------- app ----------

const byName = new Intl.Collator(locale); // same order as localeCompare, without building a collator per comparison
const isPage = k => PAGES.some(([p]) => p === k);

/** Where the window is lives in the address (#home, #setup, #<server>/<page>), so a reload lands on the same page. */
function readPlace() {
  const h = location.hash.slice(1);
  if (isPage(h)) return { page: h, id: null, tab: 'overview' };
  const [id, tab] = h.includes('/') ? h.split('/') : [null, h];
  return id ? { page: null, id, tab } : { page: 'home', id: null, tab: 'overview' };
}

function App() {
  const [state, dispatch] = useLive();
  const [place, setPlace] = useState(readPlace); // page: one of PAGES, or null for the server `id`
  const [dialog, setDialog] = useState(null);    // { what, id }
  const [system, setSystem] = useState(null);
  const [waitJob, setWaitJob] = useState(null);
  const [palette, setPalette] = useState(false);
  const [assist, setAssist] = useState(null);    // the assistant drawer: { about }
  const [missing, setMissing] = useState(0);
  const [tour, setTour] = useState(null);        // the welcome tour: null until it's known whether they're new
  const [menu, setMenu] = useState(false);       // the side menu, on a narrow window
  // Sorted once per change to the servers, not on every draw, so the menus see the same list between console lines.
  const servers = useMemo(() => inOrder(Object.values(state.servers), byName.compare), [state.servers]);
  const server = place.page ? null : servers.find(s => s.id === place.id) || null;
  const tab = server && pagesOf(server).some(([k]) => k === place.tab) ? place.tab : 'overview';
  const page = place.page || (server || !state.online ? null : 'home'); // a server that's gone: back to Home

  const [watched, setWatched] = useState({});
  const watchJob = useCallback((job, onDone, onResult, onEnd) => setWatched(w => ({ ...w, [job.id]: { onDone, onResult, onEnd } })), []);
  const update = useUpdate(watchJob);

  // Everything handed to the menus keeps one identity for the life of the window, so they can skip draws.
  const now = useRef(); now.current = place;
  const go = useCallback(async to => {
    const next = { ...now.current, ...to }, was = now.current;
    setMenu(false);
    if (next.page === was.page && next.id === was.id && next.tab === was.tab) return true;
    if (!await mayLeave()) return false;
    now.current = next;
    setPlace(next);
    history.replaceState(null, '', `#${next.page || `${next.id}/${next.tab}`}`);
    return true;
  }, []);
  const toPage = useCallback(p => go({ page: p }), []);
  const pick = useCallback(id => go({ page: null, id }), []);
  const setTab = useCallback(t => go({ page: null, tab: t }), []);
  const openServer = useCallback((id, t = 'overview') => go({ page: null, id, tab: t }), []);
  const invite = useCallback(id => setDialog({ what: 'invite', id }), []);
  const open = useCallback(what => {
    setMenu(false);
    if (what === 'assist') setAssist({ about: null });
    else setDialog({ what, id: now.current.id });
  }, []);
  const openPalette = useCallback(() => setPalette(true), []);
  const toSetup = useCallback(() => { setAssist(null); setDialog(null); go({ page: 'setup' }); }, []);

  const loadSystem = () => api('GET', '/system').then(setSystem).catch(() => {});
  useEffect(() => { loadSystem(); api('GET', '/setup').then(i => setMissing(i.missing)).catch(() => {}); }, []);
  useEffect(() => {
    const on = {
      'hp-ask': e => setAssist({ about: e.detail?.about || null }), // "Explain this crash", "Ask the assistant how"
      'hp-setup': toSetup,
      'hashchange': () => { const p = readPlace(); if (p.page !== now.current.page || p.id && (p.id !== now.current.id || p.tab !== now.current.tab)) go(p.page ? { page: p.page } : p); },
      'keydown': e => { if ((e.ctrlKey || e.metaKey) && !e.altKey && e.key.toLowerCase() === 'k') { e.preventDefault(); setPalette(p => !p); } },
    };
    for (const [k, f] of Object.entries(on)) addEventListener(k, f);
    return () => { for (const [k, f] of Object.entries(on)) removeEventListener(k, f); };
  }, []);
  useEffect(() => { if (tour === null && page === 'home' && state.online && isNew(servers)) setTour(true); }, [page, state.online, servers.length]);
  useEffect(() => { document.title = server ? `${server.name} · HostPilot` : 'HostPilot'; }, [server?.name]);
  useEffect(() => {
    if (!server) return;
    if (!state.hist[server.id]) api('GET', `/servers/${server.id}/history`).then(points => dispatch({ t: 'hist', id: server.id, points })).catch(() => {});
  }, [server?.id, !!server && !state.hist[server.id]]);
  // Go to a server as soon as the job that makes it, or moves it in, finishes.
  useEffect(() => {
    const j = waitJob && state.jobs[waitJob];
    if (j?.done) { setWaitJob(null); if (j.result) openServer(j.result); }
  }, [state.jobs, waitJob]);
  useEffect(() => {
    for (const [id, w] of Object.entries(watched)) {
      const j = state.jobs[id];
      if (!j?.done) continue;
      setWatched(x => { const y = { ...x }; delete y[id]; return y; });
      w.onDone?.();
      w.onEnd?.(j);
      if (!j.error && j.result) w.onResult?.(j.result);
    }
  }, [state.jobs, watched]);

  const started = job => { setDialog(null); setWaitJob(job.id); };
  const close = () => setDialog(null);
  const talk = dialog && state.servers[dialog.id]; // the server a dialog is about

  const commands = () => {
    const s = server?.state;
    return [
      ...(server ? [
        ...(s === 'stopped' || s === 'crashed' || s === 'sleeping' ? [{ label: `Start ${server.name}`, icon: 'play', run: () => act(server, 'start'), keywords: 'run launch on' }] : []),
        ...(isUp(server) ? [{ label: `Restart ${server.name}`, icon: 'restart', run: () => act(server, 'restart') },
          { label: `Stop ${server.name}`, icon: 'stop', run: () => act(server, 'stop'), keywords: 'off shut down' }] : []),
        ...(isMc(server) || server.canBackup ? [{ label: `Back up ${server.name} now`, icon: 'backup', run: () => api('POST', `/servers/${server.id}/backups`).then(watchJob).catch(e => say(e.message, 'error')), keywords: 'save copy' }] : []),
        ...(isMc(server) ? [{ label: 'Start a game', hint: server.name, icon: 'play', opens: true, run: () => setTab('community'), keywords: 'fun play mayhem manhunt death swap item race secret roles vote night bounties quests trophies' }] : []),
        { label: `Invite a friend to ${server.name}`, icon: 'user', opens: true, run: () => invite(server.id), keywords: 'share join address link page' },
        ...navFor(server).flatMap(([group, items]) => items.map(([k, label, icon, text]) => ({ label, hint: server.name, icon, opens: true, run: () => setTab(k), keywords: `open ${group} ${text}` }))),
        ...(isMc(server) ? SECTIONS.map(([k, label, icon]) => ({ label: `Settings: ${label}`, hint: server.name, icon, opens: true, keywords: 'change option', run: async () => { if (await setTab('settings')) openSection(k); } })) : []),
        ...SPOTS[isMc(server) ? 'minecraft' : 'other'].map(([label, keywords, section, row]) => ({ label, hint: `Settings, ${server.name}`, icon: 'settings', opens: true, keywords, run: async () => { if (await setTab('settings')) openSection(section, row); } })),
      ] : []),
      ...servers.filter(x => x.id !== server?.id).map(x => ({ label: x.name, hint: x.twin ? `${STATE_TEXT[x.state] || x.state} · ${x.id}` : `${STATE_TEXT[x.state] || x.state} · server`, icon: 'arrow', run: () => openServer(x.id), keywords: 'switch go server open' })),
      { label: 'New server', icon: 'plus', opens: true, run: () => open('new'), keywords: 'create make modpack custom game' },
      { label: 'Move a server in', icon: 'download', opens: true, run: () => open('import'), keywords: 'import transfer migrate aternos realms host auto-mcs world backup zip' },
      { label: "Get a friend's world", icon: 'community', opens: true, run: () => open('shared'), keywords: 'shared world host join code sync drive' },
      ...(servers.length ? [{ label: 'Plan a game night', icon: 'moon', opens: true, run: () => open('night'), keywords: 'game night evening friends together schedule friday tonight party' }] : []),
      ...(servers.length ? [{ label: 'Show me around', icon: 'info', opens: true, run: async () => { if (await toPage('home')) setTour(true); }, keywords: 'tour welcome start help new begin' }] : []),
      { label: 'Ask Chaos', icon: 'sparkle', run: () => open('assist'), keywords: 'assistant help ai question how why fix chat' },
      ...PAGES.map(([k, label, icon]) => ({ label, icon, opens: true, run: () => toPage(k), keywords: { home: 'servers all start', people: 'mobile remote access admin moderator role share qr', bot: 'ai player',
        setup: 'install free ai ollama bot tailscale java steamcmd missing', look: 'theme colour color dark light', about: 'version upgrade' }[k] })),
      { label: 'Report a problem', icon: 'chat', opens: true, run: () => open('report'), keywords: 'bug error broken feedback github log' },
      { label: 'Check for updates', icon: 'download', run: () => { toPage('about'); update.check(true); }, keywords: 'version upgrade' },
      ...THEMES.filter(t => t.id !== getTheme()).map(t => ({ label: `Theme: ${t.name}`, hint: t.note, icon: 'palette',
        run: () => setTheme(t.id), keywords: `colour color look appearance ${t.dark == null ? 'dark light windows system automatic follow' : t.dark ? 'dark' : 'light'}` })),
    ];
  };

  return html`
    ${!state.online && html`<div class="offline" role="status">Connecting to HostPilot…</div>`}
    <div class="shell">
      <div class="topbar"><button class="icon-btn" aria-label="Menu" aria-expanded=${menu} onClick=${() => setMenu(true)}><${Icon} name="menu" size=${20} /></button>
        <b>${server ? server.name : 'HostPilot'}</b><button class="icon-btn" aria-label="Search" onClick=${openPalette}><${Icon} name="search" size=${19} /></button></div>
      <${Side} open=${menu} servers=${servers} server=${server} selected=${place.id} page=${page} tab=${tab} unread=${state.unread} missing=${missing} update=${update}
        onPage=${toPage} onPick=${pick} onTab=${setTab} onOpen=${open} onPalette=${openPalette} onClose=${() => setMenu(false)} />
      ${server ? html`<${ServerPage} key=${server.id} server=${server} tab=${tab} setTab=${setTab} system=${system}
            live=${state.live[server.id] || NONE} hist=${state.hist[server.id]} chat=${state.chat[server.id]} pcmds=${state.pcmds[server.id]} unread=${state.unread[server.id] || 0} dispatch=${dispatch} onJob=${watchJob} />`
        : html`<main class="main"><div class="body app-page" key=${page}><${PageGuard}>
          ${page === 'home' && state.online && html`<${Home} servers=${servers} night=${state.night} live=${state.live} unread=${state.unread} system=${system} missing=${missing} onOpen=${openServer} onInvite=${invite} onDialog=${open} onPage=${toPage} />`}
          ${page === 'people' && html`<${PeoplePage} servers=${servers} />`}
          ${page === 'bot' && html`<${BotPage} servers=${servers} onSetup=${toSetup} />`}
          ${page === 'setup' && html`<${SetupPage} onJob=${watchJob} onAsk=${() => open('assist')} onChanged=${n => { setMissing(n); loadSystem(); }} />`}
          ${page === 'look' && html`<${AppearancePage} />`}
          ${page === 'about' && html`<${AboutPage} update=${update} onOpen=${open} />`}
        <//></div></main>`}
    </div>
    ${dialog?.what === 'new' && html`<${NewServer} start=${dialog.start} onClose=${close} onCreated=${started} />`}
    ${dialog?.what === 'import' && html`<${MoveIn} system=${system} onClose=${close} onStarted=${started} RamSlider=${RamSlider} />`}
    ${dialog?.what === 'shared' && html`<${GetSharedWorld} system=${system} onClose=${close} onStarted=${started} />`}
    ${dialog?.what === 'invite' && talk && html`<${InviteDialog} server=${talk} onJob=${watchJob} onClose=${close} />`}
    ${dialog?.what === 'night' && servers.length > 0 && html`<${PlanNight} servers=${servers} night=${state.night} pick=${dialog.id} onPeople=${() => { close(); toPage('people'); }} onClose=${close} />`}
    ${dialog?.what === 'report' && html`<${ReportDialog} server=${server} onClose=${close} />`}
    ${palette && html`<${Palette} commands=${commands()} onClose=${() => setPalette(false)} />`}
    ${assist && html`<${Assistant} server=${server} about=${assist.about} places=${() => commands().filter(c => c.opens)}
      onBackup=${async file => { if (await setTab('backups') && file) openBackup(file); }} onJob=${watchJob} onClose=${() => setAssist(null)} onSetup=${toSetup} onNew=${start => { setAssist(null); setDialog({ what: 'new', start }); }} />`}
    ${tour && page === 'home' && !dialog && html`<${Tour} onClose=${() => setTour(false)} />`}
    <${Corner} jobs=${state.jobs} dispatch=${dispatch} />
    <${Asker} />`;
}

loadPc().then(() => render(html`<${App} />`, document.getElementById('app')));
