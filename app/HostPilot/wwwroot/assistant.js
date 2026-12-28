import { html, useState, useEffect, useRef } from './words.js';
import { api } from './api.js';
import { Icon } from './icons.js';
import { Backdrop } from './ui.js';
import { atEnd } from './order.js';

const STARTERS = [
  'Why won\'t my friends connect?',
  'How do I set up a custom server for another game?',
  'My server is lagging. What can I do?',
  'How do backups work here?',
];
// Things it can do for the server that's open; these work without an AI too.
const ACTIONS = ['Make a backup', 'Restart the server', 'Set the difficulty to hard', 'Back up every 6 hours'];

// The conversation survives closing the drawer until HostPilot's window is reloaded, answers that come in meanwhile too.
let kept = [], chat = 0;

/**
 * The assistant: answers questions about hosting with the free AI on this PC. With "include this server" on, it
 * also sees the server's settings and recent console (and its crash report, when opened from a crash), and can offer to
 * do things on it. An offer is only a button: nothing happens until it's pressed.
 */
export function Assistant({ server, about, onJob, onClose, onSetup }) {
  const [msgs, show] = useState(kept);
  const setMsgs = change => show(kept = typeof change === 'function' ? change(kept) : change);
  const [text, setText] = useState(about === 'crash' && server ? `${server.name} crashed. What went wrong, and how do I fix it?`
    : about === 'custom' ? 'How do I set up a custom server for ' : '');
  const [withServer, setWithServer] = useState(!!server);
  const [busy, setBusy] = useState(false);
  const [err, setErr] = useState(null);
  const [ready, setReady] = useState(null);
  const log = useRef(), stick = useRef(true); // follows the newest message until the reader scrolls up
  useEffect(() => { api('GET', '/setup').then(i => setReady(i.ai.assistantReady)).catch(() => setReady(false)); }, []);
  useEffect(() => { if (stick.current) log.current?.scrollTo(0, log.current.scrollHeight); }, [msgs, busy, err]);

  const send = async q => {
    const ask = (q ?? text).trim();
    if (!ask || busy) return;
    const mine = chat, next = [...msgs, { role: 'user', content: ask }];
    stick.current = true; setMsgs(next); setText(''); setErr(null); setBusy(true);
    try {
      const r = await api('POST', '/assistant', { messages: next.map(({ role, content }) => ({ role, content })), server: withServer && server ? server.id : null, about: withServer ? about : null });
      if (mine === chat) setMsgs(m => [...m, { role: 'assistant', content: r.reply, offer: r.offer && { ...r.offer, server: server.id, on: server.name } }]);
    } catch (e) { if (mine === chat) setErr(e.message); }
    finally { if (mine === chat) setBusy(false); }
  };
  // The offer keeps the server it was made for: picking another one in the sidebar can't move the button to it.
  const answer = (i, change) => setMsgs(m => m.map((x, n) => n === i ? { ...x, offer: { ...x.offer, ...change } } : x));
  const run = async (i, o) => {
    answer(i, { state: 'busy', error: null });
    try {
      const r = await api('POST', '/assistant/do', { server: o.server, do: o.do, name: o.name, value: o.value });
      if (r.job) onJob?.(r.job, null, null, j => answer(i, j.error ? { state: null, error: j.error } : { said: 'Finished.' }));
      answer(i, { state: 'done', said: r.text });
    } catch (e) { answer(i, { state: null, error: e.message }); }
  };
  const canDo = withServer && server;
  const off = ready === false && !canDo;
  const needsSetup = ready === false || (err && /Setup page/.test(err));

  return html`<${Backdrop} cls="drawer-back" onClose=${onClose}>
    <aside class="drawer" role="dialog" aria-label="Assistant">
      <div class="drawer-head"><${Icon} name="sparkle" size=${18} /><b class="grow">Assistant</b>
        ${msgs.length > 0 && html`<button class="btn ghost small" onClick=${() => { chat++; setMsgs([]); setErr(null); setBusy(false); }}>New chat</button>`}
        <button class="icon-btn" aria-label="Close" onClick=${onClose}><${Icon} name="x" /></button></div>
      <div class="drawer-log" ref=${log} onScroll=${e => { stick.current = atEnd(e.target); }}>
        ${!msgs.length && canDo && html`<div class="drawer-intro"><p class="sub">I can do things on ${server.name}. You always confirm first.</p>
          <div class="chips">${ACTIONS.filter(a => server.game === 'minecraft' || !/difficulty/.test(a)).map(s => html`<button class="chip" key=${s} onClick=${() => send(s)}>${s}</button>`)}</div></div>`}
        ${needsSetup && html`<div class="card setup-nudge"><h3><${Icon} name="sparkle" /> ${canDo ? 'Set up the free AI for questions' : 'Set up the free AI first'}</h3>
          <p class="sub">${canDo && `Without it I can still do things on ${server.name}: say it plainly, like “make a backup”. `}The assistant runs on your own PC with Ollama, which is free. It takes one click and a couple of downloads.</p>
          <button class="btn primary" onClick=${onSetup}><${Icon} name="toolbox" /> Open Setup</button></div>`}
        ${!msgs.length && !needsSetup && html`<div class="drawer-intro">
          <p class="sub">Ask me anything about hosting: setting up a server for any game, getting friends connected, mods, lag, crashes. I run on this PC, so nothing leaves it.</p>
          <div class="chips">${STARTERS.map(s => html`<button class="chip" onClick=${() => send(s)}>${s}</button>`)}</div></div>`}
        ${msgs.map((m, i) => html`<div class=${`turn ${m.role}`}><div class="ask-bubble" translate="no">${m.content}</div></div>
          ${m.offer && html`<${OfferCard} o=${m.offer} onYes=${() => run(i, m.offer)} onNo=${() => answer(i, { state: 'no' })} />`}`)}
        ${busy && html`<div class="turn assistant"><div class="ask-bubble"><span class="spin"></span> Thinking…</div></div>`}
        ${err && !needsSetup && html`<div class="err">${err}</div>`}
      </div>
      <div class="drawer-foot">
        ${server && html`<label class="check"><input type="checkbox" checked=${withServer} onChange=${e => setWithServer(e.target.checked)} />
          <span>Include ${server.name}'s settings and console</span></label>`}
        <div class="row tight">
          <textarea rows="2" class="grow" placeholder=${canDo ? 'Ask, or tell me what to do…' : 'Ask the assistant…'} value=${text} disabled=${off}
            onInput=${e => setText(e.target.value)} onKeyDown=${e => { if (e.key === 'Enter' && !e.shiftKey) { e.preventDefault(); send(); } }}></textarea>
          <button class="btn primary" aria-label="Send" disabled=${!text.trim() || busy || off} onClick=${() => send()}><${Icon} name="send" /></button>
        </div>
        <small class="sub">AI answers can be wrong. Check anything important, like port numbers, in the game's own guide.</small>
      </div>
    </aside>
  <//>`;
}

/** What the assistant would do, on which server, with the yes and the no. */
function OfferCard({ o, onYes, onNo }) {
  return html`<div class=${`offer ${o.state || ''}`}>
    <b>${o.title}</b>
    ${!o.title.includes(o.on) && html`<small>On ${o.on}</small>`}
    ${o.state !== 'done' && o.state !== 'no' && html`<p class="sub">${o.detail}</p>`}
    ${o.error && html`<div class="err">${o.error}</div>`}
    ${o.state === 'done' ? html`<div class="ok"><${Icon} name="check" size=${14} /> ${o.said}</div>`
      : o.state === 'no' ? html`<small>Nothing was changed.</small>`
      : html`<div class="row tight"><button class="btn primary small" disabled=${o.state === 'busy'} onClick=${onYes}>${o.state === 'busy' ? html`<span class="spin"></span> Working…` : o.button}</button>
        <button class="btn ghost small" disabled=${o.state === 'busy'} onClick=${onNo}>Not now</button></div>`}
  </div>`;
}
