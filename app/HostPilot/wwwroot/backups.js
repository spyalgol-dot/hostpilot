import { html, useState, useEffect, useRef, locale, dec } from './words.js';
import { api } from './api.js';
import { openResult } from './pc.js';
import { want } from './lib.js';
import { Backdrop, ask } from './ui.js';

/** Where a backup is, when second copies are on (or a copy outlived the backup on this PC). */
const whereIs = (b, copying) =>
  !b.here ? ' · only in the second place' : b.copied ? ' · on this PC and in the second place' : copying ? ' · only on this PC' : '';

/** The "second copy" part of the Backups card: pick a cloud folder or another drive, and see when copying fails. */
export function BackupCopy({ server, backups, onJob, onChanged }) {
  const [c, setC] = useState(null);
  const [open, setOpen] = useState(false);
  const [folder, setFolder] = useState('');
  const [busy, setBusy] = useState(false);
  const [err, setErr] = useState('');
  const load = () => api('GET', `/servers/${server.id}/backup-copy`).then(r => { setC(r); setFolder(f => f || r.folder || ''); }).catch(e => setErr(e.message));
  useEffect(() => { setC(null); setErr(''); setOpen(false); }, [server.id]);
  useEffect(() => { load(); }, [server.id, backups]); // a backup just finished: did its copy work?
  const save = async path => {
    setBusy(true); setErr('');
    try {
      const job = await api('PUT', `/servers/${server.id}/backup-copy`, { folder: path });
      setOpen(false);
      if (job) onJob(job, () => { load(); onChanged?.(); });
      await load();
      onChanged?.();
    } catch (e) { setErr(e.message); }
    setBusy(false);
  };
  if (!c) return err ? html`<div class="err">${err}</div>` : null;

  return html`<div class="field second-copy"><span>Second copy, somewhere else</span>
    ${c.folder && !open ? html`<div class="row">
        <span class="grow" style="overflow-wrap:anywhere">Every backup is also copied to <b>${c.folder}</b></span>
        <button class="btn" disabled=${busy} onClick=${() => setOpen(true)}>Change</button>
        <button class="btn ghost" disabled=${busy} onClick=${() => save('')}>Turn off</button></div>`
      : !open ? html`<div class="row"><span class="sub grow" style="margin:0">Off. If this PC's disk dies, the world and its backups go with it.</span>
        <button class="btn" onClick=${() => setOpen(true)}>Choose a place</button></div>`
      : html`
        ${c.places.map(p => html`<div class="list-item"><div class="grow"><b translate="no">${p.name}</b><div class="sub" style="overflow-wrap:anywhere">${p.path}</div></div>
          <button class="btn" disabled=${busy} onClick=${() => save(p.path)}>Use this</button></div>`)}
        ${c.places.length === 0 && html`<small>No cloud folder or other drive found on this PC. Plug in a USB drive, or type a folder.</small>`}
        <div class="row" style="margin-top:8px">
          <input type="text" class="grow" aria-label="Folder for the second copy" placeholder="E:\\ or C:\\Users\\you\\OneDrive" value=${folder} onInput=${e => setFolder(e.target.value)} />
          <button class="btn primary" disabled=${busy || !folder.trim()} onClick=${() => save(folder)}>${busy ? 'Checking…' : 'Save'}</button>
          <button class="btn ghost" onClick=${() => { setOpen(false); setErr(''); setFolder(c.folder || ''); }}>Cancel</button></div>`}
    ${(open || c.folder) && html`<small>A cloud folder uploads it with that app's own space (a big world can be several GB). Old copies are cleaned up like the ones here, and each copy is read back to check it.</small>`}
    ${c.problem && html`<small class="warn-text">The last copy didn't work: ${c.problem} The backup on this PC is fine, and the next one tries again.</small>`}
    ${err && html`<div class="err" key="err">${err}</div>`}
  </div>`;
}

const fmtSize = b => b > 1 << 30 ? `${dec(b / (1 << 30), 1)} GB` : b < 1 << 20 ? `${Math.max(1, Math.round(b / 1024))} KB` : `${Math.round(b / (1 << 20))} MB`;
const REASONS = { manual: 'Manual', auto: 'Automatic', scheduled: 'Scheduled', 'before-restore': 'Before a restore', 'before-undo': 'Before an undo', 'before-area': 'Before bringing back an area',
  'before-version': 'Before a version change', 'before-reset-nether': 'Before Nether reset', 'before-reset-end': 'Before End reset', 'before-import': 'Before a world import', 'before-update': 'Before a mod update', 'before-fix': 'Before fixing a crash', 'before-shared': 'Before getting the shared world', 'before-game-night': 'Before a game night', 'before-season': 'Before a new season' };
const why = b => { const r = b.file.replace(/^\d{8}-\d{6}-/, '').replace(/(-\d+)?\.(zip|hpb)$/, ''); return REASONS[r] || r; };
const when = b => new Date(b.time).toLocaleString(locale);

/** How backups are kept: only what changed or whole .zip files, and a password on them. */
export function BackupKind({ server, config, backups, onSave, onChanged }) {
  const [room, setRoom] = useState(null);
  const [asking, setAsking] = useState(false);
  const [err, setErr] = useState('');
  const load = () => api('GET', `/servers/${server.id}/backup-room`).then(setRoom).catch(() => {});
  useEffect(() => { load(); }, [server.id, backups]);
  const small = config.smallBackups !== false;
  const unlock = async () => {
    setErr('');
    try { await api('PUT', `/servers/${server.id}/backup-lock`, { password: null }); await load(); onChanged?.(); } catch (e) { setErr(e.message); }
  };
  return html`
    <label class="check"><input type="checkbox" checked=${small || room?.locked} disabled=${room?.locked} onChange=${e => onSave({ smallBackups: e.target.checked })} />
      <span>Only store what changed<small>${small
        ? `Every backup is still a full one to restore, but takes a fraction of the room.${room ? ` All of them together use ${fmtSize(room.bytes)}.` : ''} Need a file for another program? Use "Save as .zip" on a backup.`
        : `Every backup is a whole .zip.${room ? ` All of them together use ${fmtSize(room.bytes)}.` : ''}`}</small></span></label>
    ${(small || room?.locked) && html`<label class="check"><input type="checkbox" checked=${room?.locked || false} disabled=${!room} onChange=${e => { if (room.locked) unlock(); else setAsking(true); e.target.checked = room.locked; }} />
      <span>Lock backups with a password<small>${room?.locked
        ? 'New backups are encrypted. This PC opens them by itself; anywhere else needs the password. Unticking this leaves the older ones locked.'
        : 'So nobody else with access to the cloud folder or USB drive can open your world.'}</small></span></label>`}
    ${err && html`<div class="err" key="err">${err}</div>`}
    ${asking && html`<${LockDialog} server=${server} onClose=${() => setAsking(false)} onDone=${() => { setAsking(false); load(); onChanged?.(); }} />`}`;
}

function LockDialog({ server, onClose, onDone }) {
  const [p, setP] = useState('');
  const [again, setAgain] = useState('');
  const [busy, setBusy] = useState(false);
  const [err, setErr] = useState('');
  const go = async () => {
    setBusy(true); setErr('');
    try { await api('PUT', `/servers/${server.id}/backup-lock`, { password: p }); onDone(); } catch (e) { setErr(e.message); setBusy(false); }
  };
  return html`<${Backdrop} onClose=${onClose}><div class="modal" role="dialog" aria-label="Lock backups"><h2>Lock backups with a password</h2>
    <p>Write it down somewhere safe. If this PC breaks and the password is lost, nobody can open these backups, not even HostPilot.</p>
    <label class="field"><span>Password (8 characters or more)</span><input type="password" autocomplete="new-password" value=${p} onInput=${e => setP(e.target.value)} /></label>
    <label class="field"><span>The same password again</span><input type="password" autocomplete="new-password" value=${again} onInput=${e => setAgain(e.target.value)} /></label>
    ${again && p !== again && html`<p class="sub">They're not the same yet.</p>`}
    ${err && html`<div class="err" key="err">${err}</div>`}
    <div class="foot"><button class="btn ghost" onClick=${onClose}>Cancel</button>
      <button class="btn primary" disabled=${busy || p.length < 8 || p !== again} onClick=${go}>${busy ? 'Locking…' : 'Lock new backups'}</button></div>
  </div><//>`;
}

