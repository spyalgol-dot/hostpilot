import { html, useState, useEffect, useRef, locale, dec } from './words.js';
import { api, reach } from './api.js';
import { openResult } from './pc.js';
import { ModSettingsCard, ModSyncCard } from './modsettings.js';
import { ask } from './ui.js';
import { Loading, Nothing } from './lib.js';

const first = name => [...(name || '?')][0]; // a whole character: half of an emoji shows as a box
const same = (a, b) => JSON.stringify(a) === JSON.stringify(b);

const fmtNum = n => n >= 1e6 ? `${dec(n / 1e6, 1)}M` : n >= 1e3 ? `${Math.round(n / 1e3)}k` : `${n}`;

/** Modrinth search results with an Install button each (mods or modpacks). */
const NAMES = { mod: 'mods', modpack: 'modpacks', datapack: 'data packs', resourcepack: 'resource packs' };
export function ModrinthSearch({ mc, type, loader, what = NAMES[type], onPick, picked, hangar = false }) {
  const [site, setSite] = useState('Modrinth');
  const [q, setQ] = useState('');
  const [hits, setHits] = useState(null);
  const [err, setErr] = useState('');
  useEffect(() => {
    let gone = false; // an answer to an older search must not replace a newer one
    const t = setTimeout(() => {
      setErr('');
      api('GET', site === 'Hangar' ? `/hangar/search?q=${encodeURIComponent(q)}&mc=${encodeURIComponent(mc || '')}`
        : `/modrinth/search?type=${type}&q=${encodeURIComponent(q)}&mc=${encodeURIComponent(mc || '')}&loader=${loader || ''}`)
        .then(r => { if (!gone) setHits(r.hits); }).catch(e => { if (!gone) { setErr(e.message); setHits(null); } });
    }, 300);
    return () => { gone = true; clearTimeout(t); };
  }, [q, mc, type, loader, site]);
  return html`<div>
    ${hangar && html`<div class="seg" style="margin-bottom:8px">${['Modrinth', 'Hangar'].map(x => html`<button class=${site === x ? 'on' : ''} onClick=${() => { setSite(x); setHits(null); }}>${x}</button>`)}</div>`}
    <input type="text" placeholder=${`Search ${site} for ${what}…`} value=${q} onInput=${e => setQ(e.target.value)} />
    ${err && html`<div class="err" key="err">${err}</div>`}
    <div class="hits">
      ${hits?.map(h => html`<div class="hit">
        ${h.icon_url ? html`<img src=${h.icon_url} width="40" height="40" alt="" loading="lazy" />` : html`<span class="avatar">${first(h.title)}</span>`}
        <div class="grow"><b>${h.title}</b> <span class="sub">by ${h.author} · ${fmtNum(h.downloads)} downloads${h.page && html` · <a href=${h.page} target="_blank" rel="noreferrer">page</a>`}</span>
          <div class="sub clamp">${h.description}</div>
          ${type === 'mod' && what === 'mods' && h.client_side === 'required' && html`<span class="badge warn">players need it too</span>`}</div>
        <button class="btn" disabled=${picked === h.project_id} onClick=${() => onPick(h)}>${picked === h.project_id ? 'Chosen' : type === 'modpack' ? 'Choose' : type === 'resourcepack' ? 'Use' : 'Install'}</button>
      </div>`)}
      ${hits?.length === 0 && html`<p class="sub">Nothing found${mc ? ` for ${mc}` : ''}.</p>`}
    </div>
  </div>`;
}

