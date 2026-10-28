import { html, useState, useEffect, useRef } from './vendor/preact-htm.js';
import { api } from './api.js';
import { Icon } from './icons.js';

const hue = name => [...(name || '?')].reduce((h, c) => (h * 31 + c.charCodeAt(0)) % 360, 7);
const time = t => new Date(t).toLocaleTimeString([], { hour: '2-digit', minute: '2-digit' });
const FILTERS = [['all', 'All'], ['chat', 'Chat'], ['whisper', 'Whispers'], ['commands', 'Commands']];

/**
 * The server's chat as a messenger: players' messages, whispers (only the host sees those), joins, deaths, and the
 * host's own messages. "Commands" shows what players typed (owners included). History lives in the app, so it's
 * all here whenever the window opens.
 */
export function ChatTab({ server, chat, commands, dispatch }) {
  const [filter, setFilter] = useState('all');
  const [text, setText] = useState('');
  const [to, setTo] = useState('');
  const [err, setErr] = useState('');
  const [busy, setBusy] = useState(false);
  const box = useRef();
  const stick = useRef(true);
  const up = server.state === 'running';

  useEffect(() => {
    if (!chat) api('GET', `/servers/${server.id}/chat`).then(lines => dispatch({ t: 'chatset', id: server.id, lines })).catch(() => {});
    if (!commands) api('GET', `/servers/${server.id}/player-commands`).then(lines => dispatch({ t: 'pcmdset', id: server.id, lines })).catch(() => {});
  }, [server.id]);

  const lines = filter === 'commands' ? commands || []
    : (chat || []).filter(l => filter === 'all' || l.kind === filter || (filter === 'chat' && l.kind === 'host'));
  useEffect(() => { if (stick.current && box.current) box.current.scrollTop = box.current.scrollHeight; }, [lines.length, filter]);

  const send = async e => {
    e.preventDefault();
    if (!text.trim() || busy) return;
    setErr(''); setBusy(true);
    try { await api('POST', `/servers/${server.id}/chat`, { text, to: to || null }); setText(''); }
    catch (x) { setErr(x.message); } finally { setBusy(false); }
  };
  const counts = { whisper: (chat || []).filter(l => l.kind === 'whisper').length, commands: (commands || []).length };

  return html`<div class="chat">
    <div class="row chat-bar">
      <div class="seg" role="tablist" aria-label="Show">${FILTERS.map(([k, label]) =>
        html`<button role="tab" aria-selected=${filter === k} class=${filter === k ? 'on' : ''} onClick=${() => setFilter(k)}>${label}
          ${counts[k] > 0 && html`<span class="seg-count">${counts[k]}</span>`}</button>`)}</div>
      <span class="spacer"></span>
      <span class="sub chat-note"><${Icon} name="lock" size=${13} /> Whispers and commands are only shown to you.</span>
    </div>
    <div class="chat-log" ref=${box} role="log" aria-live="polite"
      onScroll=${e => { const b = e.target; stick.current = b.scrollHeight - b.scrollTop - b.clientHeight < 60; }}>
      ${lines.length === 0 && html`<div class="chat-empty"><${Icon} name=${filter === 'commands' ? 'console' : 'chat'} size=${28} />
        <p>${filter === 'commands' ? 'Commands players type show up here.' : filter === 'whisper' ? 'Private messages (/msg, /tell, /w) show up here.' : server.linked ? 'No messages yet. Say hi!' : 'Chat shows up once the server is running with HostPilot Link.'}</p></div>`}
      ${lines.map(l => html`<${Line} l=${l} />`)}
    </div>
    ${err && html`<div class="err">${err}</div>`}
    <form class="composer" onSubmit=${send}>
      <select value=${to} onChange=${e => setTo(e.target.value)} aria-label="Send to" disabled=${!up}>
        <option value="">Everyone</option>
        ${server.players.map(p => html`<option value=${p}>Whisper ${p}</option>`)}
      </select>
      <input type="text" value=${text} maxLength="256" onInput=${e => setText(e.target.value)} disabled=${!up}
        placeholder=${!up ? 'Start the server to chat' : to ? `Private message to ${to}…` : 'Message everyone as [Host]…'} aria-label="Message" />
      <button class="btn primary" disabled=${!up || !text.trim() || busy}><${Icon} name="send" /> Send</button>
    </form>
  </div>`;
}

function Line({ l }) {
  if (l.kind === 'join' || l.kind === 'leave' || l.kind === 'death')
    return html`<div class=${`chat-event ${l.kind}`}><${Icon} name=${l.kind === 'join' ? 'enter' : l.kind === 'leave' ? 'leave' : 'skull'} size=${13} />
      <span>${l.kind === 'death' ? l.text || `${l.name} died` : `${l.name} ${l.kind === 'join' ? 'joined' : 'left'}`}</span><time>${time(l.time)}</time></div>`;
  if (l.kind === 'host')
    return html`<div class="msg mine"><div class="bubble"><div class="msg-head"><b>Host${l.to ? ` → ${l.to}` : ''}</b><time>${time(l.time)}</time></div>${l.text}</div></div>`;
  return html`<div class=${`msg ${l.kind}`}>
    <span class="avatar small" style=${`--h:${hue(l.name)}`}>${l.name?.[0]?.toUpperCase()}</span>
    <div class="bubble"><div class="msg-head">
      <b>${l.name}</b>
      ${l.kind === 'whisper' && html`<span class="whisper-tag"><${Icon} name="lock" size=${11} /> to ${l.to}</span>`}
      ${l.kind === 'command' && html`<span class="whisper-tag">command</span>`}
      <time>${time(l.time)}</time></div>
      ${l.kind === 'command' ? html`<code>/${l.text}</code>` : l.text}</div>
  </div>`;
}
