import { html, useState, useEffect } from './words.js';
import { api } from './api.js';
import { Backdrop } from './ui.js';

/** Another Minecraft version (or the newest build of the same one) for a server that already exists. */
export function VersionCard({ server, onJob }) {
  const [look, setLook] = useState(null);
  const [to, setTo] = useState('');
  const [open, setOpen] = useState(false);
  const [err, setErr] = useState('');
  useEffect(() => {
    setLook(null); setErr(''); setTo('');
    api('GET', `/servers/${server.id}/version`).then(l => { setLook(l); setTo(l.versions[0] || ''); }).catch(e => setErr(e.message));
  }, [server.id, server.mcVersion]);
  const same = look && to === look.now;
  return html`<div class="card"><h3>Minecraft version</h3>
    <p class="sub">This server is on <b>${server.mcVersion}</b>${look ? ` (${look.type})` : ''}. HostPilot backs up first, updates the mods that have a version for it, and puts everything back if the server doesn't start.</p>
    ${look?.why && html`<p class="sub" style="margin:0">${look.why}</p>`}
    ${look && !look.why && (look.versions.length === 0 ? html`<p class="sub" style="margin:0">There's no newer version yet.</p>` : html`
      <div class="row">
        <select aria-label="Minecraft version" style="width:220px" value=${to} onChange=${e => setTo(e.target.value)}>
          ${look.versions.map(v => html`<option value=${v}>${v === look.now ? `${v} (its newest build)` : v}</option>`)}</select>
        <button class="btn" onClick=${() => setOpen(true)}>${same ? `Get the newest ${look.type} build` : 'Change version'}</button>
      </div>
      ${look.oldest && html`<small class="sub">A world only goes forward, so versions older than ${look.oldest} aren't listed. To go back later, restore the backup from before the change, then pick the old version here.</small>`}`)}
    ${err && html`<p class="sub" style="margin:0">${err}</p>`}
    ${open && html`<${ChangeDialog} server=${server} look=${look} to=${to} onJob=${onJob} onClose=${() => setOpen(false)} />`}
  </div>`;
}

const SAYS = {
  new: a => `Updates to ${a.version}`,
  same: () => 'Already fits',
  missing: a => a.needs ? `Needs ${a.needs}, which has no version for it yet` : 'No version for it yet',
  unknown: () => 'Not on Modrinth, so HostPilot can\'t tell',
};

function ChangeDialog({ server, look, to, onJob, onClose }) {
  const [addons, setAddons] = useState(null);
  const [off, setOff] = useState([]);
  const [err, setErr] = useState('');
  const what = server.addons === 'plugins' ? 'plugin' : 'mod';
  const n = k => `${k} ${what}${k === 1 ? '' : 's'}`;
  useEffect(() => {
    api('GET', `/servers/${server.id}/version/${encodeURIComponent(to)}`)
      .then(a => { setAddons(a); setOff(a.filter(x => x.off).map(x => x.file)); }).catch(e => { setAddons([]); setErr(`Couldn't check your ${what}s: ${e.message}`); });
  }, []);
  const go = async () => {
    try { onJob(await api('POST', `/servers/${server.id}/version`, { version: to, off })); onClose(); } catch (e) { setErr(e.message); }
  };
  const doubtful = (addons || []).filter(a => a.enabled && (a.state === 'missing' || a.state === 'unknown'));
  const fine = (addons || []).filter(a => a.state === 'new' || a.state === 'same');
  return html`<${Backdrop} onClose=${onClose}>
    <div class="modal" role="dialog" aria-label="Change the Minecraft version">
      <h2>${to === look.now ? `Newest ${look.type} build for ${to}` : `Minecraft ${look.now} to ${to}`}</h2>
      ${!addons ? html`<p class="sub">Checking your ${what}s…</p>` : html`
        ${fine.length > 0 && html`<p>${fine.length === 1 ? `${n(1)} is ready for ${to}.` : `${n(fine.length)} are ready for ${to}.`}</p>`}
        ${doubtful.length > 0 && html`<p>${n(doubtful.length)} ${doubtful.length === 1 ? 'isn\'t' : 'aren\'t'}. ${what === 'mod'
          ? 'A mod for another version usually stops the server, so these are switched off. Things in the world that come from them disappear.'
          : 'Plugins usually keep working on newer versions, so these stay on.'}</p>
          <div class="ticks">${doubtful.map(a => html`<label class="check"><input type="checkbox" checked=${!off.includes(a.file)}
            onChange=${e => setOff(e.target.checked ? off.filter(f => f !== a.file) : [...off, a.file])} />
            <span>Keep ${a.name} on<small>${SAYS[a.state](a)}</small></span></label>`)}</div>`}
        ${fine.length > 0 && html`<details><summary>What's ready</summary>${fine.map(a => html`<div class="sub">${a.name}: ${SAYS[a.state](a)}</div>`)}</details>`}
        ${to !== look.now && html`<p class="sub">Friends need Minecraft ${to} too${server.addons === 'mods' ? ', with the same mods' : ''}. ${server.state === 'running' ? 'The server restarts for this.' : ''}</p>`}`}
      ${err && html`<div class="err" key="err">${err}</div>`}
      <div class="foot"><button class="btn ghost" onClick=${onClose}>Cancel</button>
        <button class="btn primary" disabled=${!addons} onClick=${go}>${to === look.now ? 'Get it' : `Change to ${to}`}</button></div>
    </div><//>`;
}

/** The same server again, to try things on. */
export function CopyCard({ server, onJob }) {
  const [name, setName] = useState('');
  const [err, setErr] = useState('');
  const on = ['running', 'starting', 'stopping'].includes(server.state);
  useEffect(() => { setName(`${server.name} copy`); setErr(''); }, [server.id]);
  const go = async () => {
    setErr('');
    try { onJob(await api('POST', `/servers/${server.id}/copy`, { name })); } catch (e) { setErr(e.message); }
  };
  return html`<div class="card"><h3>Copy this server</h3>
    <p class="sub">A second server with the same world, mods and settings, on its own port. Good for trying something out first. It doesn't take the schedule, the Discord messages or a shared world along.</p>
    <div class="row"><input type="text" style="width:260px" aria-label="Name of the copy" value=${name} maxlength="64" onInput=${e => setName(e.target.value)} />
      <button class="btn" disabled=${on || !name.trim()} onClick=${go}>Copy</button>
      ${on && html`<span class="sub">Stop the server first.</span>`}</div>
    ${err && html`<div class="err" key="err">${err}</div>`}
  </div>`;
}
