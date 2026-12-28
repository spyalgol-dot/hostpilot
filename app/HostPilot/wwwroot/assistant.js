import { html, useState, useEffect, useRef, locale } from './words.js';
import { api } from './api.js';
import { Icon } from './icons.js';
import { Backdrop, Switch, getTheme, setTheme } from './ui.js';
import { backupFrom, findPlace, newServerFrom } from './chaos.js';
import { atEnd } from './order.js';
import { Chaos } from './lib.js';

const STARTERS = [
  'Make me a hardcore server with dungeons for 6 friends',
  'Why won\'t my friends connect?',
  'How do I set up a custom server for another game?',
  'My server is lagging. What can I do?',
  'How do backups work here?',
];
// Things it can do for the server that's open; these work without an AI too.
const ACTIONS = ['Make a backup', 'Get ready for game night', 'Set the difficulty to hard', 'Where do I change the view distance?'];
/** What can be done without asking first, once that's switched on. */
const ALWAYS = { start: 'Start the server', backup: 'Make a backup', say: 'Say something in the game', weather: 'Change the weather', time: 'Change the time of day',
  give: 'Give items', teleport: 'Teleport players', theme: 'Change the theme' };

// The conversation survives closing the drawer until HostPilot's window is reloaded, answers that come in meanwhile too.
let kept = [], chat = 0;

/**
 * Chaos, the assistant: answers questions about hosting with the free AI on this PC. With "include this server" on, it
 * also sees the server's settings and recent console (and its crash report, when opened from a crash), and can offer to
 * do things on it. An offer is only a button: nothing happens until it's pressed, unless the host switched "always" on
 * for it. Places in the app it opens by itself: `places` gives the ones Ctrl+K knows.
 */
