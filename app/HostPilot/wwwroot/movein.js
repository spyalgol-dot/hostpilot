import { html, useState, useEffect, useRef, locale, dec } from './words.js';
import { api, parse, reach } from './api.js';
import { Backdrop } from './ui.js';
import { FromBackups } from './backups.js';

const fmtSize = b => b > 1 << 30 ? `${dec(b / (1 << 30), 1)} GB` : `${Math.max(1, Math.round(b / (1 << 20)))} MB`;
const TYPES = { fabric: 'Fabric', paper: 'Paper', purpur: 'Purpur', neoforge: 'NeoForge', forge: 'Forge', vanilla: 'Vanilla' };
const many = (n, one, more = one + 's') => `${n} ${n === 1 ? one : more}`;
const parts = v => v.split('.').map(Number);
const older = (a, b) => { const [x, y] = [parts(a), parts(b)]; for (let i = 0; i < 3; i++) if ((x[i] || 0) !== (y[i] || 0)) return (x[i] || 0) < (y[i] || 0); return false; };

/** Where each host keeps the download. "from" says which box shows under the steps. */
const HOSTS = [
  { id: 'aternos', name: 'Aternos', from: 'file', steps: ['Stop the server on Aternos.', 'Open Worlds and download your world.', 'Pick that .zip here.'],
    note: 'That download holds the world with everyone\'s items. Add the mods or plugins again in HostPilot afterwards; most are one click.' },
  { id: 'host', name: 'Another host', from: 'file', steps: ['Stop the server there, so nothing changes any more.', 'Open Backups, make a new one and download it.', 'Pick the .zip or .tar.gz here.'],
    note: 'No download button? Copy the server\'s files to this PC with FTP (FileZilla) and pick "A folder" instead.' },
  { id: 'realms', name: 'Realms or singleplayer', from: 'save', steps: ['For a Realm: in Minecraft, configure your Realm, then World Backups and Download Latest. It joins your singleplayer worlds.', 'Pick the world below.'] },
  { id: 'folder', name: 'A folder', from: 'folder', steps: ['Paste the full path of the folder with the server or world in it. HostPilot copies it, so the original stays as it is.'] },
  { id: 'backups', name: 'A HostPilot backup', from: 'backups', steps: [], note: 'From a USB drive or cloud folder, also when another PC made it: the way back after a broken disk or on a new PC.' },
  { id: 'automcs', name: 'Auto-MCS', from: 'automcs', steps: [] },
];

