import { html, useState, useEffect } from './vendor/preact-htm.js';
import { api } from './api.js';

const fmtNum = n => n >= 1e6 ? `${(n / 1e6).toFixed(1)}M` : n >= 1e3 ? `${Math.round(n / 1e3)}k` : `${n}`;

/** Modrinth search results with an Install button each (mods or modpacks). */
export function ModrinthSearch({ mc, type, loader, what = type === 'mod' ? 'mods' : 'modpacks', onPick, picked }) {
  const [q, setQ] = useState('');
  const [hits, setHits] = useState(null);
  const [err, setErr] = useState('');
  useEffect(() => {
    const t = setTimeout(() => {
      setErr('');
      api('GET', `/modrinth/search?type=${type}&q=${encodeURIComponent(q)}&mc=${encodeURIComponent(mc || '')}&loader=${loader || ''}`)
        .then(r => setHits(r.hits)).catch(e => setErr(e.message));
    }, 300);
    return () => clearTimeout(t);
  }, [q, mc, type, loader]);
  return html`<div>
    <input type="text" placeholder=${`Search Modrinth for ${what}…`} value=${q} onInput=${e => setQ(e.target.value)} />
    ${err && html`<div class="err">${err}</div>`}
    <div class="hits">
      ${hits?.map(h => html`<div class="hit">
        ${h.icon_url ? html`<img src=${h.icon_url} width="40" height="40" alt="" loading="lazy" />` : html`<span class="avatar">${h.title[0]}</span>`}
        <div class="grow"><b>${h.title}</b> <span class="sub">by ${h.author} · ${fmtNum(h.downloads)} downloads</span>
          <div class="sub clamp">${h.description}</div>
          ${type === 'mod' && what === 'mods' && h.client_side === 'required' && html`<span class="badge warn">players need it too</span>`}</div>
        <button class="btn" disabled=${picked === h.project_id} onClick=${() => onPick(h)}>${picked === h.project_id ? 'Chosen' : type === 'mod' ? 'Install' : 'Choose'}</button>
      </div>`)}
      ${hits?.length === 0 && html`<p class="sub">Nothing found${mc ? ` for ${mc}` : ''}.</p>`}
    </div>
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
    try { onJob(await api('POST', `/servers/${server.id}/mods/install`, { project: h.project_id }), load); setMsg(`Installing ${h.title}…`); }
    catch (e) { setErr(e.message); }
  };
  const everything = async undo => {
    if (!confirm((undo ? `Put the old ${what} back? The world stays as it is.` : `Update all ${updates} ${what}?`)
      + `\n\nHostPilot makes a backup, then starts the server to check that it works. If it doesn't, everything goes back to how it was.`
      + (data.isRunning ? ' The server restarts for this.' : ''))) return;
    setErr(''); setMsg('');
    try { onJob(await api('POST', `/servers/${server.id}/mods/${undo ? 'undo-update' : 'update-all'}`), load); } catch (e) { setErr(e.message); }
  };
  const friendPack = async () => {
    try { onJob(await api('POST', `/servers/${server.id}/friend-pack`), null, dir => api('POST', '/reveal', { path: dir })); }
    catch (e) { setErr(e.message); }
  };

  const plugins = server.addons === 'plugins';
  const what = plugins ? 'plugins' : 'mods';
  if (!data) return html`<p class="sub">${err || 'Loading…'}</p>`;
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
    ${err && html`<div class="err">${err}</div>`}
    ${msg && html`<div class="ok" style="margin-bottom:10px">${msg}</div>`}
    ${adding && html`<div class="card"><${ModrinthSearch} mc=${server.mcVersion} type="mod" loader=${server.loader} what=${what} onPick=${install} /></div>`}
    <div class="card">
      <div class="row"><h3 class="grow">Installed (${data.mods.length})</h3>
        ${updates > 0 && html`<button class="btn primary" onClick=${() => everything(false)}>Update all (${updates})</button>`}</div>
      ${data.last && html`<div class="row" style="margin-bottom:8px"><span class="sub grow">${data.last.swaps.filter(x => x.old).length} updated on ${new Date(data.last.time).toLocaleString()}.</span>
        <button class="btn small" onClick=${() => everything(true)}>Undo that update</button></div>`}
      ${data.mods.length === 0 && html`<p class="sub">No ${what} yet.</p>`}
      ${data.mods.map(m => {
        const info = data.info[m.file];
        return html`<div class=${`list-item ${m.enabled ? '' : 'off'}`}>
          ${info?.icon ? html`<img src=${info.icon} width="32" height="32" alt="" loading="lazy" />` : html`<span class="avatar">${m.name[0]}</span>`}
          <div class="grow"><b>${m.name}</b> <span class="sub">${m.version || ''}</span>
            <div class="sub">${m.file}</div>
            ${clientOnly(m) && html`<span class="badge warn" title="It only changes the game screen, so on a server it just uses memory.">client-only: does nothing on a server</span>`}
            ${m.id === 'hostpilot-link' && html`<span class="badge">HostPilot's own: keeps the Players tab live</span>`}
            ${!info && m.id !== 'hostpilot-link' && html`<span class="badge">not on Modrinth</span>`}</div>
          ${info?.update && html`<button class="btn" disabled=${running} onClick=${() => act(() => api('POST', `/servers/${server.id}/mods/${encodeURIComponent(m.file)}/update`), `Updated ${m.name}.`)}>Update to ${info.update}</button>`}
          ${m.id !== 'hostpilot-link' && html`
            <button class="btn" disabled=${running} onClick=${() => act(() => api('POST', `/servers/${server.id}/mods/${encodeURIComponent(m.file)}/enabled`, { enabled: !m.enabled }), m.enabled ? 'Disabled.' : 'Enabled.')}>${m.enabled ? 'Disable' : 'Enable'}</button>
            <button class="btn danger" disabled=${running} onClick=${() => confirm(`Remove ${m.name}? It's kept in the server's backups.`) && act(() => api('DELETE', `/servers/${server.id}/mods/${encodeURIComponent(m.file)}`), 'Removed (kept in backups).')}>Remove</button>`}
        </div>`;
      })}
    </div>`;
}
