import { html, render, useState, useEffect, useRef, dec } from './words.js';
import { FriendPage } from './friend.js';
import { Night } from './night.js';

// The phone's own colours: Ember in dark mode, Latte in light.
const dark = matchMedia('(prefers-color-scheme: dark)');
const paint = () => { document.documentElement.dataset.theme = dark.matches ? 'ember' : 'latte'; };
paint();
dark.addEventListener?.('change', paint);

class SignedOut extends Error { }
class NoAnswer extends Error { }

async function api(method, path, body) {
  let r;
  try {
    r = await fetch('/api' + path, { method, headers: { 'X-HostPilot': '1', ...(body ? { 'Content-Type': 'application/json' } : {}) }, body: body && JSON.stringify(body) });
  } catch { throw new NoAnswer("Can't reach the PC. Is it on, with HostPilot running, and is this phone on the same network (Tailscale, for example)?"); }
  let data = null;
  try { data = await r.json(); } catch { /* no text to show */ }
  if (r.status === 401) throw new SignedOut(data?.error);
  if (!r.ok) throw new Error(data?.error || `That didn't work (${r.status}).`);
  return data;
}

const STATES = { running: 'Online', starting: 'Starting…', stopping: 'Stopping…', stopped: 'Off', crashed: 'Crashed', sleeping: 'Asleep until someone joins' };
const up = s => s.state === 'running';
const isOff = s => s.state === 'stopped' || s.state === 'crashed' || s.state === 'sleeping';
const hue = t => [...t].reduce((h, c) => (h * 31 + c.charCodeAt(0)) % 360, 7);
const plural = (n, one, many) => `${n} ${n === 1 ? one : many}`;

const ICONS = {
  back: 'M15 5l-7 7 7 7', status: 'M3 12h4l3-8 4 16 3-8h4', players: 'M9 11.5a3.5 3.5 0 1 0 0-7 3.5 3.5 0 0 0 0 7zM2.5 20a6.5 6.5 0 0 1 13 0M16 4.6a3.5 3.5 0 0 1 0 6.8M18 14.2a6.5 6.5 0 0 1 3.5 5.8',
  chat: 'M4 5h16v11H9l-5 4zM8 9.5h8M8 12.5h5', console: 'M5 7l5 5-5 5M12.5 17H19', play: 'M8 5v14l11-7z', send: 'M4 12L20 4l-5 16-3-6zM12 14l8-10',
};
const Icon = ({ name, size = 22 }) => html`<svg width=${size} height=${size} viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="1.8"
  stroke-linecap="round" stroke-linejoin="round" aria-hidden="true"><path d=${ICONS[name]} /></svg>`;
const Face = ({ name, big }) => html`<span class=${`p-face ${big ? 'big' : ''}`} style=${`--h:${hue(name)}`} aria-hidden="true">${[...name][0]?.toUpperCase()}</span>`;

