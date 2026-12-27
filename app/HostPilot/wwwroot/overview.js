import { html, useState, useEffect, locale } from './words.js';
import { api } from './api.js';
import { Icon } from './icons.js';
import { fmtGb, health, hue, isUp, want } from './lib.js';
import { every } from './live.js';
import { act, useAddress } from './shell.js';
import { LobbyCard } from './lobby.js';
import { Performance } from './performance.js';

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

/** One figure in the strip at the top: its name, a word on how it is, the figure, and its last few minutes. */
function Stat({ label, word, level, value, children }) {
  return html`<section class="fig" aria-label=${label}><div class="fig-name"><span>${label}</span>${word && html`<em class=${level || ''}>${word}</em>`}</div><b>${value}</b>${children}</section>`;
}

const EVENT_TEXT = { join: 'joined', leave: 'left', death: 'died' };
const EVENT_ICON = { join: 'enter', leave: 'leave', death: 'skull' };
const LEVEL_COLOR = { good: 'var(--good)', warn: 'var(--warn)', bad: 'var(--danger)', info: 'var(--info)', idle: 'var(--muted)' };
const WORLDS = { overworld: 'Overworld', the_nether: 'The Nether', the_end: 'The End' };
const MODES = { survival: 'Survival', creative: 'Creative', adventure: 'Adventure', spectator: 'Spectator' };
/** Where a player is and how they play; a mod's own world keeps its own name. */
const whereIs = p => [p.dim && (WORLDS[p.dim.replace('minecraft:', '')] || p.dim), p.gamemode && (MODES[p.gamemode] || p.gamemode)].filter(Boolean);

const pingLevel = ms => ms == null ? '' : ms < 60 ? 'good' : ms < 130 ? 'warn' : 'bad';

/** In place of the numbers while a server is off: what's left before friends can play, and the button that starts it. */
function Off({ server, goto }) {
  const asleep = server.state === 'sleeping', busy = server.state === 'stopping', address = useAddress(server);
  if (address === undefined && !server.lobby) return html`<section class="card off-card"><div class="skeleton"></div></section>`;
  const way = !!(address || server.lobby);
  const step = (n, done, title, text, go, label, main) => html`<li class=${done ? 'done' : ''}><span class="off-n">${done ? html`<${Icon} name="check" size=${15} />` : n}</span>
    <span class="grow"><b>${title}</b><small>${text}</small></span>
    ${label && html`<button class=${`btn ${main ? 'primary' : ''}`} disabled=${busy} onClick=${go}>${label}</button>`}</li>`;
  return html`<section class="card off-card">
    <h3>${asleep ? 'Asleep until someone joins' : busy ? 'Stopping…' : way ? 'Ready when you are' : 'Two steps and friends can play'}</h3>
    <ol class="off-steps">
      ${step(1, way, way ? 'Friends have a way in' : 'Pick how friends join', way ? server.lobby ? `Through ${server.lobby.name}.` : html`At <code>${address}</code>` : 'Free, and it takes a few minutes the first time.',
        () => goto('friends'), way ? null : 'Set it up', true)}
      ${step(2, false, asleep ? 'Wake it up yourself' : 'Start the server', asleep ? 'Or let the first friend who joins do it.' : 'The first start takes a little longer.', () => act(server, 'start'), asleep ? 'Wake up' : 'Start', way)}
    </ol></section>`;
}

