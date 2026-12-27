import { html, useState, useEffect } from './words.js';
import { api } from './api.js';
import { copyText } from './pc.js';
import { ask } from './ui.js';

/** "max-players" and "maxPlayers" read as "Max players"; the file's own spelling stays in the tooltip. */
export const nice = key => {
  const words = key.replace(/([a-z0-9])([A-Z])/g, '$1 $2').replace(/[-_.]+/g, ' ').trim();
  return words ? words[0].toUpperCase() + words.slice(1).replace(/\b[A-Z][a-z]+\b/g, w => w.toLowerCase()) : key;
};
const limits = x => x.min != null && x.max != null ? `${x.min} to ${x.max}` : x.min != null ? `${x.min} or more` : x.max != null ? `${x.max} or less` : '';

function Field({ x, value, changed, onChange }) {
  const name = nice(x.path[x.path.length - 1]), about = [x.about, limits(x)].filter(Boolean).join(' · ');
  const title = x.path.join(' › ');
  if (x.kind === 'switch') return html`<label class=${`check setting ${changed ? 'changed' : ''}`} title=${title}>
    <input type="checkbox" checked=${value === 'true'} onChange=${e => onChange(e.target.checked ? 'true' : 'false')} /><span>${name}${about && html`<small>${about}</small>`}</span></label>`;
  return html`<label class=${`field setting ${changed ? 'changed' : ''}`} title=${title}><span>${name}</span>
    ${x.options ? html`<select value=${value} onChange=${e => onChange(e.target.value)}>${[...new Set([x.value, ...x.options])].map(o => html`<option value=${o}>${o}</option>`)}</select>`
      : html`<input type=${x.secret ? 'password' : 'text'} autocomplete="off" inputmode=${x.kind === 'text' ? 'text' : 'decimal'} value=${value} onInput=${e => onChange(e.target.value)} />`}
    ${about && html`<small class="sub">${about}</small>`}</label>`;
}