function App() {
  const [state, setState] = useState(null);
  const [open, setOpen] = useState(null);
  const [out, setOut] = useState('');
  const [err, setErr] = useState('');
  const failed = e => { if (e instanceof SignedOut) setOut(e.message || "You're signed out. Ask for a new link."); else setErr(e.message); };
  const load = async () => { try { setState(await api('GET', '/state')); setErr(''); } catch (e) { failed(e); } };

  useEffect(() => {
    let t, gone = false;
    const start = async () => {
      const code = location.hash.slice(1);
      if (code) {
        let bad = null;
        try { await api('POST', '/in', { code }); }
        catch (e) {
          // The PC may only be waking up: the code is still good, so keep it and try again.
          if (e instanceof NoAnswer) { if (!gone) { failed(e); t = setTimeout(start, 4000); } return; }
          if (!(e instanceof SignedOut)) bad = e; // used before: maybe by this phone, so look on
        }
        history.replaceState(null, '', '/'); // the code is used up, and has no business in the history
        if (bad) return failed(bad);
      }
      await load();
      if (!gone) t = setInterval(() => document.hidden || load(), 4000);
    };
    start();
    const back = () => setOpen(null);
    addEventListener('popstate', back);
    return () => { gone = true; clearInterval(t); removeEventListener('popstate', back); };
  }, []);

  if (out) return html`<div class="p-door"><img src="icon.png" alt="" width="56" height="56" /><h1>HostPilot</h1><p role="alert">${out}</p></div>`;
  if (!state) return html`<div class="p-door"><img src="icon.png" alt="" width="56" height="56" /><h1>HostPilot</h1><p role=${err ? 'alert' : 'status'}>${err || 'Connecting…'}</p></div>`;
  if (state.me.role === 'friend') return html`<${FriendPage} state=${state} api=${api} lost=${err} failed=${failed} refresh=${load} />`;
  const s = state.servers.find(x => x.id === open);
  if (s) return html`<${Server} key=${s.id} s=${s} role=${state.me.role} lost=${err} onSignedOut=${failed} onBack=${() => history.back()} refresh=${load} />`;
  const on = state.servers.filter(up), playing = on.reduce((n, x) => n + x.players.length, 0);
  return html`<header class="p-home"><h1>${state.pc}</h1>
      <p>${on.length === 0 ? 'No server is on.' : on.length === 1 ? 'One server is on.' : `${on.length} servers are on.`}${on.length > 0 && html` ${playing ? `${plural(playing, 'player', 'players')} online.` : 'Nobody is playing.'}`}</p></header>
    ${err && html`<div class="p-note bad" role="alert">${err}</div>`}
    ${state.night && html`<${Night} night=${state.night} named mayAnswer=${state.me.role !== 'manager'} onAnswer=${async coming => { try { await api('POST', '/night', { coming }); await load(); } catch (e) { failed(e); } }} />`}
    ${state.servers.length === 0 && html`<p class="p-empty">No servers to show yet.</p>`}
    ${state.servers.map(x => html`<button key=${x.id} class="p-server" onClick=${() => { history.pushState(1, ''); setOpen(x.id); scrollTo(0, 0); }}>
      <${Face} name=${x.name} big /><span class="grow"><b translate="no">${x.name}</b><span class="sub">${x.kind}</span></span>
      <span class="p-side"><span class=${`p-state ${x.state}`}>${x.state === 'sleeping' ? 'Asleep' : STATES[x.state] || x.state}</span>
        ${up(x) && html`<span class="sub">${x.players.length} of ${x.maxPlayers}</span>`}
        ${x.asks.length > 0 && state.me.role !== 'watch' && html`<span class="p-ask">${x.asks.length === 1 ? 'Someone wants in' : `${x.asks.length} want in`}</span>`}</span></button>`)}
    <p class="p-who">Signed in as ${state.me.name}</p>`;
}