export function Overview({ server, live, hist, onJob, goto }) {
  const [err, setErr] = useState('');
  const [say, setSay] = useState('');
  const [peers, setPeers] = useState({});
  const [most, setMost] = useState(0);
  const up = isUp(server);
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
    return every(30000, load);
  }, [online.length > 0]);

  const run = async f => { setErr(''); try { await f(); } catch (e) { setErr(e.message); } };
  const send = e => {
    e.preventDefault();
    if (!say.trim()) return;
    run(async () => { await api('POST', `/servers/${server.id}/command`, { command: `say ${say.trim()}` }); setSay(''); });
  };

  return html`
    ${err && html`<div class="err" key="err">${err}</div>`}
    ${server.state === 'running' && html`<${Lag} key=${server.id} server=${server} level=${hp?.level} onJob=${onJob} goto=${goto} />`}
    ${!up && html`<${Off} server=${server} goto=${goto} />`}
    ${up && html`<div class="figs">
      <${Stat} label="Playing" word=${most > server.players.length ? `Most today ${most}` : ''} value=${html`${server.players.length} <small>of ${server.maxPlayers}</small>`}>
        <${Spark} points=${h.map(p => p.players)} max=${server.maxPlayers} color="var(--info)" /><//>
      <${Stat} label="Speed" word=${hp?.label} level=${hp?.level}
        value=${!perf ? html`– <small>${!server.linkSupported ? 'not told by this version' : server.linked && server.fromConsole ? 'not told by this server' : 'asking the server…'}</small>`
          : perf.sprinting ? html`${new Intl.NumberFormat(locale, { notation: 'compact' }).format(perf.tps)} <small>a second</small>` : html`${perf.tps} <small>${perf.target && perf.target !== 20 ? `of ${perf.target} a second` : 'a second'}</small>`}>
        <${Spark} points=${h.filter(p => p.tps != null).map(p => p.tps)} max=${perf?.sprinting ? 0 : perf?.target || 20} color=${LEVEL_COLOR[hp?.level] || 'var(--good)'} /><//>
      <${Stat} label="Memory" value=${html`${fmtGb(server.ramMb)} ${server.ramLimitMb > 0 && html`<small>of ${fmtGb(server.ramLimitMb)}</small>`}`}>
        <${Spark} points=${h.map(p => p.ram)} max=${server.ramLimitMb} color="var(--violet)" /><//>
      <${Stat} label="Processor" value=${html`${server.cpu}% <small>of this computer</small>`}>
        <${Spark} points=${h.map(p => p.cpu)} max=${100} color="var(--warn)" /><//>
    </div>`}

    <div class="ov-grid">
      <div class="ov-col">
        ${up && html`<section>
          <div class="title"><h2>Online now</h2></div>
          ${online.length === 0 ? html`<p class="sub">${server.linked || !server.linkSupported ? 'Nobody is online right now. Send friends the address above and they can join.' : 'Players show up here in a moment.'}</p>`
          : html`<ul class="rows" role="list">${online.map(p => {
            const peer = peers[p.ip];
            return html`<li key=${p.name}>
              <span class="avatar" style=${`--h:${hue(p.name)}`}>${p.name[0]?.toUpperCase()}</span>
              <span class="grow"><b translate="no">${p.name}</b>${whereIs(p).length > 0 && html`<small>${whereIs(p).map((w, i) => html`${i ? ', ' : ''}<span>${w}</span>`)}</small>`}</span>
              ${p.health != null && html`<small class="row-more">${Math.ceil(p.health)} health</small>`}
              ${peer && html`<span class=${`link-badge ${peer.direct ? 'direct' : 'relay'}`} title=${peer.direct ? 'Connected straight to this PC' : `Through Tailscale's ${peer.relay || ''} relay`}>${peer.direct ? 'Direct' : 'Relayed'}</span>`}
              ${p.ping != null && html`<span class=${`ping ${pingLevel(p.ping)}`} title="Ping (round trip)"><i></i><i></i><i></i>${p.ping} ms</span>`}
              ${server.linked && p.uuid && html`<button class="btn" aria-label=${`Give items to ${p.name}`} onClick=${() => { want.give = p.name; goto('players'); }}>Give items</button>`}
            </li>`; })}</ul>`}
        </section>`}
        <section>
          <div class="title"><h2>What happened</h2></div>
          ${events.length === 0 && html`<p class="sub">${!server.linkSupported ? 'Joins and leaves show up here.' : server.linked || !up ? 'Joins, leaves and deaths show up here.' : 'Joins, leaves and deaths show up here in a moment.'}</p>`}
          <ul class="rows" role="list">${events.slice(0, 12).map(e => html`<li class=${`did ${e.kind}`}>
            <${Icon} name=${EVENT_ICON[e.kind] || 'info'} size=${17} />
            <span class="grow">${e.kind === 'death' && e.text ? e.text : html`<b translate="no">${e.name}</b> ${EVENT_TEXT[e.kind] || e.kind}`}</span>
            ${e.time && html`<small>${ago(e.time)}</small>`}
          </li>`)}</ul>
          ${up && html`<form class="cmdline say" onSubmit=${send}>
            <input type="text" placeholder="Say something to everyone online…" aria-label="Message to everyone online" value=${say} onInput=${e => setSay(e.target.value)} />
            <button class="btn"><${Icon} name="send" /> Send</button></form>`}
        </section>
      </div>

      <div class="ov-col">
        <section>
          <div class="title"><h2>Do something</h2></div>
          <${Things} list=${[['backup', 'Back up now', () => run(async () => onJob(await api('POST', `/servers/${server.id}/backups`)))], ['clock', 'Bring back a backup', () => goto('backups')],
            server.addons && ['mods', `Add ${server.addons}`, () => goto('mods')], ['world', 'Play on another world', () => goto('world')], ['settings', 'Change the settings', () => goto('settings')]]} />
        </section>
        <${Checkup} key=${server.id} server=${server} />
      </div>
    </div>
    <${Performance} key=${`perf-${server.id}`} server=${server} onDay=${setMost} />`;
}

