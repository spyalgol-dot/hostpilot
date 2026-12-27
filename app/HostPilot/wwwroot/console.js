import { html, useState, useEffect, useRef, useMemo, Component } from './words.js';
import { api } from './api.js';
import { Icon } from './icons.js';
import { isMc } from './lib.js';
import { configOf, saveConfig, useLog } from './live.js';

function lineClass(l) {
  if (l.startsWith('[HostPilot]')) return 'l-hp';
  if (l.startsWith('> ')) return 'l-cmd';
  if (l.includes('/ERROR]') || l.includes('/FATAL]')) return 'l-error';
  if (l.includes('/WARN]')) return 'l-warn';
  return '';
}

/** Common console messages in plain words, with a fix where HostPilot has one. Checked over the last few hundred lines. */
const KNOWN = [
  { re: /moved too quickly|moved wrongly/, min: 3, id: 'fast', title: 'Players are being snapped back (rubber-banding)',
    text: "Minecraft's anti-cheat thinks someone is moving too fast: a boat on ice, an elytra, or a laggy (relayed) connection that delivers moves in bursts. It pulls them back, which feels like lag.",
    fix: 'allowFastMovement' },
  { re: /standing on air - force-sending blocks/, min: 3, id: 'air', title: 'Ghost blocks under a player',
    text: "A player's moves arrived late, so their game showed a block that wasn't there. Minecraft re-sent the real blocks. Harmless; it comes from connection lag." },
  { re: /Can't keep up!/, min: 1, id: 'lag', title: 'The server fell behind',
    text: 'Ticks took longer than they should (a lag spike). The top of Overview says why, and fixes what it can.' },
];
function explain(lines) {
  return KNOWN.map(k => ({ ...k, count: lines.filter(l => k.re.test(l)).length })).filter(k => k.count >= k.min);
}

function Insight({ server, i }) {
  const [state, setState] = useState(''); // '' | 'working' | 'done' | error text
  const [gone, setGone] = useState(false);
  // Already switched on: say so rather than offer it again (old lines take a while to scroll out of view).
  useEffect(() => { if (i.fix) configOf(server).then(c => c[i.fix] && setState('done')).catch(() => {}); }, []);
  if (gone) return null;
  const fix = async () => {
    setState('working');
    try { await saveConfig(server, { [i.fix]: true }); setState('done'); } catch (e) { setState(e.message); }
  };
  return html`<div class="insight" role="note">
    <${Icon} name="bolt" /><div class="grow"><b>${i.title}</b> <span class="sub">(${i.count}× recently)</span><div class="sub">${i.text}</div>
      ${i.fix && state !== 'done' && html`<button class="btn small primary" style="margin-top:6px" disabled=${state === 'working'} onClick=${fix}>Allow fast movement</button>`}
      ${state === 'done' && html`<div class="ok" style="margin-top:4px">Done. Boats, elytra and laggy players are no longer snapped back (Settings → Gameplay to undo).</div>`}
      ${state && state !== 'working' && state !== 'done' && html`<div class="err">${state}</div>`}</div>
    <button class="icon-btn" aria-label="Hide" onClick=${() => setGone(true)}><${Icon} name="x" size=${14} /></button>
  </div>`;
}

/**
 * A slice of the console. Log lines never change once written (old ones only drop off the front), so a slice
 * whose first and last line are the same as last time draws the same: it skips the redraw. With 2,000 lines
 * on screen, a new batch then redraws one or two slices instead of every line.
 */
const CHUNK = 100;
// A line's fold signature (time and numbers blanked), remembered so each line is worked out once, not on every batch.
const sigs = new Map();
function foldSig(l) {
  let sig = sigs.get(l);
  if (sig === undefined) {
    if (sigs.size > 8000) sigs.clear();
    sigs.set(l, sig = l.replace(/^\[[\d:]+\] /, '').replace(/-?\d+(\.\d+)?/g, '#'));
  }
  return sig;
}
class ConsoleChunk extends Component {
  shouldComponentUpdate(next) { return next.sig !== this.props.sig || next.expanded !== this.props.expanded; }
  // Each chunk is its own box so the browser can skip laying out and drawing the ones scrolled out of view.
  render({ groups, lines, expanded, onExpand }) {
    return html`<div class="chunk">${groups.map(g => g.idx.length === 1 || expanded[lines[g.idx[0]]]
      ? g.idx.map(i => html`<div translate="no" class=${lineClass(lines[i])}>${lines[i]}</div>`)
      : html`<div class=${lineClass(lines[g.idx.at(-1)])}><span translate="no">${lines[g.idx.at(-1)]}</span> <button class="repeat" onClick=${() => onExpand(lines[g.idx[0]])}
          title="Show every line">×${g.idx.length}</button></div>`)}</div>`;
  }
}

