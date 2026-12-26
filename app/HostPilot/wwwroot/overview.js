import { html, useState, useRef, useEffect } from './vendor/preact-htm.js';
import { api } from './api.js';
import { asIcon } from './pc.js';
import { Icon } from './icons.js';
import { HowFriendsJoin } from './games.js';
import { ExtrasCard, JoinRule } from './friends.js';
import { LobbyCard } from './lobby.js';
import { Performance } from './performance.js';

const fmtGb = mb => `${(mb / 1024).toFixed(mb % 1024 ? 1 : 0)} GB`;
const ago = t => {
  const s = Math.round((Date.now() - t) / 1000);
  return s < 60 ? 'just now' : s < 3600 ? `${Math.floor(s / 60)} min ago` : `${Math.floor(s / 3600)} h ago`;
};

/** A filled line graph of the last few minutes; values are scaled to [0, max]. */
function Spark({ points, max, color = 'var(--good)' }) {
  if (points.length < 2) return html`<div class="spark empty-spark">Collecting…</div>`;
  const top = Math.max(max || 0, ...points, 1);
  const xy = points.map((v, i) => `${(i / (points.length - 1)) * 100},${30 - (v / top) * 28}`);
  return html`<svg class="spark" viewBox="0 0 100 30" preserveAspectRatio="none" aria-hidden="true">
    <polygon points=${`0,30 ${xy.join(' ')} 100,30`} fill=${color} opacity=".12" />
    <polyline points=${xy.join(' ')} fill="none" stroke=${color} stroke-width="1.6" vector-effect="non-scaling-stroke" />
  </svg>`;
}

function Stat({ icon, label, value, sub, children }) {
  return html`<section class="stat" aria-label=${typeof label === 'string' ? label : undefined}>
    <div class="stat-top"><span class="stat-label"><span class="stat-icon"><${Icon} name=${icon} /></span>${label}</span><b>${value}</b></div>
    ${sub && html`<div class="sub stat-sub">${sub}</div>`}${children}</section>`;
}

const EVENT_TEXT = { join: 'joined', leave: 'left', death: 'died' };
const LEVEL_COLOR = { good: 'var(--good)', warn: 'var(--warn)', bad: 'var(--danger)', info: 'var(--info)', idle: 'var(--muted)' };

/**
 * How the server is really doing. Lag is judged against the tick rate it is SET to, so /tick rate,
 * /tick sprint, /tick freeze, /tick step and the empty-server pause read as on purpose, not as lag.
 */
export function health(perf) {
  if (!perf) return null;
  const target = perf.target || 20;
  const budget = Math.round(1000 / target);
  const rate = target !== 20 ? ` Tick rate is set to ${target} (/tick rate).` : '';
  if (perf.stalledMs) return { level: 'bad', label: 'Stuck', note: `No tick for ${Math.round(perf.stalledMs / 1000)} s: something is blocking the server.` };
  if (perf.paused) return { level: 'idle', label: 'Paused', note: 'Nobody is online, so the world is paused until someone joins.' };
  if (perf.sprinting) return { level: 'info', label: 'Sprinting', note: `Racing through ${Math.round(perf.tps).toLocaleString()} ticks a second with /tick sprint. Not lag.` };
  if (perf.frozen) return { level: 'info', label: perf.stepping ? 'Stepping' : 'Frozen', note: perf.stepping ? 'Stepping through frozen ticks (/tick step).' : 'The world is frozen with /tick freeze. Not lag.' };
  const ratio = perf.tps / target;
  if (ratio >= 0.95) return { level: 'good', label: 'Smooth', note: `Uses ${perf.mspt} of its ${budget} ms per tick.${rate}` };
  if (ratio >= 0.8) return { level: 'warn', label: 'Slightly behind', note: `Ticks take ${perf.mspt} ms; the budget is ${budget} ms.${rate}` };
  return { level: 'bad', label: 'Lagging', note: `Ticks take ${perf.mspt} ms; the budget is ${budget} ms, so the world runs slow.${rate}` };
}

