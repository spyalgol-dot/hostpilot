import { html, useState, useEffect, useRef } from './words.js';
import { api } from './api.js';
import { Icon } from './icons.js';
import { Backdrop, ask, askText, useUnsaved } from './ui.js';
import { every } from './live.js';
import { Nothing } from './lib.js';

const SIM_EVENTS = [['join', 'Player joins'], ['leave', 'Player leaves'], ['chat', 'Player chats'], ['command', 'Player types a !command'],
  ['death', 'Player dies'], ['advancement', 'Player gets an advancement'], ['ready', 'Server is ready'], ['stop', 'Server stops']];

/**
 * HostPilot scripts (like Auto-MCS's amscript, in JavaScript): a list with on/off switches, an editor that reloads on save,
 * a gallery of ready-made scripts, a cheat sheet and a "simulate" panel to test without anyone online.
 */
export function ScriptsTab({ server }) {
  const [list, setList] = useState(null);
  const [open, setOpen] = useState(null); // { file, text, saved }
  const [status, setStatus] = useState(null);
  const [gallery, setGallery] = useState(false);
  const [err, setErr] = useState('');
  const base = `/servers/${server.id}/scripts`;

  const load = () => api('GET', base).then(l => { setList(l); return l; }).catch(e => setErr(e.message));
  useEffect(() => { load(); }, [server.id]);
  // Errors from timers and events arrive later: refresh the status of the open script now and then.
  useEffect(() => {
    if (!open) return;
    return every(4000, () => load().then(l => setStatus(l?.find(x => x.file === open.file) || null)));
  }, [open?.file]);

  const dirty = !!open && open.text !== open.saved;
  useUnsaved(dirty);
  const mayClose = async () => !dirty || await ask({ title: 'Close without saving?', body: 'Your changes to this file are lost.', yes: 'Close it', danger: true });

  const openFile = async file => {
    if (!await mayClose()) return;
    setErr('');
    try {
      const r = await api('GET', `${base}/${encodeURIComponent(file)}`);
      setOpen({ file, text: r.text, saved: r.text });
      setStatus(list?.find(x => x.file === file) || null);
    } catch (e) { setErr(e.message); }
  };
  const save = async (file = open.file, text = open.text, isNew = false) => {
    setErr('');
    try {
      const st = await api('PUT', `${base}/${encodeURIComponent(file)}`, { text });
      setStatus(st);
      setOpen(now => isNew ? { file, text, saved: text } : now?.file === file ? { ...now, saved: text } : now); // keeps what was typed meanwhile
      load();
    } catch (e) { setErr(e.message); }
  };
  const create = async t => {
    let name = await askText({ title: 'New script', yes: 'Make it', field: { label: 'Name', value: t.title.toLowerCase().replace(/[^a-z0-9 _-]/g, '').trim().replace(/\s+/g, '-'), maxLength: 80 } });
    if (!name) return;
    name = name.trim().replace(/\.js$/i, '');
    if (!name || !await mayClose()) return;
    // A script that's already there is never replaced: the new one gets a number.
    const have = new Set((await load() || list || []).map(s => s.file.toLowerCase()));
    let file = `${name}.js`;
    for (let n = 2; have.has(file.toLowerCase()); n++) file = `${name}-${n}.js`;
    setGallery(false);
    await save(file, t.code, true);
  };
  const toggle = async (s, enabled) => {
    try { await api('POST', `${base}/${encodeURIComponent(s.file)}/enabled`, { enabled }); load(); } catch (e) { setErr(e.message); }
  };
  const remove = async s => {
    if (!await ask({ title: `Delete ${s.file}?`, body: "This can't be undone.", yes: 'Delete', danger: true })) return;
    try { await api('DELETE', `${base}/${encodeURIComponent(s.file)}`); if (open?.file === s.file) setOpen(null); load(); } catch (e) { setErr(e.message); }
  };

  return html`<div class="scripts">
    <aside class="script-list">
      <div class="row" style="margin-bottom:10px"><b class="grow">Scripts</b>
        <button class=${`btn small ${list?.length ? 'primary' : ''}`} onClick=${() => setGallery(true)}><${Icon} name="plus" size=${14} /> New</button></div>
      ${list?.map(s => html`<div class=${`script-item ${open?.file === s.file ? 'active' : ''}`}>
        <button class="script-open" onClick=${() => openFile(s.file)}>
          <span class=${`dot ${!s.enabled ? '' : s.errors.length ? 'crashed' : s.running ? 'running' : ''}`}></span>
          <span class="grow"><span class="server-name">${s.file.replace(/\.js$/, '')}</span>
            <span class="meta">${!s.enabled ? 'Off' : s.errors.length ? 'Has errors' : [...s.events, ...s.commands].join(' · ') || 'Running'}</span></span>
        </button>
        <label class="switch" title=${s.enabled ? 'Turn off' : 'Turn on'}><input type="checkbox" checked=${s.enabled} onChange=${e => toggle(s, e.target.checked)} aria-label=${`${s.file} on`} /><i></i></label>
      </div>`)}
      <${Simulate} server=${server} />
    </aside>
    <section class="script-main">
      ${err && html`<div class="err" key="err">${err}</div>`}
      ${!open ? html`${list?.length === 0 && html`<${Nothing} server=${server} title="No scripts yet" text="Scripts make the server do things by itself: welcome players, add !home, reward playtime."><button class="btn primary" onClick=${() => setGallery(true)}>Pick a ready-made one</button><//>`}<${Docs} />` : html`<${Editor} file=${open} status=${status} onChange=${text => setOpen(o => ({ ...o, text }))}
        onSave=${() => save()} onDelete=${() => remove(list.find(x => x.file === open.file) || open)} onClose=${async () => await mayClose() && setOpen(null)} />`}
    </section>
    ${gallery && html`<${Gallery} onPick=${create} onClose=${() => setGallery(false)} />`}
  </div>`;
}

