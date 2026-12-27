import { html, useState, useEffect, useLayoutEffect, useRef, useMemo, locale } from './words.js';
import { api } from './api.js';
import { Icon } from './icons.js';
import { older } from './order.js';
import { Island } from './lib.js';

const hue = name => [...(name || '?')].reduce((h, c) => (h * 31 + c.charCodeAt(0)) % 360, 7);
const time = t => new Date(t).toLocaleTimeString(locale, { hour: '2-digit', minute: '2-digit' });
const dayKey = t => new Date(t).toDateString();
const dayLabel = t => {
  const d = new Date(t), today = new Date(), y = new Date(Date.now() - 86400000);
  return d.toDateString() === today.toDateString() ? 'Today' : d.toDateString() === y.toDateString() ? 'Yesterday'
    : d.toLocaleDateString(locale, { weekday: 'long', day: 'numeric', month: 'long' });
};
const FILTERS = [['all', 'All'], ['chat', 'Chat'], ['whisper', 'Whispers'], ['commands', 'Commands']];
const PART = 40; // how many lines are drawn at first, and how many more each time you scroll up to the oldest one drawn
const keys = new WeakMap(); // one key per line for as long as it's here, so a line that's already drawn stays as it is
let nextKey = 0;
const keyOf = l => keys.get(l) ?? (keys.set(l, ++nextKey), nextKey);
const isMessage = l => l.kind === 'chat' || l.kind === 'whisper' || l.kind === 'command' || l.kind === 'host' || l.kind === 'bot' || l.kind === 'discord';

/**
 * The server's chat as a messenger: players' messages, whispers (only the host sees those), joins, deaths, and the
 * host's own messages. "Commands" shows what players typed (owners included). History is kept by the app (on disk),
 * so it's all here whenever the window opens, even after an update.
 */