/** The backups themselves, newest first, with everything you can do with one. */
export function BackupList({ server, backups, config, stopped, minecraft, job }) {
  const [open, setOpen] = useState(null);
  const [dialog, setDialog] = useState(null);
  const [all, setAll] = useState(false);
  const [mark, setMark] = useState(''); // the one someone asked the assistant for
  const box = useRef();
  useEffect(() => {
    const go = () => { if (want.backup) { setMark(want.backup); want.backup = ''; } };
    go();
    addEventListener('hp-section', go);
    return () => removeEventListener('hp-section', go);
  }, []);
  useEffect(() => {
    const i = mark && backups ? backups.findIndex(b => b.file === mark) : -1;
    if (i >= 10 && !all) setAll(true);
    else if (i >= 0) box.current?.scrollIntoView({ block: 'center' });
  }, [mark, backups, all]);
  const at = b => `/servers/${server.id}/backups/${encodeURIComponent(b.file)}`;
  const what = minecraft ? 'The world, mods and configs go back to then. The current state is backed up first.' : 'The save goes back to then. The current save is backed up first.';
  if (!backups) return null;
  return html`
    ${backups.length === 0 && html`<p class="sub">No backups yet.</p>`}
    ${backups.slice(0, all ? undefined : 10).map(b => html`<div class=${`list-item wrap ${b.file === mark ? 'marked' : ''}`} key=${b.file} ref=${b.file === mark ? box : null}>
      <div class="grow"><b>${when(b)}</b> ${b.locked && html`<span class="badge">locked</span>`} ${b.problem ? html`<span class="badge warn">has a problem</span>` : b.tested && html`<span class="badge ok">tested</span>`}
        <div class="sub">${why(b)} · ${fmtSize(b.size)}${whereIs(b, config.backupCopyTo)}</div>
        ${b.problem && html`<div class="sub warn-text">${b.problem}</div>`}</div>
      <button class="btn ghost" aria-expanded=${open === b.file} onClick=${() => setOpen(open === b.file ? null : b.file)}>Options</button>
      <button class="btn" disabled=${!stopped} title=${stopped ? '' : 'Stop the server first'}
        onClick=${async () => await ask({ title: `Go back to ${when(b)}?`, body: what, yes: 'Restore it', danger: true }) && job('POST', `${at(b)}/restore`, undefined, 'Restoring…')}>Restore</button>
      ${open === b.file && html`<div class="row more">
        <button class="btn small" onClick=${() => job('POST', `${at(b)}/test`, undefined, 'Testing the backup…')}>Test it</button>
        ${minecraft && html`<button class="btn small" disabled=${!stopped} title=${stopped ? '' : 'Stop the server first'} onClick=${() => setDialog({ kind: 'area', b })}>Bring back one area</button>
          <button class="btn small" onClick=${() => setDialog({ kind: 'server', b })}>Open as a new server</button>`}
        <button class="btn small" onClick=${() => job('POST', `${at(b)}/zip`, undefined, 'Saving a .zip…', dir => openResult(dir))}>Save as .zip</button></div>`}
    </div>`)}
    ${!all && backups.length > 10 && html`<button class="btn ghost" onClick=${() => setAll(true)}>Show all ${backups.length}</button>`}
    ${dialog?.kind === 'area' && html`<${AreaDialog} b=${dialog.b} onClose=${() => setDialog(null)} onGo=${body => { setDialog(null); job('POST', `${at(dialog.b)}/area`, body, 'Bringing the area back…'); }} />`}
    ${dialog?.kind === 'server' && html`<${AsServer} name=${`${server.name} ${new Date(dialog.b.time).toLocaleDateString(locale, { day: 'numeric', month: 'short' })}`} onClose=${() => setDialog(null)}
      onGo=${name => { setDialog(null); job('POST', `${at(dialog.b)}/server`, { name }, `Making ${name}…`); }} />`}`;
}