function Server({ s, role, lost, onSignedOut, onBack, refresh }) {
  const [more, setMore] = useState(null);
  const [tab, setTab] = useState('status');
  const [busy, setBusy] = useState('');
  const [err, setErr] = useState('');
  const [note, setNote] = useState('');
  const [question, setQuestion] = useState(null); // { title, yes, danger, run }
  const [seen, setSeen] = useState(null); // the newest chat line that has been on screen
  const chat = useRef();
  const log = useRef();
  const helper = role !== 'watch', manager = role === 'manager';
  const load = async () => { try { setMore(await api('GET', `/servers/${s.id}`)); } catch (e) { if (e instanceof SignedOut) onSignedOut(e); } };
  useEffect(() => { load(); const t = setInterval(() => document.hidden || load(), 4000); return () => clearInterval(t); }, [s.id]);
  const last = more?.chat.at(-1);
  const newest = more && (last ? `${last.time} ${last.name} ${last.text}` : '');
  useEffect(() => { if (chat.current) chat.current.scrollTop = 1e9; }, [tab, newest]);
  useEffect(() => { if (log.current) log.current.scrollTop = 1e9; }, [tab, more?.log?.at(-1)]);
  useEffect(() => { if (newest != null && (tab === 'chat' || seen === null)) setSeen(newest); }, [tab, newest]);
  useEffect(() => { if (!note) return; const t = setTimeout(() => setNote(''), 6000); return () => clearTimeout(t); }, [note]);

  const act = async (what, text, done) => {
    setBusy(what); setErr(''); setNote('');
    try { await api('POST', `/servers/${s.id}/${what}`, { text }); setNote(done || ''); await Promise.all([refresh(), load()]); return true; }
    catch (e) { if (e instanceof SignedOut) onSignedOut(e); else setErr(e.message); }
    finally { setBusy(''); }
  };
  const ask = (title, yes, danger, ...a) => setQuestion({ title, yes, danger, run: () => act(...a) });
  const online = s.players.length ? (s.players.length === 1 ? 'One player is online.' : `${s.players.length} players are online.`) : '';
  const off = isOff(s);
  const tabs = [['status', 'Status'], ['players', 'Players'], ...(s.minecraft ? [['chat', 'Chat']] : []), ...(manager && more?.log ? [['console', 'Console']] : [])];
  const at = tabs.some(([k]) => k === tab) ? tab : 'status';
  const mark = { players: helper && s.asks.length > 0, chat: seen !== null && newest !== seen };

  return html`<header class="p-top"><button class="p-back" aria-label="Back to all servers" onClick=${onBack}><${Icon} name="back" /></button>
      <h1 translate="no">${s.name}</h1><span class=${`p-state ${s.state}`}>${s.state === 'sleeping' ? 'Asleep' : STATES[s.state] || s.state}</span></header>
    ${(err || lost) && html`<div class="p-note bad" role="alert">${err || lost}</div>`}

    ${at === 'status' && html`<section class="card p-hero"><${Face} name=${s.name} big />
        <h2>${STATES[s.state] || s.state}</h2>
        <p>${s.error || (s.work ? `HostPilot is ${s.work}.` : up(s) ? (s.players.length ? online : 'Nobody is playing right now.') : s.state === 'sleeping' ? 'It wakes up when a friend joins.' : off ? 'Friends can join once it is on.' : 'One moment.')}</p>
        ${helper && html`<div class="p-acts">
          ${off ? html`<button class="btn primary wide" disabled=${!!busy} onClick=${() => act('start')}><${Icon} name="play" size=${20} /> ${busy === 'start' ? 'Starting…' : 'Start'}</button>`
            : html`<button class="btn" disabled=${!!busy || !up(s)} onClick=${() => ask(`Restart ${s.name}?`, 'Restart', false, 'restart')}>${busy === 'restart' ? 'Restarting…' : 'Restart'}</button>`}
          ${(!off || s.state === 'sleeping') && html`<button class="btn danger" disabled=${!!busy} onClick=${() => ask(`Stop ${s.name}?`, 'Stop', true, 'stop')}>${busy === 'stop' ? 'Stopping…' : 'Stop'}</button>`}
          ${s.canBackup && html`<button class="btn wide" disabled=${!!busy} onClick=${() => act('backup', null, 'Backing up on the PC now.')}>Back up now</button>`}</div>`}</section>
      ${up(s) && html`<dl class="p-stats"><div><dt>Players</dt><dd>${s.players.length} of ${s.maxPlayers}</dd></div><div><dt>Processor</dt><dd>${s.cpu}%</dd></div>
        <div><dt>Memory</dt><dd>${dec(s.ramMb / 1024, 1)} GB</dd></div></dl>`}`}

    ${(at === 'players' || at === 'status') && helper && s.asks.map(name => html`<div class="card p-knock" key=${`ask-${name}`} role="status"><${Face} name=${name} /><p><b translate="no">${name}</b> wants to join.</p>
      <div class="p-acts"><button class="btn primary" disabled=${!!busy} onClick=${() => act('let-in', name, `${name} can join now, on their next try.`)}>Let in</button>
        <button class="btn" disabled=${!!busy} onClick=${() => act('say-no', name)}>No</button></div></div>`)}

    ${at === 'players' && html`<section class="card">
      ${s.players.length === 0 ? html`<p class="p-empty">${up(s) ? 'Nobody is online.' : 'The server is off.'}</p>` : html`<ul class="p-list">${s.players.map(p => html`<li key=${p}><${Face} name=${p} /><b>${p}</b>
        ${helper && s.minecraft && html`<button class="btn" disabled=${!!busy} aria-label=${`Kick ${p}`} onClick=${() => ask(`Kick ${p}? They can join again.`, 'Kick', false, 'kick', p, `Kicked ${p}.`)}>Kick</button>`}
        ${manager && s.minecraft && html`<button class="btn danger" disabled=${!!busy} aria-label=${`Ban ${p}`} onClick=${() => ask(`Ban ${p}? They can't join again until you allow it on the PC.`, 'Ban', true, 'ban', p, `Banned ${p}.`)}>Ban</button>`}</li>`)}</ul>`}</section>
      ${helper && s.minecraft && up(s) && html`<section class="card"><h3>Let someone in</h3><p class="sub">Puts their name on the whitelist.</p>
        <${Line} label="Player name to put on the whitelist" hint="Minecraft name" button="Add" busy=${!!busy} onSend=${t => act('allow', t, `${t} is on the whitelist.`)} /></section>`}`}

    ${at === 'chat' && html`<section class="p-room"><ul class="p-chat" ref=${chat}>${(more?.chat || []).map((l, i) =>
        l.kind === 'chat' || l.kind === 'bot' || l.kind === 'discord' || l.kind === 'host' ? html`<li key=${i} class=${l.kind === 'host' ? 'mine' : ''}>${l.kind === 'host' ? html`<b>Host</b>` : html`<b translate="no">${l.name}</b>`}<span translate="no">${l.text}</span></li>`
          : html`<li key=${i} class="event">${l.kind === 'join' ? `${l.name} joined` : l.kind === 'leave' ? `${l.name} left` : `${l.name || ''} ${l.text}`}</li>`)}
        ${more?.chat.length === 0 && html`<li class="event">Nothing said yet.</li>`}</ul>
      ${helper && up(s) && html`<${Line} label="Message to everyone" hint="Say something" button="Send" busy=${!!busy} onSend=${t => act('say', t)} />`}</section>`}

    ${at === 'console' && html`<section class="p-room"><pre class="p-log" ref=${log}>${more.log.join('\n')}</pre>
      ${s.takesCommands && up(s) && html`<${Line} label="Command" hint="Command, like time set day" button="Run" busy=${!!busy} onSend=${t => act('command', t)} />`}</section>`}

    ${note && html`<div class="p-toast" role="status">${note}</div>`}
    <nav class="p-tabs" aria-label="This server">${tabs.map(([k, name]) => html`<button key=${k} class=${at === k ? 'on' : ''} aria-current=${at === k ? 'page' : undefined} onClick=${() => { setTab(k); scrollTo(0, 0); }}>
      <span class="p-ic"><${Icon} name=${k} />${mark[k] && at !== k && html`<i class="p-mark"></i>`}</span>${name}${mark[k] && at !== k && html`<span class="sr">, new</span>`}</button>`)}</nav>
    ${question && html`<${Sheet} q=${question} body=${question.yes === 'Stop' || question.yes === 'Restart' ? online : ''} onDone=${yes => { setQuestion(null); if (yes) question.run(); }} />`}`;
}

/** A question from the bottom of the screen, where a thumb can reach it. */
function Sheet({ q, body, onDone }) {
  const box = useRef();
  useEffect(() => {
    const back = document.activeElement;
    box.current?.focus();
    const key = e => { if (e.key === 'Escape') onDone(false); };
    document.addEventListener('keydown', key);
    return () => { document.removeEventListener('keydown', key); back?.focus?.(); };
  }, []);
  return html`<div class="p-shade" onClick=${e => e.target === e.currentTarget && onDone(false)}><div class="p-sheet" ref=${box} tabindex="-1" role="alertdialog" aria-modal="true" aria-label=${q.title}>
    <h2>${q.title}</h2>${body && html`<p>${body}</p>`}
    <button class=${`btn ${q.danger ? 'danger-solid' : 'primary'}`} onClick=${() => onDone(true)}>${q.yes}</button>
    <button class="btn" onClick=${() => onDone(false)}>Cancel</button></div></div>`;
}

function Line({ label, hint, button, busy, onSend }) {
  const [t, setT] = useState('');
  return html`<form onSubmit=${async e => { e.preventDefault(); if (t.trim() && await onSend(t.trim())) setT(''); }}>
    <input type="text" maxlength="200" autocapitalize="none" autocomplete="off" aria-label=${label} placeholder=${hint} value=${t} onInput=${e => setT(e.target.value)} />
    <button class="btn" disabled=${busy || !t.trim()}>${button}</button></form>`;
}

render(html`<${App} />`, document.getElementById('phone'));
