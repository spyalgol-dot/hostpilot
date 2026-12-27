import { html, useState, useEffect, useRef, useMemo, locale, dec } from './words.js';
import { api, reach } from './api.js';
import { Icon } from './icons.js';
import { ask, askText, useUnsaved } from './ui.js';
import { Loading } from './lib.js';

const fmtSize = b => b < 1024 ? `${b} B` : b < 1 << 20 ? `${dec(b / 1024, 1)} KB` : b < 1 << 30 ? `${dec(b / (1 << 20), 1)} MB` : `${dec(b / (1 << 30), 2)} GB`;
const join = (dir, name) => (dir ? `${dir}/${name}` : name);
const TEXT = /\.(txt|json|json5|properties|toml|yml|yaml|cfg|conf|ini|log|md|mcmeta|js|csv|snbt|sk|xml|bat|sh)$/i;
const q = p => encodeURIComponent(p);
// One date formatter for every row: toLocaleString(locale) builds a new one per call, which is most of the cost of a
// folder with thousands of files (a mods or region folder, or a log folder that was never cleaned).
const fmtDate = new Intl.DateTimeFormat(locale, { dateStyle: 'short', timeStyle: 'short' });
const fmtWhen = v => { const d = new Date(v); return isNaN(d) ? '' : fmtDate.format(d); }; // format() throws on a bad date
const PAGE = 300; // rows drawn at first; "Show more" adds this many again
const FIND_FROM = 40; // a folder this big gets a filter box