const pingLevel = ms => ms == null ? '' : ms < 60 ? 'good' : ms < 130 ? 'warn' : 'bad';
const hue = name => [...name].reduce((h, c) => (h * 31 + c.charCodeAt(0)) % 360, 7);

export function Overview({ server, live, hist, onJob, goto }) {
  const [err, setErr] = useState('');
  const [say, setSay] = useState('');
  const [iconV, setIconV] = useState(0);
  const [peers, setPeers] = useState({});
  const pick = useRef();
  const up = server.state === 'running' || server.state === 'starting';
  const h = hist || [];
  // Live 'perf' messages come every 5 s; until the first one, use what the server summary last reported.
  const perf = server.linked && up ? live.perf || server.perf : null;
  const hp = health(perf);
  const events = (live.events || []).filter(e => EVENT_TEXT[e.kind] || e.text);
  // The live list only arrives when something changes; after the window opens, ask once so it isn't empty meanwhile.
  const [seed, setSeed] = useState([]);
  useEffect(() => {
    if (live.players || !server.players.length) return;
    api('GET', `/servers/${server.id}/players`).then(l => setSeed(l.filter(p => p.online && p.info).map(p => p.info))).catch(() => {});
  }, [server.players.length]);
  // A server too old to answer questions (before 1.13) gives names only.
  const online = live.players || (seed.length || server.linkSupported ? seed : server.players.map(name => ({ name })));

  // Which friends reach this PC directly: refreshed while someone is online.
  useEffect(() => {
    if (!online.length) return;
    const load = () => api('GET', '/tailscale/peers').then(list => setPeers(Object.fromEntries(list.map(p => [p.ip, p])))).catch(() => {});
    load();
    const t = setInterval(load, 30000);
    return () => clearInterval(t);
  }, [online.length > 0]);

  const run = async f => { setErr(''); try { await f(); } catch (e) { setErr(e.message); } };
  const upload = file => run(async () => {
    const r = await fetch(`/api/servers/${server.id}/icon`, { method: 'POST', headers: { 'X-HostPilot': '1' }, body: await asIcon(file) });
    if (!r.ok) throw new Error((await r.json().catch(() => null))?.error || 'Upload failed.');
    setIconV(v => v + 1);
  });
  const send = e => {
    e.preventDefault();
    if (!say.trim()) return;
    run(async () => { await api('POST', `/servers/${server.id}/command`, { command: `say ${say.trim()}` }); setSay(''); });
  };

  return html`
    ${err && html`<div class="err" key="err">${err}</div>`}
    ${server.state === 'running' && html`<${Lag} key=${server.id} server=${server} level=${hp?.level} onJob=${onJob} goto=${goto} />`}
    <div class="stats">
      <${Stat} icon="players" label="Players" value=${html`${server.players.length}<small> / ${server.maxPlayers}</small>`}
        sub=${server.players.length ? server.players.join(', ') : up ? 'Nobody online' : 'Server is off'}>
        <${Spark} points=${h.map(p => p.players)} max=${server.maxPlayers} color="var(--info)" /><//>
      <${Stat} icon="cpu" label="CPU" value=${up ? `${server.cpu}%` : '–'} sub="Of the whole PC">
        <${Spark} points=${h.map(p => p.cpu)} max=${100} /><//>
      <${Stat} icon="memory" label="Memory" value=${up ? fmtGb(server.ramMb) : '–'} sub=${server.ramLimitMb ? `Limit ${fmtGb(server.ramLimitMb)}` : 'Used by the game'}>
        <${Spark} points=${h.map(p => p.ram)} max=${server.ramLimitMb} color="var(--violet)" /><//>
      <${Stat} icon="ticks" label=${html`Ticks ${hp && html`<span class=${`hp-pill ${hp.level}`}>${hp.label}</span>`}`}
        value=${!perf ? '–' : perf.sprinting ? html`${new Intl.NumberFormat(undefined, { notation: 'compact' }).format(perf.tps)}<small> /s</small>` : html`${perf.tps}<small> / ${perf.target || 20}</small>`}
        sub=${hp ? hp.note : !up ? 'Shown while the server runs' : !server.linkSupported ? 'This version doesn\'t report it' : server.linked && server.fromConsole ? 'This server doesn\'t report its ticks' : 'Asking the server…'}>
        <${Spark} points=${h.filter(p => p.tps != null).map(p => p.tps)} max=${perf?.sprinting ? 0 : perf?.target || 20} color=${LEVEL_COLOR[hp?.level] || 'var(--good)'} /><//>
    </div>
    <${Performance} key=${`perf-${server.id}`} server=${server} />

    <div class="ov-grid">
      <div class="ov-col">
        <section class="card">
          <h3><${Icon} name="players" /> Online now</h3>
          ${online.length === 0 && html`<div class="empty-mini">
            <span class="sub">${!up ? 'Start the server and friends can join.' : server.linked || !server.linkSupported ? 'Nobody is online right now. Share the address at the top and friends can join.' : 'Players show up here in a moment.'}</span></div>`}
          <ul class="online" role="list">${online.map(p => {
            const peer = peers[p.ip];
            return html`<li class="online-row">
              <span class="avatar" style=${`--h:${hue(p.name)}`}>${p.name[0]?.toUpperCase()}</span>
              <span class="grow"><b>${p.name}</b>
                <span class="sub online-meta">${p.gamemode || ''}${p.health != null ? ` · ♥ ${Math.ceil(p.health)}` : ''}${p.dim ? ` · ${p.dim.replace('minecraft:', '').replace('the_', '')}` : ''}</span></span>
              ${peer && html`<span class=${`link-badge ${peer.direct ? 'direct' : 'relay'}`} title=${peer.direct ? 'Connected straight to this PC' : `Through Tailscale's ${peer.relay || ''} relay`}>${peer.direct ? 'Direct' : 'Relayed'}</span>`}
              ${p.ping != null && html`<span class=${`ping ${pingLevel(p.ping)}`} title="Ping (round trip)"><i></i><i></i><i></i>${p.ping} ms</span>`}
            </li>`; })}</ul>
        </section>
        <section class="card">
          <h3><${Icon} name="overview" /> Recent activity</h3>
          ${events.length === 0 && html`<p class="sub" style="margin:0">${!server.linkSupported ? 'Joins and leaves show up here.' : server.linked ? 'Joins, leaves and deaths show up here.' : 'Joins, leaves and deaths show up here in a moment.'}</p>`}
          <div class="feed">${events.slice(0, 12).map(e => html`<div class="feed-row">
            <span class=${`feed-dot ${e.kind}`}></span>
            <span class="grow">${e.kind === 'death' && e.text ? e.text : html`<b>${e.name}</b> ${EVENT_TEXT[e.kind] || e.kind}`}</span>
            ${e.time && html`<span class="sub">${ago(e.time)}</span>`}
          </div>`)}</div>
          ${up && html`<form class="cmdline say" onSubmit=${send}>
            <input type="text" placeholder="Say something to everyone online…" aria-label="Message to everyone online" value=${say} onInput=${e => setSay(e.target.value)} />
            <button class="btn"><${Icon} name="send" /> Send</button></form>`}
        </section>
      </div>

      <div class="ov-col">
        <${Checkup} key=${server.id} server=${server} />
        <section class="card">
          <h3><${Icon} name="bolt" /> Quick actions</h3>
          <div class="quick">
            <button class="btn" onClick=${() => run(async () => onJob(await api('POST', `/servers/${server.id}/backups`)))}><${Icon} name="backup" /> Back up now</button>
            <button class="btn" onClick=${() => goto('files')}><${Icon} name="files" /> Browse files</button>
            ${server.addons && html`<button class="btn" onClick=${() => goto('mods')}><${Icon} name="mods" /> Add ${server.addons}</button>`}
            <button class="btn" onClick=${() => goto('world')}><${Icon} name="world" /> Import a world</button>
          </div>
        </section>
        ${!server.lobby && (!server.connection || server.connection === 'tailscale') ? html`<${Connection} server=${server} />` : html`<${HowFriendsJoin} server=${server} />`}
        <${JoinRule} key=${`rule-${server.id}`} server=${server} />
        <${ExtrasCard} key=${`extras-${server.id}`} server=${server} onJob=${onJob} />
        <section class="card">
          <h3><${Icon} name="user" /> Server icon</h3>
          <div class="row">
            ${server.icon
              ? html`<img class="srv-icon big" src=${`/api/servers/${server.id}/icon?v=${server.icon}${iconV}`} alt="Server icon" />`
              : html`<div class="srv-icon big letter">${server.name[0]?.toUpperCase()}</div>`}
            <div class="grow sub">Shown next to the server in everyone's multiplayer list. Any picture works; it's cropped square.</div>
          </div>
          <div class="row" style="margin-top:12px">
            <button class="btn" onClick=${() => pick.current.click()}><${Icon} name="upload" /> ${server.icon ? 'Change' : 'Choose a picture'}</button>
            ${server.icon > 0 && html`<button class="btn ghost" onClick=${() => run(() => api('DELETE', `/servers/${server.id}/icon`))}>Remove</button>`}
            <input ref=${pick} type="file" accept="image/*" hidden onChange=${e => e.target.files[0] && upload(e.target.files[0])} />
          </div>
        </section>
      </div>
    </div>`;
}

/** Overview for games other than Minecraft: load, the quick actions that apply, and how friends join. */
export function GameOverview({ server, hist, onJob, goto }) {
  const [err, setErr] = useState('');
  const up = server.state === 'running' || server.state === 'starting';
  const h = hist || [];
  const lobby = server.game === 'lobby';
  const [inside, setInside] = useState(0);
  const run = async f => { setErr(''); try { await f(); } catch (e) { setErr(e.message); } };
  return html`
    ${err && html`<div class="err" key="err">${err}</div>`}
    <div class="stats">
      <${Stat} icon="players" label="Players" value=${html`${lobby && up ? inside : '–'}<small> / ${server.maxPlayers}</small>`} sub=${lobby ? 'In all its servers together' : `${server.gameName} doesn't tell HostPilot who's online`} />
      <${Stat} icon="cpu" label="CPU" value=${up ? `${server.cpu}%` : '–'} sub="Of the whole PC">
        <${Spark} points=${h.map(p => p.cpu)} max=${100} /><//>
      <${Stat} icon="memory" label="Memory" value=${up ? fmtGb(server.ramMb) : '–'} sub="Used by the server">
        <${Spark} points=${h.map(p => p.ram)} max=${0} color="var(--violet)" /><//>
    </div>
    <${Performance} key=${`perf-${server.id}`} server=${server} />
    <div class="ov-grid">
      <div class="ov-col">
        ${lobby && html`<${LobbyCard} key=${`lobby-${server.id}`} server=${server} onJob=${onJob} onPlayers=${setInside} />`}
        <${HowFriendsJoin} server=${server} />
      </div>
      <div class="ov-col">
        <section class="card">
          <h3><${Icon} name="bolt" /> Quick actions</h3>
          <div class="quick">
            ${server.canBackup && html`<button class="btn" onClick=${() => run(async () => onJob(await api('POST', `/servers/${server.id}/backups`)))}><${Icon} name="backup" /> Back up now</button>`}
            <button class="btn" onClick=${() => goto('files')}><${Icon} name="files" /> Browse files</button>
            <button class="btn" disabled=${up} title=${up ? 'Stop the server first' : ''} onClick=${() => run(async () => onJob(await api('POST', `/servers/${server.id}/game-update`)))}><${Icon} name="download" /> Update ${server.gameName}</button>
          </div>
        </section>
        <section class="card">
          <h3><${Icon} name="world" /> Ports</h3>
          <ul class="tune-list">${server.ports.map(p => html`<li><code>${p.port} ${p.proto.toUpperCase()}</code> ${p.what}</li>`)}</ul>
        </section>
      </div>
    </div>`;
}

/**
 * "Why is it laggy?": whose side the lag is on (this server, this PC, one friend's connection), in plain words, and
 * the fixes HostPilot can make itself. One quiet line while all is well.
 */
function Lag({ server, level, onJob, goto }) {
  const [r, setR] = useState(null);
  const [busy, setBusy] = useState('');
  const [said, setSaid] = useState([]);
  const [err, setErr] = useState('');
  const [restart, setRestart] = useState('');
  const load = () => api('GET', `/servers/${server.id}/lag`).then(setR).catch(() => {});
  useEffect(() => { load(); const t = setInterval(load, 15000); return () => clearInterval(t); }, [level, server.players.length]);
  const act = async c => {
    const { id, arg } = c.fix;
    if (id === 'goto') return goto(arg);
    setErr(''); setBusy(c.id);
    const tell = (...lines) => setSaid(l => [...l.filter(x => !lines.includes(x)), ...lines]);
    try {
      if (id === 'settings') { tell(...await api('POST', `/servers/${server.id}/lag/settings`)); setRestart('needed'); }
      else if (id === 'mods') { onJob(await api('POST', `/servers/${server.id}/lag/mods`)); tell('Once the speed-up mods are in, restart to use them.'); setRestart('needed'); }
      else if (id === 'relay') {
        const changed = await api('POST', `/servers/${server.id}/relay-tune`);
        tell(...(changed.length ? changed : ['Already tuned for a relay: nothing to change.']));
        if (changed.length) setRestart('needed');
      } else if (id === 'direct') {
        const d = await api('POST', '/tailscale/direct', { path: arg });
        tell(d.direct ? `${c.where}: direct now.` : `${c.where}: still through the relay. HostPilot keeps trying while they play.`);
      }
    } catch (e) { setErr(e.message); }
    setBusy(''); load();
  };
  const go = async () => {
    setErr('');
    try { await api('POST', `/servers/${server.id}/restart-warned`); setRestart('soon'); } catch (e) { setErr(e.message); }
  };
  if (!r || r.level === 'off') return null;
  return html`<section class=${`lag-box ${r.level}`} role=${r.level === 'good' ? 'status' : 'alert'} aria-label="Is it lagging?">
    <b>${r.headline}.</b> ${r.text}
    ${r.causes.map(c => html`<div class=${`check-row ${c.level}`} key=${c.id}>
      <div class="grow"><b>${c.title}</b> <span class="lag-where">${c.where}</span><div class="sub">${c.text}</div></div>
      ${c.fix && html`<button class="btn small" disabled=${!!busy} onClick=${() => act(c)}>${busy === c.id ? (c.fix.id === 'direct' ? 'Trying… up to 30 s' : 'Working…') : c.fix.label}</button>`}
    </div>`)}
    ${err && html`<div class="err" key="err">${err}</div>`}
    ${said.length > 0 && html`<ul class="tune-list">${said.map(d => html`<li>${d}</li>`)}</ul>`}
    ${restart && html`<div class="tune"><button class="btn" disabled=${restart === 'soon'} onClick=${go}><${Icon} name="restart" /> ${restart === 'soon' ? 'Restarting in 30 s…' : 'Restart with a 30 s warning'}</button>
      <span class="sub">Everyone online sees a countdown in chat first.</span></div>`}
  </section>`;
}

/** Settings that make the server heavy, each fixed with one click. Changes apply at the next restart, which the host picks. */
function Checkup({ server }) {
  const [list, setList] = useState(null);
  const [done, setDone] = useState([]);
  const [restarting, setRestarting] = useState(false);
  const [err, setErr] = useState('');
  const load = () => api('GET', `/servers/${server.id}/checkup`).then(setList).catch(() => {});
  useEffect(() => { load(); }, []);
  const fix = async id => {
    setErr('');
    try { const r = await api('POST', `/servers/${server.id}/checkup/${id}`); setDone(d => [...d, r.done]); } catch (e) { setErr(e.message); }
    load();
  };
  const restart = async () => {
    setErr('');
    try { await api('POST', `/servers/${server.id}/restart-warned`); setRestarting(true); } catch (e) { setErr(e.message); }
  };
  if (!list) return null;
  return html`<section class="card">
    <h3><${Icon} name="ticks" /> Performance check</h3>
    ${!list.length && !done.length && html`<p class="sub" style="margin:0">Nothing heavy found. View distance, memory and mods all look right for a friends' server.</p>`}
    ${list.map(f => html`<div class=${`check-row ${f.level}`}>
      <div class="grow"><b>${f.title}</b><div class="sub">${f.text}</div></div>
      ${f.fixLabel && html`<button class="btn small" onClick=${() => fix(f.id)}>${f.fixLabel}</button>`}
    </div>`)}
    ${err && html`<div class="err" key="err">${err}</div>`}
    ${done.length > 0 && html`<div class="tune">
      <ul class="tune-list">${done.map(d => html`<li>${d}</li>`)}</ul>
      ${server.state === 'running' && html`<button class="btn" disabled=${restarting} onClick=${restart}><${Icon} name="restart" /> ${restarting ? 'Restarting in 30 s…' : 'Restart with a 30 s warning'}</button>
        <span class="sub">Everyone online sees a countdown in chat first.</span>`}
    </div>`}
  </section>`;
}

/** Can friends reach this PC directly (low ping), or only through a Tailscale relay, and what helps either way. */
function Connection({ server }) {
  const [ts, setTs] = useState(null);
  const [check, setCheck] = useState(null);
  const [busy, setBusy] = useState(false);
  const [tuned, setTuned] = useState(null);
  const load = async fresh => {
    setBusy(true);
    try {
      const t = await api('GET', '/tailscale');
      setTs(t);
      if (t.installed) setCheck(await api('GET', `/tailscale/check${fresh ? '?fresh=true' : ''}`));
    } catch { /* shown as unknown */ } finally { setBusy(false); }
  };
  useEffect(() => { load(false); }, []);
  const tune = async () => { setTuned('working'); setTuned(await api('POST', `/servers/${server.id}/relay-tune`).catch(e => [e.message])); };
  if (!ts) return null;
  return html`<section class="card">
    <h3><${Icon} name="link" /> Friends' connection</h3>
    ${!ts.installed ? html`<p class="sub" style="margin:0">Install <a href="https://tailscale.com/download" target="_blank" rel="noopener">Tailscale</a> so friends can join with low ping and no port forwarding.</p>`
      : !ts.running ? html`<p class="sub">Tailscale isn't connected, so friends can't reach this PC right now.</p>
          <button class="btn primary" onClick=${() => api('POST', '/tailscale/open').then(() => setTimeout(() => load(true), 8000))}>Open Tailscale</button>`
      : html`
        ${!check && html`<div class="skeleton" aria-busy="true" aria-label="Checking the connection"></div>`}
        ${check && html`<div class=${`conn-verdict ${check.good ? 'good' : 'warn'}`}>${check.verdict}</div>`}
        ${check?.sharedAddress && html`<details class="conn-more"><summary>What can I do?</summary>
          <ul>
            <li><b>Keep the relay</b> (now): it works; friends just have more ping. "Smooth over relay" below makes it steadier.</li>
            <li><b>Your own relay</b> (free): a Tailscale "peer relay" on a free Oracle Cloud server in Johannesburg. Steadier than the shared one.</li>
            <li><b>Ask your internet provider</b> for a public IPv4 address, or IPv6: then friends connect directly.</li>
          </ul></details>`}
        ${check?.nearestRelay && html`<p class="sub" style="margin:8px 0 0">Relayed friends go through Tailscale's ${check.nearestRelay} relay${check.relayMs ? ` (${Math.round(check.relayMs)} ms from you)` : ''}. HostPilot keeps nudging them onto a direct path while they play.</p>`}
        ${check && !check.good && html`<div class="tune">
          <button class="btn" disabled=${tuned === 'working'} onClick=${tune}><${Icon} name="bolt" /> ${tuned === 'working' ? 'Tuning…' : 'Smooth over relay'}</button>
          <span class="sub">Sends less data per player, so the relay stutters less. Only lowers settings; restart to apply.</span>
          ${Array.isArray(tuned) && html`<ul class="tune-list">${tuned.length ? tuned.map(t => html`<li>${t}</li>`) : html`<li>Already tuned: nothing to change.</li>`}</ul>`}
        </div>`}
        <${Friends} firewall=${check?.firewall} />
        <button class="btn ghost small" style="margin-top:10px" disabled=${busy} onClick=${() => load(true)}><${Icon} name="restart" size=${14} /> ${busy ? 'Checking…' : 'Check again'}</button>`}
  </section>`;
}

/** Friends online on Tailscale, direct or relayed, with a button that keeps trying until it's direct. */
function Friends({ firewall }) {
  const [peers, setPeers] = useState(null);
  const [tries, setTries] = useState({}); // ip → 'trying' | { direct, via }
  const [all, setAll] = useState(false);
  const load = () => api('GET', '/tailscale/peers').then(setPeers).catch(() => {});
  useEffect(() => { load(); }, []);
  const force = async ip => {
    setTries(t => ({ ...t, [ip]: 'trying' }));
    const r = await api('POST', '/tailscale/direct', { path: ip }).catch(() => ({ direct: false }));
    setTries(t => ({ ...t, [ip]: r }));
    load();
  };
  if (!peers?.length) return null;
  const failed = Object.values(tries).some(r => r && r !== 'trying' && !r.direct);
  return html`<div class="friends">
    <div class="side-label" style="padding:0;margin:12px 0 4px">On Tailscale now</div>
    ${(all ? peers : peers.slice(0, 4)).map(p => { const t = tries[p.ip]; return html`<div class="friend">
      <span class="avatar small" style=${`--h:${hue(p.user)}`}>${p.user[0]?.toUpperCase()}</span>
      <span class="grow">${p.user}<div class="sub">${t === 'trying' ? 'Trying to connect directly… (up to 30 s)'
        : t ? (t.direct ? `Direct now: ${t.via}` : `Still relayed${t.via ? `: ${t.via}` : ''}`)
        : p.direct ? 'Direct' : `Relayed through ${p.relay || 'Tailscale'}`}</div></span>
      ${!p.direct && html`<button class="btn small" disabled=${t === 'trying'} onClick=${() => force(p.ip)}>Connect directly</button>`}
    </div>`; })}
    ${peers.length > 4 && html`<button class="btn ghost small" style="justify-self:start" onClick=${() => setAll(a => !a)}>${all ? 'Show fewer' : `Show all ${peers.length}`}</button>`}
    ${failed && html`<div class="conn-verdict warn" style="margin-top:8px">
      Direct didn't work. ${firewall ? html`If <b>${firewall}</b>'s firewall is on, allow <code>tailscaled.exe</code> in it.` : ''}
      With a shared internet address (above), a direct path only works to friends whose own internet isn't shared.</div>`}
  </div>`;
}