/** Data packs and the resource pack: they work on every kind of server, and friends install nothing. */
export function PacksCard({ server, onJob }) {
  const [data, setData] = useState(null);
  const [err, setErr] = useState('');
  const [msg, setMsg] = useState('');
  const [adding, setAdding] = useState('');
  const [look, setLook] = useState({ url: '', required: false, prompt: '' });
  const loaded = useRef(look);
  const load = () => api('GET', `/servers/${server.id}/packs`).then(d => {
    const was = loaded.current, now = { url: d.look.url || '', required: d.look.required, prompt: d.look.prompt || '' };
    loaded.current = now;
    setData(d); setLook(typed => same(typed, was) ? now : typed); // a refresh never wipes what's being typed
  }).catch(e => setErr(e.message));
  useEffect(() => { load(); }, [server.id, server.state]);
  const act = async (fn, done) => {
    setErr(''); setMsg('');
    try { await fn(); setMsg(done); load(); } catch (e) { setErr(e.message); }
  };
  const job = (path, body, done) => act(async () => onJob(await api('POST', `/servers/${server.id}/${path}`, body), () => { setMsg(''); load(); }), done);
  const upload = file => file && act(async () => {
    const r = await reach(`/api/servers/${server.id}/packs/upload?name=${encodeURIComponent(file.name)}`, { method: 'POST', headers: { 'X-HostPilot': '1', 'Content-Type': 'application/octet-stream' }, body: file });
    if (!r.ok) throw new Error((await r.json().catch(() => null))?.error || `Couldn't add it (${r.status}).`);
  }, `Added ${file.name}.`);
  if (!data) return err ? html`<div class="card"><h3>Data packs</h3><div class="err">${err}</div></div>` : null;
  const running = data.isRunning;
  const again = running ? ' It works from the next start.' : '';
  return html`<div class="card">
      <div class="row"><h3 class="grow">Data packs (${data.packs.length})</h3>
        <label class="btn small">Add a .zip<input type="file" accept=".zip" hidden onChange=${e => { upload(e.target.files[0]); e.target.value = ''; }} /></label>
        <button class="btn small" onClick=${() => setAdding(a => a === 'data' ? '' : 'data')}>${adding === 'data' ? 'Done' : 'Find on Modrinth'}</button></div>
      <p class="sub">New land, dungeons, recipes and rules, kept inside the world. Friends don't install anything.</p>
      ${err && html`<div class="err" key="err">${err}</div>`}
      ${msg && html`<div class="ok" key="ok">${msg}</div>`}
      ${adding === 'data' && html`<div class="warn-note sub">New land only shows where nobody has been yet, so add land packs before you explore.</div>
        <${ModrinthSearch} mc=${server.mcVersion} type="datapack" onPick=${h => job('packs/install', { project: h.project_id }, `Adding ${h.title}…${again}`)} />`}
      ${data.packs.map(p => html`<div class=${`list-item ${p.enabled ? '' : 'off'}`}>
        <div class="grow"><b translate="no">${p.name}</b>${p.about && html`<div class="sub">${p.about}</div>`}</div>
        <button class="btn" disabled=${running} title=${running ? 'Stop the server first' : ''} onClick=${() => act(() => api('POST', `/servers/${server.id}/packs/${encodeURIComponent(p.file)}/enabled`, { enabled: !p.enabled }), p.enabled ? 'Switched off.' : 'Switched on.')}>${p.enabled ? 'Switch off' : 'Switch on'}</button>
        <button class="btn danger" disabled=${running} title=${running ? 'Stop the server first' : ''} onClick=${async () => await ask({ title: `Remove ${p.name}?`, body: "Things it added to the world can disappear. It's kept with the server's backups.", yes: 'Remove', danger: true })
          && act(() => api('DELETE', `/servers/${server.id}/packs/${encodeURIComponent(p.file)}`), 'Removed (kept in backups).')}>Remove</button>
      </div>`)}
    </div>
    <div class="card">
      <div class="row"><h3 class="grow">Resource pack</h3>
        <button class="btn small" onClick=${() => setAdding(a => a === 'look' ? '' : 'look')}>${adding === 'look' ? 'Done' : 'Find on Modrinth'}</button></div>
      <p class="sub">Your server's own look and sounds. Minecraft offers it to everyone who joins and downloads it for them.</p>
      ${adding === 'look' && html`<${ModrinthSearch} mc=${server.mcVersion} type="resourcepack" onPick=${h => job('resource-pack', { project: h.project_id, required: look.required, prompt: look.prompt }, `Setting ${h.title}…`)} />`}
      <label class="field"><span>Download address of the .zip</span>
        <input type="text" placeholder="https://…" value=${look.url} onInput=${e => setLook(l => ({ ...l, url: e.target.value }))} /></label>
      <label class="field"><span>Message when Minecraft asks (optional)</span>
        <input type="text" maxlength="200" placeholder="This gives the server its own look" value=${look.prompt} onInput=${e => setLook(l => ({ ...l, prompt: e.target.value }))} /></label>
      <label class="check"><input type="checkbox" checked=${look.required} onChange=${e => setLook(l => ({ ...l, required: e.target.checked }))} />
        <span>Players need it to join<small>Without this, they can say no and still play.</small></span></label>
      <div class="row"><button class="btn primary" disabled=${!look.url.trim()} onClick=${() => job('resource-pack', look, `Checking the pack…${again}`)}>Save</button>
        ${data.look.url && html`<button class="btn" onClick=${() => act(() => api('DELETE', `/servers/${server.id}/resource-pack`), 'No resource pack from the next start.')}>Stop offering it</button>`}</div>
    </div>`;
}

