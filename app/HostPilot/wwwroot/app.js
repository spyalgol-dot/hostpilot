import { html, render, useState, useEffect, useRef, useReducer, useMemo, useCallback, Component } from './vendor/preact-htm.js';
import { api, parse } from './api.js';
import { loadPc } from './pc.js';
import { Players } from './players.js';
import { ModsTab, ModrinthSearch } from './mods.js';
import { WorldTab, CrashBox } from './world.js';
import { DiscordCard } from './discord.js';
import { SharedAlert, GetSharedWorld } from './shared.js';
import { PeopleDialog } from './people.js';
import { MoveIn } from './movein.js';
import { Overview, GameOverview, health } from './overview.js';
import { HowFriendsJoin, GameWorldTab, CopyAddress } from './games.js';
import { JoinAsks } from './friends.js';
import { CommunityTab } from './community.js';
import { FilesTab } from './files.js';
import { Icon } from './icons.js';
import { Palette } from './palette.js';
import { ChatTab } from './chat.js';
import { ScriptsTab } from './scripts.js';
import { BotDialog } from './bot.js';
import { InviteDialog } from './invite.js';
import { VersionCard, CopyCard } from './version.js';
import { Backdrop, THEMES, useTheme, setTheme, getTheme, memo } from './ui.js';
import { SetupPage } from './setup.js';
import { Assistant } from './assistant.js';
import { ReportDialog } from './report.js';

