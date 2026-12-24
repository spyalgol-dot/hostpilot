import { html, useState, useEffect } from './vendor/preact-htm.js';
import { api } from './api.js';

/** Where a backup is, when second copies are on (or a copy outlived the backup on this PC). */
export const whereIs = (b, copying) =>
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

  return html`<div class="field"><span>Second copy, somewhere else</span>
    ${c.folder && !open ? html`<div class="row">
        <span class="grow" style="overflow-wrap:anywhere">Every backup is also copied to <b>${c.folder}</b></span>
        <button class="btn" disabled=${busy} onClick=${() => setOpen(true)}>Change</button>
        <button class="btn ghost" disabled=${busy} onClick=${() => save('')}>Turn off</button></div>`
      : !open ? html`<div class="row"><span class="sub grow" style="margin:0">Off. If this PC's disk dies, the world and its backups go with it.</span>
        <button class="btn" onClick=${() => setOpen(true)}>Choose a place</button></div>`
      : html`
        ${c.places.map(p => html`<div class="list-item"><div class="grow"><b>${p.name}</b><div class="sub" style="overflow-wrap:anywhere">${p.path}</div></div>
          <button class="btn" disabled=${busy} onClick=${() => save(p.path)}>Use this</button></div>`)}
        ${c.places.length === 0 && html`<small>No cloud folder or other drive found on this PC. Plug in a USB drive, or type a folder.</small>`}
        <div class="row" style="margin-top:8px">
          <input type="text" class="grow" aria-label="Folder for the second copy" placeholder="E:\\ or C:\\Users\\you\\OneDrive" value=${folder} onInput=${e => setFolder(e.target.value)} />
          <button class="btn primary" disabled=${busy || !folder.trim()} onClick=${() => save(folder)}>${busy ? 'Checking…' : 'Save'}</button>
          <button class="btn ghost" onClick=${() => { setOpen(false); setErr(''); setFolder(c.folder || ''); }}>Cancel</button></div>`}
    ${(open || c.folder) && html`<small>A cloud folder uploads it with that app's own space (backups can be several GB). Old copies are cleaned up like the ones here, and each copy is read back to check it.</small>`}
    ${c.problem && html`<small class="warn-text">The last copy didn't work: ${c.problem} The backup on this PC is fine, and the next one tries again.</small>`}
    ${err && html`<div class="err">${err}</div>`}
  </div>`;
}