export function Assistant({ server, about, places, onBackup, onJob, onClose, onSetup, onNew }) {
  const [msgs, show] = useState(kept);
  const setMsgs = change => show(kept = typeof change === 'function' ? change(kept) : change);
  const [text, setText] = useState(about === 'crash' && server ? `${server.name} crashed. What went wrong, and how do I fix it?`
    : about === 'custom' ? 'How do I set up a custom server for ' : '');
  const [withServer, setWithServer] = useState(!!server);
  const [busy, setBusy] = useState(false);
  const [err, setErr] = useState(null);
  const [ready, setReady] = useState(null);
  const [past, setPast] = useState(false);
  const log = useRef(), stick = useRef(true); // follows the newest message until the reader scrolls up
  useEffect(() => { api('GET', '/setup').then(i => setReady(i.ai.assistantReady)).catch(() => setReady(false)); }, []);
  useEffect(() => { if (stick.current) log.current?.scrollTo(0, log.current.scrollHeight); }, [msgs, busy, err]);

  const send = async q => {
    const ask = (q ?? text).trim();
    if (!ask || busy) return;
    const mine = chat, next = [...msgs, { role: 'user', content: ask }];
    // "Where do I change the difficulty?" needs no AI and no yes: it only opens a page.
    const tell = (content, how = { glad: true }) => { setMsgs([...next, { role: 'assistant', content, fixed: true, ...how }]); setText(''); setErr(null); };
    if (server && backupFrom(ask, [])) {
      const hit = backupFrom(ask, await api('GET', `/servers/${server.id}/backups`).catch(() => []));
      if (hit.none) { tell("No backup like that, sadly. The Backups page has them all.", { oops: true }); return; }
      tell("Here are the backups. Press Restore on the one you want, and I'll ask once more."); onClose(); onBackup?.(hit.file);
      return;
    }
    // "Make me a hardcore server for 6": the plan is in the New server window, and making it is a button there.
    const fresh = onNew && newServerFrom(ask, /server|smp/i.test(ask) ? await api('GET', '/games').catch(() => []) : []);
    if (fresh) { tell("Ooh, a new one. Your words are in the New server window, and nothing is made until you press Create server."); onNew(fresh); return; }
    const place = findPlace(ask, places?.() ?? []);
    if (place) { tell("There you go, I opened it for you."); onClose(); place.run(); return; }
    stick.current = true; setMsgs(next); setText(''); setErr(null); setBusy(true);
    try {
      const r = await api('POST', '/assistant', { messages: next.map(({ role, content }) => ({ role, content })), server: withServer && server ? server.id : null, about: withServer ? about : null, theme: getTheme() });
      const at = withServer && server ? { server: server.id, on: server.name } : {};
      const offer = r.plan ? { ...at, steps: r.plan } : r.offer && { ...(r.offer.do === 'theme' ? {} : at), ...r.offer };
      if (mine === chat) setMsgs(m => [...m, { role: 'assistant', content: r.reply, fixed: r.fixed, offer }]);
      if (r.done) finish(next.length, r.done);
    } catch (e) { if (mine === chat) setErr(e.message); }
    finally { if (mine === chat) setBusy(false); }
  };
  // The offer keeps the server it was made for: picking another one in the sidebar can't move the button to it.
  const answer = (i, change) => setMsgs(m => m.map((x, n) => n === i ? { ...x, offer: { ...x.offer, ...change } } : x));
  const watch = (i, job) => onJob?.(job, null, null, j => answer(i, j.error ? { state: null, error: j.error } : { said: 'Finished.' }));
  const finish = (i, r) => {
    if (r.theme) setTheme(r.theme);
    if (r.job) watch(i, r.job);
    answer(i, { state: 'done', said: r.text, id: r.canUndo && !r.job ? r.id : null });
  };
  const run = async (i, o) => {
    answer(i, { state: 'busy', error: null });
    try {
      if (o.steps) { // one yes for all of it; the job stops at the first step that fails
        watch(i, await api('POST', '/assistant/plan', { server: o.server, steps: o.steps.map(s => ({ do: s.do, name: s.name, value: s.value })) }));
        answer(i, { state: 'done', said: 'Working on it. The bar at the bottom shows how far it is.' });
      } else finish(i, await api('POST', '/assistant/do', { server: o.server, do: o.do, name: o.name, value: o.value }));
    } catch (e) { answer(i, { state: null, error: e.message }); }
  };
  const undo = async (i, o) => {
    try {
      const r = await api('POST', '/assistant/undo', { id: o.id });
      if (r.theme) setTheme(r.theme);
      answer(i, { said: 'Undone.', id: null });
    } catch (e) { answer(i, { error: e.message, id: null }); }
  };
  const canDo = withServer && server;
  const off = ready === false && !canDo && !onNew; // it opens places and New server without the AI
  const needsSetup = ready === false || (err && /Setup page/.test(err));

  return html`<${Backdrop} cls="drawer-back" onClose=${onClose}>
    <aside class="drawer" role="dialog" aria-label="Chaos">
      <div class="drawer-head"><${Chaos} size=${28} mood=${busy ? 'think' : err ? 'oops' : 'calm'} /><b class="grow">Chaos</b>
        <button class="btn ghost small" aria-pressed=${past} onClick=${() => setPast(!past)}>${past ? 'Back to the chat' : 'What I did'}</button>
        ${msgs.length > 0 && !past && html`<button class="btn ghost small" onClick=${() => { chat++; setMsgs([]); setErr(null); setBusy(false); }}>New chat</button>`}
        <button class="icon-btn" aria-label="Close" onClick=${onClose}><${Icon} name="x" /></button></div>
      ${past ? html`<${Past} />` : html`<div class="drawer-log" ref=${log} onScroll=${e => { stick.current = atEnd(e.target); }}>
        ${!msgs.length && canDo && html`<div class="drawer-intro"><p class="sub">I'm Chaos. I can do things on ${server.name}, and I only cause trouble after you say yes.</p>
          <div class="chips">${ACTIONS.filter(a => server.game === 'minecraft' || !/difficulty/.test(a)).map(s => html`<button class="chip" key=${s} onClick=${() => send(s)}>${s}</button>`)}</div></div>`}
        ${needsSetup && html`<div class="card setup-nudge"><h3><${Icon} name="sparkle" /> ${canDo ? 'Set up the free AI for questions' : 'Set up the free AI first'}</h3>
          <p class="sub">${canDo && `Without it I can still do things on ${server.name}: say it plainly, like “make a backup”. `}I run on your own PC with Ollama, which is free. It takes one click and a couple of downloads.</p>
          <button class="btn primary" onClick=${onSetup}><${Icon} name="toolbox" /> Open Setup</button></div>`}
        ${!msgs.length && !needsSetup && html`<div class="drawer-intro">
          <p class="sub">Ask me anything about hosting: a server for any game, friends who can't get in, mods, lag, crashes. I run on this PC, so nothing leaves it.</p>
          <div class="chips">${STARTERS.map(s => html`<button class="chip" onClick=${() => send(s)}>${s}</button>`)}</div></div>`}
        ${msgs.map((m, i) => html`<div class=${`turn ${m.role}`}>${m.role === 'assistant' && html`<${Chaos} size=${26} mood=${moodOf(m)} />`}${m.content && m.fixed ? html`<div class="ask-bubble">${m.content}</div>` : m.content && html`<div class="ask-bubble" translate="no">${m.content}</div>`}</div>
          ${m.offer && html`<${OfferCard} o=${m.offer} onYes=${() => run(i, m.offer)} onNo=${() => answer(i, { state: 'no' })} onUndo=${() => undo(i, m.offer)} />`}`)}
        ${busy && html`<div class="turn assistant"><${Chaos} size=${26} mood="think" /><div class="ask-bubble"><span class="spin"></span> Thinking…</div></div>`}
        ${err && !needsSetup && html`<div class="err">${err}</div>`}
      </div>`}
      <div class="drawer-foot">
        ${server && html`<label class="check"><input type="checkbox" checked=${withServer} onChange=${e => setWithServer(e.target.checked)} />
          <span>Include ${server.name}'s settings and console</span></label>`}
        <div class="row tight">
          <textarea rows="2" class="grow" placeholder=${canDo ? 'Ask, or tell me what to do…' : 'Ask Chaos…'} value=${text} disabled=${off}
            onInput=${e => setText(e.target.value)} onKeyDown=${e => { if (e.key === 'Enter' && !e.shiftKey) { e.preventDefault(); send(); } }}></textarea>
          <button class="btn primary" aria-label="Send" disabled=${!text.trim() || busy || off} onClick=${() => send()}><${Icon} name="send" /></button>
        </div>
        <small class="sub">Chaos can be wrong. Check anything important, like port numbers, in the game's own guide.</small>
      </div>
    </aside>
  <//>`;
}