/** The settings files of mods and plugins, as forms. */
export function ModSettingsCard({ server }) {
  const [files, setFiles] = useState(null);
  const [running, setRunning] = useState(false);
  const [form, setForm] = useState(null);
  const [edits, setEdits] = useState({});
  const [q, setQ] = useState('');
  const [err, setErr] = useState('');
  const [msg, setMsg] = useState('');
  const load = () => api('GET', `/servers/${server.id}/mod-settings`).then(r => { setFiles(r.files); setRunning(r.isRunning); }).catch(e => setErr(e.message));
  useEffect(() => { load(); }, [server.id, server.state]);
  const count = Object.keys(edits).length;
  const show = f => { setForm(f); setEdits({}); };
  const open = async path => {
    if (count && !await ask({ title: 'Leave without saving?', body: 'Your changes on this page are lost.', yes: 'Leave', danger: true })) return;
    setErr(''); setMsg(''); setQ('');
    if (!path) return show(null);
    try { show(await api('GET', `/servers/${server.id}/mod-settings/file?path=${encodeURIComponent(path)}`)); } catch (e) { show(null); setErr(e.message); }
  };
  const act = async (path, body, done) => {
    setErr(''); setMsg('');
    try { show(await api('POST', `/servers/${server.id}/mod-settings/${path}`, body)); setMsg(done); load(); } catch (e) { setErr(e.message); }
  };
  if (!files) return err ? html`<div class="card"><h3>Settings</h3><div class="err">${err}</div></div>` : null;
  const what = server.addons === 'plugins' ? 'plugins' : 'mods';
  const groups = Object.entries(files.reduce((g, f) => { (g[f.mod || 'Other files'] ||= []).push(f); return g; }, {}));
  const words = q.trim().toLowerCase();
  const shown = form?.settings.filter(x => !words || `${x.path.join(' ')} ${nice(x.path.join('.'))} ${x.about || ''}`.toLowerCase().includes(words)) || [];
  let section = '';
  return html`<div class="card">
    <h3>Settings of your ${what}</h3>
    <p class="sub">${files.length ? 'Change them here instead of in their files. The version before is kept, so you can undo.' : `Start the server once: that's when ${what} write their settings.`}</p>
    ${err && html`<div class="err" key="err">${err}</div>`}
    ${msg && html`<div class="ok" key="ok">${msg}</div>`}
    ${files.length > 0 && html`<label class="field"><span>Which settings</span><select value=${form?.path || ''} onChange=${async e => { const v = e.target.value; e.target.value = form?.path || ''; await open(v); }}>
      <option value="">Choose…</option>
      ${groups.map(([mod, list]) => html`<optgroup label=${mod}>${list.map(f => html`<option value=${f.path} translate="no">${f.name}</option>`)}</optgroup>`)}</select></label>`}
    ${form && html`<div key=${form.path}>
      ${form.settings.length > 8 && html`<input type="search" placeholder="Find a setting…" value=${q} onInput=${e => setQ(e.target.value)} />`}
      ${form.settings.length === 0 && html`<p class="sub">Nothing in this file fits a form: it holds lists or something of its own.</p>`}
      ${form.settings.length > 0 && shown.length === 0 && html`<p class="sub">No setting here has that in it.</p>`}
      <div class="settings-list">
        ${shown.slice(0, 300).map(x => {
          const under = x.path.slice(0, -1).map(nice).join(' › '), head = under !== section;
          section = under;
          return html`${head && under && html`<h4>${under}</h4>`}<${Field} key=${x.id} x=${x} value=${edits[x.id] ?? x.value} changed=${x.id in edits}
            onChange=${v => setEdits(e => { const next = { ...e, [x.id]: v }; if (v === x.value) delete next[x.id]; return next; })} />`;
        })}
      </div>
      ${shown.length > 300 && html`<p class="sub">Only the first 300 show. Search to find the rest.</p>`}
      <div class="row save-bar">
        <button class="btn primary" disabled=${!count || running} onClick=${() => act('file', { path: form.path, stamp: form.stamp, changes: edits }, 'Saved. It works from the next start.')}>${count ? `Save ${count} change${count > 1 ? 's' : ''}` : 'Save'}</button>
        ${count > 0 && html`<button class="btn" onClick=${() => setEdits({})}>Reset</button>`}
        ${form.canUndo && !count && html`<button class="btn" disabled=${running} title="Swaps this file with the version from before the last save" onClick=${() => act('undo', { path: form.path }, 'The earlier version is back.')}>Undo the last save</button>`}
        <span class="spacer"></span>
        ${running && html`<span class="sub">Stop the server to save: many ${what} write their settings again as they close.</span>`}
      </div></div>`}
  </div>`;
}

/** Friends add one mod, once; later changes to the server's mods reach them when they join. */
export function ModSyncCard({ server, onJob }) {
  const [d, setD] = useState(null);
  const [err, setErr] = useState('');
  const [copied, setCopied] = useState(false);
  const load = () => api('GET', `/servers/${server.id}/mod-sync`).then(setD).catch(e => setErr(e.message));
  useEffect(() => { load(); }, [server.id, server.state]);
  useEffect(() => { if (!d?.on || d.address) return; const t = setInterval(load, 15000); return () => clearInterval(t); }, [d?.on, d?.address, server.id]);
  if (!d?.fits) return null;
  const running = server.state !== 'stopped' && server.state !== 'crashed';
  const act = async fn => { setErr(''); try { await fn(); load(); } catch (e) { setErr(e.message); } };
  return html`<div class="card">
    <div class="row"><h3 class="grow">Keep friends' mods current${d.on && html` <span class="badge ok">On</span>`}</h3>
      ${d.on ? html`<button class="btn small" disabled=${running} title=${running ? 'Stop the server first' : ''} onClick=${async () => await ask({ title: 'Turn it off?', body: "Friends keep the mods they have, but later changes don't reach them.", yes: 'Turn it off' }) && act(() => api('DELETE', `/servers/${server.id}/mod-sync`))}>Turn off</button>`
        : html`<button class="btn small primary" disabled=${running} title=${running ? 'Stop the server first' : ''} onClick=${() => act(async () => onJob(await api('POST', `/servers/${server.id}/mod-sync`), load))}>Turn on</button>`}</div>
    <p class="sub">Friends add one mod, AutoModpack, and join. Their game then gets the server's mods, and gets every later change by itself when they join again. It uses the server's own port, so there's nothing else to open.</p>
    ${err && html`<div class="err" key="err">${err}</div>`}
    ${d.on && (d.address ? html`<div class="field"><span>The address for friends</span><div class="row"><input class="grow" type="text" readonly value=${d.address} onFocus=${e => e.target.select()} />
        <button class="btn" onClick=${async () => { try { await copyText(d.address); setCopied(true); setTimeout(() => setCopied(false), 1500); } catch { setErr("Couldn't copy it. Select it and press Ctrl+C."); } }}>${copied ? 'Copied' : 'Copy'}</button></div>
        <small class="sub">The end of it proves to their game that it's really your server. The invite has every step in it.</small></div>` : html`<p class="warn-note sub">${d.waiting}</p>`)}
  </div>`;
}