export function ChatTab({ server, chat, commands, dispatch }) {
  const [filter, setFilter] = useState('all');
  const [find, setFind] = useState('');
  const [text, setText] = useState('');
  const [to, setTo] = useState('');
  const [err, setErr] = useState('');
  const [busy, setBusy] = useState(false);
  const [unseen, setUnseen] = useState(0);
  const box = useRef();
  const input = useRef();
  const stick = useRef(true);
  const up = server.state === 'running';

  useEffect(() => {
    if (!chat) api('GET', `/servers/${server.id}/chat`).then(lines => dispatch({ t: 'chatset', id: server.id, lines })).catch(() => {});
    if (!commands) api('GET', `/servers/${server.id}/player-commands`).then(lines => dispatch({ t: 'pcmdset', id: server.id, lines })).catch(() => {});
  }, [server.id, !chat, !commands]);

  const q = find.trim().toLowerCase();
  const lines = useMemo(() => (filter === 'commands' ? commands || []
    : (chat || []).filter(l => filter === 'all' || l.kind === filter || (filter === 'chat' && (l.kind === 'host' || l.kind === 'bot' || l.kind === 'discord'))))
    .filter(l => !q || `${l.name || 'host'} ${l.text} ${l.to || ''}`.toLowerCase().includes(q)), [chat, commands, filter, q]);

  // Stay at the bottom while reading the latest; if scrolled up, count what arrives instead of jumping.
  const newest = useRef();
  useLayoutEffect(() => {
    const was = newest.current && lines.lastIndexOf(newest.current), added = was >= 0 ? lines.length - 1 - was : 0;
    newest.current = lines.at(-1);
    if (stick.current && box.current) box.current.scrollTop = box.current.scrollHeight;
    else if (added > 0) setUnseen(n => n + added);
  }, [lines]);
  // Only the newest lines are drawn. Reading back, the first one drawn stays the first until you scroll up to it:
  // then older ones are put above it, and what you were reading stays where it is on the screen.
  const view = `${filter} ${q}`;
  const [top, setTop] = useState(null); // the first line drawn and what was shown then; null: whichever the newest lines start with
  const [part, setPart] = useState(PART);
  const from = older(lines, top?.view === view ? top.line : null, part);
  const keep = useRef(null);
  useLayoutEffect(() => { // a tall window needs more of them, or there'd be nothing to scroll up
    const b = box.current;
    if (from > 0 && b.clientHeight > 0 && b.scrollHeight < b.clientHeight + 400) setPart(part + PART);
  }, [lines, part]);
  useLayoutEffect(() => {
    if (keep.current == null || !box.current) return;
    box.current.scrollTop = box.current.scrollHeight - keep.current;
    keep.current = null;
  }, [from]);
  const onScroll = e => {
    const b = e.target;
    stick.current = b.scrollHeight - b.scrollTop - b.clientHeight < 60;
    if (stick.current) { setUnseen(0); setTop(null); return; }
    if (b.scrollTop < 300 && from > 0) { keep.current = b.scrollHeight - b.scrollTop; setTop({ view, line: lines[Math.max(0, from - PART)] }); }
    else if (top?.view !== view) setTop({ view, line: lines[from] });
  };
  useLayoutEffect(() => { stick.current = true; setUnseen(0); setTop(null); if (box.current) box.current.scrollTop = box.current.scrollHeight; }, [filter, q]);
  const toBottom = () => { box.current.scrollTop = box.current.scrollHeight; stick.current = true; setUnseen(0); setTop(null); };

  const send = async e => {
    e.preventDefault();
    if (!text.trim() || busy) return;
    setErr(''); setBusy(true);
    try { await api('POST', `/servers/${server.id}/chat`, { text, to: to || null }); setText(''); toBottom(); }
    catch (x) { setErr(x.message); } finally { setBusy(false); }
  };
  const whisperTo = name => {
    if (!server.players.some(p => p.toLowerCase() === name?.toLowerCase())) return;
    setTo(server.players.find(p => p.toLowerCase() === name.toLowerCase()));
    input.current?.focus();
  };
  const counts = { whisper: (chat || []).filter(l => l.kind === 'whisper').length, commands: (commands || []).length };

  // A message continues the one before when it's the same person, same kind, same day, within 5 minutes.
  const rows = [];
  for (let i = from; i < lines.length; i++) {
    const l = lines[i], prev = lines[i - 1];
    if (i === from || dayKey(prev.time) !== dayKey(l.time)) rows.push(html`<div class="day-sep" key=${`d${keyOf(l)}`}><span>${dayLabel(l.time)}</span></div>`);
    const follows = i > from && isMessage(l) && isMessage(prev) && prev.kind === l.kind && (prev.name || '') === (l.name || '') && (prev.to || '') === (l.to || '')
      && dayKey(prev.time) === dayKey(l.time) && new Date(l.time) - new Date(prev.time) < 5 * 60000;
    rows.push(html`<${Line} key=${keyOf(l)} l=${l} follows=${follows} onName=${whisperTo} />`);
  }

  return html`<div class="chat-tab">
    <div class="row chat-bar">
      <div class="seg" role="tablist" aria-label="Show">${FILTERS.map(([k, label]) =>
        html`<button role="tab" aria-selected=${filter === k} class=${filter === k ? 'on' : ''} onClick=${() => setFilter(k)}>${label}
          ${counts[k] > 0 && html`<span class="seg-count">${counts[k]}</span>`}</button>`)}</div>
      <label class="console-find chat-find"><${Icon} name="search" size=${14} /><input type="text" placeholder="Search chat…" value=${find} onInput=${e => setFind(e.target.value)} aria-label="Search chat" /></label>
      <span class="sub chat-note" title="Whispers and commands are only shown to you, never in game."><${Icon} name="lock" size=${13} /> Private to you</span>
    </div>
    <div class="chat-wrap">
      <div class="chat-log" ref=${box} role="log" aria-live="polite"
        onScroll=${onScroll}>
        ${lines.length === 0 && html`<div class="chat-empty">${q ? html`<${Icon} name="search" size=${28} />` : html`<${Island} server=${server} state="running" />`}
          <p>${q ? `Nothing matches “${find}”.` : !server.linkSupported && (filter === 'commands' || filter === 'whisper') ? 'This server is too old to show these.' : filter === 'commands' ? server.fromConsole && !['paper', 'purpur'].includes(server.loader) ? 'Commands show up here when the server writes them down. Paper and Purpur write down every one.' : 'Commands players type show up here.' : filter === 'whisper' ? 'Private messages (/msg, /tell, /w) show up here.' : server.linked || !server.linkSupported ? 'No messages yet. Say hi!' : 'Chat shows up once the server is running.'}</p></div>`}
        ${rows}
      </div>
      ${unseen > 0 && html`<button class="jump-latest" onClick=${toBottom}><${Icon} name="download" size=${14} /> ${unseen} new message${unseen === 1 ? '' : 's'}</button>`}
    </div>
    ${err && html`<div class="err" key="err">${err}</div>`}
    <form class="composer" onSubmit=${send}>
      <select value=${to} onChange=${e => setTo(e.target.value)} aria-label="Send to" disabled=${!up}>
        <option value="">Everyone</option>
        ${server.players.map(p => html`<option value=${p}>Whisper ${p}</option>`)}
      </select>
      <input ref=${input} type="text" value=${text} maxLength="256" onInput=${e => setText(e.target.value)} disabled=${!up}
        placeholder=${!up ? 'Start the server to chat' : to ? `Private message to ${to}…` : 'Message everyone as [Host]… (click a name to whisper)'} aria-label="Message" />
      <button class="btn primary" disabled=${!up || !text.trim() || busy}><${Icon} name="send" /> Send</button>
    </form>
  </div>`;
}

