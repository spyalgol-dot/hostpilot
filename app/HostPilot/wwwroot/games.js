import { html, useState, useEffect } from './vendor/preact-htm.js';
import { BackupCopy, whereIs } from './backups.js';
import { api } from './api.js';
import { Icon } from './icons.js';
import { DangerConfirm } from './world.js';

const fmtSize = b => b > 1 << 30 ? `${(b / (1 << 30)).toFixed(1)} GB` : `${Math.max(1, Math.round(b / (1 << 20)))} MB`;
const portList = ports => ports.map(p => `${p.port} ${p.proto.toUpperCase()}`).join(', ');
const ext = (href, text) => html`<a href=${href} target="_blank" rel="noopener">${text}</a>`;

/** The address to give friends, as a button that copies it. */
export function CopyAddress({ address, title }) {
  const [copied, setCopied] = useState(false);
  const copy = () => { navigator.clipboard.writeText(address); setCopied(true); setTimeout(() => setCopied(false), 1500); };
  return html`<button class="address" onClick=${copy} title=${title || 'Copy the address friends join with'}>
    <${Icon} name="link" size=${14} /><code>${address}</code><span class="address-copy">${copied ? html`<${Icon} name="check" size=${14} /> Copied` : html`<${Icon} name="copy" size=${14} /> Copy`}</span></button>`;
}

/** What the host does for each way of connecting. HostPilot finds the apps; signing up and signing in happen in their own windows. */
function Steps({ c, server, opt, address, setAddress, save, busy, open, close }) {
  const port = c.port;
  switch (c.connection) {
    case 'playit': return html`<ol class="conn-steps">
      <li>Install ${ext('https://playit.gg/download', 'playit.gg')} on this PC and sign in to it in its own window.${opt.running ? html` <span class="badge">running</span>` : ''}</li>
      <li>${c.playitTunnel
        ? html`In playit, add a tunnel of type <b>${c.playitTunnel}</b> with local port <b>${port}</b>.`
        : html`playit's free plan has no tunnel type for this game. A custom tunnel for ${portList(c.ports)} needs playit Premium, so ZeroTier or Radmin VPN may suit better.`}</li>
      <li>Paste the address playit shows for the tunnel:
        <div class="row" style="margin-top:6px">
          <input type="text" placeholder="name.joinmc.link or 147.185.221.1:12345" value=${address} onInput=${e => setAddress(e.target.value)} style="flex:1" />
          <button class="btn" disabled=${busy} onClick=${save}>Save</button></div></li>
      <li>Friends join that address. They don't install anything.</li></ol>`;
    case 'zerotier': return html`<ol class="conn-steps">
      <li>Install ${ext('https://www.zerotier.com/download/', 'ZeroTier')} on this PC, make a free network at ${ext('https://my.zerotier.com', 'my.zerotier.com')} and join it.${opt.ip ? html` <span class="badge">connected</span>` : ''}</li>
      <li>Each friend installs ZeroTier and joins with your network ID.</li>
      <li>On my.zerotier.com, tick <b>Auth</b> next to each friend's device.</li>
      <li>${opt.ip ? 'Friends join the address below.' : "Once ZeroTier is connected on this PC, the address to give friends shows here."}</li></ol>`;
    case 'radmin': return html`<ol class="conn-steps">
      <li>Install ${ext('https://www.radmin-vpn.com/', 'Radmin VPN')} on this PC and create a network with a name and password.${opt.ip ? html` <span class="badge">connected</span>` : ''}</li>
      <li>Each friend installs Radmin VPN and joins that network.</li>
      <li>${opt.ip ? 'Friends join the address below.' : "Once Radmin VPN is connected on this PC, the address to give friends shows here."}</li></ol>`;
    case 'router': return html`<ol class="conn-steps">
      <li>HostPilot asks your router to forward ${portList(c.ports)} to this PC (UPnP must be on in the router's settings).
        <div class="row" style="margin-top:6px">
          ${server.routerPortsOpen
            ? html`<button class="btn" disabled=${busy} onClick=${close}>Close the ports</button>`
            : html`<button class="btn primary" disabled=${busy} onClick=${open}>${busy ? 'Asking the router…' : 'Open the ports'}</button>`}</div></li>
      <li>If Windows asks whether the server may use the network, allow it.</li>
      <li>Friends join your internet address below. It can change when the router restarts, so open the ports again then.</li></ol>`;
    default: return html`<ol class="conn-steps">
      <li>Install ${ext('https://tailscale.com/download', 'Tailscale')} on this PC and sign in.${opt.running ? html` <span class="badge">connected</span>` : ''}</li>
      <li>Each friend installs Tailscale, and you share this PC with them from Tailscale's admin page.</li>
      <li>Friends join the address below.</li></ol>`;
  }
}