/** File manager for the server's folder: browse, edit text files, upload, download, rename, delete. */
export function FilesTab({ server }) {
  const [dir, setDir] = useState('');
  const [entries, setEntries] = useState(null);
  const [err, setErr] = useState('');
  const [editing, setEditing] = useState(null); // { path, text, original }
  const [busy, setBusy] = useState(false);
  const [drag, setDrag] = useState(false);
  const [find, setFind] = useState('');
  const [limit, setLimit] = useState(PAGE);
  const pick = useRef();
  const base = `/servers/${server.id}/files`;

  // Folders can be opened faster than a big one is listed: only the last one asked for is shown.
  const asked = useRef(0);
  const load = (d = dir) => {
    const mine = ++asked.current, still = f => x => { if (mine === asked.current) f(x); };
    return api('GET', `${base}?path=${q(d)}`).then(still(e => { setEntries(e); setErr(''); })).catch(still(e => setErr(e.message)));
  };
  useEffect(() => { setEntries(null); setFind(''); setLimit(PAGE); load(dir); }, [dir, server.id]);
  const matches = useMemo(() => {
    const f = find.trim().toLowerCase();
    return !entries ? null : f ? entries.filter(e => e.name.toLowerCase().includes(f)) : entries;
  }, [entries, find]);
  const shown = matches && matches.length > limit ? matches.slice(0, limit) : matches;

  const run = async f => { setErr(''); try { await f(); await load(); } catch (e) { setErr(e.message); } };
  const open = e => {
    if (e.dir) return setDir(join(dir, e.name));
    run(async () => {
      const r = await api('GET', `${base}/read?path=${q(join(dir, e.name))}`);
      setEditing({ path: join(dir, e.name), text: r.text, original: r.text });
    });
  };
  const upload = files => run(async () => {
    setBusy(true);
    try {
      for (const f of files) {
        const r = await reach(`/api${base}/upload?path=${q(dir)}&name=${q(f.name)}`, { method: 'POST', headers: { 'X-HostPilot': '1' }, body: f });
        if (!r.ok) throw new Error((await r.json().catch(() => null))?.error || `Couldn't upload ${f.name}.`);
      }
    } finally { setBusy(false); }
  });
  const rename = async e => {
    const to = await askText({ title: `Rename ${e.name}`, yes: 'Rename', field: { label: 'New name', value: e.name, stem: !e.dir, maxLength: 200 } });
    if (to && to !== e.name) run(() => api('POST', `${base}/rename`, { from: join(dir, e.name), to: join(dir, to) }));
  };
  const remove = async e => await ask({ title: `Delete ${e.name}?`, body: `${e.dir ? 'Everything in it goes too. ' : ''}This can't be undone, but a backup may still have it.`, yes: 'Delete', danger: true })
    && run(() => api('POST', `${base}/delete`, { path: join(dir, e.name) }));
  const mkdir = async () => {
    const name = await askText({ title: 'New folder', yes: 'Make it', field: { label: 'Name', maxLength: 200 } });
    if (name) run(() => api('POST', `${base}/mkdir`, { path: join(dir, name) }));
  };

  if (editing) return html`<${Editor} server=${server} file=${editing} onChange=${setEditing}
    onSave=${() => run(async () => { await api('PUT', `${base}/write`, { path: editing.path, text: editing.text }); setEditing(now => now && { ...now, original: editing.text }); })}
    onClose=${async () => (editing.text === editing.original || await ask({ title: 'Close without saving?', body: 'Your changes to this file are lost.', yes: 'Close it', danger: true })) && setEditing(null)} err=${err} />`;

  const crumbs = dir ? dir.split('/') : [];
  return html`
    <div class=${`files ${drag ? 'drag' : ''}`}
      onDragOver=${e => { e.preventDefault(); setDrag(true); }} onDragLeave=${() => setDrag(false)}
      onDrop=${e => { e.preventDefault(); setDrag(false); e.dataTransfer.files.length && upload([...e.dataTransfer.files]); }}>
      <div class="row files-bar">
        <nav class="crumbs">
          <button class="crumb" onClick=${() => setDir('')} translate="no">${server.name}</button>
          ${crumbs.map((c, i) => html`<span class="sub">/</span><button class="crumb" onClick=${() => setDir(crumbs.slice(0, i + 1).join('/'))}>${c}</button>`)}
        </nav>
        <span class="spacer"></span>
        ${entries?.length >= FIND_FROM && html`<label class="console-find files-find"><${Icon} name="search" size=${14} />
          <input type="text" placeholder=${`Filter ${entries.length} items…`} value=${find} onInput=${e => { setFind(e.target.value); setLimit(PAGE); }} aria-label="Filter this folder" /></label>`}
        <button class="btn" onClick=${mkdir}>New folder</button>
        <button class="btn primary" disabled=${busy} onClick=${() => pick.current.click()}>${busy ? 'Uploading…' : 'Upload'}</button>
        <input ref=${pick} type="file" multiple hidden onChange=${e => { upload([...e.target.files]); e.target.value = ''; }} />
      </div>
      ${err && html`<div class="err" key="err">${err}</div>`}
      <div class="ftable">
        ${dir && html`<div class="frow"><span class="ficon">↩</span><button class="fname grow" onClick=${() => setDir(crumbs.slice(0, -1).join('/'))} title="Up one folder" aria-label="Up one folder">..</button></div>`}
        ${!entries && !err && html`<${Loading} rows=${6} />`}
        ${entries?.length === 0 && html`<p class="sub" style="padding:10px">Empty folder. Drop files here to upload them.</p>`}
        ${entries?.length > 0 && matches.length === 0 && html`<p class="sub" style="padding:10px">Nothing here matches "${find.trim()}".</p>`}
        ${shown?.map(e => html`<div class="frow" key=${e.name}>
          <span class=${`ficon ${e.dir ? 'dir' : ''}`}>${e.dir ? '▸' : '·'}</span>
          <button class="fname grow" onClick=${() => open(e)} title=${e.dir || TEXT.test(e.name) ? 'Open' : 'Try to open as text'} translate="no">${e.name}</button>
          <span class="sub fsize">${e.dir ? '' : fmtSize(e.size)}</span>
          <span class="sub fdate">${fmtWhen(e.modified)}</span>
          <span class="factions">
            ${!e.dir && html`<a class="btn ghost small" href=${`/api${base}/download?path=${q(join(dir, e.name))}`} download=${e.name}>Download</a>`}
            <button class="btn ghost small" onClick=${() => rename(e)}>Rename</button>
            <button class="btn ghost small danger" onClick=${() => remove(e)}>Delete</button>
          </span>
        </div>`)}
        ${matches && matches.length > shown.length && html`<div class="frow more-row">
          <span class="sub grow">Showing ${shown.length} of ${matches.length}${find.trim() ? ' matches' : ''}</span>
          <button class="btn ghost small" onClick=${() => setLimit(l => l + PAGE)}>Show ${Math.min(PAGE, matches.length - shown.length)} more</button>
          <button class="btn ghost small" onClick=${() => setLimit(Infinity)}>Show all</button></div>`}
      </div>
      <p class="sub" style="margin-top:10px">Tip: drag files from Explorer onto this list to upload. Most config changes apply after a restart.</p>
    </div>`;
}

function Editor({ server, file, onChange, onSave, onClose, err }) {
  const dirty = file.text !== file.original;
  useUnsaved(dirty);
  useEffect(() => {
    const k = e => { if ((e.ctrlKey || e.metaKey) && e.key === 's') { e.preventDefault(); onSave(); } };
    addEventListener('keydown', k);
    return () => removeEventListener('keydown', k);
  }, [file]);
  return html`<div class="editor">
    <div class="row files-bar">
      <button class="btn ghost" onClick=${onClose}>← Back</button>
      <code class="grow">${file.path}</code>
      ${dirty && html`<span class="badge warn">Unsaved</span>`}
      <button class="btn primary" disabled=${!dirty} onClick=${onSave}>Save</button>
    </div>
    ${err && html`<div class="err" key="err">${err}</div>`}
    ${server.state === 'running' && /server\.properties$/.test(file.path) && html`<div class="sub" style="margin-bottom:8px">The server reads this file on start: restart it after saving.</div>`}
    <textarea class="code" spellcheck="false" value=${file.text} onInput=${e => onChange({ ...file, text: e.target.value })}></textarea>
  </div>`;
}