function Line({ l, follows, onName }) {
  if (l.kind === 'join' || l.kind === 'leave' || l.kind === 'death')
    return html`<div class=${`chat-event ${l.kind}`}><${Icon} name=${l.kind === 'join' ? 'enter' : l.kind === 'leave' ? 'leave' : 'skull'} size=${13} />
      <span>${l.kind === 'death' ? l.text || `${l.name} died` : `${l.name} ${l.kind === 'join' ? 'joined' : 'left'}`}</span><time>${time(l.time)}</time></div>`;
  if (l.kind === 'host')
    return html`<div class=${`msg mine ${follows ? 'follows' : ''}`}><div class="bubble">
      ${!follows && html`<div class="msg-head"><b>Host${l.to ? ` → ${l.to}` : ''}</b><time>${time(l.time)}</time></div>`}<span translate="no">${l.text}</span></div></div>`;
  if (l.kind === 'bot' || l.kind === 'discord') // a script talking (the AI chat bot) or someone in Discord: not a player, so no whisper button
    return html`<div class=${`msg bot ${follows ? 'follows' : ''}`}>
      ${follows ? html`<time class="msg-side-time">${time(l.time)}</time>` : html`<span class="avatar small bot-avatar"><${Icon} name=${l.kind === 'bot' ? 'bolt' : 'chat'} size=${14} /></span>`}
      <div class="bubble">${!follows && html`<div class="msg-head"><b translate="no">${l.name}</b><span class="whisper-tag bot-tag">${l.kind === 'bot' ? 'bot' : 'Discord'}</span><time>${time(l.time)}</time></div>`}<span translate="no">${l.text}</span></div>
    </div>`;
  return html`<div class=${`msg ${l.kind} ${follows ? 'follows' : ''}`}>
    ${follows ? html`<time class="msg-side-time">${time(l.time)}</time>`
      : html`<button class="avatar small" style=${`--h:${hue(l.name)}`} title=${`Whisper ${l.name}`} onClick=${() => onName(l.name)}>${l.name?.[0]?.toUpperCase()}</button>`}
    <div class="bubble">
      ${!follows && html`<div class="msg-head">
        <button class="name-btn" onClick=${() => onName(l.name)} title=${`Whisper ${l.name}`} translate="no">${l.name}</button>
        ${l.kind === 'whisper' && html`<span class="whisper-tag"><${Icon} name="lock" size=${11} /> to ${l.to}</span>`}
        ${l.kind === 'command' && html`<span class="whisper-tag">command</span>`}
        <time>${time(l.time)}</time></div>`}
      ${l.kind === 'command' ? html`<code translate="no">/${l.text}</code>` : html`<span translate="no">${l.text}</span>`}</div>
  </div>`;
}