/** Picks how friends reach this server: Tailscale, playit.gg, ZeroTier, Radmin VPN or the router's ports. */
export function HowFriendsJoin({ server }) {
  const [c, setC] = useState(null);
  const [err, setErr] = useState('');
  const [busy, setBusy] = useState(false);
  const [address, setAddress] = useState('');
  const load = () => api('GET', `/servers/${server.id}/connection`)
    .then(r => { setC(r); setAddress(r.connection === 'playit' ? server.publicAddress || '' : ''); })
    .catch(e => setErr(e.message));
  useEffect(() => { load(); }, [server.id, server.port, server.connection, server.publicAddress, server.routerPortsOpen]);
  const run = async f => { setErr(''); setBusy(true); try { await f(); await load(); } catch (e) { setErr(e.message); } finally { setBusy(false); } };
  if (!c) return html`<section class="card"><h3><${Icon} name="link" /> How friends join</h3><p class="sub" style="margin:0">${err || 'Loading…'}</p></section>`;
  const opt = c.options.find(o => o.id === c.connection) || c.options[0];
  return html`<section class="card">
    <h3><${Icon} name="link" /> How friends join</h3>
    <div class="conn-options" role="radiogroup" aria-label="How friends join">
      ${c.options.map(o => html`<label class=${`conn-option ${o.id === c.connection ? 'on' : ''}`}>
        <input type="radio" name=${`conn-${server.id}`} checked=${o.id === c.connection} disabled=${busy || !!o.blocked}
          onChange=${() => run(() => api('PUT', `/servers/${server.id}/config`, { connection: o.id }))} />
        <span class="grow"><b>${o.name}</b>${o.id !== 'router' && o.running ? html` <span class="badge">on this PC</span>` : o.id !== 'router' && o.installed ? html` <span class="badge">installed</span>` : ''}
          <small class=${o.blocked ? 'warn-text' : ''}>${o.blocked || o.free}</small></span></label>`)}
    </div>
    <${Steps} c=${c} server=${server} opt=${opt} address=${address} setAddress=${setAddress} busy=${busy}
      save=${() => run(() => api('PUT', `/servers/${server.id}/config`, { publicAddress: address }))}
      open=${() => run(() => api('POST', `/servers/${server.id}/router/open`))}
      close=${() => run(() => api('POST', `/servers/${server.id}/router/close`))} />
    ${c.address && html`<div class="row"><span class="sub">Give friends:</span><${CopyAddress} address=${c.address} /></div>`}
    ${err && html`<div class="err" style="margin-top:8px">${err}</div>`}
  </section>`;
}