const LOG_MAX = 2000;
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
      return { ...s, online: true, servers: Object.fromEntries(a.servers.map(x => [x.id, x])), jobs: Object.fromEntries(a.jobs.map(j => [j.id, j])) };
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
    case 'log': {
      if (!s.logs[a.id]) return s; // not loaded yet; the backlog fetch will include these
      const lines = s.logs[a.id].concat(a.lines);
      if (lines.length <= LOG_MAX) return { ...s, logs: { ...s.logs, [a.id]: lines } };
      // logBase counts lines dropped off the front, so the console knows which old lines are unchanged.
      return { ...s, logs: { ...s.logs, [a.id]: lines.slice(-LOG_MAX) }, logBase: { ...s.logBase, [a.id]: (s.logBase[a.id] || 0) + lines.length - LOG_MAX } };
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
    case 'backlog':
      return { ...s, logs: { ...s.logs, [a.id]: a.lines }, logBase: { ...s.logBase, [a.id]: 0 } };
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
  const [state, dispatch] = useReducer(reducer, { online: false, servers: {}, jobs: {}, logs: {}, logBase: {}, live: {}, hist: {}, chat: {}, pcmds: {}, unread: {}, selected: null });
  useEffect(() => {
    let ws, stop = false, retry;
    // Messages are queued and applied once per frame: a busy server sends logs, stats and perf in bursts,
    // and drawing once for the whole burst costs far less than once per message. While the window is hidden
    // (minimised) nothing is on screen, so bursts are gathered for a few seconds and drawn once; showing the
    // window again draws straight away.
    let queue = [], pending = false;
    const flush = () => {
      pending = false;
      const list = queue;
      queue = [];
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

// ---------- small pieces ----------

const fmtGb = mb => `${(mb / 1024).toFixed(mb % 1024 ? 1 : 0)} GB`;
const isMc = s => !s.game || s.game === 'minecraft';
const kindName = s => isMc(s) ? `${loaderName(s.loader)} ${s.mcVersion}` : s.gameName;
const loaderName = l => ({ fabric: 'Fabric', forge: 'Forge', neoforge: 'NeoForge', quilt: 'Quilt', paper: 'Paper', purpur: 'Purpur', spigot: 'Spigot', craftbukkit: 'CraftBukkit', vanilla: 'Vanilla' }[l] || l);

function Modal({ title, onClose, children }) {
  return html`<${Backdrop} onClose=${onClose}>
    <div class="modal" role="dialog" aria-label=${title}><h2>${title}</h2>${children}</div>
  <//>`;
}

function Check({ checked, onChange, label, hint }) {
  return html`<label class="check"><input type="checkbox" checked=${checked} onChange=${e => onChange(e.target.checked)} />
    <span>${label}${hint && html`<small>${hint}</small>`}</span></label>`;
}

function RamSlider({ value, onChange, system }) {
  const max = Math.max(4096, Math.min(32768, Math.floor((system?.totalMb || 16384) / 1024) * 1024));
  const tight = system && value > system.freeCommitMb;
  return html`<label class="field"><span>Memory (RAM): <b>${fmtGb(value)}</b></span>
    <input type="range" min="1024" max=${max} step="512" value=${value} onInput=${e => onChange(+e.target.value)} />
    ${system && html`<small style=${tight ? 'color:var(--warn)' : ''}>
      ${tight ? 'More than this PC can spare right now; the server may fail to start. ' : ''}
      This PC: ${fmtGb(system.totalMb)} total, ${fmtGb(system.freeCommitMb)} free to use.</small>`}
  </label>`;
}

// ---------- dialogs ----------

/** New server: Minecraft or one of the other games HostPilot can host. */
function NewServer(props) {
  const [games, setGames] = useState(null);
  const [game, setGame] = useState('minecraft');
  useEffect(() => { api('GET', '/games').then(setGames).catch(() => setGames([])); }, []);
  const picker = games?.length > 1 && html`<label class="field"><span>Game</span>
    <select value=${game} onChange=${e => setGame(e.target.value)}>
      ${games.map(g => html`<option value=${g.id}>${g.id === 'minecraft' ? 'Minecraft' : g.id === 'custom' ? 'Another game (custom server)' : g.name}</option>`)}</select></label>`;
  const def = games?.find(g => g.id === game);
  return game === 'minecraft' || !def
    ? html`<${NewMinecraftServer} ...${props} picker=${picker} />`
    : game === 'custom'
      ? html`<${NewCustomServer} ...${props} game=${def} picker=${picker} />`
      : html`<${NewGameServer} key=${game} ...${props} game=${def} picker=${picker} />`;
}

function NewGameServer({ game, picker, onClose, onCreated }) {
  const [f, setF] = useState({ name: '', port: game.defaultPort, password: '', maxPlayers: game.id === 'lobby' ? 50 : 10 });
  const [err, setErr] = useState('');
  const [busy, setBusy] = useState(false);
  const set = (k, v) => setF(x => ({ ...x, [k]: v }));
  useEffect(() => { api('GET', `/free-port?game=${game.id}`).then(p => set('port', p)).catch(() => {}); }, []);
  const create = async () => {
    setErr(''); setBusy(true);
    try { onCreated(await api('POST', '/games/servers', { game: game.id, name: f.name.trim(), port: f.port, password: f.password || null, maxPlayers: f.maxPlayers })); }
    catch (e) { setErr(e.message); setBusy(false); }
  };
  const ready = f.name.trim() && (!game.needsPassword || f.password) && !busy;
  const ports = game.ports.map(p => `${f.port + p.offset} ${p.proto.toUpperCase()}`).join(', ');
  return html`<${Modal} title="New server" onClose=${onClose}>
    ${picker}
    ${game.notes && html`<p class="sub" style="margin-top:-4px">${game.notes}</p>`}
    <label class="field"><span>Name</span>
      <input type="text" value=${f.name} placeholder="Friends' ${game.name}" maxlength="64" onInput=${e => set('name', e.target.value)} autofocus /></label>
    <div class="grid2">
      <label class="field"><span>Port</span>
        <input type="number" value=${f.port} onInput=${e => set('port', +e.target.value)} /><small>Uses ${ports}.</small></label>
      <label class="field"><span>Players</span>
        <input type="number" min="1" max=${game.id === 'lobby' ? 500 : 64} value=${f.maxPlayers} onInput=${e => set('maxPlayers', +e.target.value)} /></label>
    </div>
    ${game.id !== 'lobby' && !game.noPassword && html`<label class="field"><span>Password${game.needsPassword ? '' : ' (optional)'}</span>
      <input type="text" value=${f.password} maxlength="64" onInput=${e => set('password', e.target.value)} />
      <small>Friends type it when they join.${game.needsPassword ? ` ${game.name} needs one.` : ''}</small></label>`}
    <p class="sub">${game.id === 'lobby' ? 'One address for several of your Minecraft servers. Friends join it and change servers in the game. After this you pick which servers are in it.' : game.fromSite ? 'HostPilot downloads the server from the game\'s own site. It\'s a small download.' : html`HostPilot downloads the dedicated server with Valve's SteamCMD (no Steam account needed). It's a few GB, so the first download takes a while.`}</p>
    ${err && html`<div class="err" key="err">${err}</div>`}
    <div class="foot">
      <button class="btn ghost" onClick=${onClose}>Cancel</button>
      <button class="btn primary" onClick=${create} disabled=${!ready}>Create server</button>
    </div>
  <//>`;
}

const SOURCES = [['steam', 'Download from Steam'], ['folder', 'Copy a folder I have'], ['empty', 'Start empty']];
const askAssistant = about => dispatchEvent(new CustomEvent('hp-ask', { detail: { about } }));

/** Ports a custom server uses: the main one plus extras, each an offset from it (query ports, RCON and the like). */
function PortList({ ports, base, onChange }) {
  const set = (i, k, v) => onChange(ports.map((p, j) => j === i ? { ...p, [k]: v } : p));
  return html`<div class="port-list">
    ${ports.map((p, i) => html`<div class="row tight port-row">
      <span class="port-num">${(base || 0) + (+p.offset || 0)}</span>
      <input type="number" aria-label="Distance from the main port" value=${p.offset} disabled=${i === 0} onInput=${e => set(i, 'offset', +e.target.value)} style="width:84px" />
      <select aria-label="Protocol" value=${p.proto} onChange=${e => set(i, 'proto', e.target.value)}><option value="udp">UDP</option><option value="tcp">TCP</option></select>
      <input type="text" class="grow" aria-label="What it's for" maxlength="32" value=${p.what} onInput=${e => set(i, 'what', e.target.value)} />
      ${i > 0 && html`<button class="icon-btn" aria-label="Remove port" onClick=${() => onChange(ports.filter((_, j) => j !== i))}><${Icon} name="x" size=${14} /></button>`}
    </div>`)}
    ${ports.length < 8 && html`<button class="btn ghost small" onClick=${() => onChange([...ports, { offset: ports.length, proto: 'udp', what: 'query' }])}><${Icon} name="plus" size=${13} /> Add a port</button>`}
  </div>`;
}

function NewCustomServer({ game, picker, onClose, onCreated }) {
  const [f, setF] = useState({ name: '', title: '', source: 'steam', steamAppId: '', folder: '', port: game.defaultPort, password: '', maxPlayers: 10,
    args: '', ports: [{ offset: 0, proto: 'udp', what: 'game' }], logFile: '', readyText: '', saveDir: '' });
  const [err, setErr] = useState('');
  const [busy, setBusy] = useState(false);
  const set = (k, v) => setF(x => ({ ...x, [k]: v }));
  useEffect(() => { api('GET', '/free-port?game=custom').then(p => set('port', p)).catch(() => {}); }, []);
  const create = async () => {
    setErr(''); setBusy(true);
    try {
      onCreated(await api('POST', '/custom/servers', {
        name: f.name.trim(), port: f.port, password: f.password || null, maxPlayers: f.maxPlayers, source: f.source,
        steamAppId: +f.steamAppId || 0, folder: f.folder.trim() || null,
        custom: { title: f.title.trim() || f.name.trim(), exe: '', args: f.args, ports: f.ports, logFile: f.logFile || null, readyText: f.readyText || null, saveDir: f.saveDir || null },
      }));
    } catch (e) { setErr(e.message); setBusy(false); }
  };
  const ready = f.name.trim() && !busy && (f.source !== 'steam' || +f.steamAppId > 0) && (f.source !== 'folder' || f.folder.trim());
  return html`<${Modal} title="New custom server" onClose=${onClose}>
    ${picker}
    <p class="sub" style="margin-top:-4px">For any game with a dedicated server program. HostPilot runs it, shows its console, backs up its saves and helps friends connect.
      <button class="btn ghost small" onClick=${() => askAssistant('custom')}><${Icon} name="sparkle" size=${13} /> Ask the assistant how</button></p>
    <div class="grid2">
      <label class="field"><span>Server name</span>
        <input type="text" value=${f.name} placeholder="Friends' server" maxlength="64" onInput=${e => set('name', e.target.value)} autofocus /></label>
      <label class="field"><span>Game</span>
        <input type="text" value=${f.title} placeholder="Like Project Zomboid" maxlength="64" onInput=${e => set('title', e.target.value)} /></label>
    </div>
    <label class="field"><span>Where the server's files come from</span>
      <div class="seg">${SOURCES.map(([k, label]) => html`<button class=${f.source === k ? 'on' : ''} onClick=${() => set('source', k)}>${label}</button>`)}</div></label>
    ${f.source === 'steam' && html`<label class="field"><span>Steam app ID of the dedicated server</span>
      <input type="number" min="1" value=${f.steamAppId} placeholder="Like 376030" onInput=${e => set('steamAppId', e.target.value)} />
      <small>Search the game's "Dedicated Server" on <a href="https://steamdb.info" target="_blank" rel="noreferrer">steamdb.info</a>. Downloaded with SteamCMD, free, no Steam account needed (a few games do need one).</small></label>`}
    ${f.source === 'folder' && html`<label class="field"><span>The server's folder</span>
      <input type="text" value=${f.folder} placeholder="D:\\Servers\\MyGame" onInput=${e => set('folder', e.target.value)} />
      <small>HostPilot copies it, so the original stays as it is.</small></label>`}
    ${f.source === 'empty' && html`<p class="sub">You'll add the files in the Files tab, then pick the program in Settings.</p>`}
    <div class="grid2">
      <label class="field"><span>Main port</span><input type="number" value=${f.port} onInput=${e => set('port', +e.target.value)} /></label>
      <label class="field"><span>Players</span><input type="number" min="1" max="256" value=${f.maxPlayers} onInput=${e => set('maxPlayers', +e.target.value)} /></label>
    </div>
    <label class="field"><span>Password (optional)</span><input type="text" value=${f.password} maxlength="64" onInput=${e => set('password', e.target.value)} /></label>
    <details class="setup-more"><summary>How it starts (you can change all of this later)</summary>
      <label class="field"><span>Command line</span>
        <input type="text" value=${f.args} placeholder=${'-port {port} -servername "{name}"'} maxlength="1000" onInput=${e => set('args', e.target.value)} />
        <small>HostPilot fills in {port}, {name}, {password}, {players} and {dir}. The program is picked after the files arrive.</small></label>
      <div class="field"><span>Ports friends need</span><${PortList} ports=${f.ports} base=${f.port} onChange=${v => set('ports', v)} /></div>
      <div class="grid2">
        <label class="field"><span>Save folder</span><input type="text" value=${f.saveDir} placeholder="Saves" onInput=${e => set('saveDir', e.target.value)} /><small>Inside the server folder. Turns on backups.</small></label>
        <label class="field"><span>"Ready" line in its console</span><input type="text" value=${f.readyText} placeholder="Server started" maxlength="200" onInput=${e => set('readyText', e.target.value)} /></label>
      </div>
      <label class="field"><span>Log file (if it doesn't print to its console)</span><input type="text" value=${f.logFile} placeholder="Logs\\server.log" onInput=${e => set('logFile', e.target.value)} /></label>
    </details>
    ${err && html`<div class="err" key="err">${err}</div>`}
    <div class="foot">
      <button class="btn ghost" onClick=${onClose}>Cancel</button>
      <button class="btn primary" onClick=${create} disabled=${!ready}>Create server</button>
    </div>
  <//>`;
}

/** How a custom server starts: the program, its command line, ports, log, ready line and saves. */
function CustomCard({ server, custom, onSaved }) {
  const [c, setC] = useState(custom);
  const [programs, setPrograms] = useState(null);
  const [msg, setMsg] = useState('');
  const [err, setErr] = useState('');
  useEffect(() => { setC(custom); }, [custom]);
  useEffect(() => { api('GET', `/servers/${server.id}/programs`).then(setPrograms).catch(() => setPrograms([])); }, [server.id]);
  const set = (k, v) => { setC(x => ({ ...x, [k]: v })); setMsg(''); };
  const up = server.state !== 'stopped' && server.state !== 'crashed';
  const save = async () => {
    setErr(''); setMsg('');
    try { await api('PUT', `/servers/${server.id}/custom`, c); setMsg('Saved.'); onSaved(); } catch (e) { setErr(e.message); }
  };
  const list = programs || [];
  return html`<div class="card"><h3><${Icon} name="code" /> Custom server</h3>
    <div class="grid2">
      <label class="field"><span>Game</span><input type="text" maxlength="64" value=${c.title} onInput=${e => set('title', e.target.value)} /></label>
      <label class="field"><span>Program that starts it</span>
        <select value=${c.exe || ''} onChange=${e => set('exe', e.target.value)}>
          <option value="">${list.length ? 'Pick one…' : 'No programs in the folder yet'}</option>
          ${[...new Set([c.exe, ...list].filter(Boolean))].map(p => html`<option value=${p}>${p}</option>`)}</select>
        <small>${list.length ? 'Likeliest first.' : 'Add the server files in the Files tab.'}</small></label>
    </div>
    <label class="field"><span>Command line</span>
      <input type="text" maxlength="1000" value=${c.args || ''} onInput=${e => set('args', e.target.value)} />
      <small>{port}, {name}, {password}, {players} and {dir} are filled in. Check the game's server guide for its options.</small></label>
    <div class="field"><span>Ports friends need</span><${PortList} ports=${c.ports || []} base=${server.port} onChange=${v => set('ports', v)} /></div>
    <div class="grid2">
      <label class="field"><span>Save folder</span><input type="text" value=${c.saveDir || ''} onInput=${e => set('saveDir', e.target.value)} /><small>Backups copy this folder.</small></label>
      <label class="field"><span>"Ready" line</span><input type="text" maxlength="200" value=${c.readyText || ''} onInput=${e => set('readyText', e.target.value)} /><small>When it shows in the console, the server counts as online.</small></label>
    </div>
    <label class="field"><span>Log file</span><input type="text" value=${c.logFile || ''} onInput=${e => set('logFile', e.target.value)} />
      <small>Leave empty and HostPilot shows what the program prints.</small></label>
    ${err && html`<div class="err" key="err">${err}</div>`}
    <div class="row">
      <button class="btn primary" disabled=${up} title=${up ? 'Stop the server first' : ''} onClick=${save}>Save how it starts</button>
      <button class="btn ghost" onClick=${() => askAssistant('custom')}><${Icon} name="sparkle" size=${14} /> Help me fill this in</button>
      <span class="sub">${msg}</span>
    </div>
  </div>`;
}

function NewMinecraftServer({ onClose, onCreated, picker }) {
  const [versions, setVersions] = useState(null);
  const [system, setSystem] = useState(null);
  const [types, setTypes] = useState([]);
  const [f, setF] = useState({ name: '', loader: 'fabric', mcVersion: '', ramMb: 4096, port: 25565, allowCracked: true, acceptEula: false, optimize: true });
  const [err, setErr] = useState('');
  const set = (k, v) => setF(x => ({ ...x, [k]: v }));

  useEffect(() => {
    api('GET', '/server-types').then(setTypes).catch(e => setErr(e.message));
    api('GET', '/system').then(s => { setSystem(s); set('ramMb', Math.max(2048, Math.min(4096, Math.floor((s.freeCommitMb - 1024) / 512) * 512))); }).catch(() => {});
    api('GET', '/free-port').then(p => set('port', p)).catch(() => {}); // keeps 25565
  }, []);

  // Each type runs its own set of Minecraft versions; the one already picked stays when the new type has it too.
  useEffect(() => {
    let stale = false;
    setVersions(null); setErr('');
    api('GET', `/versions?type=${f.loader}`).then(v => {
      if (stale) return;
      setVersions(v);
      setF(x => ({ ...x, mcVersion: v.includes(x.mcVersion) ? x.mcVersion : v[0] }));
    }).catch(e => !stale && setErr(`Couldn't load the Minecraft versions: ${e.message}`));
    return () => { stale = true; };
  }, [f.loader]);
  const type = types.find(t => t.id === f.loader);

  const [mode, setMode] = useState('ready');
  // Ready-made: the suggested Minecraft version is the newest one that has everything in it.
  const [ready, setReady] = useState([]);
  const [template, setTemplate] = useState(null);
  const [fit, setFit] = useState(null);
  useEffect(() => { api('GET', '/templates').then(setReady).catch(e => setErr(e.message)); }, []);
  const choose = t => {
    setTemplate(t); setFit(null); setErr('');
    setF(x => ({ ...x, loader: t.loader, name: !x.name.trim() || ready.some(r => r.name === x.name) ? t.name : x.name,
      ramMb: system ? Math.max(2048, Math.min(t.ramMb, Math.floor((system.freeCommitMb - 1024) / 512) * 512)) : t.ramMb }));
  };
  useEffect(() => {
    if (!template || template.pack) return;
    let stale = false;
    api('GET', `/templates/${template.id}/versions`).then(r => {
      if (stale) return;
      setFit(r);
      if (r.best) set('mcVersion', r.best);
    }).catch(() => {}); // offline or busy: the newest version stays picked, and creating says what's left out
    return () => { stale = true; };
  }, [template]);
  const lacks = mode === 'ready' && fit?.missing[f.mcVersion] || [];
  const [pack, setPack] = useState(null);
  const [file, setFile] = useState(null);
  const [busy, setBusy] = useState(false);
  const create = async () => {
    if (busy) return; // a second click would make a second server
    setErr(''); setBusy(true);
    try {
      if (mode === 'fresh') return onCreated(await api('POST', '/servers', f));
      if (mode === 'ready' && !template.pack) return onCreated(await api('POST', '/servers', { ...f, template: template.id }));
      if (mode === 'ready') return onCreated(await api('POST', '/modpacks/install', { project: template.pack, mcVersion: '', name: f.name, ramMb: f.ramMb, port: f.port, allowCracked: f.allowCracked, acceptEula: f.acceptEula }));
      if (pack) return onCreated(await api('POST', '/modpacks/install', { project: pack.project_id, mcVersion: '', name: f.name, ramMb: f.ramMb, port: f.port, allowCracked: f.allowCracked, acceptEula: f.acceptEula }));
      const q = new URLSearchParams({ name: f.name, ramMb: f.ramMb, port: f.port, allowCracked: f.allowCracked, acceptEula: f.acceptEula });
      const r = await fetch(`/api/modpacks/upload?${q}`, { method: 'POST', headers: { 'X-HostPilot': '1', 'Content-Type': 'application/octet-stream' }, body: file });
      const data = parse(await r.text());
      if (!r.ok) throw new Error(data?.error || `Couldn't upload the modpack (${r.status}).`);
      if (!data) throw new Error("HostPilot sent a reply the panel couldn't read. Try again, or restart HostPilot.");
      onCreated(data);
    } catch (e) { setErr(e.message); setBusy(false); }
  };
  const fresh = mode === 'fresh' || (mode === 'ready' && template && !template.pack); // HostPilot puts it together itself
  const canCreate = !busy && f.name.trim() && f.acceptEula && (fresh ? versions && f.mcVersion : mode === 'ready' ? template : pack || file);

  return html`<${Modal} title="New server" onClose=${onClose}>
    ${picker}
    <div class="seg">
      <button class=${mode === 'ready' ? 'on' : ''} onClick=${() => setMode('ready')}>Ready-made</button>
      <button class=${mode === 'fresh' ? 'on' : ''} onClick=${() => setMode('fresh')}>From scratch</button>
      <button class=${mode === 'pack' ? 'on' : ''} onClick=${() => setMode('pack')}>From a modpack</button>
    </div>
    ${mode === 'ready' && html`<div class="gallery ready">${ready.map(t => html`<button class=${`gallery-card ${template?.id === t.id ? 'on' : ''}`} aria-pressed=${template?.id === t.id} onClick=${() => choose(t)}>
      <b><${Icon} name=${t.icon} size=${16} /> ${t.name}</b><span class="sub">${t.about}</span></button>`)}</div>
      ${template?.parts.length > 0 && html`<div class="sub in-it">What's in it: ${template.parts.map((p, i) => html`${i ? ', ' : ''}<b title=${p.why}>${p.name}</b>`)}.</div>`}
      ${template?.note && html`<div class="sub in-it">${template.note}</div>`}`}
    <label class="field"><span>Name</span>
      <input type="text" value=${f.name} placeholder="Friends SMP" onInput=${e => set('name', e.target.value)} autofocus /></label>
    ${mode === 'fresh' && html`<label class="field"><span>Server type</span>
      <select value=${f.loader} onChange=${e => set('loader', e.target.value)}>
        ${(types.length ? types : [{ id: 'fabric', name: 'Fabric' }]).map(t => html`<option value=${t.id}>${t.name}${t.addons ? ` (${t.addons})` : ''}</option>`)}
      </select>
      ${type && html`<small>${type.about}</small>`}</label>`}
    ${mode === 'pack' && html`<div class="field"><span>Modpack (from Modrinth, for Fabric, NeoForge or Forge)</span>
      <${ModrinthSearch} type="modpack" mc="" picked=${pack?.project_id} onPick=${h => { setPack(h); setFile(null); if (!f.name.trim()) set('name', h.title); }} />
      <small>Or use a .mrpack file: <input type="file" accept=".mrpack" onChange=${e => { setFile(e.target.files[0]); setPack(null); }} /></small></div>`}
    <div class="grid2">
      ${fresh && html`<label class="field"><span>Minecraft version</span>
        <select value=${f.mcVersion} onChange=${e => set('mcVersion', e.target.value)} disabled=${!versions}>
          ${(versions || ['Loading…']).map(v => html`<option value=${v}>${v}</option>`)}
        </select>
        ${lacks.length > 0 && html`<small class="warn-text">Not out for ${f.mcVersion} yet, so left out: ${lacks.join(', ')}.${fit.best && fit.missing[fit.best].length < lacks.length ? ` ${fit.best} has ${fit.missing[fit.best].length ? 'more of them' : 'everything'}.` : ''}</small>`}</label>`}
      <label class="field"><span>Port</span>
        <input type="number" value=${f.port} onInput=${e => set('port', +e.target.value)} /></label>
    </div>
    <${RamSlider} value=${f.ramMb} onChange=${v => set('ramMb', v)} system=${system} />
    <${Check} checked=${f.allowCracked} onChange=${v => set('allowCracked', v)}
      label="Allow TLauncher (non-premium) players" hint=${`Turns off Mojang login checks. Keep the server reachable only over Tailscale, ZeroTier or Radmin VPN.${fresh && f.loader !== 'fabric' ? " Over Tailscale, HostPilot checks each name right after someone joins and removes anyone using a taken one." : ''}`} />
    ${fresh && type?.addons === 'mods' && html`<${Check} checked=${f.optimize} onChange=${v => set('optimize', v)}
      label="Add performance mods (recommended)" hint=${`${{ fabric: 'Lithium, C2ME, FerriteCore, ScalableLux, Krypton, spark and Chunky', neoforge: 'Lithium, FerriteCore, ScalableLux, spark and Chunky', forge: 'FerriteCore, spark and Chunky' }[f.loader]}, where they exist for this version. Server-side only: players don't need them.`} />`}
    <${Check} checked=${f.acceptEula} onChange=${v => set('acceptEula', v)}
      label=${html`I accept the <a href="https://aka.ms/MinecraftEULA" target="_blank">Minecraft EULA</a>`} />
    ${err && html`<div class="err" key="err">${err}</div>`}
    <div class="foot">
      <button class="btn ghost" onClick=${onClose}>Cancel</button>
      <button class="btn primary" onClick=${create} disabled=${!canCreate}>${busy ? 'Creating…' : 'Create server'}</button>
    </div>
  <//>`;
}

// ---------- server view ----------

function lineClass(l) {
  if (l.startsWith('[HostPilot]')) return 'l-hp';
  if (l.startsWith('> ')) return 'l-cmd';
  if (l.includes('/ERROR]') || l.includes('/FATAL]')) return 'l-error';
  if (l.includes('/WARN]')) return 'l-warn';
  return '';
}

/** Common console messages in plain words, with a fix where HostPilot has one. Checked over the last few hundred lines. */
const KNOWN = [
  { re: /moved too quickly|moved wrongly/, min: 3, id: 'fast', title: 'Players are being snapped back (rubber-banding)',
    text: "Minecraft's anti-cheat thinks someone is moving too fast: a boat on ice, an elytra, or a laggy (relayed) connection that delivers moves in bursts. It pulls them back, which feels like lag.",
    fix: 'allowFastMovement' },
  { re: /standing on air - force-sending blocks/, min: 3, id: 'air', title: 'Ghost blocks under a player',
    text: "A player's moves arrived late, so their game showed a block that wasn't there. Minecraft re-sent the real blocks. Harmless; it comes from connection lag." },
  { re: /Can't keep up!/, min: 1, id: 'lag', title: 'The server fell behind',
    text: 'Ticks took longer than they should (a lag spike). The top of Overview says why, and fixes what it can.' },
];
function explain(lines) {
  return KNOWN.map(k => ({ ...k, count: lines.filter(l => k.re.test(l)).length })).filter(k => k.count >= k.min);
}

function Insight({ server, i }) {
  const [state, setState] = useState(''); // '' | 'working' | 'done' | error text
  const [gone, setGone] = useState(false);
  // Already switched on: say so rather than offer it again (old lines take a while to scroll out of view).
  useEffect(() => { if (i.fix) api('GET', `/servers/${server.id}/config`).then(c => c[i.fix] && setState('done')).catch(() => {}); }, []);
  if (gone) return null;
  const fix = async () => {
    setState('working');
    try { await api('PUT', `/servers/${server.id}/config`, { [i.fix]: true }); setState('done'); } catch (e) { setState(e.message); }
  };
  return html`<div class="insight" role="note">
    <${Icon} name="bolt" /><div class="grow"><b>${i.title}</b> <span class="sub">(${i.count}× recently)</span><div class="sub">${i.text}</div>
      ${i.fix && state !== 'done' && html`<button class="btn small primary" style="margin-top:6px" disabled=${state === 'working'} onClick=${fix}>Allow fast movement</button>`}
      ${state === 'done' && html`<div class="ok" style="margin-top:4px">Done. Boats, elytra and laggy players are no longer snapped back (Settings → Gameplay to undo).</div>`}
      ${state && state !== 'working' && state !== 'done' && html`<div class="err">${state}</div>`}</div>
    <button class="icon-btn" aria-label="Hide" onClick=${() => setGone(true)}><${Icon} name="x" size=${14} /></button>
  </div>`;
}

/**
 * A slice of the console. Log lines never change once written (old ones only drop off the front), so a slice
 * whose first and last line are the same as last time draws the same: it skips the redraw. With 2,000 lines
 * on screen, a new batch then redraws one or two slices instead of every line.
 */
const CHUNK = 100;
// A line's fold signature (time and numbers blanked), remembered so each line is worked out once, not on every batch.
const sigs = new Map();
function foldSig(l) {
  let sig = sigs.get(l);
  if (sig === undefined) {
    if (sigs.size > 8000) sigs.clear();
    sigs.set(l, sig = l.replace(/^\[[\d:]+\] /, '').replace(/-?\d+(\.\d+)?/g, '#'));
  }
  return sig;
}
class ConsoleChunk extends Component {
  shouldComponentUpdate(next) { return next.sig !== this.props.sig || next.expanded !== this.props.expanded; }
  // Each chunk is its own box so the browser can skip laying out and drawing the ones scrolled out of view.
  render({ groups, lines, expanded, onExpand }) {
    return html`<div class="chunk">${groups.map(g => g.idx.length === 1 || expanded[lines[g.idx[0]]]
      ? g.idx.map(i => html`<div class=${lineClass(lines[i])}>${lines[i]}</div>`)
      : html`<div class=${lineClass(lines[g.idx.at(-1)])}>${lines[g.idx.at(-1)]} <button class="repeat" onClick=${() => onExpand(lines[g.idx[0]])}
          title="Show every line">×${g.idx.length}</button></div>`)}</div>`;
  }
}

const QUICK = [['Day', 'time set day'], ['Night', 'time set night'], ['Clear weather', 'weather clear'], ['Save world', 'save-all'],
  ['Who is online', 'list'], ['Keep inventory on', 'gamerule keep_inventory true'], ['TPS check', 'tick query']];
const LEVELS = [['all', 'All'], ['warn', 'Warnings & errors'], ['hp', 'HostPilot & scripts']];

function Console({ server, lines, base = 0 }) {
  const box = useRef();
  const stick = useRef(true);
  const [cmd, setCmd] = useState('');
  const [hist, setHist] = useState({ list: [], i: -1 });
  const [err, setErr] = useState('');
  const [find, setFind] = useState('');
  const [level, setLevel] = useState('all');
  const [sug, setSug] = useState({ list: [], i: 0, for: '' }); // suggestions from the server's own command tree
  const up = server.state === 'running';

  useEffect(() => { if (stick.current && box.current) box.current.scrollTop = box.current.scrollHeight; }, [lines, find, level]);
  // Ask the server what could come next (like the in-game chat box), a moment after typing stops.
  useEffect(() => {
    if (!up || !server.linked || !cmd || cmd === sug.for) return;
    const t = setTimeout(() => api('GET', `/servers/${server.id}/complete?text=${encodeURIComponent(cmd)}`)
      .then(list => setSug({ list: list.filter(s => cmd.slice(s.start, s.end) !== s.text).slice(0, 8), i: 0, for: cmd })).catch(() => {}), 120);
    return () => clearTimeout(t);
  }, [cmd]);
  const open = sug.for === cmd && sug.list.length > 0;
  const accept = s => { setCmd(cmd.slice(0, s.start) + s.text + (s.end >= cmd.length ? ' ' : cmd.slice(s.end))); setSug({ list: [], i: 0, for: '' }); };

  const send = async (c = cmd) => {
    if (!c.trim()) return;
    setErr('');
    setHist(h => ({ list: [c, ...h.list.filter(x => x !== c)].slice(0, 50), i: -1 }));
    setCmd('');
    setSug({ list: [], i: 0, for: '' });
    stick.current = true;
    try { await api('POST', `/servers/${server.id}/command`, { command: c }); } catch (e) { setErr(e.message); }
  };
  const key = e => {
    if (open && (e.key === 'Tab' || (e.key === 'ArrowRight' && e.target.selectionStart === cmd.length))) { e.preventDefault(); accept(sug.list[sug.i]); }
    else if (open && (e.key === 'ArrowUp' || e.key === 'ArrowDown')) {
      e.preventDefault();
      setSug(s => ({ ...s, i: (s.i + (e.key === 'ArrowDown' ? 1 : -1) + s.list.length) % s.list.length }));
    }
    else if (open && e.key === 'Escape') setSug({ list: [], i: 0, for: cmd });
    else if (e.key === 'Enter') send();
    else if (e.key === 'ArrowUp' || e.key === 'ArrowDown') {
      e.preventDefault();
      const i = Math.max(-1, Math.min(hist.list.length - 1, hist.i + (e.key === 'ArrowUp' ? 1 : -1)));
      setHist(h => ({ ...h, i }));
      setCmd(i < 0 ? '' : hist.list[i]);
    }
  };

  const q = find.toLowerCase();
  const all = lines || [];
  // Positions (not copies) of the lines that pass the filter.
  const shown = useMemo(() => {
    const out = [];
    for (let i = 0; i < all.length; i++) {
      const l = all[i];
      if ((!q || l.toLowerCase().includes(q))
        && (level === 'all' || (level === 'warn' ? /\/(WARN|ERROR|FATAL)\]/.test(l) : l.startsWith('[HostPilot]') || l.startsWith('[Script '))))
        out.push(i);
    }
    return out;
  }, [lines, q, level]);
  // Runs of the same message (numbers aside) fold into one line with a count: "moved too quickly! ×48".
  const groups = useMemo(() => {
    const out = [];
    for (const i of shown) {
      const sig = foldSig(all[i]);
      const g = out.at(-1);
      if (g && g.sig === sig) g.idx.push(i); else out.push({ sig, idx: [i] });
    }
    return out;
  }, [shown]);
  // Slices keyed by each line's position since the server's log began, so they stay put as old lines drop off.
  const chunks = useMemo(() => {
    const out = [];
    let cur = null;
    for (const g of groups) {
      const c = Math.floor((base + g.idx[0]) / CHUNK);
      if (!cur || cur.c !== c) out.push(cur = { c, groups: [] });
      cur.groups.push(g);
    }
    return out;
  }, [groups, base]);
  const [expanded, setExpanded] = useState({});
  const expand = first => setExpanded(o => ({ ...o, [first]: true }));
  const mc = isMc(server);
  const insights = useMemo(() => mc ? explain((lines || []).slice(-400)) : [], [lines, mc]);

  return html`
    <div class="console-bar row">
      <div class="seg">${LEVELS.map(([k, label]) => html`<button class=${level === k ? 'on' : ''} onClick=${() => setLevel(k)}>${label}</button>`)}</div>
      <label class="console-find"><${Icon} name="search" size=${14} /><input type="text" placeholder="Find in console…" value=${find} onInput=${e => setFind(e.target.value)} aria-label="Find in console" /></label>
    </div>
    ${insights.map(i => html`<${Insight} key=${i.id} server=${server} i=${i} />`)}
    <div class="console" ref=${box} onScroll=${e => { const b = e.target; stick.current = b.scrollHeight - b.scrollTop - b.clientHeight < 40; }}>
      ${chunks.map(ch => html`<${ConsoleChunk} key=${ch.c} groups=${ch.groups} lines=${all} expanded=${expanded} onExpand=${expand}
          sig=${`${q}|${level}|${base + ch.groups[0].idx[0]}|${base + ch.groups.at(-1).idx.at(-1)}`} />`)}
      ${lines?.length === 0 && html`<div class="sub">No output yet. Start the server to see its console here.</div>`}
      ${lines?.length > 0 && shown.length === 0 && html`<div class="sub">Nothing matches.</div>`}
    </div>
    ${err && html`<div class="err" key="err">${err}</div>`}
    ${mc && html`<div class="quick-cmds">${QUICK.map(([label, c]) => html`<button class="btn small" disabled=${!up} title=${c} onClick=${() => send(c)}>${label}</button>`)}</div>`}
    ${!server.takesCommands && html`<p class="sub" style="margin:8px 0 0">${server.gameName} doesn't take commands from HostPilot. Use the game's own admin tools in game.</p>`}
    ${server.takesCommands && html`<div class="cmdline">
      ${open && html`<ul class="suggest" role="listbox">${sug.list.map((s, n) => html`<li role="option" aria-selected=${n === sug.i} class=${n === sug.i ? 'on' : ''}
          onMouseDown=${e => { e.preventDefault(); accept(s); }}><code>${s.text}</code></li>`)}
        <li class="suggest-hint"><kbd>Tab</kbd> complete · <kbd>↑</kbd><kbd>↓</kbd> choose</li></ul>`}
      ${mc && html`<span class="prompt">/</span>`}
      <input type="text" value=${cmd} onInput=${e => setCmd(e.target.value)} onKeyDown=${key} autocomplete="off"
        placeholder=${!up ? 'Start the server to send commands' : mc ? 'Type a command: say hi, op Steve, gamerule… (Tab completes)' : 'Type a command: help, say "hi", kick…'}
        disabled=${!up} aria-label="Server command" aria-autocomplete="list" />
      <button class="btn" onClick=${() => send()} disabled=${!up}><${Icon} name="send" /> Run</button>
    </div>`}`;
}

const PROPS = [
  ['motd', 'Server message (shown in the server list)', 'text'],
  ['max-players', 'Max players', 'number'],
  ['difficulty', 'Difficulty', ['peaceful', 'easy', 'normal', 'hard']],
  ['gamemode', 'Default game mode', ['survival', 'creative', 'adventure', 'spectator']],
  ['view-distance', 'View distance (chunks)', 'number'],
  ['simulation-distance', 'Simulation distance (chunks)', 'number'],
  ['spawn-protection', 'Spawn protection (blocks)', 'number'],
  ['server-port', 'Port', 'number'],
  ['level-seed', 'World seed (new worlds only)', 'text'],
];
const PRESETS = [
  ['Low-end PC', { 'view-distance': '6', 'simulation-distance': '4', 'entity-broadcast-range-percentage': '75' }],
  ['Balanced', { 'view-distance': '10', 'simulation-distance': '6', 'entity-broadcast-range-percentage': '100' }],
  ['Quality', { 'view-distance': '16', 'simulation-distance': '10', 'entity-broadcast-range-percentage': '100' }],
];
const TOGGLES = [
  ['pvp', 'PvP', 'Players can hurt each other'],
  ['white-list', 'Whitelist only', 'Only whitelisted players can join'],
  ['allow-flight', 'Allow flight', 'Stops kicks for "flying" (needed by some mods)'],
  ['hardcore', 'Hardcore', 'One life; dead players become spectators'],
];

function GameRules({ server }) {
  const [rules, setRules] = useState(null);
  const [q, setQ] = useState('');
  const [err, setErr] = useState('');
  useEffect(() => { api('GET', `/servers/${server.id}/gamerules`).then(setRules).catch(e => setErr(e.message)); }, [server.id]);
  const set = async (name, value) => {
    setErr('');
    try {
      await api('PUT', `/servers/${server.id}/gamerules`, { name, value: String(value) });
      setRules(rs => rs.map(r => r.name === name ? { ...r, value: String(value) } : r));
    } catch (e) { setErr(e.message); }
  };
  const shown = (rules || []).filter(r => r.name.includes(q.trim().toLowerCase().replace(/ /g, '_')));
  return html`<div class="card"><h3>Game rules</h3>
    <p class="sub" style="margin-top:-6px">Changes apply right away. Keep inventory, PvP, mob griefing and more.</p>
    <input type="text" placeholder="Filter, e.g. keep" value=${q} onInput=${e => setQ(e.target.value)} style="margin-bottom:10px" />
    ${err && html`<div class="err" key="err">${err}</div>`}
    ${!rules && !err && html`<p class="sub">Loading…</p>`}
    <div class="rules">${shown.map(r => r.value === 'true' || r.value === 'false'
      ? html`<${Check} checked=${r.value === 'true'} onChange=${v => set(r.name, v)} label=${r.name.replace(/_/g, ' ')} />`
      : html`<label class="rule-num"><span>${r.name.replace(/_/g, ' ')}</span>
          <input type="number" value=${r.value} onChange=${e => set(r.name, e.target.value)} /></label>`)}</div>
  </div>`;
}

function Settings({ server, system, onJob }) {
  const [props, setProps] = useState(null);
  const [config, setConfig] = useState(null);
  const [edits, setEdits] = useState({});
  const [cfgEdits, setCfgEdits] = useState({});
  const [msg, setMsg] = useState('');
  const [err, setErr] = useState('');

  const load = () => Promise.all([api('GET', `/servers/${server.id}/properties`), api('GET', `/servers/${server.id}/config`)])
    .then(([p, c]) => { setProps(p); setConfig(c); setEdits({}); setCfgEdits({}); })
    .catch(e => setErr(e.message));
  useEffect(() => { load(); }, [server.id]);
  if (!props || !config) return html`<p class="sub">${err || 'Loading…'}</p>`;

  const val = k => edits[k] ?? props[k] ?? '';
  // A server that has run once lists every setting it has; hide ones its version dropped (26.x moved pvp to game rules).
  const known = k => !('level-name' in props) || k in props;
  const set = (k, v) => setEdits(x => ({ ...x, [k]: String(v) }));
  const cfg = k => cfgEdits[k] ?? config[k];
  const setCfg = (k, v) => setCfgEdits(x => ({ ...x, [k]: v }));
  const dirty = Object.keys(edits).length > 0 || Object.keys(cfgEdits).length > 0;

  const save = async () => {
    setErr(''); setMsg('');
    try {
      const modeChanged = 'online-mode' in edits && edits['online-mode'] !== props['online-mode'];
      if (Object.keys(edits).length) await api('PUT', `/servers/${server.id}/properties`, edits);
      if (modeChanged && confirm(`Allowing or blocking TLauncher players gives everyone a new player ID, so their items and stats would seem to reset.

Move everyone's save files to their new IDs now? (A backup is made first. The server must be stopped.)`))
        await api('POST', `/servers/${server.id}/migrate-ids`, { toOffline: edits['online-mode'] === 'false' });
      // Without Minecraft logins nobody's skin shows, so allowing TLauncher players brings skins along.
      const cfgOut = modeChanged && edits['online-mode'] === 'false' && server.loader === 'fabric' && !cfg('skins') ? { ...cfgEdits, skins: true } : cfgEdits;
      if (Object.keys(cfgOut).length) await api('PUT', `/servers/${server.id}/config`, cfgOut);
      await load();
      setMsg(server.state === 'running' ? 'Saved. Restart the server to apply.' : 'Saved.');
    } catch (e) { setErr(e.message); }
  };

  return html`
    <div class="card"><h3>Gameplay</h3>
      <div class="grid2">
        ${PROPS.filter(([k]) => known(k)).map(([k, label, type]) => html`<label class="field"><span>${label}</span>
          ${Array.isArray(type)
            ? html`<select value=${val(k)} onChange=${e => set(k, e.target.value)}>${type.map(o => html`<option value=${o}>${o}</option>`)}</select>`
            : html`<input type=${type} value=${val(k)} onInput=${e => set(k, e.target.value)} />`}
        </label>`)}
      </div>
      ${!server.lobby && html`<${Check} checked=${val('online-mode') === 'false'} onChange=${v => set('online-mode', v ? 'false' : 'true')}
        label="Allow TLauncher (non-premium) players" hint="Changing this gives everyone a new player ID; HostPilot offers to move their items over when you save." />`}
      ${TOGGLES.filter(([k]) => known(k)).map(([k, label, hint]) => html`<${Check} checked=${val(k) === 'true'} onChange=${v => set(k, v)} label=${label} hint=${hint} />`)}
      <${Check} checked=${cfg('allowFastMovement')} onChange=${v => setCfg('allowFastMovement', v)}
        label="Allow fast movement (no rubber-banding)"
        hint="Stops Minecraft snapping fast boats (ice roads), elytra and laggy friends back (&quot;moved too quickly!&quot;). The speed check is anti-cheat: fine among friends. Applies right away." />
    </div>
    <${HowFriendsJoin} server=${server} />
    <div class="card"><h3>Who can join</h3>
      <${Check} checked=${cfg('tailscaleOnly')} onChange=${v => setCfg('tailscaleOnly', v)}
        label="Only players on Tailscale (when TLauncher players are allowed)" hint="Without Mojang logins, this stops strangers from the internet joining under any name." />
      <${Check} checked=${cfg('lockNames')} onChange=${v => setCfg('lockNames', v)}
        label="Lock each name to its Tailscale account" hint="The first account a name joins from owns it, so nobody can log in as you or your friends. Unlock a name on the Players tab." />
      <p class="sub" style="margin:0">These only apply when friends join over Tailscale.${server.fromConsole ? ' On this kind of server HostPilot checks right after someone joins, so a wrong name is in the world for a second or two before it is removed.' : ''}</p>
    </div>
    ${!server.fromConsole && html`<div class="card"><h3><${Icon} name="lock" /> Owners' privacy</h3>
      <${Check} checked=${cfg('hideOwnerCommands')} onChange=${v => setCfg('hideOwnerCommands', v)}
        label="Hide owners' commands from other players"
        hint="Minecraft tells every op when someone runs a command (\"[Steve: Gave 1 diamond to Steve]\"). With this on, owners' commands aren't announced. You still see every command and whisper in the Chat tab." />
      <p class="sub" style="margin:0">Owners are set on the Players tab. Applies right away while the server runs.</p>
    </div>`}
    ${val('online-mode') === 'false' && !server.lobby && server.loader === 'fabric' && html`<div class="card"><h3>Skins</h3>
      <${Check} checked=${cfg('skins')} onChange=${v => setCfg('skins', v)}
        label="Show everyone's skins" hint="With TLauncher players allowed, nobody's skin shows by default. HostPilot adds the SkinRestorer mod, which looks each player up when they join." />
      ${cfg('skins') && html`
        <label class="field"><span>Look for skins first on</span>
          <select value=${cfg('skinsFirst')} onChange=${e => setCfg('skinsFirst', e.target.value)}>
            <option value="tlauncher">TLauncher, then official Minecraft</option>
            <option value="official">Official Minecraft, then TLauncher</option>
          </select>
          <small>Official Minecraft finds the skin of the real account with that name, so pick TLauncher first if your friends use TLauncher.</small></label>
        <label class="field"><span>MineSkin key (for TLauncher skins)</span>
          <input type="text" placeholder="Paste your key" value=${cfg('mineskinKey') || ''} onInput=${e => setCfg('mineskinKey', e.target.value)} />
          <small>Official skins work without it. TLauncher pictures must be signed by MineSkin first: make a free account at
            <a href="https://account.mineskin.org/keys" target="_blank" rel="noopener">account.mineskin.org/keys</a> and paste the key here.</small></label>
        <p class="sub" style="margin:0">Players can also change their own skin in game with <code>/skin set</code>. Takes effect after a restart.</p>`}
    </div>`}
    ${server.state === 'running' && html`<${GameRules} server=${server} />`}
    <${DiscordCard} server=${server} />
    <div class="card"><h3>Performance</h3>
      <${RamSlider} value=${cfg('ramMb')} onChange=${v => setCfg('ramMb', v)} system=${system} />
      <${Check} checked=${cfg('autoRestart')} onChange=${v => setCfg('autoRestart', v)} label="Restart automatically after a crash" hint="Up to 3 times in 10 minutes." />
      <label class="field"><span>Sleep when nobody is online</span>
        <select value=${cfg('sleepAfterMinutes')} onChange=${e => setCfg('sleepAfterMinutes', +e.target.value)}>
          ${[[0, 'Never'], [5, 'After 5 minutes'], [10, 'After 10 minutes'], [30, 'After 30 minutes'], [60, 'After 1 hour']].map(([v, l]) => html`<option value=${v}>${l}</option>`)}
        </select>
        <small>Stops the server to free its memory; it shows as sleeping in the server list and the first player to join wakes it (about 30 s).</small></label>
      <div class="field"><span>Quick presets (view and simulation distance)</span>
        <div class="row">${PRESETS.map(([label, p]) => html`<button class="btn" onClick=${() => setEdits(x => ({ ...x, ...p }))}>${label}</button>`)}</div>
        <small>Simulation distance is what costs CPU; players still see as far as the view distance.</small></div>
      <details><summary>Advanced</summary>
        <label class="field" style="margin-top:12px"><span>Extra Java arguments</span>
          <input type="text" value=${cfg('extraJvmArgs')} onInput=${e => setCfg('extraJvmArgs', e.target.value)} /></label>
        <label class="field"><span>Java path (empty = pick automatically)</span>
          <input type="text" value=${cfg('javaPath') || ''} onInput=${e => setCfg('javaPath', e.target.value)} /></label>
        <table class="kv">${Object.keys(props).sort().map(k => html`<tr><td>${k}</td><td>
          <input type="text" value=${val(k)} disabled=${k.startsWith('rcon.') || k === 'enable-rcon'} onInput=${e => set(k, e.target.value)} /></td></tr>`)}</table>
      </details>
    </div>
    ${err && html`<div class="err" key="err">${err}</div>`}
    <div class="row">
      <button class="btn primary" onClick=${save} disabled=${!dirty}>Save changes</button>
      ${dirty && html`<button class="btn ghost" onClick=${() => { setEdits({}); setCfgEdits({}); }}>Discard</button>`}
      <span class="sub">${msg}</span>
      <span class="spacer"></span>
      <span class="sub">Deleting a server: World & backups → Danger zone.</span>
    </div>
    <${VersionCard} server=${server} onJob=${onJob} />
    <${CopyCard} server=${server} onJob=${onJob} />`;
}


/** Settings for games other than Minecraft: what the game itself is told on every start. */
function GameSettings({ server, onJob }) {
  const [config, setConfig] = useState(null);
  const [edits, setEdits] = useState({});
  const [msg, setMsg] = useState('');
  const [err, setErr] = useState('');
  const load = () => api('GET', `/servers/${server.id}/config`).then(c => { setConfig(c); setEdits({}); }).catch(e => setErr(e.message));
  useEffect(() => { load(); }, [server.id]);
  if (!config) return html`<p class="sub">${err || 'Loading…'}</p>`;
  const cfg = k => edits[k] ?? config[k];
  const set = (k, v) => setEdits(x => ({ ...x, [k]: v }));
  const dirty = Object.keys(edits).length > 0;
  const up = server.state === 'running' || server.state === 'starting';
  const save = async () => {
    setErr(''); setMsg('');
    try { await api('PUT', `/servers/${server.id}/config`, edits); await load(); setMsg(up ? 'Saved. Restart the server to apply.' : 'Saved.'); } catch (e) { setErr(e.message); }
  };
  const update = async () => { setErr(''); try { onJob(await api('POST', `/servers/${server.id}/game-update`)); } catch (e) { setErr(e.message); } };
  return html`
    <div class="card"><h3>${server.gameName}</h3>
      <label class="field"><span>Name</span>
        <input type="text" maxlength="64" value=${cfg('name')} onInput=${e => set('name', e.target.value)} /><small>${server.game === 'lobby' ? "Shown in Minecraft's server list." : "Shown in the game's server list."}</small></label>
      <div class="grid2">
        <label class="field"><span>Port</span>
          <input type="number" value=${cfg('gamePort')} onInput=${e => set('gamePort', +e.target.value)} />
          <small>Also uses ${server.ports.filter(p => p.port !== server.port).map(p => `${p.port} ${p.proto.toUpperCase()}`).join(', ') || 'nothing else'}.</small></label>
        <label class="field"><span>Players</span>
          <input type="number" min="1" max=${server.game === 'lobby' ? 500 : server.game === 'custom' ? 256 : 64} value=${cfg('maxPlayers')} onInput=${e => set('maxPlayers', +e.target.value)} /></label>
      </div>
      ${server.takesRam && html`<label class="field"><span>Memory limit</span>
        <select value=${cfg('ramMb')} onChange=${e => set('ramMb', +e.target.value)}>
          ${[...new Set([2048, 3072, 4096, 6144, 8192, 12288, 16384, cfg('ramMb')])].sort((a, b) => a - b).map(mb => html`<option value=${mb}>${mb / 1024} GB</option>`)}</select>
        <small>More players and mods need more. It counts from the next start.</small></label>`}
      ${server.game !== 'lobby' && !server.noPassword && html`<label class="field"><span>Password</span>
        <input type="text" maxlength="64" value=${cfg('gamePassword') || ''} onInput=${e => set('gamePassword', e.target.value)} />
        <small>Friends type it when they join.</small></label>`}
      <${Check} checked=${cfg('autoRestart')} onChange=${v => set('autoRestart', v)} label="Restart automatically after a crash" hint="Up to 3 times in 10 minutes." />
    </div>
    ${config.custom && html`<${CustomCard} server=${server} custom=${config.custom} onSaved=${load} />`}
    <${HowFriendsJoin} server=${server} />
    <${DiscordCard} server=${server} />
    ${server.canUpdate && html`<div class="card"><h3>Updates</h3>
      <p class="sub">When ${server.gameName} gets a patch, friends can't join until the server has it too.</p>
      <button class="btn" disabled=${up} title=${up ? 'Stop the server first' : ''} onClick=${update}><${Icon} name="download" /> Update ${server.gameName}</button>
    </div>`}
    ${err && html`<div class="err" key="err">${err}</div>`}
    <div class="row">
      <button class="btn primary" onClick=${save} disabled=${!dirty}>Save changes</button>
      ${dirty && html`<button class="btn ghost" onClick=${() => setEdits({})}>Discard</button>`}
      <span class="sub">${msg}</span>
      <span class="spacer"></span>
      <span class="sub">Deleting a server: Backups → Danger zone.</span>
    </div>
    <${CopyCard} server=${server} onJob=${onJob} />`;
}

let tailscale = null;
/** The address friends join, for whichever way of connecting the server uses. */
function Invite({ server }) {
  const viaTs = !server.connection || server.connection === 'tailscale';
  const [ts, setTs] = useState(tailscale);
  const [other, setOther] = useState(null);
  useEffect(() => { if (viaTs && !ts) api('GET', '/tailscale').then(t => { tailscale = t; setTs(t); }).catch(() => {}); }, [viaTs]);
  useEffect(() => {
    if (!viaTs) api('GET', `/servers/${server.id}/connection`).then(setOther).catch(() => setOther(null));
  }, [server.id, server.connection, server.publicAddress, server.routerPortsOpen, server.port]);
  const hidePort = isMc(server) && server.port === 25565;
  if (viaTs) {
    if (!ts) return null;
    return ts.running && ts.dnsName
      ? html`<${CopyAddress} address=${`${ts.dnsName}${hidePort ? '' : `:${server.port}`}`} title="Copy the address friends join with (over Tailscale)" />`
      : html`<span class="address off"><${Icon} name="link" size=${14} />${ts.installed ? "Tailscale isn't connected: friends can't reach this PC" : 'Install Tailscale so friends can join'}</span>`;
  }
  if (!other) return null;
  return other.address
    ? html`<${CopyAddress} address=${other.address} />`
    : html`<span class="address off"><${Icon} name="link" size=${14} />Finish "How friends join" in Settings so friends can reach this server</span>`;
}

const TABS = [['overview', 'Overview', 'overview'], ['console', 'Console', 'console'], ['chat', 'Chat', 'chat'], ['players', 'Players', 'players'],
  ['scripts', 'Scripts', 'code'], ['files', 'Files', 'files'], ['mods', 'Mods', 'mods'], ['world', 'World & backups', 'world'], ['community', 'Community', 'community'], ['settings', 'Settings', 'settings']];
const STATE_TEXT = { running: 'Online', starting: 'Starting', stopping: 'Stopping', stopped: 'Offline', crashed: 'Crashed', sleeping: 'Sleeping' };

const SrvIcon = ({ server, big }) => server.icon
  ? html`<img class=${`srv-icon ${big ? 'big' : ''}`} src=${`/api/servers/${server.id}/icon?v=${server.icon}`} alt="" />`
  : html`<span class=${`srv-icon letter ${big ? 'big' : ''}`}>${server.name[0]?.toUpperCase()}</span>`;

function ServerView({ server, lines, logBase, system, live, hist, chat, pcmds, unread, dispatch, onJob, onInvite, tab, setTab }) {
  useEffect(() => { if (tab === 'chat' && unread) dispatch({ t: 'seen', id: server.id }); }, [tab, unread]);
  const [err, setErr] = useState('');
  const act = async a => { setErr(''); try { await api('POST', `/servers/${server.id}/${a}`); } catch (e) { setErr(e.message); } };
  const s = server.state;
  const up = s === 'running' || s === 'starting';
  const asleep = s === 'sleeping';
  const mc = isMc(server);
  // Paper and its family take plugins instead of mods, and plain Minecraft takes neither. Other games get the basics: no chat, players, scripts or mods (those go through Minecraft's HostPilot Link mod).
  const tabs = mc ? TABS.map(t => t[0] === 'mods' && server.addons !== 'mods' ? ['mods', server.addons ? 'Plugins' : 'Packs', 'mods'] : t) : TABS.filter(([k]) => ['overview', 'console', 'files', 'world', 'settings'].includes(k))
    .map(([k, label, icon]) => k === 'world' ? [k, 'Backups', 'backup'] : [k, label, icon]);
  if (!tabs.some(([k]) => k === tab)) tab = 'overview';

  return html`<main class="main">
    <header class="head">
      <div class="head-row">
        <${SrvIcon} server=${server} big />
        <div class="head-title">
          <div class="row tight"><h1>${server.name}</h1><span class=${`status ${s}`}><span class="status-dot"></span>${STATE_TEXT[s] || s}</span></div>
          <div class="head-meta">
            <span class="meta-chip">${kindName(server)}</span>
            <span class="meta-chip">Port ${server.port}</span>
            ${mc && server.cracked && html`<span class="meta-chip">TLauncher allowed</span>`}
            ${server.lobby && html`<span class="meta-chip">In ${server.lobby.name}</span>`}
            ${!server.lobby && html`<${Invite} server=${server} />`}
            <button class="btn small" onClick=${onInvite}><${Icon} name="user" size=${14} /> Invite a friend</button>
          </div>
        </div>
        <div class="head-actions">
          ${up && html`<button class="btn" onClick=${() => act('restart')}><${Icon} name="restart" /> Restart</button>`}
          ${up && html`<button class="btn danger" onClick=${() => act('stop')}><${Icon} name="stop" size=${14} /> Stop</button>`}
          ${asleep && html`<button class="btn" onClick=${() => act('stop')}><${Icon} name="moon" /> Stop sleeping</button>`}
          ${!up && s !== 'stopping' && html`<button class="btn primary big" onClick=${() => act('start')}><${Icon} name="play" size=${14} /> ${asleep ? 'Wake up' : 'Start'}</button>`}
        </div>
      </div>
      ${server.needs && html`<div class="alert soft"><span class="grow">${server.needs.why}</span>
        <a class="btn" href=${server.needs.url} target="_blank" rel="noopener">Get ${server.needs.name}</a></div>`}
      ${(err || server.error && server.error !== server.needs?.why) && html`<div class="alert">${err || server.error}</div>`}
      <${JoinAsks} key=${server.id} server=${server} />
      <${SharedAlert} server=${server} goto=${setTab} />
      <${CrashBox} server=${server} onJob=${onJob} />
    </header>
    <nav class="tabs" role="tablist" aria-label="Server sections">
      ${tabs.map(([k, label, icon]) =>
        html`<button class=${`tab ${tab === k ? 'active' : ''}`} role="tab" aria-selected=${tab === k} onClick=${() => setTab(k)}><${Icon} name=${icon} />${label}
          ${k === 'chat' && unread > 0 && tab !== 'chat' && html`<span class="tab-badge" aria-label=${`${unread} unread`}>${unread > 99 ? '99+' : unread}</span>`}</button>`)}
    </nav>
    <div class=${`body ${tab === 'console' || tab === 'chat' || tab === 'scripts' ? 'fill' : ''}`} key=${tab}><${TabGuard}>
      ${tab === 'chat' && html`<${ChatTab} server=${server} chat=${chat} commands=${pcmds} dispatch=${dispatch} />`}
      ${tab === 'scripts' && html`<${ScriptsTab} server=${server} />`}
      ${tab === 'overview' && (mc ? html`<${Overview} server=${server} live=${live} hist=${hist} onJob=${onJob} goto=${setTab} />`
        : html`<${GameOverview} server=${server} hist=${hist} onJob=${onJob} goto=${setTab} />`)}
      ${tab === 'console' && html`<${Console} server=${server} lines=${lines} base=${logBase} />`}
      ${tab === 'files' && html`<${FilesTab} server=${server} />`}
      ${tab === 'players' && html`<${Players} server=${server} live=${live} dispatch=${dispatch} />`}
      ${tab === 'mods' && html`<${ModsTab} server=${server} onJob=${onJob} />`}
      ${tab === 'world' && (mc ? html`<${WorldTab} server=${server} lines=${lines} onJob=${onJob} />` : html`<${GameWorldTab} server=${server} onJob=${onJob} />`)}
      ${tab === 'community' && html`<${CommunityTab} key=${server.id} server=${server} onJob=${onJob} />`}
      ${tab === 'settings' && (mc ? html`<${Settings} server=${server} system=${system} onJob=${onJob} />` : html`<${GameSettings} server=${server} onJob=${onJob} />`)}
    <//></div>
  </main>`;
}

/** One tab failing to draw (an unexpected reply, say) shows a note in that tab instead of freezing the whole window. */
class TabGuard extends Component {
  constructor() { super(); this.state = { error: null }; }
  static getDerivedStateFromError(error) { return { error }; }
  componentDidCatch(error) { this.setState({ error }); }
  render() {
    const e = this.state.error;
    if (!e) return this.props.children;
    return html`<div class="empty-mini tab-error" role="alert">
      <b>This tab couldn't be shown.</b>
      <div class="sub">${String(e?.message || e)}</div>
      <button class="btn small" onClick=${() => this.setState({ error: null })}><${Icon} name="restart" size=${13} /> Try again</button>
    </div>`;
  }
}

// ---------- app ----------

/** Version line, and an "update available" card when GitHub has a newer release. */
function UpdateBox({ onJob, onReport }) {
  const [u, setU] = useState(null);
  const [busy, setBusy] = useState(false);
  const [err, setErr] = useState('');
  const [status, setStatus] = useState(''); // after a manual check: 'checking' | 'latest' | 'offline'
  const check = force => {
    if (force) setStatus('checking');
    return api('GET', `/update${force ? '?force=true' : ''}`)
      .then(r => { setU(r); if (force) setStatus(r.available ? '' : 'latest'); })
      .catch(() => force && setStatus('offline'));
  };
  useEffect(() => {
    check();
    const t = setInterval(check, 6 * 3600 * 1000);
    const manual = () => check(true); // the command palette's "Check for updates"
    addEventListener('hp-check-update', manual);
    return () => { clearInterval(t); removeEventListener('hp-check-update', manual); };
  }, []);
  if (!u) return null;
  const install = async () => {
    setBusy(true); setErr('');
    try { onJob(await api('POST', '/update/install'), null, null, j => { if (j.error) { setErr(j.error); setBusy(false); } }); } catch (e) { setErr(e.message); setBusy(false); }
  };
  return html`<div class="update">
    ${u.available && html`<div class="update-card">
      <div class="row tight"><${Icon} name="download" /><b>Update ready: v${u.available.version}</b></div>
      <div class="sub">Servers keep running while HostPilot updates and restarts.</div>
      <button class="btn primary block" disabled=${busy} onClick=${install}>${busy ? 'Updating…' : 'Install update'}</button>
      ${err && html`<div class="err" key="err">${err}</div>`}
    </div>`}
    <div class="update-check">
      <span class="ver">v${u.current}${status === 'latest' ? ' · up to date' : status === 'offline' ? ' · offline' : ''}</span>
      ${!u.available && html`<button class="btn ghost small" disabled=${status === 'checking'} onClick=${() => check(true)}>${status === 'checking' ? 'Checking…' : 'Check for updates'}</button>`}
      <button class="btn ghost small" onClick=${onReport}>Report a problem</button>
    </div>
  </div>`;
}

const Swatch = ({ t }) => html`<span class="swatch" aria-hidden="true">${t.sw.map(c => html`<i style=${`background:${c}`}></i>`)}</span>`;

/** The colour theme: a button in the sidebar that opens a small grid of themes. Remembered between launches. */
function ThemePicker() {
  const [theme, set] = useTheme();
  const [open, setOpen] = useState(false);
  const box = useRef();
  const cur = THEMES.find(t => t.id === theme) || THEMES[0];
  useEffect(() => {
    if (!open) return;
    const away = e => { if (!box.current?.contains(e.target)) setOpen(false); };
    const esc = e => { if (e.key === 'Escape') { e.stopPropagation(); setOpen(false); } };
    addEventListener('pointerdown', away);
    box.current?.addEventListener('keydown', esc);
    const b = box.current;
    return () => { removeEventListener('pointerdown', away); b?.removeEventListener('keydown', esc); };
  }, [open]);
  return html`<div class="theme-pick" ref=${box}>
    ${open && html`<div class="theme-menu" role="listbox" aria-label="Theme">
      ${THEMES.map(t => html`<button class=${`theme-opt ${t.id === theme ? 'on' : ''}`} role="option" aria-selected=${t.id === theme}
          onClick=${() => { set(t.id); setOpen(false); }}>
        <${Swatch} t=${t} /><span class="grow"><b>${t.name}</b><span class="sub">${t.note}</span></span>
        ${t.id === theme && html`<${Icon} name="check" size=${14} />`}</button>`)}
    </div>`}
    <button class="theme-btn" aria-haspopup="listbox" aria-expanded=${open} onClick=${() => setOpen(o => !o)} title="Change the colours">
      <${Icon} name="palette" size=${15} /><span class="grow">Theme: ${cur.name}</span><${Swatch} t=${cur} /></button>
  </div>`;
}

function Jobs({ jobs, dispatch }) {
  const list = Object.values(jobs);
  if (!list.length) return null;
  return html`<div class="toasts" role="status" aria-live="polite">${list.map(j => html`<div class=${`toast ${j.error ? 'error' : j.done ? 'done' : ''}`}>
    <div class="t">${!j.done ? html`<span class="spin"></span>` : html`<${Icon} name=${j.error ? 'x' : 'check'} />`}<span class="grow">${j.title}</span>
      ${j.done && html`<button class="icon-btn" aria-label="Dismiss" onClick=${() => dispatch({ t: 'dismiss', id: j.id })}><${Icon} name="x" size=${14} /></button>`}</div>
    <div class="d">${j.error || j.lines.at(-1) || 'Working…'}</div>
    ${!j.done && html`<div class="toast-bar"><i></i></div>`}
  </div>`)}</div>`;
}

// Drawn again only when its own server, its health numbers or whether it's picked change, not on every console line.
const ServerItem = memo(function ServerItem({ s, active, perf, onPick }) {
  const h = s.state === 'running' && health(perf || s.perf);
  const note = h && h.level !== 'good' ? h.label : STATE_TEXT[s.state] || s.state;
  return html`<button class=${`server-item ${active ? 'active' : ''}`} onClick=${() => onPick(s.id)} aria-current=${active ? 'page' : undefined}>
    <span class="side-icon"><${SrvIcon} server=${s} /><span class=${`dot ${s.state}`}></span></span>
    <span class="grow">
      <span class="server-name">${s.name}</span>
      <span class=${`meta ${h && h.level !== 'good' ? `hp-text ${h.level}` : ''}`}>${note} · ${kindName(s)}</span>
    </span>
    ${s.state === 'running' && html`<span class="count-pill" title="Players online"><${Icon} name="user" size=${12} />${s.players.length}</span>`}
  </button>`;
});

/**
 * The left column. It gets only what it shows, and every handler it gets keeps the same identity between draws,
 * so console lines, chat and stats for the open server (which redraw the main view many times a second on a busy
 * server) leave the sidebar alone. It draws again when a server's details or health change, or a page is picked.
 */
const Sidebar = memo(function Sidebar({ servers, selected, page, live, system, missing, onPick, onOpen, onSetup, onPalette, onJob }) {
  const botNote = !system?.botInstalled ? 'set up' : (servers.find(s => s.bot)?.name || 'off');
  return html`<aside class="side">
    <div class="brand"><img class="brand-mark" src="icon.png" alt="" /><span>HostPilot</span></div>
    <button class="jump" onClick=${onPalette}><${Icon} name="search" /><span class="grow">Search or jump…</span><kbd>Ctrl K</kbd></button>
    <div class="side-label"><span>Servers</span><span class="side-count">${servers.length}</span>
      <button class="icon-btn" aria-label="New server" title="New server" onClick=${() => onOpen('new')}><${Icon} name="plus" size=${14} /></button></div>
    <nav class="server-list" aria-label="Servers">
      ${servers.map(s => html`<${ServerItem} key=${s.id} s=${s} active=${!page && s.id === selected} perf=${live[s.id]?.perf} onPick=${onPick} />`)}
    </nav>
    <div class="side-actions">
      <button class="btn primary block" onClick=${() => onOpen('new')}><${Icon} name="plus" /> New server</button>
      <button class="btn block" onClick=${() => onOpen('import')}><${Icon} name="download" /> Move a server in</button>
      <button class="btn block" onClick=${() => onOpen('shared')}><${Icon} name="user" /> Get a friend's world</button>
      <div class="side-tools">
        <button class="side-tool" onClick=${() => onOpen('assist')} title="Help with setting up and fixing servers"><${Icon} name="sparkle" size=${15} /><span class="grow">Assistant</span></button>
        <button class=${`side-tool ${page === 'setup' ? 'on' : ''}`} onClick=${onSetup} title="Free AI, the Bot, ways for friends to join">
          <${Icon} name="toolbox" size=${15} /><span class="grow">Setup & extras</span>${missing > 0 && html`<span class="side-badge" title=${`${missing} to set up`}>${missing}</span>`}</button>
        <button class="side-tool" onClick=${() => onOpen('people')} title="Use HostPilot from your phone, or let a friend help"><${Icon} name="players" size=${15} /><span class="grow">Phone and helpers</span></button>
        <button class="side-tool" onClick=${() => system?.botInstalled ? onOpen('bot') : onSetup()} title="The AI player that plays with everyone">
          <${Icon} name="user" size=${15} /><span class="grow">Bot player</span><span class="sub">${botNote}</span></button>
      </div>
      <${ThemePicker} />
      <${UpdateBox} onJob=${onJob} onReport=${() => onOpen('report')} />
    </div>
  </aside>`;
});

const byName = new Intl.Collator(); // same order as localeCompare, without building a collator per comparison

function App() {
  const [state, dispatch] = useLive();
  const [dialog, setDialog] = useState(null);
  const [system, setSystem] = useState(null);
  const [waitJob, setWaitJob] = useState(null);
  const [palette, setPalette] = useState(false);
  const [page, setPage] = useState(null); // 'setup' shows Setup & extras in place of the server
  const [assist, setAssist] = useState(null); // the assistant drawer: { about }
  const [missing, setMissing] = useState(0);
  // The tab lives in the URL hash, so a reload (or the tray's "Open in browser") lands on the same page.
  const [tab, setTabState] = useState(() => TABS.some(([k]) => k === location.hash.slice(1)) ? location.hash.slice(1) : 'overview');
  const setTab = k => { setTabState(k); history.replaceState(null, '', `#${k}`); };
  // Sorted once per change to the servers, not on every draw, so the sidebar sees the same list between console lines.
  const servers = useMemo(() => Object.values(state.servers).sort((a, b) => byName.compare(a.name, b.name)), [state.servers]);
  const selected = state.servers[state.selected] || null;

  useEffect(() => { api('GET', '/system').then(setSystem).catch(() => {}); }, []);
  useEffect(() => { api('GET', '/setup').then(i => setMissing(i.missing)).catch(() => {}); }, []);
  useEffect(() => {
    const ask = e => setAssist({ about: e.detail?.about || null }); // "Explain this crash", "Ask the assistant how"
    addEventListener('hp-ask', ask);
    return () => removeEventListener('hp-ask', ask);
  }, []);
  // These keep one identity for the life of the window (they only call state setters), so the sidebar can skip draws.
  const pick = useCallback(id => { setPage(null); dispatch({ t: 'select', id }); }, []);
  const openSetup = useCallback(() => { setAssist(null); setDialog(null); setPage('setup'); }, []);
  useEffect(() => {
    addEventListener('hp-setup', openSetup);
    return () => removeEventListener('hp-setup', openSetup);
  }, []);
  const openSide = useCallback(what => what === 'assist' ? setAssist({ about: null }) : setDialog(what), []);
  const openPalette = useCallback(() => setPalette(true), []);
  useEffect(() => { if (!state.selected && servers.length) dispatch({ t: 'select', id: servers[0].id }); }, [servers.length]);
  useEffect(() => {
    if (state.selected && !state.logs[state.selected])
      api('GET', `/servers/${state.selected}/log`).then(lines => dispatch({ t: 'backlog', id: state.selected, lines })).catch(() => {});
    if (state.selected && !state.hist[state.selected])
      api('GET', `/servers/${state.selected}/history`).then(points => dispatch({ t: 'hist', id: state.selected, points })).catch(() => {});
  }, [state.selected]);
  // Jump to a server as soon as the job that creates or imports it finishes.
  useEffect(() => {
    const j = waitJob && state.jobs[waitJob];
    if (j?.done && j.result) { dispatch({ t: 'select', id: j.result }); setWaitJob(null); }
  }, [state.jobs]);
  useEffect(() => {
    const k = e => { if ((e.ctrlKey || e.metaKey) && e.key.toLowerCase() === 'k') { e.preventDefault(); setPalette(p => !p); } };
    addEventListener('keydown', k);
    return () => removeEventListener('keydown', k);
  }, []);

  const started = job => { setDialog(null); setPage(null); setWaitJob(job.id); };
  const [watched, setWatched] = useState({});
  const watchJob = useCallback((job, onDone, onResult, onEnd) => setWatched(w => ({ ...w, [job.id]: { onDone, onResult, onEnd } })), []);
  useEffect(() => {
    for (const [id, w] of Object.entries(watched)) {
      const j = state.jobs[id];
      if (!j?.done) continue;
      setWatched(x => { const y = { ...x }; delete y[id]; return y; });
      w.onDone?.();
      w.onEnd?.(j);
      if (!j.error && j.result) w.onResult?.(j.result);
    }
  }, [state.jobs]);

  const commands = () => {
    const act = a => api('POST', `/servers/${selected.id}/${a}`).catch(() => {});
    const s = selected?.state;
    return [
      ...(selected ? [
        ...(s === 'stopped' || s === 'crashed' || s === 'sleeping' ? [{ label: `Start ${selected.name}`, icon: 'play', run: () => act('start'), keywords: 'run launch on' }] : []),
        ...(s === 'running' ? [{ label: `Restart ${selected.name}`, icon: 'restart', run: () => act('restart') },
          { label: `Stop ${selected.name}`, icon: 'stop', run: () => act('stop'), keywords: 'off shut down' }] : []),
        { label: `Back up ${selected.name} now`, icon: 'backup', run: () => api('POST', `/servers/${selected.id}/backups`).then(watchJob).catch(() => {}), keywords: 'save copy' },
        { label: `Invite a friend to ${selected.name}`, icon: 'user', run: () => setDialog('invite'), keywords: 'share join address link page' },
        ...TABS.map(([k, label, icon]) => ({ label: `Open ${label}`, hint: selected.name, icon, run: () => setTab(k) })),
      ] : []),
      ...servers.filter(x => x.id !== selected?.id).map(x => ({ label: x.name, hint: `${STATE_TEXT[x.state] || x.state} · server`, icon: 'arrow', run: () => pick(x.id), keywords: 'switch go server' })),
      { label: 'Ask the assistant', icon: 'sparkle', run: () => setAssist({ about: null }), keywords: 'help ai question how why fix chat' },
      { label: 'Setup & extras', icon: 'toolbox', run: openSetup, keywords: 'install free ai ollama bot tailscale java steamcmd missing' },
      { label: 'New server', icon: 'plus', run: () => setDialog('new'), keywords: 'create make modpack custom game' },
      { label: 'Move a server in', icon: 'download', run: () => setDialog('import'), keywords: 'import transfer migrate aternos realms host auto-mcs world backup zip' },
      { label: 'Phone and helpers', icon: 'players', run: () => setDialog('people'), keywords: 'mobile remote access admin moderator role share qr' },
      { label: "Get a friend's world", icon: 'user', run: () => setDialog('shared'), keywords: 'shared world host join code sync drive' },
      { label: 'Report a problem', icon: 'chat', run: () => setDialog('report'), keywords: 'bug error broken feedback github log' },
      { label: 'Check for updates', icon: 'download', run: () => dispatchEvent(new Event('hp-check-update')), keywords: 'version upgrade' },
      ...THEMES.filter(t => t.id !== getTheme()).map(t => ({ label: `Theme: ${t.name}`, hint: t.note, icon: 'palette',
        run: () => setTheme(t.id), keywords: `colour color look appearance ${t.dark == null ? 'dark light windows system automatic follow' : t.dark ? 'dark' : 'light'}` })),
    ];
  };

  return html`
    ${!state.online && html`<div class="offline" role="status">Connecting to HostPilot…</div>`}
    <div class="shell">
      <${Sidebar} servers=${servers} selected=${state.selected} page=${page} live=${state.live} system=${system} missing=${missing}
        onPick=${pick} onOpen=${openSide} onSetup=${openSetup} onPalette=${openPalette} onJob=${watchJob} />
      ${page === 'setup'
        ? html`<${SetupPage} onJob=${watchJob} onAsk=${() => setAssist({ about: null })} onChanged=${n => { setMissing(n); api('GET', '/system').then(setSystem).catch(() => {}); }} />`
        : selected
        ? html`<${ServerView} key=${selected.id} server=${selected} lines=${state.logs[selected.id]} logBase=${state.logBase[selected.id] || 0} system=${system} live=${state.live[selected.id] || {}}
            hist=${state.hist[selected.id]} chat=${state.chat[selected.id]} pcmds=${state.pcmds[selected.id]} unread=${state.unread[selected.id] || 0} dispatch=${dispatch} onJob=${watchJob} onInvite=${() => setDialog('invite')} tab=${tab} setTab=${setTab} />`
        : html`<main class="main"><div class="empty">
            <img src="icon.png" alt="" width="88" height="88" />
            <h2>${servers.length ? 'Pick a server' : 'Host your first server'}</h2>
            <p>Make a Minecraft server in a minute (Fabric, Paper, NeoForge and more), host Valheim, Palworld, Terraria, Rust and more, set up any other game's server, or move in from Aternos, Realms or any other host.</p>
            <div class="row" style="justify-content:center">
              <button class="btn primary big" onClick=${() => setDialog('new')}><${Icon} name="plus" /> New server</button>
              <button class="btn big" onClick=${() => setDialog('import')}><${Icon} name="download" /> Move a server in</button>
              <button class="btn big" onClick=${() => setDialog('shared')}><${Icon} name="user" /> Get a friend's world</button>
            </div></div></main>`}
    </div>
    ${dialog === 'new' && html`<${NewServer} onClose=${() => setDialog(null)} onCreated=${started} />`}
    ${dialog === 'import' && html`<${MoveIn} system=${system} onClose=${() => setDialog(null)} onStarted=${started} RamSlider=${RamSlider} />`}
    ${dialog === 'shared' && html`<${GetSharedWorld} system=${system} onClose=${() => setDialog(null)} onStarted=${started} />`}
    ${dialog === 'people' && html`<${PeopleDialog} servers=${servers} onClose=${() => setDialog(null)} />`}
    ${dialog === 'invite' && selected && html`<${InviteDialog} server=${selected} onJob=${watchJob} onClose=${() => setDialog(null)} />`}
    ${dialog === 'report' && html`<${ReportDialog} server=${page ? null : selected} onClose=${() => setDialog(null)} />`}
    ${dialog === 'bot' && html`<${BotDialog} servers=${servers} onClose=${() => setDialog(null)} />`}
    ${palette && html`<${Palette} commands=${commands()} onClose=${() => setPalette(false)} />`}
    ${assist && html`<${Assistant} server=${page ? null : selected} about=${assist.about} onJob=${watchJob} onClose=${() => setAssist(null)} onSetup=${openSetup} />`}
    <${Jobs} jobs=${state.jobs} dispatch=${dispatch} />`;
}

loadPc().then(() => render(html`<${App} />`, document.getElementById('app')));