function AreaDialog({ b, onClose, onGo }) {
  const [a, setA] = useState({ dimension: 'overworld', x: '', z: '', radius: 48 });
  const put = k => e => setA({ ...a, [k]: e.target.value });
  const whole = v => /^-?\d{1,8}$/.test(String(v).trim());
  const ok = whole(a.x) && whole(a.z) && +a.radius >= 1 && +a.radius <= 1024;
  return html`<${Backdrop} onClose=${onClose}><div class="modal" role="dialog" aria-label="Bring back one area"><h2>Bring back one area</h2>
    <p class="sub" style="margin-top:-6px">The land, buildings, chests and animals there go back to ${when(b)}. The rest of the world and everyone's items stay as they are.</p>
    <label class="field"><span>Where</span><select value=${a.dimension} onChange=${put('dimension')}>
      <option value="overworld">Overworld</option><option value="nether">Nether</option><option value="end">End</option></select></label>
    <div class="grid2">
      <label class="field"><span>X in the middle</span><input type="text" inputmode="numeric" placeholder="120" value=${a.x} onInput=${put('x')} /></label>
      <label class="field"><span>Z in the middle</span><input type="text" inputmode="numeric" placeholder="-340" value=${a.z} onInput=${put('z')} /></label></div>
    <label class="field"><span>Blocks to each side</span><input type="number" min="1" max="1024" value=${a.radius} onInput=${put('radius')} />
      <small>Press F3 in the game and stand in the middle: the first and last numbers after XYZ are X and Z. It works in squares of 16 blocks, so a little more around the edge comes along.</small></label>
    <div class="foot"><button class="btn ghost" onClick=${onClose}>Cancel</button>
      <button class="btn primary" disabled=${!ok} onClick=${() => onGo({ dimension: a.dimension, x: +a.x, z: +a.z, radius: Math.round(+a.radius) })}>Bring it back</button></div>
  </div><//>`;
}