/** Bring a server over from another host: get the files, check what HostPilot found, make the server. */
export function MoveIn({ onClose, onStarted, system, RamSlider }) {
  const [host, setHost] = useState('aternos');
  const [found, setFound] = useState(null);
  const [busy, setBusy] = useState('');
  const [err, setErr] = useState('');
  const stop = useRef(null);
  const h = HOSTS.find(x => x.id === host);

  const look = async (what, go) => {
    const ctl = stop.current = new AbortController();
    setErr(''); setBusy(what);
    try {
      const f = await go(ctl.signal);
      if (ctl.signal.aborted) api('POST', '/move-in/forget', { id: f.id }).catch(() => {}); else setFound(f);
    } catch (e) { if (!ctl.signal.aborted) setErr(e.message); }
    if (!ctl.signal.aborted) setBusy('');
  };
  const fromFile = file => look(`Reading ${file.name} (${fmtSize(file.size)}). Big servers take a few minutes.`, async signal => {
    const r = await reach('/api/move-in/upload', { method: 'POST', headers: { 'X-HostPilot': '1', 'Content-Type': 'application/octet-stream' }, body: file, signal });
    const data = parse(await r.text());
    if (!r.ok || !data) throw new Error(data?.error || `Couldn't read that file (${r.status}).`);
    return data;
  });
  const fromFolder = path => look('Copying and reading the folder…', () => api('POST', '/move-in/folder', { path }));
  const forget = () => { stop.current?.abort(); if (found) api('POST', '/move-in/forget', { id: found.id }).catch(() => {}); };
  const close = () => { forget(); onClose(); };

  return html`<${Backdrop} onClose=${close}><div class="modal" role="dialog" aria-label="Move a server in"><h2>Move a server in</h2>
    ${found ? html`<${Confirm} found=${found} system=${system} RamSlider=${RamSlider} onBack=${() => { forget(); setFound(null); }} onStarted=${onStarted} />` : html`
      <p class="sub" style="margin-top:-6px">Bring your world, players and settings. Your old server isn't touched.</p>
      <div class="seg wrap" role="group" aria-label="Where it is now">${HOSTS.map(x => html`<button class=${x.id === host ? 'on' : ''} disabled=${!!busy} onClick=${() => { setHost(x.id); setErr(''); }}>${x.name}</button>`)}</div>
      ${h.steps.length > 0 && html`<ol class="steps">${h.steps.map(s => html`<li>${s}</li>`)}</ol>`}
      ${h.note && html`<p class="sub">${h.note}</p>`}
      ${busy ? html`<p role="status">${busy}</p>`
        : h.from === 'file' ? html`<label class="field"><span>The file you downloaded</span>
            <input type="file" accept=".zip,.gz,.tgz,.tar" onChange=${e => { const f = e.target.files[0]; e.target.value = ''; if (f) fromFile(f); }} /></label>`
        : h.from === 'folder' ? html`<${FolderBox} onGo=${fromFolder} />`
        : h.from === 'save' ? html`<${Saves} onPick=${fromFolder} />` : h.from === 'backups' ? html`<${FromBackups} onStarted=${onStarted} onErr=${setErr} />` : html`<${AutoMcs} onStarted=${onStarted} onErr=${setErr} />`}
      ${err && html`<div class="err" key="err">${err}</div>`}
      <div class="foot"><button class="btn ghost" onClick=${close}>Cancel</button></div>`}
  </div><//>`;
}

function FolderBox({ onGo }) {
  const [path, setPath] = useState('');
  return html`<label class="field"><span>Folder</span><div class="row">
    <input type="text" class="grow" value=${path} placeholder="D:\\Downloads\\my-server" onInput=${e => setPath(e.target.value)} onKeyDown=${e => e.key === 'Enter' && path.trim() && onGo(path)} />
    <button class="btn" disabled=${!path.trim()} onClick=${() => onGo(path)}>Read it</button></div></label>`;
}

function Saves({ onPick }) {
  const [saves, setSaves] = useState(null);
  const [q, setQ] = useState('');
  useEffect(() => { api('GET', '/saves').then(setSaves).catch(() => setSaves([])); }, []);
  const shown = (saves || []).filter(s => !q || `${s.name} ${s.launcher}`.toLowerCase().includes(q.toLowerCase()));
  return html`${saves === null && html`<p class="sub" role="status">Looking for worlds…</p>`}
    ${saves?.length === 0 && html`<p class="sub">No singleplayer worlds found on this PC.</p>`}
    ${saves?.length > 6 && html`<input type="text" placeholder="Search worlds…" value=${q} onInput=${e => setQ(e.target.value)} />`}
    <div class="saves">${shown.slice(0, 40).map(s => html`<div class="save">
      ${s.hasIcon ? html`<img src=${`/api/saves/icon?path=${encodeURIComponent(s.path)}`} alt="" width="40" height="40" />` : html`<span class="save-blank"></span>`}
      <div class="grow"><b translate="no">${s.name}</b><div class="sub">${s.launcher} · played ${new Date(s.played).toLocaleDateString(locale)}</div></div>
      <button class="btn small" onClick=${() => onPick(s.path)}>Use this world</button></div>`)}</div>`;
}