export function ModsTab({ server, onJob }) {
  const [data, setData] = useState(null);
  const [err, setErr] = useState('');
  const [msg, setMsg] = useState('');
  const [adding, setAdding] = useState(false);
  const load = () => api('GET', `/servers/${server.id}/mods`).then(setData).catch(e => setErr(e.message));
  useEffect(() => { load(); }, [server.id, server.state]);

  const act = async (fn, done) => {
    setErr(''); setMsg('');
    try { await fn(); setMsg(done); load(); } catch (e) { setErr(e.message); }
  };
  const install = async h => {
    setErr('');
    try { onJob(await api('POST', `/servers/${server.id}/mods/install`, { project: h.project_id }), () => { setMsg(''); load(); }); setMsg(`Installing ${h.title}…`); }
    catch (e) { setErr(e.message); }
  };
  const everything = async undo => {
    if (!await ask({ title: undo ? `Put the old ${what} back?` : `Update all ${updates} ${what}?`, yes: undo ? 'Put them back' : 'Update all',
      body: (undo ? 'The world stays as it is. ' : '') + "HostPilot makes a backup, then starts the server to check that it works. If it doesn't, everything goes back to how it was."
        + (data.isRunning ? undo ? ' The server restarts for this.' : ' A copy of the server tries the update first, so yours only restarts once that works.' : '') })) return;
    setErr(''); setMsg('');
    try { onJob(await api('POST', `/servers/${server.id}/mods/${undo ? 'undo-update' : 'update-all'}`), load); } catch (e) { setErr(e.message); }
  };
  const friendPack = async () => {
    try { onJob(await api('POST', `/servers/${server.id}/friend-pack`), null, dir => openResult(dir)); }
    catch (e) { setErr(e.message); }
  };

  const plugins = server.addons === 'plugins';
  const what = plugins ? 'plugins' : 'mods';
  if (!data) return html`<${Loading} err=${err} />`;
  if (!server.addons) return html`<${PacksCard} server=${server} onJob=${onJob} />`;
  const running = data.isRunning;
  const updates = data.mods.filter(m => data.info[m.file]?.update).length;
  const clientOnly = m => !plugins && (m.environment === 'client' || (data.info[m.file]?.serverSide === 'unsupported'));
  return html`
    <div class="row" style="margin-bottom:12px">
      <button class="btn primary" onClick=${() => setAdding(a => !a)}>${adding ? 'Done adding' : `+ Add ${what}`}</button>
      ${plugins
        ? html`<span class="sub">Friends don't install anything: they join with plain Minecraft.</span>`
        : html`<button class="btn" onClick=${friendPack} title="A .mrpack for the Modrinth app, Prism or CurseForge, and a mods.zip for TLauncher">Make friends' pack</button>`}
      <span class="spacer"></span>
      ${running && html`<span class="sub">Stop the server to remove or change a single one. New ${what} apply on the next start.</span>`}
    </div>
    ${err && html`<div class="err" key="err">${err}</div>`}
    ${msg && html`<div class="ok" key="ok" style="margin-bottom:10px">${msg}</div>`}
    ${adding && html`<div class="card"><${ModrinthSearch} mc=${server.mcVersion} type="mod" loader=${server.loader} what=${what} hangar=${plugins} onPick=${install} /></div>`}
    <div class="card">
      <div class="row"><h3 class="grow">Installed (${data.mods.length})</h3>
        ${updates > 0 && html`<button class="btn primary" onClick=${() => everything(false)}>Update all (${updates})</button>`}</div>
      ${data.last && html`<div class="row" style="margin-bottom:8px"><span class="sub grow">${data.last.swaps.filter(x => x.old).length} updated on ${new Date(data.last.time).toLocaleString(locale)}.</span>
        <button class="btn small" onClick=${() => everything(true)}>Undo that update</button></div>`}
      ${data.mods.length === 0 && html`<${Nothing} server=${server} title=${plugins ? 'No plugins yet' : 'No mods yet'} text=${adding ? 'Pick one above and it goes in here.' : plugins ? 'Plugins add commands, land claims, shops and more, and friends install nothing.' : 'Mods add blocks, creatures and whole new worlds. Press Add mods to look through them.'} />`}
      ${data.mods.map(m => {
        const info = data.info[m.file];
        return html`<div class=${`list-item ${m.enabled ? '' : 'off'}`}>
          ${info?.icon ? html`<img src=${info.icon} width="32" height="32" alt="" loading="lazy" />` : html`<span class="avatar">${first(m.name)}</span>`}
          <div class="grow"><b translate="no">${m.name}</b> <span class="sub">${m.version || ''}</span>
            <div class="sub">${m.file}</div>
            ${clientOnly(m) && html`<span class="badge warn" title="It only changes the game screen, so on a server it just uses memory.">client-only: does nothing on a server</span>`}
            ${m.id === 'hostpilot-link' && html`<span class="badge">HostPilot's own: keeps the Players page live</span>`}
            ${!info && m.id !== 'hostpilot-link' && html`<span class="badge" title="HostPilot can't look for updates of this one">added by hand</span>`}
            ${info?.source === 'Hangar' && html`<span class="badge">from Hangar</span>`}</div>
          ${info?.update && html`<button class="btn" disabled=${running} onClick=${() => act(() => api('POST', `/servers/${server.id}/mods/${encodeURIComponent(m.file)}/update`), `Updated ${m.name}.`)}>Update to ${info.update}</button>`}
          ${m.id !== 'hostpilot-link' && html`
            <button class="btn" disabled=${running} onClick=${() => act(() => api('POST', `/servers/${server.id}/mods/${encodeURIComponent(m.file)}/enabled`, { enabled: !m.enabled }), m.enabled ? 'Disabled.' : 'Enabled.')}>${m.enabled ? 'Disable' : 'Enable'}</button>
            <button class="btn danger" disabled=${running} onClick=${async () => await ask({ title: `Remove ${m.name}?`, body: "It's kept with the server's backups.", yes: 'Remove', danger: true }) && act(() => api('DELETE', `/servers/${server.id}/mods/${encodeURIComponent(m.file)}`), 'Removed (kept in backups).')}>Remove</button>`}
        </div>`;
      })}
    </div>
    <${ModSyncCard} server=${server} onJob=${onJob} />
    <${ModSettingsCard} server=${server} />
    <${PacksCard} server=${server} onJob=${onJob} />`;
}