function Editor({ file, status, onChange, onSave, onDelete, onClose }) {
  const area = useRef();
  const gutter = useRef();
  const dirty = file.text !== file.saved;
  useEffect(() => {
    const k = e => { if ((e.ctrlKey || e.metaKey) && e.key === 's') { e.preventDefault(); onSave(); } };
    addEventListener('keydown', k);
    return () => removeEventListener('keydown', k);
  }, [file]);
  const lines = file.text.split('\n').length;
  // Tab indents (two spaces) instead of leaving the editor; Enter keeps the line's indentation.
  const key = e => {
    const t = e.target, { selectionStart: a, selectionEnd: b, value: v } = t;
    if (e.key === 'Tab') {
      e.preventDefault();
      const next = v.slice(0, a) + '  ' + v.slice(b);
      onChange(next);
      requestAnimationFrame(() => { t.selectionStart = t.selectionEnd = a + 2; });
    } else if (e.key === 'Enter') {
      const indent = v.slice(v.lastIndexOf('\n', a - 1) + 1, a).match(/^\s*/)[0] + (/[{([]\s*$/.test(v.slice(0, a)) ? '  ' : '');
      e.preventDefault();
      onChange(v.slice(0, a) + '\n' + indent + v.slice(b));
      requestAnimationFrame(() => { t.selectionStart = t.selectionEnd = a + 1 + indent.length; });
    }
  };
  return html`<div class="editor-wrap">
    <div class="row editor-bar">
      <${Icon} name="code" /><b class="grow">${file.file}</b>
      ${dirty ? html`<span class="badge warn">Unsaved</span>` : status?.running && !status.errors.length ? html`<span class="badge ok-badge">Running</span>` : null}
      <button class="btn ghost small" onClick=${onClose}>Close</button>
      <button class="btn ghost small danger" onClick=${onDelete}><${Icon} name="trash" size=${14} /> Delete</button>
      <button class="btn primary small" disabled=${!dirty} onClick=${onSave}>Save <kbd>Ctrl S</kbd></button>
    </div>
    <div class="code-area">
      <pre class="gutter" ref=${gutter} aria-hidden="true">${Array.from({ length: lines }, (_, i) => i + 1).join('\n')}</pre>
      <textarea ref=${area} class="code" spellcheck="false" value=${file.text} aria-label="Script code"
        onInput=${e => onChange(e.target.value)} onKeyDown=${key} onScroll=${e => { gutter.current.scrollTop = e.target.scrollTop; }}></textarea>
    </div>
    ${status && html`<div class="script-status">
      ${status.errors.length > 0 && html`<div class="script-errors">${status.errors.map(e => html`<div><${Icon} name="x" size=${13} /> ${e}</div>`)}</div>`}
      <span>Events: <b>${status.events.join(', ') || 'none'}</b></span>
      <span>Commands: <b>${status.commands.join(', ') || 'none'}</b></span>
      <span>Timers: <b>${status.timers}</b></span>
      ${!status.enabled && html`<span class="badge">Switched off</span>`}
    </div>`}
  </div>`;
}

function Simulate({ server }) {
  const [ev, setEv] = useState('join');
  const [player, setPlayer] = useState('');
  const [text, setText] = useState('');
  const [msg, setMsg] = useState('');
  const run = async () => {
    setMsg('');
    try {
      await api('POST', `/servers/${server.id}/scripts/simulate`, { event: ev, player, text });
      setMsg('Fired. Script output appears in the Console.');
    } catch (e) { setMsg(e.message); }
  };
  const needsText = ev === 'chat' || ev === 'command' || ev === 'advancement' || ev === 'death';
  return html`<div class="simulate">
    <div class="side-label" style="padding:0 0 6px"><${Icon} name="flask" size=${13} /> Test a script</div>
    <select value=${ev} onChange=${e => setEv(e.target.value)} aria-label="Event to simulate">${SIM_EVENTS.map(([k, l]) => html`<option value=${k}>${l}</option>`)}</select>
    ${!['ready', 'stop'].includes(ev) && html`<input type="text" placeholder="Player name (Steve)" value=${player} onInput=${e => setPlayer(e.target.value)} aria-label="Player name" />`}
    ${needsText && html`<input type="text" placeholder=${ev === 'command' ? '!home' : ev === 'chat' ? 'hello everyone' : ev === 'death' ? 'Steve fell from a high place' : 'Stone Age'}
      value=${text} onInput=${e => setText(e.target.value)} aria-label="Text" />`}
    <button class="btn small" onClick=${run}><${Icon} name="play" size=${12} /> Simulate</button>
    ${msg && html`<div class="sub" style="font-size:12px">${msg}</div>`}
  </div>`;
}

function Gallery({ onPick, onClose }) {
  const [list, setList] = useState(null);
  const [err, setErr] = useState('');
  useEffect(() => { api('GET', '/script-templates').then(setList).catch(e => setErr(e.message)); }, []);
  const [q, setQ] = useState('');
  const hits = (list || []).filter(t => `${t.title} ${t.description} ${t.kind}`.toLowerCase().includes(q.trim().toLowerCase()));
  const kinds = [...new Set(hits.map(t => t.kind))].sort((a, b) => (a === 'Your own') - (b === 'Your own'));
  return html`<${Backdrop} onClose=${onClose}>
    <div class="modal wide" role="dialog" aria-label="New script"><h2>New script</h2>
      <p class="sub" style="margin-top:-8px">Start from one of these; you can change everything after.</p>
      ${err && html`<div class="err" key="err">${err}</div>`}
      ${!list && !err && html`<div class="skeleton"></div>`}
      <input type="text" placeholder="Search: games, rewards, homes…" aria-label="Search the scripts" value=${q} onInput=${e => setQ(e.target.value)} />
      ${list && !hits.length && html`<p class="sub">Nothing fits that. Start from the blank script, or ask the Assistant to write it.</p>`}
      ${kinds.map(k => html`<div class="side-label" style="padding:14px 0 6px">${k}</div>
        <div class="gallery">${hits.filter(t => t.kind === k).map(t => html`<button class="gallery-card" onClick=${() => onPick(t)}>
          <b>${t.title}</b><span class="sub">${t.description}</span></button>`)}</div>`)}
      <div class="foot"><button class="btn ghost" onClick=${onClose}>Cancel</button></div>
    </div><//>`;
}

const API = [
  ['Events', [
    ["on('join', player => …)", 'a player joins (also leave)'],
    ["on('chat', (player, message) => …)", 'a chat message'],
    ["on('whisper', (player, to, message) => …)", 'a /msg between players'],
    ["on('death', (player, killer, message, mob) => …)", 'killer is a player or null; mob is a name'],
    ["on('advancement', (player, title) => …)", 'an advancement'],
    ["on('output', line => …)", 'every console line'],
    ["on('start' | 'ready' | 'stop', …)", 'server lifecycle'],
  ]],
  ['Chat commands', [
    ["command('home', (player, args) => …, { help, ownerOnly })", 'players type !home; hidden from chat'],
    ['Built in', '!help, !tps, !online, owners: !backup, !restart'],
  ]],
  ['Timers', [
    ["every(10, 'minutes', () => …)", "seconds, minutes, hours (runs while online)"],
    ["after(30, () => …)", 'once, in 30 seconds'],
  ]],
  ['server', [
    ["server.run('time set day')", 'any command; returns the reply'],
    ["server.command('mayhem') · server.commands", "use another script's !command; all of them"],
    ["server.say('Hi!', 'gold')", 'message everyone'],
    ['server.players / server.player(name)', 'who is online'],
    ['server.log(text) · server.backup() · server.restart()', 'console line · backup · restart'],
    ["server.sayAs('Bot', 'Hi!', 'aqua')", 'talk as a named bot (shows on the Chat page)'],
    ['server.name, version, tps, online', ''],
  ]],
  ['ai (a small model on this PC, via Ollama)', [
    ["ai.ask('question', (reply, error) => …, { system, history, model, maxWords })", 'answers arrive a moment later'],
    ['Default model: qwen2.5:0.5b', 'loads while chatting, unloads after a minute'],
  ]],
  ['player', [
    ["player.tell('hi', 'green') · player.title('Hi', 'sub')", 'message them'],
    ["player.give('minecraft:diamond', 3)", ''],
    ['player.teleport(x, y, z) · player.teleportTo(name)', ''],
    ["player.run('effect give @s speed') · player.kick(reason)", ''],
    ['player.name, x, y, z, dimension, health, food, level, gamemode, ping, isOwner', ''],
  ]],
  ['store (kept across restarts)', [
    ["store.set('key', value) · store.get('key', fallback) · store.delete('key')", ''],
  ]],
];

function Docs() {
  return html`<div class="docs">
    <h3><${Icon} name="book" /> Scripting cheat sheet</h3>
    <p class="sub">Scripts are JavaScript. They run safely inside HostPilot (no access to your files or PC), and every call is time-limited.
      Pick a script on the left, or press <b>New</b> for ready-made ones.</p>
    ${API.map(([title, rows]) => html`<div class="docs-group"><div class="side-label" style="padding:10px 0 4px">${title}</div>
      ${rows.map(([code, what]) => html`<div class="docs-row"><code translate="no">${code}</code><span class="sub">${what}</span></div>`)}</div>`)}
  </div>`;
}
