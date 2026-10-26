import { html, useState, useEffect } from './vendor/preact-htm.js';
import { api } from './api.js';

const fmtSize = b => b > 1 << 30 ? `${(b / (1 << 30)).toFixed(1)} GB` : `${Math.max(1, Math.round(b / (1 << 20)))} MB`;
const REASONS = { manual: 'Manual', auto: 'Automatic', scheduled: 'Scheduled', 'before-restore': 'Before a restore', 'before-reset-nether': 'Before Nether reset', 'before-reset-end': 'Before End reset' };

export function WorldTab({ server, lines, onJob }) {
  const [backups, setBackups] = useState(null);
  const [config, setConfig] = useState(null);
  const [err, setErr] = useState('');
  const [msg, setMsg] = useState('');
  const [radius, setRadius] = useState(2000);
  const running = server.state === 'running';
  const stopped = server.state === 'stopped' || server.state === 'crashed';

  const load = () => Promise.all([api('GET', `/servers/${server.id}/backups`), api('GET', `/servers/${server.id}/config`)])
    .then(([b, c]) => { setBackups(b); setConfig(c); }).catch(e => setErr(e.message));
  useEffect(() => { load(); }, [server.id]);

  const job = async (method, path, body, title, onResult) => {
    setErr(''); setMsg('');
    try { onJob(await api(method, path, body), load, onResult); if (title) setMsg(title); } catch (e) { setErr(e.message); }
  };
  const saveCfg = async patch => {
    setErr('');
    try { await api('PUT', `/servers/${server.id}/config`, patch); setConfig(c => ({ ...c, ...patch })); setMsg('Saved.'); } catch (e) { setErr(e.message); }
  };
  const cmd = c => api('POST', `/servers/${server.id}/command`, { command: c }).catch(e => setErr(e.message));
  const chunky = [...(lines || [])].reverse().find(l => l.includes('[Chunky]') || l.includes('Task running for') || l.includes('Task finished for'));

  if (!config) return html`<p class="sub">${err || 'Loading…'}</p>`;
  const schedule = config.schedule || [];
  const setSchedule = s => saveCfg({ schedule: s });

  return html`
    ${err && html`<div class="err">${err}</div>`}
    ${msg && html`<div class="ok" style="margin-bottom:10px">${msg}</div>`}
    <div class="card"><div class="row" style="margin-bottom:10px"><h3 style="margin:0">Backups</h3><span class="spacer"></span>
      <button class="btn primary" onClick=${() => job('POST', `/servers/${server.id}/backups`, undefined, 'Backing up…')}>Back up now</button></div>
      <div class="row">
        <label class="rule-num" style="flex:1"><span>Automatic backup every</span>
          <select value=${config.backupEveryHours} onChange=${e => saveCfg({ backupEveryHours: +e.target.value })}>
            ${[[0, 'Off'], [1, '1 hour'], [3, '3 hours'], [6, '6 hours'], [12, '12 hours'], [24, 'day']].map(([v, l]) => html`<option value=${v}>${l}</option>`)}
          </select></label>
        <label class="rule-num" style="flex:1"><span>Keep the newest</span>
          <input type="number" min="1" max="200" value=${config.backupKeep} onChange=${e => saveCfg({ backupKeep: +e.target.value })} /></label>
      </div>
      <p class="sub" style="margin:0 0 10px">Taken while the server runs (saving pauses for a moment). The world, mods and configs; not logs or downloadable libraries.</p>
      ${backups?.length === 0 && html`<p class="sub">No backups yet.</p>`}
      ${backups?.slice(0, 20).map(b => {
        const reason = b.file.replace(/^\d{8}-\d{6}-/, '').replace(/\.zip$/, '');
        return html`<div class="list-item">
          <div class="grow"><b>${new Date(b.time).toLocaleString()}</b><div class="sub">${REASONS[reason] || reason} · ${fmtSize(b.size)}</div></div>
          <button class="btn" disabled=${!stopped} title=${stopped ? '' : 'Stop the server first'}
            onClick=${() => confirm(`Restore the backup from ${new Date(b.time).toLocaleString()}? The world, mods and configs go back to then. The current state is backed up first.`) && job('POST', `/servers/${server.id}/backups/${encodeURIComponent(b.file)}/restore`, undefined, 'Restoring…')}>Restore</button>
        </div>`;
      })}
    </div>

    <div class="card"><h3>Daily schedule</h3>
      ${schedule.length === 0 && html`<p class="sub">Nothing scheduled. A nightly restart keeps long-running servers smooth.</p>`}
      ${schedule.map((t, i) => html`<div class="row" style="margin-bottom:8px">
        <input type="time" value=${t.time} onChange=${e => setSchedule(schedule.map((x, j) => j === i ? { ...x, time: e.target.value } : x))} style="width:120px" />
        <select value=${t.action} onChange=${e => setSchedule(schedule.map((x, j) => j === i ? { ...x, action: e.target.value } : x))} style="width:170px">
          <option value="restart">Restart (warns at 5 and 1 min)</option><option value="backup">Back up</option><option value="command">Run a command</option></select>
        ${t.action === 'command' && html`<input type="text" placeholder="say Good morning!" value=${t.command || ''} onChange=${e => setSchedule(schedule.map((x, j) => j === i ? { ...x, command: e.target.value } : x))} style="flex:1" />`}
        <button class="btn ghost" aria-label="Remove" onClick=${() => setSchedule(schedule.filter((_, j) => j !== i))}>✕</button>
      </div>`)}
      <button class="btn" onClick=${() => setSchedule([...schedule, { time: '05:00', action: 'restart' }])}>+ Add a job</button>
    </div>

    <div class="card"><h3>World</h3>
      <div class="field"><span>Pre-generate chunks (needs Chunky, part of the performance mods)</span>
        <div class="row">
          <input type="number" min="100" step="100" value=${radius} onInput=${e => setRadius(+e.target.value)} style="width:120px" aria-label="Radius in blocks" />
          <span class="sub">blocks around 0,0</span>
          <button class="btn" disabled=${!running} onClick=${async () => { await cmd('chunky center 0 0'); await cmd(`chunky radius ${radius}`); await cmd('chunky start'); setMsg('Pre-generation started; it runs in the background.'); }}>Start</button>
          <button class="btn" disabled=${!running} onClick=${() => cmd('chunky pause')}>Pause</button>
          <button class="btn" disabled=${!running} onClick=${() => cmd('chunky continue')}>Continue</button>
        </div>
        <small>Generating the world ahead of time stops lag spikes when friends explore. ${chunky ? `Last: ${chunky.replace(/^\[[^\]]*\] \[[^\]]*\]: /, '')}` : ''}</small></div>
      <div class="row">
        <button class="btn" disabled=${!stopped} onClick=${() => confirm('Delete the Nether? It regenerates when someone next goes there. A backup is taken first.') && job('POST', `/servers/${server.id}/reset/nether`, undefined, 'Resetting the Nether…')}>Reset the Nether</button>
        <button class="btn" disabled=${!stopped} onClick=${() => confirm('Delete the End (including the dragon fight)? A backup is taken first.') && job('POST', `/servers/${server.id}/reset/end`, undefined, 'Resetting the End…')}>Reset the End</button>
        <button class="btn" onClick=${() => job('POST', `/servers/${server.id}/export-world`, undefined, 'Exporting…', dir => api('POST', '/reveal', { path: dir }))}>Export world as .zip</button>
      </div>
      ${!stopped && html`<p class="sub" style="margin:8px 0 0">Stop the server to reset dimensions or restore backups.</p>`}
    </div>`;
}