function AsServer({ name, onClose, onGo }) {
  const [n, setN] = useState(name);
  return html`<${Backdrop} onClose=${onClose}><div class="modal" role="dialog" aria-label="Open as a new server"><h2>Open as a new server</h2>
    <p>Makes a separate server from this backup, to look around in or play on. Your server now stays exactly as it is.</p>
    <label class="field"><span>Name</span><input type="text" value=${n} onInput=${e => setN(e.target.value)} /></label>
    <div class="foot"><button class="btn ghost" onClick=${onClose}>Cancel</button><button class="btn primary" disabled=${!n.trim()} onClick=${() => onGo(n.trim())}>Make it</button></div>
  </div><//>`;
}

/** "Move a server in" from HostPilot's own backups: a USB drive or cloud folder, maybe filled by another PC. */
export function FromBackups({ onStarted, onErr }) {
  const [list, setList] = useState(null);
  const [folder, setFolder] = useState('');
  const [pick, setPick] = useState(null);
  const [password, setPassword] = useState('');
  const [name, setName] = useState('');
  const [busy, setBusy] = useState(false);
  const look = async f => { onErr(''); setPick(null); setList(null); try { setList(await api('POST', '/found-backups', { folder: f })); } catch (e) { setList([]); onErr(e.message); } };
  useEffect(() => { look(''); }, []);
  const use = async zip => {
    onErr(''); setBusy(true);
    try { onStarted(await api('POST', '/found-backups/use', { dir: pick.dir, file: pick.file, password, name, zip })); } catch (e) { onErr(e.message); }
    setBusy(false);
  };
  if (pick) return html`
    <p>The newest backup of <b translate="no">${pick.server}</b>, from ${when(pick)}.</p>
    <label class="field"><span>Name for the server here</span><input type="text" value=${name} onInput=${e => setName(e.target.value)} /></label>
    ${pick.locked && html`<label class="field"><span>The password these backups are locked with</span><input type="password" autocomplete="off" value=${password} onInput=${e => setPassword(e.target.value)} /></label>`}
    <div class="row"><button class="btn primary" disabled=${busy || !name.trim() || (pick.locked && !password)} onClick=${() => use(false)}>${busy ? 'Opening…' : 'Make the server'}</button>
      <button class="btn" disabled=${busy || (pick.locked && !password)} onClick=${() => use(true)}>Only save it as a .zip</button>
      <button class="btn ghost" onClick=${() => setPick(null)}>Back</button></div>`;
  return html`${list === null && html`<p class="sub" role="status">Looking in your cloud folders and other drives…</p>`}
    ${list?.length === 0 && html`<p class="sub">No HostPilot backups found there. Plug in the drive, or type its folder.</p>`}
    ${list?.slice(0, 40).map(f => html`<div class="list-item"><div class="grow"><b translate="no">${f.server}</b> ${f.locked && html`<span class="badge">locked</span>`}
        <div class="sub" style="overflow-wrap:anywhere">${f.count} backup${f.count === 1 ? '' : 's'} from ${f.pc}, newest ${when(f)}</div></div>
      <button class="btn small" onClick=${() => { setPick(f); setName(f.server); setPassword(''); }}>Use this</button></div>`)}
    <label class="field"><span>Another folder</span><div class="row"><input type="text" class="grow" placeholder="E:\\HostPilot backups" value=${folder} onInput=${e => setFolder(e.target.value)} onKeyDown=${e => e.key === 'Enter' && folder.trim() && look(folder)} />
      <button class="btn" disabled=${!folder.trim()} onClick=${() => look(folder)}>Look there</button></div></label>`;
}
