import { html, render, useState, useEffect, useRef, useReducer } from './vendor/preact-htm.js';
import { api } from './api.js';
import { Players } from './players.js';

const LOG_MAX = 2000;

const live = (s, id, f) => ({ ...s, live: { ...s.live, [id]: f(s.live[id] || {}) } });
function applyDiff(base, diff) {
  const out = { ...base };
  for (const [k, v] of Object.entries(diff || {})) { if (v == null) delete out[k]; else out[k] = v; }
  return out;
}

function reducer(s, a) {
  switch (a.t) {
    case 'hello':
      return { ...s, online: true, servers: Object.fromEntries(a.servers.map(x => [x.id, x])), jobs: Object.fromEntries(a.jobs.map(j => [j.id, j])) };
    case 'server':
      return { ...s, servers: { ...s.servers, [a.server.id]: a.server } };
    case 'deleted': {
      const servers = { ...s.servers };
      delete servers[a.id];
      return { ...s, servers, selected: s.selected === a.id ? null : s.selected };
    }
    case 'stats': {
      const servers = { ...s.servers };
      for (const st of a.stats) if (servers[st.id]) servers[st.id] = { ...servers[st.id], cpu: st.cpu, ramMb: st.ramMb };
      return { ...s, servers };
    }
    case 'log': {
      if (!s.logs[a.id]) return s; // not loaded yet; the backlog fetch will include these
      const lines = s.logs[a.id].concat(a.lines);
      return { ...s, logs: { ...s.logs, [a.id]: lines.length > LOG_MAX ? lines.slice(-LOG_MAX) : lines } };
    }
    case 'backlog':
      return { ...s, logs: { ...s.logs, [a.id]: a.lines } };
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
      return live(s, a.id, L => ({ ...L, perf: { mspt: a.mspt, tps: a.tps } }));
    case 'event':
      return live(s, a.id, L => ({ ...L, events: [a.ev, ...(L.events || [])].slice(0, 50) }));
    default:
      return s;
  }
}

function useLive() {
  const [state, dispatch] = useReducer(reducer, { online: false, servers: {}, jobs: {}, logs: {}, live: {}, selected: null });
  useEffect(() => {
    let ws, stop = false, retry;
    const connect = () => {
      ws = new WebSocket(`${location.protocol === 'https:' ? 'wss' : 'ws'}://${location.host}/ws`);
      ws.onmessage = e => dispatch(JSON.parse(e.data));
      ws.onclose = () => { if (!stop) { dispatch({ t: 'offline' }); retry = setTimeout(connect, 1500); } };
    };
    connect();
    return () => { stop = true; clearTimeout(retry); ws?.close(); };
  }, []);
  return [state, dispatch];
}

// ---------- small pieces ----------

const fmtGb = mb => `${(mb / 1024).toFixed(mb % 1024 ? 1 : 0)} GB`;
const loaderName = l => ({ fabric: 'Fabric', forge: 'Forge', neoforge: 'NeoForge', quilt: 'Quilt', paper: 'Paper', vanilla: 'Vanilla' }[l] || l);

function Modal({ title, onClose, children }) {
  useEffect(() => {
    const k = e => e.key === 'Escape' && onClose();
    addEventListener('keydown', k);
    return () => removeEventListener('keydown', k);
  }, []);
  return html`<div class="backdrop" onClick=${e => e.target === e.currentTarget && onClose()}>
    <div class="modal" role="dialog" aria-label=${title}><h2>${title}</h2>${children}</div>
  </div>`;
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
      ${tight ? 'More than Windows can spare right now; the server may fail to start. ' : ''}
      This PC: ${fmtGb(system.totalMb)} total, ${fmtGb(system.freeCommitMb)} free to use.</small>`}
  </label>`;
}

// ---------- dialogs ----------