/** Things to do, one row each: [icon, words, what it does, why it can't be done now]. */
const Things = ({ list }) => html`<div class="things">${list.filter(Boolean).map(([icon, label, go, not]) => html`<button key=${icon} disabled=${!!not} title=${not || undefined} onClick=${go}><${Icon} name=${icon} size=${18} /><span class="grow">${label}</span></button>`)}</div>`;

/** Overview for games other than Minecraft: load, the quick actions that apply, and how friends join. */
export function GameOverview({ server, hist, onJob, goto }) {
  const [err, setErr] = useState('');
  const up = isUp(server);
  const h = hist || [];
  const lobby = server.game === 'lobby';
  const [inside, setInside] = useState(0);
  const run = async f => { setErr(''); try { await f(); } catch (e) { setErr(e.message); } };
  const quick = html`<section>
    <div class="title"><h2>Do something</h2></div>
    <${Things} list=${[server.canBackup && ['backup', 'Back up now', () => run(async () => onJob(await api('POST', `/servers/${server.id}/backups`)))], ['files', 'Browse files', () => goto('files')],
      ['download', `Update ${server.gameName}`, () => run(async () => onJob(await api('POST', `/servers/${server.id}/game-update`))), up && 'Stop the server first'], ['settings', 'Change the settings', () => goto('settings')]]} />
  </section>`;
  const ports = html`<section>
    <div class="title"><h2>Ports</h2></div>
    <ul class="rows" role="list">${server.ports.map(p => html`<li><code>${p.port} ${p.proto.toUpperCase()}</code><small>${p.what}</small></li>`)}</ul>
  </section>`;
  return html`
    ${err && html`<div class="err" key="err">${err}</div>`}
    ${!up && html`<${Off} server=${server} goto=${goto} />`}
    ${up && html`<div class="figs">
      <${Stat} label="Playing" value=${lobby ? html`${inside} <small>in all its servers</small>` : html`– <small>${server.gameName} doesn't say</small>`} />
      <${Stat} label="Memory" value=${fmtGb(server.ramMb)}>
        <${Spark} points=${h.map(p => p.ram)} max=${0} color="var(--violet)" /><//>
      <${Stat} label="Processor" value=${html`${server.cpu}% <small>of this computer</small>`}>
        <${Spark} points=${h.map(p => p.cpu)} max=${100} color="var(--warn)" /><//>
    </div>`}
    <div class=${`ov-grid ${lobby ? '' : 'even'}`}>
      ${lobby && html`<div class="ov-col"><${LobbyCard} key=${`lobby-${server.id}`} server=${server} onJob=${onJob} onPlayers=${setInside} /></div>`}
      ${lobby ? html`<div class="ov-col">${quick}${ports}</div>` : html`${quick}${ports}`}
    </div>
    <${Performance} key=${`perf-${server.id}`} server=${server} />`;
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
  useEffect(() => { load(); return every(15000, load); }, [level, server.players.length]);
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
  if (!r || r.level === 'off' || r.level === 'good' && !r.causes.length && !said.length && !err) return null; // the page's own heading says that all is well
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
  return html`<section>
    <div class="title"><h2>Performance check</h2></div>
    ${!list.length && !done.length && html`<p class="sub">Nothing heavy found. View distance, memory and mods all look right for a friends' server.</p>`}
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
