import { html, useState, useRef, useEffect } from './vendor/preact-htm.js';
import { api } from './api.js';

const fmtGb = mb => `${(mb / 1024).toFixed(mb % 1024 ? 1 : 0)} GB`;
const ago = t => {
  const s = Math.round((Date.now() - t) / 1000);
  return s < 60 ? 'just now' : s < 3600 ? `${Math.floor(s / 60)} min ago` : `${Math.floor(s / 3600)} h ago`;
};

/** A filled line graph of the last few minutes; values are scaled to [0, max]. */
function Spark({ points, max, color = 'var(--accent)' }) {
  if (points.length < 2) return html`<div class="spark empty-spark">Collecting…</div>`;
  const top = Math.max(max || 0, ...points, 1);
  const xy = points.map((v, i) => `${(i / (points.length - 1)) * 100},${30 - (v / top) * 28}`);
  return html`<svg class="spark" viewBox="0 0 100 30" preserveAspectRatio="none" aria-hidden="true">
    <polygon points=${`0,30 ${xy.join(' ')} 100,30`} fill=${color} opacity=".14" />
    <polyline points=${xy.join(' ')} fill="none" stroke=${color} stroke-width="1.6" vector-effect="non-scaling-stroke" />
  </svg>`;
}

function Stat({ label, value, sub, children }) {
  return html`<div class="stat"><div class="stat-top"><span>${label}</span><b>${value}</b></div>
    ${sub && html`<div class="sub stat-sub">${sub}</div>`}${children}</div>`;
}

const EVENT_TEXT = { join: 'joined', leave: 'left', death: 'died' };
const LEVEL_COLOR = { good: 'var(--accent)', warn: 'var(--warn)', bad: 'var(--danger)', info: 'var(--info)', idle: 'var(--muted)' };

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

const LAG_TIPS = [
  ['Pre-generate the world', 'World & backups → Pre-generate. Exploring new land is the biggest cause of lag.', 'world'],
  ['Lower view and simulation distance', 'Settings. Simulation distance 4–6 is plenty for friends.', 'settings'],
  ['Remove heavy or client-only mods', 'Mods. Client-only mods do nothing on a server but still cost memory.', 'mods'],
];

export function Overview({ server, live, hist, onJob, goto }) {
  const [err, setErr] = useState('');
  const [say, setSay] = useState('');
  const [iconV, setIconV] = useState(0);
  const pick = useRef();
  const up = server.state === 'running' || server.state === 'starting';
  const h = hist || [];
  // Live 'perf' messages come every 5 s; until the first one, use what the server summary last reported.
  const perf = server.linked && up ? live.perf || server.perf : null;
  const hp = health(perf);
  const events = (live.events || []).filter(e => EVENT_TEXT[e.kind] || e.text);

  const run = async f => { setErr(''); try { await f(); } catch (e) { setErr(e.message); } };
  const upload = file => run(async () => {
    const r = await fetch(`/api/servers/${server.id}/icon`, { method: 'POST', headers: { 'X-HostPilot': '1' }, body: file });
    if (!r.ok) throw new Error((await r.json().catch(() => null))?.error || 'Upload failed.');
    setIconV(v => v + 1);
  });
  const send = e => {
    e.preventDefault();
    if (!say.trim()) return;
    run(async () => { await api('POST', `/servers/${server.id}/command`, { command: `say ${say.trim()}` }); setSay(''); });
  };

  return html`
    ${err && html`<div class="err">${err}</div>`}
    ${hp && (hp.level === 'bad' || hp.level === 'warn') && html`<div class=${`lag-box ${hp.level}`}>
      <b>${hp.label}.</b> ${hp.note}
      ${!perf.stalledMs && html`<div class="lag-tips">${LAG_TIPS.map(([t, d, tab]) => html`<button class="lag-tip" onClick=${() => goto(tab)}><b>${t}</b><span>${d}</span></button>`)}</div>`}
    </div>`}
    <div class="stats">
      <${Stat} label="Players" value=${`${server.players.length} / ${server.maxPlayers}`}
        sub=${server.players.length ? server.players.join(', ') : up ? 'Nobody online' : 'Server is off'}>
        <${Spark} points=${h.map(p => p.players)} max=${server.maxPlayers} color="var(--info)" /><//>
      <${Stat} label="CPU" value=${up ? `${server.cpu}%` : '–'} sub="Of the whole PC">
        <${Spark} points=${h.map(p => p.cpu)} max=${100} /><//>
      <${Stat} label="Memory" value=${up ? fmtGb(server.ramMb) : '–'} sub=${`Limit ${fmtGb(server.ramLimitMb)}`}>
        <${Spark} points=${h.map(p => p.ram)} max=${server.ramLimitMb} color="#b07cff" /><//>
      <${Stat} label=${html`Ticks ${hp && html`<span class=${`hp-pill ${hp.level}`}>${hp.label}</span>`}`}
        value=${!perf ? '–' : perf.sprinting ? html`${new Intl.NumberFormat(undefined, { notation: 'compact' }).format(perf.tps)}<small> /s</small>` : html`${perf.tps}<small> / ${perf.target || 20}</small>`}
        sub=${hp ? hp.note : !up ? 'Shown while the server runs' : !server.linkSupported ? 'Needs a Fabric server' : 'Waiting for HostPilot Link…'}>
        <${Spark} points=${h.filter(p => p.tps != null).map(p => p.tps)} max=${perf?.sprinting ? 0 : perf?.target || 20} color=${LEVEL_COLOR[hp?.level] || 'var(--accent)'} /><//>
    </div>

    <div class="ov-grid">
      <div class="card">
        <h3>Recent activity</h3>
        ${events.length === 0 && html`<p class="sub" style="margin:0">${server.linked ? 'Joins, leaves and deaths show up here.' : 'Joins, leaves and deaths show up here once HostPilot Link is connected.'}</p>`}
        <div class="feed">${events.slice(0, 12).map(e => html`<div class="feed-row">
          <span class=${`feed-dot ${e.kind}`}></span>
          <span class="grow">${e.kind === 'death' && e.text ? e.text : html`<b>${e.name}</b> ${EVENT_TEXT[e.kind] || e.kind}`}</span>
          ${e.time && html`<span class="sub">${ago(e.time)}</span>`}
        </div>`)}</div>
        ${up && html`<form class="cmdline say" onSubmit=${send}>
          <input type="text" placeholder="Say something to everyone online…" value=${say} onInput=${e => setSay(e.target.value)} />
          <button class="btn">Send</button></form>`}
      </div>

      <div>
        <div class="card">
          <h3>Server icon</h3>
          <div class="row">
            ${server.icon
              ? html`<img class="srv-icon big" src=${`/api/servers/${server.id}/icon?v=${server.icon}${iconV}`} alt="Server icon" />`
              : html`<div class="srv-icon big letter">${server.name[0]?.toUpperCase()}</div>`}
            <div class="grow sub">Shown next to the server in everyone's multiplayer list. Any picture works; it's cropped square.</div>
          </div>
          <div class="row" style="margin-top:12px">
            <button class="btn" onClick=${() => pick.current.click()}>${server.icon ? 'Change' : 'Choose a picture'}</button>
            ${server.icon > 0 && html`<button class="btn ghost" onClick=${() => run(() => api('DELETE', `/servers/${server.id}/icon`))}>Remove</button>`}
            <input ref=${pick} type="file" accept="image/*" hidden onChange=${e => e.target.files[0] && upload(e.target.files[0])} />
          </div>
        </div>
        <div class="card">
          <h3>Quick actions</h3>
          <div class="quick">
            <button class="btn" onClick=${() => run(async () => onJob(await api('POST', `/servers/${server.id}/backups`)))}>Back up now</button>
            <button class="btn" onClick=${() => goto('files')}>Browse files</button>
            <button class="btn" onClick=${() => goto('mods')}>Add mods</button>
            <button class="btn" onClick=${() => goto('settings')}>Settings</button>
          </div>
        </div>
        <${Connection} />
      </div>
    </div>`;
}