const moodOf = m => m.oops || m.offer?.error ? 'oops' : m.offer?.state === 'done' || m.glad ? 'glad' : 'calm';

/** What the assistant would do, on which server, with the yes and the no. */
function OfferCard({ o, onYes, onNo, onUndo }) {
  const steps = o.steps, open = o.state !== 'done' && o.state !== 'no';
  return html`<div class=${`offer ${o.state || ''}`}>
    ${steps ? html`<b>Do ${steps.length} things, one after the other</b>` : html`<b>${o.title}</b>`}
    ${o.on && !o.title?.includes(o.on) && html`<small>On ${o.on}</small>`}
    ${steps && html`<ol>${steps.map(s => html`<li>${s.title}${s.command && html`<code translate="no">${s.command}</code>`}<small>${s.detail}</small></li>`)}</ol>`}
    ${o.command && html`<code translate="no">${o.command}</code>`}
    ${open && !steps && html`<p class="sub">${o.detail}</p>`}
    ${open && steps && html`<p class="sub">If one step fails, the ones after it are left out.</p>`}
    ${o.error && html`<div class="err">${o.error}</div>`}
    ${o.state === 'done' ? html`<div class="ok"><${Icon} name="check" size=${14} /> ${o.said}</div>${o.id && html`<div class="row tight"><button class="btn ghost small" onClick=${onUndo}>Undo</button></div>`}`
      : o.state === 'no' ? html`<small>Nothing was changed.</small>`
      : html`<div class="row tight"><button class="btn primary small" disabled=${o.state === 'busy'} onClick=${onYes}>${o.state === 'busy' ? html`<span class="spin"></span> Working…` : steps ? html`Do all ${steps.length}` : o.button}</button>
        <button class="btn ghost small" disabled=${o.state === 'busy'} onClick=${onNo}>Not now</button></div>`}
  </div>`;
}

/** Everything it did, with a way back where there is one, and what it may do without asking. */
function Past() {
  const [now, setNow] = useState(null);
  const [err, setErr] = useState(null);
  const load = () => api('GET', '/assistant/done').then(setNow).catch(e => setErr(e.message));
  useEffect(() => { load(); }, []);
  const change = async (method, url, body) => {
    setErr(null);
    try {
      const r = await api(method, url, body);
      if (r.theme) setTheme(r.theme);
      if (r.done) setNow(r); else await load();
    } catch (e) { setErr(e.message); }
  };
  return html`<div class="drawer-log">
    ${err && html`<div class="err">${err}</div>`}
    ${now && html`<div>${now.done.length === 0 && html`<p class="sub">Nothing yet. I've been good. What I do for you shows up here.</p>`}
      ${now.done.map(d => html`<div class="did" key=${d.id}><div class="grow"><b>${d.text}</b><small>${new Date(d.at).toLocaleString(locale, { dateStyle: 'short', timeStyle: 'short' })}${d.on && html` · <span translate="no">${d.on}</span>`}</small></div>
        ${d.undone ? html`<small>Undone</small>` : d.canUndo && html`<button class="btn small" onClick=${() => change('POST', '/assistant/undo', { id: d.id })}>Undo</button>`}</div>`)}
      ${now.done.length > 0 && html`<button class="btn ghost small" onClick=${() => change('DELETE', '/assistant/done')}>Clear this list</button>`}</div>
    <div><h3>Do these without asking</h3>
      <p class="sub">Only when you say it plainly yourself. What the AI works out, and commands, always wait for your yes.</p>
      ${now.harmless.map(k => html`<${Switch} key=${k} checked=${now.always.includes(k)} onChange=${on => change('PUT', '/assistant/always', { do: k, on })} label=${ALWAYS[k]} />`)}</div>`}
  </div>`;
}