const QUICK = [['Day', 'time set day'], ['Night', 'time set night'], ['Clear weather', 'weather clear'], ['Save world', 'save-all'],
  ['Who is online', 'list'], ['Keep inventory on', 'gamerule keep_inventory true'], ['TPS check', 'tick query']];
const LEVELS = [['all', 'All'], ['warn', 'Warnings & errors'], ['hp', 'HostPilot & scripts']];

export function Console({ server }) {
  const { lines, base } = useLog(server.id);
  const box = useRef();
  const stick = useRef(true);
  const [cmd, setCmd] = useState('');
  const [hist, setHist] = useState({ list: [], i: -1 });
  const [err, setErr] = useState('');
  const [find, setFind] = useState('');
  const [level, setLevel] = useState('all');
  const [sug, setSug] = useState({ list: [], i: 0, for: '' }); // suggestions from the server's own command tree
  const up = server.state === 'running';

  useEffect(() => { if (stick.current && box.current) box.current.scrollTop = box.current.scrollHeight; }, [lines, find, level]);
  // Ask the server what could come next (like the in-game chat box), a moment after typing stops.
  useEffect(() => {
    if (!up || !server.linked || !cmd || cmd === sug.for) return;
    const t = setTimeout(() => api('GET', `/servers/${server.id}/complete?text=${encodeURIComponent(cmd)}`)
      .then(list => setSug({ list: list.filter(s => cmd.slice(s.start, s.end) !== s.text).slice(0, 8), i: 0, for: cmd })).catch(() => {}), 120);
    return () => clearTimeout(t);
  }, [cmd]);
  const open = sug.for === cmd && sug.list.length > 0;
  const accept = s => { setCmd(cmd.slice(0, s.start) + s.text + (s.end >= cmd.length ? ' ' : cmd.slice(s.end))); setSug({ list: [], i: 0, for: '' }); };

  const send = async (c = cmd) => {
    if (!c.trim()) return;
    setErr('');
    setHist(h => ({ list: [c, ...h.list.filter(x => x !== c)].slice(0, 50), i: -1 }));
    setCmd('');
    setSug({ list: [], i: 0, for: '' });
    stick.current = true;
    try { await api('POST', `/servers/${server.id}/command`, { command: c }); } catch (e) { setErr(e.message); }
  };
  const key = e => {
    if (open && (e.key === 'Tab' || (e.key === 'ArrowRight' && e.target.selectionStart === cmd.length))) { e.preventDefault(); accept(sug.list[sug.i]); }
    else if (open && (e.key === 'ArrowUp' || e.key === 'ArrowDown')) {
      e.preventDefault();
      setSug(s => ({ ...s, i: (s.i + (e.key === 'ArrowDown' ? 1 : -1) + s.list.length) % s.list.length }));
    }
    else if (open && e.key === 'Escape') setSug({ list: [], i: 0, for: cmd });
    else if (e.key === 'Enter') send();
    else if (e.key === 'ArrowUp' || e.key === 'ArrowDown') {
      e.preventDefault();
      const i = Math.max(-1, Math.min(hist.list.length - 1, hist.i + (e.key === 'ArrowUp' ? 1 : -1)));
      setHist(h => ({ ...h, i }));
      setCmd(i < 0 ? '' : hist.list[i]);
    }
  };

  const q = find.toLowerCase();
  const all = lines || [];
  // Positions (not copies) of the lines that pass the filter.
  const shown = useMemo(() => {
    const out = [];
    for (let i = 0; i < all.length; i++) {
      const l = all[i];
      if ((!q || l.toLowerCase().includes(q))
        && (level === 'all' || (level === 'warn' ? /\/(WARN|ERROR|FATAL)\]/.test(l) : l.startsWith('[HostPilot]') || l.startsWith('[Script '))))
        out.push(i);
    }
    return out;
  }, [lines, q, level]);
  // Runs of the same message (numbers aside) fold into one line with a count: "moved too quickly! ×48".
  const groups = useMemo(() => {
    const out = [];
    for (const i of shown) {
      const sig = foldSig(all[i]);
      const g = out.at(-1);
      if (g && g.sig === sig) g.idx.push(i); else out.push({ sig, idx: [i] });
    }
    return out;
  }, [shown]);
  // Slices keyed by each line's position since the server's log began, so they stay put as old lines drop off.
  const chunks = useMemo(() => {
    const out = [];
    let cur = null;
    for (const g of groups) {
      const c = Math.floor((base + g.idx[0]) / CHUNK);
      if (!cur || cur.c !== c) out.push(cur = { c, groups: [] });
      cur.groups.push(g);
    }
    return out;
  }, [groups, base]);
  const [expanded, setExpanded] = useState({});
  const expand = first => setExpanded(o => ({ ...o, [first]: true }));
  const mc = isMc(server);
  const insights = useMemo(() => mc ? explain((lines || []).slice(-400)) : [], [lines, mc]);

  return html`
    <div class="console-bar row">
      <div class="seg">${LEVELS.map(([k, label]) => html`<button class=${level === k ? 'on' : ''} onClick=${() => setLevel(k)}>${label}</button>`)}</div>
      <label class="console-find"><${Icon} name="search" size=${14} /><input type="text" placeholder="Find in console…" value=${find} onInput=${e => setFind(e.target.value)} aria-label="Find in console" /></label>
    </div>
    ${insights.map(i => html`<${Insight} key=${i.id} server=${server} i=${i} />`)}
    <div class="console" ref=${box} onScroll=${e => { const b = e.target; stick.current = b.scrollHeight - b.scrollTop - b.clientHeight < 40; }}>
      ${chunks.map(ch => html`<${ConsoleChunk} key=${ch.c} groups=${ch.groups} lines=${all} expanded=${expanded} onExpand=${expand}
          sig=${`${q}|${level}|${base + ch.groups[0].idx[0]}|${base + ch.groups.at(-1).idx.at(-1)}`} />`)}
      ${lines?.length === 0 && html`<div class="sub">No output yet. Start the server to see its console here.</div>`}
      ${lines?.length > 0 && shown.length === 0 && html`<div class="sub">Nothing matches.</div>`}
    </div>
    ${err && html`<div class="err" key="err">${err}</div>`}
    ${mc && html`<div class="quick-cmds">${QUICK.map(([label, c]) => html`<button class="btn small" disabled=${!up} title=${c} onClick=${() => send(c)}>${label}</button>`)}</div>`}
    ${!server.takesCommands && html`<p class="sub" style="margin:8px 0 0">${server.gameName} doesn't take commands from HostPilot. Use the game's own admin tools in game.</p>`}
    ${server.takesCommands && html`<div class="cmdline">
      ${open && html`<ul class="suggest" role="listbox">${sug.list.map((s, n) => html`<li role="option" aria-selected=${n === sug.i} class=${n === sug.i ? 'on' : ''}
          onMouseDown=${e => { e.preventDefault(); accept(s); }}><code translate="no">${s.text}</code></li>`)}
        <li class="suggest-hint"><kbd>Tab</kbd> complete · <kbd>↑</kbd><kbd>↓</kbd> choose</li></ul>`}
      ${mc && html`<span class="prompt">/</span>`}
      <input type="text" value=${cmd} onInput=${e => setCmd(e.target.value)} onKeyDown=${key} autocomplete="off"
        placeholder=${!up ? 'Start the server to send commands' : mc ? 'Type a command: say hi, op Steve, gamerule… (Tab completes)' : 'Type a command: help, say "hi", kick…'}
        disabled=${!up} aria-label="Server command" aria-autocomplete="list" />
      <button class="btn" onClick=${() => send()} disabled=${!up}><${Icon} name="send" /> Run</button>
    </div>`}`;
}