function AutoMcs({ onStarted, onErr }) {
  const [found, setFound] = useState(null);
  const [busy, setBusy] = useState(false);
  useEffect(() => { api('GET', '/import/automcs').then(setFound).catch(e => { setFound([]); onErr(e.message); }); }, []);
  const go = async s => { onErr(''); setBusy(true); try { onStarted(await api('POST', '/import/automcs', { folder: s.folder })); } catch (e) { onErr(e.message); } finally { setBusy(false); } };
  return html`<p class="sub">Servers are <b>copied</b>; your Auto-MCS folders stay untouched.</p>
    ${found === null && html`<p class="sub" role="status">Looking…</p>`}
    ${found?.length === 0 && html`<p class="sub">No Auto-MCS servers found on this PC.</p>`}
    ${found?.map(s => html`<div class="list-item">
      <div class="grow"><b translate="no">${s.name}</b>
        <div class="sub">${TYPES[s.type] || s.type} ${s.version}${s.ramGb ? ` · ${s.ramGb} GB` : ''}
          ${s.type !== 'fabric' && html` <span class="badge">no Bot</span>`}
          ${s.running && html` <span class="badge warn">running in Auto-MCS</span>`}</div></div>
      <button class="btn" disabled=${busy || s.running} title=${s.running ? 'Stop it in Auto-MCS first' : ''} onClick=${() => go(s)}>Import</button></div>`)}`;
}

