import { html, useState, useEffect, useRef } from './vendor/preact-htm.js';
import { api } from './api.js';
import { Icon } from './icons.js';
import { Backdrop } from './ui.js';

const STARTERS = [
  'Why won\'t my friends connect?',
  'How do I set up a custom server for another game?',
  'My server is lagging. What can I do?',
  'How do backups work here?',
];

// The conversation survives closing the drawer until HostPilot's window is reloaded.
let kept = [];

/**
 * The assistant: answers questions about hosting with the free AI on this PC. With "include this server" on, it
 * also sees the server's settings and recent console (and its crash report, when opened from a crash).
 */
export function Assistant({ server, about, onClose, onSetup }) {
  const [msgs, setMsgs] = useState(kept);
  const [text, setText] = useState(about === 'crash' && server ? `${server.name} crashed. What went wrong, and how do I fix it?`
    : about === 'custom' ? 'How do I set up a custom server for ' : '');
  const [withServer, setWithServer] = useState(!!server);
  const [busy, setBusy] = useState(false);
  const [err, setErr] = useState(null);
  const [ready, setReady] = useState(null);
  const log = useRef();
  useEffect(() => { api('GET', '/setup').then(i => setReady(i.ai.assistantReady)).catch(() => setReady(false)); }, []);
  useEffect(() => { kept = msgs; log.current?.scrollTo(0, log.current.scrollHeight); }, [msgs, busy]);

  const send = async q => {
    const ask = (q ?? text).trim();
    if (!ask || busy) return;
    const next = [...msgs, { role: 'user', content: ask }];
    setMsgs(next); setText(''); setErr(null); setBusy(true);
    try {
      const r = await api('POST', '/assistant', { messages: next, server: withServer && server ? server.id : null, about: withServer ? about : null });
      setMsgs(m => [...m, { role: 'assistant', content: r.reply }]);
    } catch (e) { setErr(e.message); }
    finally { setBusy(false); }
  };
  const needsSetup = ready === false || (err && /Setup page/.test(err));

  return html`<${Backdrop} cls="drawer-back" onClose=${onClose}>
    <aside class="drawer" role="dialog" aria-label="Assistant">
      <div class="drawer-head"><${Icon} name="sparkle" size=${18} /><b class="grow">Assistant</b>
        ${msgs.length > 0 && html`<button class="btn ghost small" onClick=${() => { setMsgs([]); setErr(null); }}>New chat</button>`}
        <button class="icon-btn" aria-label="Close" onClick=${onClose}><${Icon} name="x" /></button></div>
      <div class="drawer-log" ref=${log}>
        ${needsSetup && html`<div class="card setup-nudge"><h3><${Icon} name="sparkle" /> Set up the free AI first</h3>
          <p class="sub">The assistant runs on your own PC with Ollama, which is free. It takes one click and a couple of downloads.</p>
          <button class="btn primary" onClick=${onSetup}><${Icon} name="toolbox" /> Open Setup</button></div>`}
        ${!msgs.length && !needsSetup && html`<div class="drawer-intro">
          <p class="sub">Ask me anything about hosting: setting up a server for any game, getting friends connected, mods, lag, crashes. I run on this PC, so nothing leaves it.</p>
          <div class="chips">${STARTERS.map(s => html`<button class="chip" onClick=${() => send(s)}>${s}</button>`)}</div></div>`}
        ${msgs.map(m => html`<div class=${`ask ${m.role}`}><div class="ask-bubble">${m.content}</div></div>`)}
        ${busy && html`<div class="ask assistant"><div class="ask-bubble"><span class="spin"></span> Thinking…</div></div>`}
        ${err && !needsSetup && html`<div class="err">${err}</div>`}
      </div>
      <div class="drawer-foot">
        ${server && html`<label class="check"><input type="checkbox" checked=${withServer} onChange=${e => setWithServer(e.target.checked)} />
          <span>Include ${server.name}'s settings and console</span></label>`}
        <div class="row tight">
          <textarea rows="2" class="grow" placeholder="Ask the assistant…" value=${text} disabled=${ready === false}
            onInput=${e => setText(e.target.value)} onKeyDown=${e => { if (e.key === 'Enter' && !e.shiftKey) { e.preventDefault(); send(); } }}></textarea>
          <button class="btn primary" aria-label="Send" disabled=${!text.trim() || busy || ready === false} onClick=${() => send()}><${Icon} name="send" /></button>
        </div>
        <small class="sub">AI answers can be wrong. Check anything important, like port numbers, in the game's own guide.</small>
      </div>
    </aside>
  <//>`;
}
