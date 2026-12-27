import { html, useState, useEffect, useRef } from './vendor/preact-htm.js';
import { api } from './api.js';
import { Backdrop } from './ui.js';
import { BackupCopy, whereIs } from './backups.js';
import { SharedCard, SendCard } from './shared.js';

const fmtSize = b => b > 1 << 30 ? `${(b / (1 << 30)).toFixed(1)} GB` : `${Math.max(1, Math.round(b / (1 << 20)))} MB`;
const REASONS = { manual: 'Manual', auto: 'Automatic', scheduled: 'Scheduled', 'before-restore': 'Before a restore', 'before-version': 'Before a version change', 'before-reset-nether': 'Before Nether reset', 'before-reset-end': 'Before End reset', 'before-import': 'Before a world import', 'before-update': 'Before a mod update', 'before-fix': 'Before fixing a crash', 'before-shared': 'Before getting the shared world' };

export function WorldTab({ server, lines, onJob }) {
  const [backups, setBackups] = useState(null);
  const [config, setConfig] = useState(null);
  const [err, setErr] = useState('');
  const [msg, setMsg] = useState('');
  const [radius, setRadius] = useState(2000);
  const [danger, setDanger] = useState(null);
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
    <${SharedCard} server=${server} stopped=${stopped} onJob=${onJob} />
    <${SendCard} server=${server} stopped=${stopped} onJob=${onJob} />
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
      <${BackupCopy} server=${server} backups=${backups} onJob=${onJob} onChanged=${load} />
      ${backups?.length === 0 && html`<p class="sub">No backups yet.</p>`}
      ${backups?.slice(0, 20).map(b => {
        const reason = b.file.replace(/^\d{8}-\d{6}-/, '').replace(/(-\d+)?\.zip$/, '');
        return html`<div class="list-item">
          <div class="grow"><b>${new Date(b.time).toLocaleString()}</b><div class="sub">${REASONS[reason] || reason} · ${fmtSize(b.size)}${whereIs(b, config.backupCopyTo)}</div></div>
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
      <button class="btn" onClick=${() => job('POST', `/servers/${server.id}/export-world`, undefined, 'Exporting…', dir => api('POST', '/reveal', { path: dir }))}>Export world as .zip</button>
    </div>

    <${MapPresetCard} server=${server} stopped=${stopped} config=${config} saveCfg=${saveCfg} job=${job} />

    <${ImportWorld} server=${server} stopped=${stopped} onAsk=${setDanger} />

    <div class="card danger-zone"><h3>Danger zone</h3>
      <p class="sub" style="margin-top:-6px">These delete things for good. HostPilot backs up first, but players lose anything they built since.</p>
      <div class="danger-row">
        <div class="grow"><b>Reset the Nether</b><div class="sub">Deletes every Nether build, portal link and fortress loot. It regenerates on the next visit.</div></div>
        <button class="btn danger-solid" disabled=${!stopped} onClick=${() => setDanger({ title: 'Reset the Nether', word: 'nether',
          body: 'Everything built in the Nether is deleted for good (a backup is taken first). Portals lead to a brand-new Nether.',
          go: () => job('POST', `/servers/${server.id}/reset/nether`, undefined, 'Resetting the Nether…') })}>Reset the Nether</button>
      </div>
      <div class="danger-row">
        <div class="grow"><b>Reset the End</b><div class="sub">Deletes the End islands, builds and the dragon fight state.</div></div>
        <button class="btn danger-solid" disabled=${!stopped} onClick=${() => setDanger({ title: 'Reset the End', word: 'end',
          body: 'Every End island, build and elytra spot is deleted for good (a backup is taken first). The dragon fight starts over.',
          go: () => job('POST', `/servers/${server.id}/reset/end`, undefined, 'Resetting the End…') })}>Reset the End</button>
      </div>
      <div class="danger-row">
        <div class="grow"><b>Delete this server</b><div class="sub">Only if you're sure you'll never play it again. The whole server folder (world, mods, settings) goes to the Recycle Bin; its backups stay in HostPilot's backups folder.</div></div>
        <button class="btn danger-solid" disabled=${!stopped} onClick=${() => setDanger({ title: 'Delete this server', word: server.name.trim().toLowerCase(),
          body: `${server.name} disappears from HostPilot and its folder goes to the Recycle Bin. Friends can't join it any more. Its backups are kept, and you can restore the folder from the Recycle Bin until it's emptied.`,
          go: () => api('DELETE', `/servers/${server.id}`).catch(e => setErr(e.message)) })}>Delete server</button>
      </div>
      ${!stopped && html`<p class="sub" style="margin:8px 0 0">Stop the server to use these.</p>`}
    </div>
    ${danger && html`<${DangerConfirm} ...${danger} onClose=${() => setDanger(null)} />`}`;
}

/** Minigame maps (Lucky Block Bedwars, Hunger Games…): keep the ready-to-play world and put it back after every game. */
function MapPresetCard({ server, stopped, config, saveCfg, job }) {
  const [savedAt, setSavedAt] = useState(undefined);
  const load = () => api('GET', `/servers/${server.id}/map`).then(r => setSavedAt(r.savedAt)).catch(() => {});
  useEffect(() => { load(); }, [server.id]);
  const run = (action, title) => job('POST', `/servers/${server.id}/map/${action}`, undefined, title, load);
  return html`<div class="card"><h3>Map preset</h3>
    <p class="sub" style="margin-top:-6px">For minigame maps: save the world while it's ready to play, then get a fresh copy back after every game.</p>
    <div class="row" style="margin-bottom:10px">
      <span class="grow sub">${savedAt === undefined ? '' : savedAt ? `Preset saved ${new Date(savedAt).toLocaleString()}.` : 'No preset saved yet.'}</span>
      <button class="btn" disabled=${!stopped} title=${stopped ? '' : 'Stop the server first'}
        onClick=${() => (!savedAt || confirm('Replace the saved preset with the map as it is now?')) && run('save', 'Saving the map preset…')}>Save this map as the preset</button>
      <button class="btn primary" disabled=${!stopped || !savedAt} title=${stopped ? '' : 'Stop the server first'}
        onClick=${() => confirm('Put the fresh map back? Everything changed since the preset was saved is replaced.') && run('reset', 'Putting the fresh map back…')}>Reset to the preset</button>
    </div>
    <label class="check"><input type="checkbox" checked=${config.resetMapOnStart} disabled=${!savedAt} onChange=${e => saveCfg({ resetMapOnStart: e.target.checked })} />
      <span>Fresh map every time the server starts<small>Each round begins on the preset. Players' items and levels reset with the map's player data.</small></span></label>
  </div>`;
}

/** A red, typed confirmation for things that can't be undone by clicking around. */
export function DangerConfirm({ title, body, word, go, onClose }) {
  const [typed, setTyped] = useState('');
  const box = useRef();
  useEffect(() => box.current?.focus(), []); // autofocus doesn't fire for a dialog added after page load
  const ok = typed.trim().toLowerCase() === word;
  return html`<${Backdrop} onClose=${onClose}>
    <div class="modal danger-modal" role="alertdialog" aria-label=${title}>
      <h2>${title}?</h2>
      <p>${body}</p>
      <label class="field"><span>Type <b>${word}</b> to confirm</span>
        <input ref=${box} type="text" value=${typed} onInput=${e => setTyped(e.target.value)}
          onKeyDown=${e => e.key === 'Enter' && ok && (go(), onClose())} /></label>
      <div class="foot">
        <button class="btn ghost" onClick=${onClose}>Cancel</button>
        <button class="btn danger-solid" disabled=${!ok} onClick=${() => { go(); onClose(); }}>${title}</button>
      </div>
    </div><//>`;
}

const ago = t => {
  const d = (Date.now() - new Date(t)) / 86400000;
  return d < 1 ? 'today' : d < 2 ? 'yesterday' : d < 30 ? `${Math.floor(d)} days ago` : new Date(t).toLocaleDateString();
};

/** Bring in a singleplayer world from this PC's launchers, or a .zip someone sent. */
function ImportWorld({ server, stopped, onAsk }) {
  const [saves, setSaves] = useState(null);
  const [err, setErr] = useState('');
  const [msg, setMsg] = useState('');
  const [q, setQ] = useState('');
  const pick = useRef();
  useEffect(() => { api('GET', '/saves').then(setSaves).catch(e => setErr(e.message)); }, []);

  const replace = (what, go) => onAsk({ title: 'Replace the world', word: 'replace',
    body: `${server.name}'s current world is swapped for ${what}. HostPilot backs the current one up first, so you can get it back from Backups.`, go });
  const run = async f => { setErr(''); setMsg(''); try { await f(); setMsg('Importing… watch the progress in the corner.'); } catch (e) { setErr(e.message); } };
  const fromSave = s => replace(`"${s.name}" (${s.launcher})`, () => run(() => api('POST', `/servers/${server.id}/world/import`, { path: s.path })));
  const fromZip = file => replace(`the world in ${file.name}`, () => run(async () => {
    const r = await fetch(`/api/servers/${server.id}/world/upload`, { method: 'POST', headers: { 'X-HostPilot': '1' }, body: file });
    if (!r.ok) throw new Error((await r.json().catch(() => null))?.error || 'Upload failed.');
  }));
  const shown = (saves || []).filter(s => !q || `${s.name} ${s.launcher}`.toLowerCase().includes(q.toLowerCase()));

  return html`<div class="card"><div class="row" style="margin-bottom:10px"><h3 style="margin:0">Import a world</h3><span class="spacer"></span>
      <button class="btn" disabled=${!stopped} onClick=${() => pick.current.click()}>Upload a .zip</button>
      <input ref=${pick} type="file" accept=".zip" hidden onChange=${e => { e.target.files[0] && fromZip(e.target.files[0]); e.target.value = ''; }} /></div>
    <p class="sub" style="margin:-4px 0 10px">Play a singleplayer world with friends: pick one from this PC (Minecraft, TLauncher, CurseForge, Modrinth, Prism) or upload a .zip.
      ${!stopped && html` <b>Stop the server first.</b>`}</p>
    ${err && html`<div class="err">${err}</div>`}${msg && html`<div class="ok" style="margin-bottom:8px">${msg}</div>`}
    ${saves?.length > 6 && html`<input type="text" placeholder="Search worlds…" value=${q} onInput=${e => setQ(e.target.value)} style="margin-bottom:8px" />`}
    ${saves?.length === 0 && html`<p class="sub">No singleplayer worlds found on this PC.</p>`}
    <div class="saves">${shown.slice(0, 40).map(s => html`<div class="save">
      ${s.hasIcon ? html`<img src=${`/api/saves/icon?path=${encodeURIComponent(s.path)}`} alt="" width="40" height="40" />` : html`<span class="save-blank"></span>`}
      <div class="grow"><b>${s.name}</b><div class="sub">${s.launcher} · played ${ago(s.played)}</div></div>
      <button class="btn small" disabled=${!stopped} onClick=${() => fromSave(s)}>Use this world</button>
    </div>`)}</div>
  </div>`;
}

/** Shown when a server crashed: what broke, which mod is to blame, and a button for each thing to try. */
export function CrashBox({ server, onJob }) {
  const [crash, setCrash] = useState(null);
  const [open, setOpen] = useState(false);
  const [err, setErr] = useState('');
  useEffect(() => { setErr(''); if (server.state === 'crashed') api('GET', `/servers/${server.id}/crash`).then(setCrash).catch(() => {}); }, [server.state]);
  if (server.state !== 'crashed' || !crash) return null;
  const fix = async f => {
    if (!f.install && !confirm(`Switch ${f.name} off and start the server?\n\nWhile it's off, blocks and items it added disappear from the world. A backup is made first.`)) return;
    setErr('');
    try { onJob(await api('POST', `/servers/${server.id}/crash/fix`, { file: f.file, install: f.install })); } catch (e) { setErr(e.message); }
  };
  return html`<div class="alert">
    ${crash.file === 'latest.log' ? 'The server closed' : 'Crash report from'} ${new Date(crash.time).toLocaleString()}${crash.cause ? `: ${crash.cause}` : ''}.
    ${crash.hint && html`<div>${crash.hint}</div>`}
    ${crash.fixes.slice(0, 3).map((f, i) => html`<div class="row" style="margin:6px 0">
      <span class="grow">${i === 0 ? 'Likely cause: ' : 'Or: '}<b>${f.name}</b> ${f.why}.</span>
      <button class="btn small" onClick=${() => fix(f)}>${f.install ? 'Get it and start' : 'Switch it off and start'}</button></div>`)}
    ${err && html`<div class="err">${err}</div>`}
    <button class="btn ghost small" onClick=${() => setOpen(true)}>View crash report</button>
    <button class="btn ghost small" onClick=${() => dispatchEvent(new CustomEvent('hp-ask', { detail: { about: 'crash' } }))}>Explain this crash</button>
    ${open && html`<${Backdrop} onClose=${() => setOpen(false)}>
      <div class="modal wide" role="dialog"><h2>${crash.file}</h2><pre class="console" style="max-height:60vh">${crash.text}</pre>
        <div class="foot"><button class="btn" onClick=${() => navigator.clipboard.writeText(crash.text)}>Copy</button>
          <button class="btn ghost" onClick=${() => setOpen(false)}>Close</button></div></div><//>`}
  </div>`;
}

/** Discord channel messages for up/down/crash and player activity. */
export function DiscordCard({ server }) {
  const [cfg, setCfg] = useState(null);
  const [url, setUrl] = useState('');
  const [msg, setMsg] = useState('');
  const [err, setErr] = useState('');
  useEffect(() => { api('GET', `/servers/${server.id}/config`).then(c => { setCfg(c); setUrl(c.discordWebhook || ''); }).catch(() => {}); }, [server.id]);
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