/** Backups, a daily schedule and delete, for games other than Minecraft (no worlds to reset or import). */
export function GameWorldTab({ server, onJob }) {
  const [backups, setBackups] = useState(null);
  const [config, setConfig] = useState(null);
  const [err, setErr] = useState('');
  const [msg, setMsg] = useState('');
  const [danger, setDanger] = useState(null);
  const stopped = server.state === 'stopped' || server.state === 'crashed';
  const load = () => Promise.all([server.canBackup ? api('GET', `/servers/${server.id}/backups`) : [], api('GET', `/servers/${server.id}/config`)])
    .then(([b, c]) => { setBackups(b); setConfig(c); }).catch(e => setErr(e.message));
  useEffect(() => { load(); }, [server.id]);
  const job = async (path, title) => { setErr(''); setMsg(''); try { onJob(await api('POST', path), load); setMsg(title); } catch (e) { setErr(e.message); } };
  const saveCfg = async patch => {
    setErr('');
    try { await api('PUT', `/servers/${server.id}/config`, patch); setConfig(x => ({ ...x, ...patch })); setMsg('Saved.'); } catch (e) { setErr(e.message); }
  };
  if (!config) return html`<p class="sub">${err || 'Loading…'}</p>`;
  const schedule = config.schedule || [];
  const setSchedule = s => saveCfg({ schedule: s });

  return html`
    ${err && html`<div class="err">${err}</div>`}
    ${msg && html`<div class="ok" style="margin-bottom:10px">${msg}</div>`}
    <div class="card"><div class="row" style="margin-bottom:10px"><h3 style="margin:0">Backups</h3><span class="spacer"></span>
      ${server.canBackup && html`<button class="btn primary" onClick=${() => job(`/servers/${server.id}/backups`, 'Backing up…')}>Back up now</button>`}</div>
      ${!server.canBackup ? html`<p class="sub" style="margin:0">${server.gameName} keeps its saves outside the server folder and makes its own autosaves, so HostPilot doesn't back it up.</p>` : html`
        <div class="row">
          <label class="rule-num" style="flex:1"><span>Automatic backup every</span>
            <select value=${config.backupEveryHours} onChange=${e => saveCfg({ backupEveryHours: +e.target.value })}>
              ${[[0, 'Off'], [1, '1 hour'], [3, '3 hours'], [6, '6 hours'], [12, '12 hours'], [24, 'day']].map(([v, l]) => html`<option value=${v}>${l}</option>`)}
            </select></label>
          <label class="rule-num" style="flex:1"><span>Keep the newest</span>
            <input type="number" min="1" max="200" value=${config.backupKeep} onChange=${e => saveCfg({ backupKeep: +e.target.value })} /></label>
        </div>
        <p class="sub" style="margin:0 0 10px">The save folder only. Taken while the server runs, so a backup can miss the last few minutes before the game's own save.</p>
        <${BackupCopy} server=${server} backups=${backups} onJob=${onJob} onChanged=${load} />
        ${backups?.length === 0 && html`<p class="sub">No backups yet.</p>`}
        ${backups?.slice(0, 20).map(b => html`<div class="list-item">
          <div class="grow"><b>${new Date(b.time).toLocaleString()}</b><div class="sub">${fmtSize(b.size)}${whereIs(b, config.backupCopyTo)}</div></div>
          <button class="btn" disabled=${!stopped} title=${stopped ? '' : 'Stop the server first'}
            onClick=${() => confirm(`Restore the backup from ${new Date(b.time).toLocaleString()}? The save goes back to then. The current save is backed up first.`)
              && job(`/servers/${server.id}/backups/${encodeURIComponent(b.file)}/restore`, 'Restoring…')}>Restore</button>
        </div>`)}`}
    </div>

    <div class="card"><h3>Daily schedule</h3>
      ${schedule.length === 0 && html`<p class="sub">Nothing scheduled. A nightly restart keeps long-running servers smooth.</p>`}
      ${schedule.map((t, i) => html`<div class="row" style="margin-bottom:8px">
        <input type="time" value=${t.time} onChange=${e => setSchedule(schedule.map((x, j) => j === i ? { ...x, time: e.target.value } : x))} style="width:120px" />
        <select value=${t.action} onChange=${e => setSchedule(schedule.map((x, j) => j === i ? { ...x, action: e.target.value } : x))} style="width:170px">
          <option value="restart">Restart</option>${server.canBackup && html`<option value="backup">Back up</option>`}
          ${server.takesCommands && html`<option value="command">Run a command</option>`}</select>
        ${t.action === 'command' && html`<input type="text" value=${t.command || ''} onChange=${e => setSchedule(schedule.map((x, j) => j === i ? { ...x, command: e.target.value } : x))} style="flex:1" />`}
        <button class="btn ghost" aria-label="Remove" onClick=${() => setSchedule(schedule.filter((_, j) => j !== i))}>✕</button>
      </div>`)}
      <button class="btn" onClick=${() => setSchedule([...schedule, { time: '05:00', action: 'restart' }])}>+ Add a job</button>
    </div>

    <div class="card danger-zone"><h3>Danger zone</h3>
      <div class="danger-row">
        <div class="grow"><b>Delete this server</b><div class="sub">The whole server folder goes to the Recycle Bin; its backups stay in HostPilot's backups folder.</div></div>
        <button class="btn danger-solid" disabled=${!stopped} onClick=${() => setDanger({ title: 'Delete this server', word: server.name.trim().toLowerCase(),
          body: `${server.name} disappears from HostPilot and its folder goes to the Recycle Bin. Friends can't join it any more. Its backups are kept.`,
          go: () => api('DELETE', `/servers/${server.id}`).catch(e => setErr(e.message)) })}>Delete server</button>
      </div>
      ${!stopped && html`<p class="sub" style="margin:8px 0 0">Stop the server to use this.</p>`}
    </div>
    ${danger && html`<${DangerConfirm} ...${danger} onClose=${() => setDanger(null)} />`}`;
}