/** What HostPilot found, and the few things only the host can decide. */
function Confirm({ found, system, onBack, onStarted, RamSlider }) {
  const addons = found.addons.length;
  const strangers = found.addons.filter(a => !a.known);
  const [f, setF] = useState({ name: found.name, world: found.worlds[0].folder, loader: found.type, mcVersion: '', port: 25565,
    ramMb: Math.max(2048, Math.min(addons > 60 ? 8192 : addons > 20 ? 6144 : 4096, Math.floor(((system?.freeCommitMb || 6000) - 1024) / 512) * 512)),
    allowCracked: found.cracked === true, acceptEula: false, turnOnUnknown: false, keepOps: true });
  const [versions, setVersions] = useState(null);
  const [err, setErr] = useState('');
  const [busy, setBusy] = useState(false);
  const set = (k, v) => setF(x => ({ ...x, [k]: v }));
  const world = found.worlds.find(w => w.folder === f.world);
  useEffect(() => { api('GET', '/free-port').then(p => set('port', p)).catch(() => {}); }, []);
  useEffect(() => {
    let stale = false;
    setVersions(null); setErr('');
    api('GET', `/versions?type=${f.loader}`).then(all => {
      if (stale) return;
      // Only this version or newer: an older one would damage the world. Closest first choice.
      const fit = world.mcVersion ? all.filter(v => !older(v, world.mcVersion)) : all;
      setVersions(fit);
      set('mcVersion', world.mcVersion ? fit.at(-1) || '' : fit[0] || '');
      if (!fit.length) setErr(`${TYPES[f.loader]} doesn't run Minecraft ${world.mcVersion} yet. Pick another server type.`);
    }).catch(e => !stale && setErr(`Couldn't load the Minecraft versions: ${e.message}`));
    return () => { stale = true; };
  }, [f.loader, f.world]);
  const plugins = t => t === 'paper' || t === 'purpur';
  const same = f.loader === found.type || (plugins(f.loader) && plugins(found.type));
  const moved = f.mcVersion && world.mcVersion && f.mcVersion !== world.mcVersion;
  const create = async () => {
    setErr(''); setBusy(true);
    try { onStarted(await api('POST', '/move-in/create', { ...f, id: found.id })); } catch (e) { setErr(e.message); setBusy(false); }
  };
  const facts = [
    `${found.was}${world.mcVersion ? ` ${world.mcVersion}` : ''}`,
    found.players > 0 && `${many(found.players, 'player')}, with their items`,
    addons > 0 && many(addons, found.addonDir === 'plugins' ? 'plugin' : 'mod'),
    found.whitelisted > 0 && `${found.whitelisted} on the whitelist`, found.banned > 0 && `${found.banned} banned`, fmtSize(found.bytes),
  ].filter(Boolean);
  return html`
    <div class="ok" role="status">Found: ${facts.join(' · ')}</div>
    ${!world.mcVersion && html`<p class="sub">${world.snapshot ? 'This world was made on a test version of Minecraft. Pick the newest version.' : "This world doesn't say which Minecraft version it's from. Pick the version it was played on, or newer. Never an older one."}</p>`}
    ${found.worlds.length > 1 && html`<label class="field"><span>Main world</span><select value=${f.world} onChange=${e => set('world', e.target.value)}>
      ${found.worlds.map(w => html`<option value=${w.folder}>${w.folder.split('/').at(-1) || w.name}</option>`)}</select></label>`}
    <label class="field"><span>Name</span><input type="text" maxlength="64" value=${f.name} onInput=${e => set('name', e.target.value)} /></label>
    <div class="grid2">
      <label class="field"><span>Server type</span><select value=${f.loader} onChange=${e => set('loader', e.target.value)}>
        ${Object.entries(TYPES).map(([k, v]) => html`<option value=${k}>${v}</option>`)}</select></label>
      <label class="field"><span>Minecraft version</span><select value=${f.mcVersion} disabled=${!versions} onChange=${e => set('mcVersion', e.target.value)}>
        ${(versions || ['Loading…']).map(v => html`<option value=${v}>${v}</option>`)}</select></label>
    </div>
    ${addons > 0 && !same && html`<div class="alert">The ${found.addonDir} don't run on ${TYPES[f.loader]}, so they stay behind. Pick ${TYPES[found.type]} to keep them.</div>`}
    ${addons > 0 && same && moved && html`<div class="alert">${found.addonDir === 'mods' ? `The mods are for Minecraft ${world.mcVersion}, so they arrive switched off.` : `The plugins were made for Minecraft ${world.mcVersion}. Most still work, but check them.`} Players need ${f.mcVersion} too.</div>`}
    <${RamSlider} value=${f.ramMb} onChange=${v => set('ramMb', v)} system=${system} />
    <label class="check"><input type="checkbox" checked=${f.allowCracked} onChange=${e => set('allowCracked', e.target.checked)} />
      <span>Allow TLauncher (non-premium) players<small>${found.cracked === true ? 'Your old server did. Keep it reachable only over Tailscale, ZeroTier or Radmin VPN.' : found.cracked === false ? 'Your old server didn\'t.' : 'Turns off Mojang login checks. Keep the server reachable only over Tailscale, ZeroTier or Radmin VPN.'}
        ${found.cracked != null && f.allowCracked !== found.cracked && (found.knowsNames ? ' Everyone\'s player ID changes with this, so HostPilot moves their items to the new ones.' : ' Changing this gives everyone a new player ID, and this download doesn\'t say whose items are whose, so players would start with nothing.')}</small></span></label>
    ${found.ops.length > 0 && html`<label class="check"><input type="checkbox" checked=${f.keepOps} onChange=${e => set('keepOps', e.target.checked)} />
      <span>Keep the operators<small>${found.ops.slice(0, 12).join(', ')}${found.ops.length > 12 ? ` and ${found.ops.length - 12} more` : ''}</small></span></label>`}
    ${same && strangers.length > 0 && !(moved && found.addonDir === 'mods') && html`<label class="check"><input type="checkbox" checked=${f.turnOnUnknown} onChange=${e => set('turnOnUnknown', e.target.checked)} />
      <span>Turn on ${many(strangers.length, 'file')} Modrinth doesn't know<small>${strangers.slice(0, 8).map(a => a.file).join(', ')}${strangers.length > 8 ? '…' : ''}. They run as programs on this PC, so only tick this for files you put on the server yourself. Otherwise they arrive switched off.</small></span></label>`}
    ${found.left.length > 0 && html`<p class="sub">Stays behind: ${found.left.join(', ')}. You can add what you need on the Files page.</p>`}
    <label class="check"><input type="checkbox" checked=${f.acceptEula} onChange=${e => set('acceptEula', e.target.checked)} />
      <span>I accept the <a href="https://aka.ms/MinecraftEULA" target="_blank" rel="noreferrer">Minecraft EULA</a></span></label>
    ${err && html`<div class="err" key="err">${err}</div>`}
    <div class="foot"><button class="btn ghost" disabled=${busy} onClick=${onBack}>Back</button>
      <button class="btn primary" disabled=${busy || !f.name.trim() || !f.acceptEula || !versions || !f.mcVersion} onClick=${create}>${busy ? 'Moving…' : 'Move it in'}</button></div>`;
}