/** Shown when a server crashed: what broke and which mod Fabric blames. */
export function CrashBox({ server }) {
  const [crash, setCrash] = useState(null);
  const [open, setOpen] = useState(false);
  useEffect(() => { if (server.state === 'crashed') api('GET', `/servers/${server.id}/crash`).then(setCrash).catch(() => {}); }, [server.state]);
  if (server.state !== 'crashed' || !crash) return null;
  return html`<div class="alert">
    Crash report from ${new Date(crash.time).toLocaleString()}${crash.cause ? `: ${crash.cause}` : ''}.
    ${crash.suspects && html`<div>Likely cause: <b>${crash.suspects}</b>. Try disabling it on the Mods tab.</div>`}
    <button class="btn ghost small" onClick=${() => setOpen(true)}>View crash report</button>
    ${open && html`<div class="backdrop" onClick=${e => e.target === e.currentTarget && setOpen(false)}>
      <div class="modal wide"><h2>${crash.file}</h2><pre class="console" style="max-height:60vh">${crash.text}</pre>
        <div class="foot"><button class="btn" onClick=${() => navigator.clipboard.writeText(crash.text)}>Copy</button>
          <button class="btn ghost" onClick=${() => setOpen(false)}>Close</button></div></div></div>`}
  </div>`;
}

/** Discord channel messages for up/down/crash and player activity. */
export function DiscordCard({ server }) {
  const [cfg, setCfg] = useState(null);
  const [url, setUrl] = useState('');
  const [msg, setMsg] = useState('');
  const [err, setErr] = useState('');
  useEffect(() => { api('GET', `/servers/${server.id}/config`).then(c => { setCfg(c); setUrl(c.discordWebhook || ''); }); }, [server.id]);
  if (!cfg) return null;
  const save = async patch => {
    setErr(''); setMsg('');
    try { await api('PUT', `/servers/${server.id}/config`, patch); setCfg(c => ({ ...c, ...patch })); setMsg('Saved.'); } catch (e) { setErr(e.message); }
  };
  return html`<div class="card"><h3>Discord</h3>
    <label class="field"><span>Webhook URL (Discord channel settings → Integrations → Webhooks → Copy URL)</span>
      <div class="row"><input type="text" value=${url} onInput=${e => setUrl(e.target.value)} placeholder="https://discord.com/api/webhooks/…" style="flex:1" />
        <button class="btn" onClick=${() => save({ discordWebhook: url.trim() })}>Save</button>
        <button class="btn" onClick=${() => api('POST', `/servers/${server.id}/discord-test`).then(() => setMsg('Sent a test message.')).catch(e => setErr(e.message))}>Test</button></div></label>
    <label class="check"><input type="checkbox" checked=${cfg.discordJoins} onChange=${e => save({ discordJoins: e.target.checked })} />
      <span>Also post joins, leaves and deaths<small>Server up, down and crashes are always posted.</small></span></label>
    ${err && html`<div class="err">${err}</div>`}${msg && html`<div class="ok">${msg}</div>`}
  </div>`;
}