function NewServer({ onClose, onCreated }) {
  const [versions, setVersions] = useState(null);
  const [system, setSystem] = useState(null);
  const [f, setF] = useState({ name: '', mcVersion: '', ramMb: 4096, port: 25565, allowCracked: true, acceptEula: false });
  const [err, setErr] = useState('');
  const set = (k, v) => setF(x => ({ ...x, [k]: v }));

  useEffect(() => {
    api('GET', '/versions').then(v => { setVersions(v); set('mcVersion', v[0]); }).catch(e => setErr(e.message));
    api('GET', '/system').then(s => { setSystem(s); set('ramMb', Math.max(2048, Math.min(4096, Math.floor((s.freeCommitMb - 1024) / 512) * 512))); });
    api('GET', '/free-port').then(p => set('port', p));
  }, []);

  const create = async () => {
    setErr('');
    try { onCreated(await api('POST', '/servers', f)); } catch (e) { setErr(e.message); }
  };

  return html`<${Modal} title="New Fabric server" onClose=${onClose}>
    <label class="field"><span>Name</span>
      <input type="text" value=${f.name} placeholder="Friends SMP" onInput=${e => set('name', e.target.value)} autofocus /></label>
    <div class="grid2">
      <label class="field"><span>Minecraft version</span>
        <select value=${f.mcVersion} onChange=${e => set('mcVersion', e.target.value)} disabled=${!versions}>
          ${(versions || ['Loading…']).map(v => html`<option value=${v}>${v}</option>`)}
        </select></label>
      <label class="field"><span>Port</span>
        <input type="number" value=${f.port} onInput=${e => set('port', +e.target.value)} /></label>
    </div>
    <${RamSlider} value=${f.ramMb} onChange=${v => set('ramMb', v)} system=${system} />
    <${Check} checked=${f.allowCracked} onChange=${v => set('allowCracked', v)}
      label="Allow TLauncher (non-premium) players" hint="Turns off Mojang login checks. Keep the server reachable only over Tailscale." />
    <${Check} checked=${f.acceptEula} onChange=${v => set('acceptEula', v)}
      label=${html`I accept the <a href="https://aka.ms/MinecraftEULA" target="_blank">Minecraft EULA</a>`} />
    ${err && html`<div class="err">${err}</div>`}
    <div class="foot">
      <button class="btn ghost" onClick=${onClose}>Cancel</button>
      <button class="btn primary" onClick=${create} disabled=${!f.name.trim() || !f.mcVersion || !f.acceptEula}>Create server</button>
    </div>
  <//>`;
}