/** Can friends reach this PC directly (low ping), or only through a Tailscale relay? */
function Connection() {
  const [ts, setTs] = useState(null);
  const [check, setCheck] = useState(null);
  const [busy, setBusy] = useState(false);
  const load = async fresh => {
    setBusy(true);
    try {
      const t = await api('GET', '/tailscale');
      setTs(t);
      if (t.installed) setCheck(await api('GET', `/tailscale/check${fresh ? '?fresh=true' : ''}`));
    } catch { /* shown as unknown */ } finally { setBusy(false); }
  };
  useEffect(() => { load(false); }, []);
  if (!ts) return null;
  return html`<div class="card"><h3>Friends' connection</h3>
    ${!ts.installed ? html`<p class="sub" style="margin:0">Install <a href="https://tailscale.com/download" target="_blank" rel="noopener">Tailscale</a> so friends can join with low ping and no port forwarding.</p>`
      : !ts.running ? html`<p class="sub">Tailscale isn't connected, so friends can't reach this PC right now.</p>
          <button class="btn primary" onClick=${() => api('POST', '/tailscale/open').then(() => setTimeout(() => load(true), 8000))}>Open Tailscale</button>`
      : html`
        ${check && html`<div class=${`conn-verdict ${check.good ? 'good' : 'warn'}`}>${check.verdict}</div>`}
        ${check?.nearestRelay && html`<p class="sub" style="margin:8px 0 0">If a friend can't connect directly, they go through Tailscale's ${check.nearestRelay} relay${check.relayMs ? ` (${Math.round(check.relayMs)} ms from you)` : ''}. HostPilot keeps nudging relayed players onto a direct path while they play.</p>`}
        <${Friends} firewall=${check?.firewall} />
        <button class="btn small" style="margin-top:10px" disabled=${busy} onClick=${() => load(true)}>${busy ? 'Checking…' : 'Check again'}</button>`}
  </div>`;
}

/** Friends online on Tailscale, direct or relayed, with a button that keeps trying until it's direct. */
function Friends({ firewall }) {
  const [peers, setPeers] = useState(null);
  const [tries, setTries] = useState({}); // ip → 'trying' | { direct, via }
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
    ${peers.map(p => { const t = tries[p.ip]; return html`<div class="friend">
      <span class=${`dot ${p.direct ? 'running' : 'starting'}`}></span>
      <span class="grow">${p.user}<div class="sub">${t === 'trying' ? 'Trying to connect directly… (up to 30 s)'
        : t ? (t.direct ? `Direct now: ${t.via}` : `Still relayed${t.via ? `: ${t.via}` : ''}`)
        : p.direct ? 'Direct' : `Relayed through ${p.relay || 'Tailscale'}`}</div></span>
      ${!p.direct && html`<button class="btn small" disabled=${t === 'trying'} onClick=${() => force(p.ip)}>Connect directly</button>`}
    </div>`; })}
    ${failed && html`<div class="conn-verdict warn" style="margin-top:8px">
      Direct didn't work. ${firewall ? html`<b>${firewall}</b> is this PC's firewall and is the usual cause: in it, allow <code>tailscaled.exe</code> (C:\\Program Files\\Tailscale) for incoming and outgoing traffic.` : 'An antivirus firewall on this PC is the usual cause: allow tailscaled.exe in it.'}
      If it still fails, the block is on your friend's side (their firewall, or a mobile/hotspot connection).</div>`}
  </div>`;
}