function ImportAutoMcs({ onClose, onStarted }) {
  const [found, setFound] = useState(null);
  const [err, setErr] = useState('');
  useEffect(() => { api('GET', '/import/automcs').then(setFound).catch(e => setErr(e.message)); }, []);
  const go = async s => {
    setErr('');
    try { onStarted(await api('POST', '/import/automcs', { folder: s.folder })); } catch (e) { setErr(e.message); }
  };
  return html`<${Modal} title="Import from Auto-MCS" onClose=${onClose}>
    <p class="sub" style="margin-top:-6px">Servers are <b>copied</b>; your Auto-MCS folders stay untouched.</p>
    ${err && html`<div class="err">${err}</div>`}
    ${found === null && !err && html`<p class="sub">Looking…</p>`}
    ${found?.length === 0 && html`<p class="sub">No Auto-MCS servers found on this PC.</p>`}
    ${found?.map(s => html`<div class="list-item">
      <div class="grow"><b>${s.name}</b>
        <div class="sub">${loaderName(s.type)} ${s.version}${s.ramGb ? ` · ${s.ramGb} GB` : ''}
          ${s.type !== 'fabric' && html` <span class="badge">basic controls only</span>`}
          ${s.running && html` <span class="badge warn">running in Auto-MCS</span>`}</div></div>
      <button class="btn" disabled=${s.running} title=${s.running ? 'Stop it in Auto-MCS first' : ''} onClick=${() => go(s)}>Import</button>
    </div>`)}
    <div class="foot"><button class="btn ghost" onClick=${onClose}>Close</button></div>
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

function Console({ server, lines }) {
  const box = useRef();
  const stick = useRef(true);
  const [cmd, setCmd] = useState('');
  const [hist, setHist] = useState({ list: [], i: -1 });
  const [err, setErr] = useState('');

  useEffect(() => { if (stick.current && box.current) box.current.scrollTop = box.current.scrollHeight; }, [lines]);

  const send = async () => {
    if (!cmd.trim()) return;
    setErr('');
    setHist(h => ({ list: [cmd, ...h.list.filter(x => x !== cmd)].slice(0, 50), i: -1 }));
    const c = cmd;
    setCmd('');
    try { await api('POST', `/servers/${server.id}/command`, { command: c }); } catch (e) { setErr(e.message); }
  };
  const key = e => {
    if (e.key === 'Enter') send();
    else if (e.key === 'ArrowUp' || e.key === 'ArrowDown') {
      e.preventDefault();
      const i = Math.max(-1, Math.min(hist.list.length - 1, hist.i + (e.key === 'ArrowUp' ? 1 : -1)));
      setHist(h => ({ ...h, i }));
      setCmd(i < 0 ? '' : hist.list[i]);
    }
  };

  return html`
    <div class="console" ref=${box} onScroll=${e => { const b = e.target; stick.current = b.scrollHeight - b.scrollTop - b.clientHeight < 40; }}>
      ${(lines || []).map(l => html`<div class=${lineClass(l)}>${l}</div>`)}
      ${lines?.length === 0 && html`<div class="sub">No output yet. Start the server to see its console here.</div>`}
    </div>
    ${err && html`<div class="err">${err}</div>`}
    <div class="cmdline">
      <input type="text" value=${cmd} onInput=${e => setCmd(e.target.value)} onKeyDown=${key}
        placeholder=${server.state === 'running' ? 'Type a command, e.g. say hi or op Steve' : 'Start the server to send commands'}
        disabled=${server.state !== 'running'} aria-label="Server command" />
      <button class="btn" onClick=${send} disabled=${server.state !== 'running'}>Send</button>
    </div>`;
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
const TOGGLES = [
  ['pvp', 'PvP', 'Players can hurt each other'],
  ['white-list', 'Whitelist only', 'Only whitelisted players can join'],
  ['allow-flight', 'Allow flight', 'Stops kicks for "flying" (needed by some mods)'],
  ['hardcore', 'Hardcore', 'One life; dead players become spectators'],
];

function Settings({ server, system, onDeleted }) {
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
  const set = (k, v) => setEdits(x => ({ ...x, [k]: String(v) }));
  const cfg = k => cfgEdits[k] ?? config[k];
  const setCfg = (k, v) => setCfgEdits(x => ({ ...x, [k]: v }));
  const dirty = Object.keys(edits).length > 0 || Object.keys(cfgEdits).length > 0;

  const save = async () => {
    setErr(''); setMsg('');
    try {
      if (Object.keys(edits).length) await api('PUT', `/servers/${server.id}/properties`, edits);
      if (Object.keys(cfgEdits).length) await api('PUT', `/servers/${server.id}/config`, cfgEdits);
      await load();
      setMsg(server.state === 'running' ? 'Saved. Restart the server to apply.' : 'Saved.');
    } catch (e) { setErr(e.message); }
  };
  const del = async () => {
    if (!confirm(`Delete "${server.name}"? The folder goes to the Recycle Bin.`)) return;
    try { await api('DELETE', `/servers/${server.id}`); onDeleted(); } catch (e) { setErr(e.message); }
  };

  return html`
    <div class="card"><h3>Gameplay</h3>
      <div class="grid2">
        ${PROPS.map(([k, label, type]) => html`<label class="field"><span>${label}</span>
          ${Array.isArray(type)
            ? html`<select value=${val(k)} onChange=${e => set(k, e.target.value)}>${type.map(o => html`<option value=${o}>${o}</option>`)}</select>`
            : html`<input type=${type} value=${val(k)} onInput=${e => set(k, e.target.value)} />`}
        </label>`)}
      </div>
      <${Check} checked=${val('online-mode') === 'false'} onChange=${v => set('online-mode', v ? 'false' : 'true')}
        label="Allow TLauncher (non-premium) players" hint="Changing this changes everyone's player ID, so inventories look reset. A migration tool is coming." />
      ${TOGGLES.map(([k, label, hint]) => html`<${Check} checked=${val(k) === 'true'} onChange=${v => set(k, v)} label=${label} hint=${hint} />`)}
    </div>
    <div class="card"><h3>Performance</h3>
      <${RamSlider} value=${cfg('ramMb')} onChange=${v => setCfg('ramMb', v)} system=${system} />
      <${Check} checked=${cfg('autoRestart')} onChange=${v => setCfg('autoRestart', v)} label="Restart automatically after a crash" hint="Up to 3 times in 10 minutes." />
      <details><summary>Advanced</summary>
        <label class="field" style="margin-top:12px"><span>Extra Java arguments</span>
          <input type="text" value=${cfg('extraJvmArgs')} onInput=${e => setCfg('extraJvmArgs', e.target.value)} /></label>
        <label class="field"><span>Java path (empty = pick automatically)</span>
          <input type="text" value=${cfg('javaPath') || ''} onInput=${e => setCfg('javaPath', e.target.value)} /></label>
        <table class="kv">${Object.keys(props).sort().map(k => html`<tr><td>${k}</td><td>
          <input type="text" value=${val(k)} disabled=${k.startsWith('rcon.') || k === 'enable-rcon'} onInput=${e => set(k, e.target.value)} /></td></tr>`)}</table>
      </details>
    </div>
    ${err && html`<div class="err">${err}</div>`}
    <div class="row">
      <button class="btn primary" onClick=${save} disabled=${!dirty}>Save changes</button>
      ${dirty && html`<button class="btn ghost" onClick=${() => { setEdits({}); setCfgEdits({}); }}>Discard</button>`}
      <span class="sub">${msg}</span>
      <span class="spacer"></span>
      <button class="btn danger" onClick=${del} disabled=${server.state !== 'stopped' && server.state !== 'crashed'}>Delete server</button>
    </div>`;
}

function ServerView({ server, lines, system, live, dispatch }) {
  const [tab, setTab] = useState('console');
  const [err, setErr] = useState('');
  const act = async a => { setErr(''); try { await api('POST', `/servers/${server.id}/${a}`); } catch (e) { setErr(e.message); } };
  const s = server.state;
  const up = s === 'running' || s === 'starting';

  return html`<div class="main">
    <div class="head">
      <div class="head-row">
        <h1>${server.name}</h1>
        <span class=${`pill ${s}`}>${s}</span>
        <span class="spacer"></span>
        ${!up && s !== 'stopping' && html`<button class="btn primary" onClick=${() => act('start')}>Start</button>`}
        ${up && html`<button class="btn" onClick=${() => act('restart')}>Restart</button>`}
        ${up && html`<button class="btn danger" onClick=${() => act('stop')}>Stop</button>`}
      </div>
      <div class="sub">${loaderName(server.loader)} ${server.mcVersion} · port ${server.port}${server.cracked ? ' · TLauncher allowed' : ''}</div>
      <div class="chips">
        <div class="chip"><span>Players</span><b>${server.players.length}/${server.maxPlayers}</b></div>
        <div class="chip"><span>CPU</span><b>${up ? `${server.cpu}%` : '–'}</b></div>
        ${server.linked && live.perf && html`<div class="chip" title=${`${live.perf.mspt} ms per tick`}><span>TPS</span><b style=${live.perf.tps < 18 ? 'color:var(--warn)' : ''}>${live.perf.tps}</b></div>`}
        <div class="chip"><span>RAM</span><b>${up ? `${fmtGb(server.ramMb)} / ${fmtGb(server.ramLimitMb)}` : fmtGb(server.ramLimitMb)}</b></div>
        ${server.players.length > 0 && html`<div class="chip"><span>Online</span>${server.players.join(', ')}</div>`}
      </div>
      ${(err || server.error) && html`<div class="alert">${err || server.error}</div>`}
    </div>
    <div class="tabs" role="tablist">
      ${[['console', 'Console'], ['players', 'Players'], ['settings', 'Settings']].map(([k, label]) =>
        html`<button class=${`tab ${tab === k ? 'active' : ''}`} role="tab" aria-selected=${tab === k} onClick=${() => setTab(k)}>${label}</button>`)}
    </div>
    <div class=${`body ${tab === 'console' ? 'fill' : ''}`}>
      ${tab === 'console' && html`<${Console} server=${server} lines=${lines} />`}
      ${tab === 'players' && html`<${Players} server=${server} live=${live} dispatch=${dispatch} />`}
      ${tab === 'settings' && html`<${Settings} server=${server} system=${system} onDeleted=${() => dispatch({ t: 'select', id: null })} />`}
    </div>
  </div>`;
}

// ---------- app ----------

function Jobs({ jobs, dispatch }) {
  const list = Object.values(jobs);
  if (!list.length) return null;
  return html`<div class="toasts">${list.map(j => html`<div class=${`toast ${j.error ? 'error' : ''}`}>
    <div class="t">${!j.done && html`<span class="spin"></span>`}${j.title}${j.done && !j.error ? ' ✓' : ''}
      <span class="spacer"></span>${j.done && html`<button class="btn ghost" style="padding:0 6px" aria-label="Dismiss" onClick=${() => dispatch({ t: 'dismiss', id: j.id })}>✕</button>`}</div>
    <div class="d">${j.error || j.lines.at(-1) || 'Working…'}</div>
  </div>`)}</div>`;
}

function App() {
  const [state, dispatch] = useLive();
  const [dialog, setDialog] = useState(null);
  const [system, setSystem] = useState(null);
  const [waitJob, setWaitJob] = useState(null);
  const servers = Object.values(state.servers).sort((a, b) => a.name.localeCompare(b.name));
  const selected = state.servers[state.selected] || null;

  useEffect(() => { api('GET', '/system').then(setSystem); }, []);
  useEffect(() => { if (!state.selected && servers.length) dispatch({ t: 'select', id: servers[0].id }); }, [servers.length]);
  useEffect(() => {
    if (state.selected && !state.logs[state.selected])
      api('GET', `/servers/${state.selected}/log`).then(lines => dispatch({ t: 'backlog', id: state.selected, lines }));
  }, [state.selected]);
  // Jump to a server as soon as the job that creates or imports it finishes.
  useEffect(() => {
    const j = waitJob && state.jobs[waitJob];
    if (j?.done && j.result) { dispatch({ t: 'select', id: j.result }); setWaitJob(null); }
  }, [state.jobs]);

  const started = job => { setDialog(null); setWaitJob(job.id); };

  return html`
    ${!state.online && html`<div class="offline">Connecting to HostPilot…</div>`}
    <div class="shell">
      <aside class="side">
        <div class="brand"><div class="brand-mark">H</div>HostPilot</div>
        <div class="side-label">Servers</div>
        <nav class="server-list">
          ${servers.map(s => html`<button class=${`server-item ${s.id === state.selected ? 'active' : ''}`} onClick=${() => dispatch({ t: 'select', id: s.id })}>
            <span class=${`dot ${s.state}`}></span>
            <span><div>${s.name}</div><div class="meta">${loaderName(s.loader)} ${s.mcVersion}${s.players.length ? ` · ${s.players.length} online` : ''}</div></span>
          </button>`)}
        </nav>
        <div class="side-actions">
          <button class="btn primary block" onClick=${() => setDialog('new')}>+ New server</button>
          <button class="btn block" onClick=${() => setDialog('import')}>Import from Auto-MCS</button>
        </div>
      </aside>
      ${selected
        ? html`<${ServerView} key=${selected.id} server=${selected} lines=${state.logs[selected.id]} system=${system} live=${state.live[selected.id] || {}} dispatch=${dispatch} />`
        : html`<div class="main"><div class="empty">
            <h2>${servers.length ? 'Pick a server' : 'Host your first server'}</h2>
            <p>Make a fresh Fabric server in a minute, or bring over the ones you already run in Auto-MCS.</p>
            <div class="row" style="justify-content:center">
              <button class="btn primary" onClick=${() => setDialog('new')}>+ New server</button>
              <button class="btn" onClick=${() => setDialog('import')}>Import from Auto-MCS</button>
            </div></div></div>`}
    </div>
    ${dialog === 'new' && html`<${NewServer} onClose=${() => setDialog(null)} onCreated=${started} />`}
    ${dialog === 'import' && html`<${ImportAutoMcs} onClose=${() => setDialog(null)} onStarted=${started} />`}
    <${Jobs} jobs=${state.jobs} dispatch=${dispatch} />`;
}

render(html`<${App} />`, document.getElementById('app'));
