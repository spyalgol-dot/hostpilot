import { html, render, useState, useEffect, useRef } from './vendor/preact-htm.js';

// The phone's own colours: Ember in dark mode, Latte in light.
const dark = matchMedia('(prefers-color-scheme: dark)');
const paint = () => { document.documentElement.dataset.theme = dark.matches ? 'ember' : 'latte'; };
paint();
dark.addEventListener?.('change', paint);

class SignedOut extends Error { }

async function api(method, path, body) {
  let r;
  try {
    r = await fetch('/api' + path, { method, headers: { 'X-HostPilot': '1', ...(body ? { 'Content-Type': 'application/json' } : {}) }, body: body && JSON.stringify(body) });
  } catch { throw new Error("Can't reach the PC. Is it on, with HostPilot running, and is this phone on the same network (Tailscale, for example)?"); }
  let data = null;
  try { data = await r.json(); } catch { /* no text to show */ }
  if (r.status === 401) throw new SignedOut(data?.error);
  if (!r.ok) throw new Error(data?.error || `That didn't work (${r.status}).`);
  return data;
}

const STATES = { running: 'Online', starting: 'Starting…', stopping: 'Stopping…', stopped: 'Off', crashed: 'Crashed', sleeping: 'Asleep until someone joins' };
const up = s => s.state === 'running';

function App() {
  const [state, setState] = useState(null);
  const [open, setOpen] = useState(null);
  const [out, setOut] = useState('');
  const [err, setErr] = useState('');
  const failed = e => { if (e instanceof SignedOut) setOut(e.message || "You're signed out. Ask for a new link."); else setErr(e.message); };
  const load = async () => { try { setState(await api('GET', '/state')); setErr(''); } catch (e) { failed(e); } };

  useEffect(() => {
    let t;
    (async () => {
      const code = location.hash.slice(1);
      if (code) {
        history.replaceState(null, '', '/'); // the code is used up, and has no business in the history
        try { await api('POST', '/in', { code }); }
        catch (e) { if (!(e instanceof SignedOut)) return failed(e); /* used before: maybe by this phone, so look on */ }
      }
      await load();
      t = setInterval(() => document.hidden || load(), 4000);
    })();
    const back = () => setOpen(null);
    addEventListener('popstate', back);
    return () => { clearInterval(t); removeEventListener('popstate', back); };
  }, []);

  if (out) return html`<header><h1>HostPilot</h1></header><div class="p-note" role="alert">${out}</div>`;
  if (!state) return html`<header><h1>HostPilot</h1></header><p class=${err ? 'p-note bad' : 'sub'} role=${err ? 'alert' : 'status'}>${err || 'Connecting…'}</p>`;
  const s = state.servers.find(x => x.id === open);
  if (s) return html`<${Server} key=${s.id} s=${s} role=${state.me.role} lost=${err} onSignedOut=${failed} onBack=${() => history.back()} refresh=${load} />`;
  return html`<header><h1>${state.pc}</h1><span class="sub">${state.me.name}</span></header>
    ${err && html`<div class="p-note bad" role="alert">${err}</div>`}
    ${state.servers.length === 0 && html`<p class="sub">No servers to show yet.</p>`}
    ${state.servers.map(x => html`<button key=${x.id} class="p-server" onClick=${() => { history.pushState(1, ''); setOpen(x.id); }}>
      <span class=${`dot ${x.state}`}></span><span class="grow"><b>${x.name}</b><br /><span class="sub">${x.kind} · ${STATES[x.state] || x.state}</span></span>
      ${up(x) && html`<span>${x.players.length}/${x.maxPlayers}</span>`}</button>`)}`;
}

function Server({ s, role, lost, onSignedOut, onBack, refresh }) {
  const [more, setMore] = useState(null);
  const [busy, setBusy] = useState('');
  const [err, setErr] = useState('');
  const [note, setNote] = useState('');
  const chat = useRef();
  const log = useRef();
  const helper = role !== 'watch', manager = role === 'manager';
  const load = async () => { try { setMore(await api('GET', `/servers/${s.id}`)); } catch (e) { if (e instanceof SignedOut) onSignedOut(e); } };
  useEffect(() => { load(); const t = setInterval(() => document.hidden || load(), 4000); return () => clearInterval(t); }, [s.id]);
  useEffect(() => { if (chat.current) chat.current.scrollTop = 1e9; }, [more?.chat.length]);
  useEffect(() => { if (log.current) log.current.scrollTop = 1e9; }, [more?.log?.at(-1)]);

  const act = async (what, text, done) => {
    setBusy(what); setErr(''); setNote('');
    try { await api('POST', `/servers/${s.id}/${what}`, { text }); setNote(done || ''); await Promise.all([refresh(), load()]); return true; }
    catch (e) { if (e instanceof SignedOut) onSignedOut(e); else setErr(e.message); }
    finally { setBusy(''); }
  };
  const ask = (question, ...a) => confirm(question) && act(...a);
  const online = s.players.length ? ` ${s.players.length === 1 ? '1 player is' : `${s.players.length} players are`} online.` : '';
  const off = s.state === 'stopped' || s.state === 'crashed' || s.state === 'sleeping';

  return html`<header><button class="btn ghost" aria-label="Back to all servers" onClick=${onBack}>←</button><h1>${s.name}</h1></header>
    ${(err || lost) && html`<div class="p-note bad" role="alert">${err || lost}</div>`}
    ${note && html`<div class="p-note" role="status">${note}</div>`}
    <div class="card"><div class="row"><span class=${`dot ${s.state}`}></span><b class="grow">${STATES[s.state] || s.state}</b>
        ${up(s) && html`<span class="sub">${s.cpu}% CPU · ${(s.ramMb / 1024).toFixed(1)} GB</span>`}</div>
      ${s.error && html`<p class="sub">${s.error}</p>`}${s.work && html`<p class="sub">HostPilot is ${s.work}.</p>`}
      ${helper && html`<div class="p-acts" style="margin-top:14px">
        ${off ? html`<button class="btn primary" disabled=${!!busy} onClick=${() => act('start')}>${busy === 'start' ? 'Starting…' : 'Start'}</button>`
          : html`<button class="btn" disabled=${!!busy || !up(s)} onClick=${() => ask(`Restart ${s.name}?${online}`, 'restart')}>${busy === 'restart' ? 'Restarting…' : 'Restart'}</button>`}
        ${(!off || s.state === 'sleeping') && html`<button class="btn danger" disabled=${!!busy} onClick=${() => ask(`Stop ${s.name}?${online}`, 'stop')}>${busy === 'stop' ? 'Stopping…' : 'Stop'}</button>`}
        ${s.canBackup && html`<button class="btn" disabled=${!!busy} onClick=${() => act('backup', null, 'Backing up on the PC now.')}>Back up</button>`}</div>`}</div>
    ${helper && s.asks.map(name => html`<div class="card" key=${`ask-${name}`} role="status"><b>${name}</b> wants to join.
      <div class="p-acts" style="margin-top:10px"><button class="btn primary" disabled=${!!busy} onClick=${() => act('let-in', name, `${name} can join now, on their next try.`)}>Let in</button>
        <button class="btn" disabled=${!!busy} onClick=${() => act('say-no', name)}>No</button></div></div>`)}
    <div class="card"><h3>Players ${up(s) ? `${s.players.length}/${s.maxPlayers}` : ''}</h3>
      ${s.players.length === 0 && html`<p class="sub" style="margin:0">Nobody is online.</p>`}
      <ul class="p-list">${s.players.map(p => html`<li class="player" key=${p}><span>${p}</span>
        ${helper && s.minecraft && html`<button class="btn" disabled=${!!busy} onClick=${() => ask(`Kick ${p}? They can join again.`, 'kick', p, `Kicked ${p}.`)}>Kick</button>`}
        ${manager && s.minecraft && html`<button class="btn danger" disabled=${!!busy} onClick=${() => ask(`Ban ${p}?`, 'ban', p, `Banned ${p}.`)}>Ban</button>`}</li>`)}</ul>
      ${helper && s.minecraft && up(s) && html`<${Line} label="Player name to put on the whitelist" hint="Name to whitelist" button="Add" busy=${!!busy} onSend=${t => act('allow', t, `${t} is on the whitelist.`)} />`}</div>
    ${s.minecraft && html`<div class="card"><h3>Chat</h3><ul class="p-list p-chat" ref=${chat}>${(more?.chat || []).map(l => html`<li>${
        l.kind === 'chat' || l.kind === 'bot' || l.kind === 'discord' ? html`<b>${l.name}</b> ${l.text}` : l.kind === 'host' ? html`<b>Host</b> ${l.text}`
          : html`<span class="sub">${l.kind === 'join' ? `${l.name} joined` : l.kind === 'leave' ? `${l.name} left` : `${l.name || ''} ${l.text}`}</span>`}</li>`)}</ul>
      ${more?.chat.length === 0 && html`<p class="sub" style="margin:0">Nothing said yet.</p>`}
      ${helper && up(s) && html`<${Line} label="Message to everyone" hint="Say something" button="Send" busy=${!!busy} onSend=${t => act('say', t)} />`}</div>`}
    ${manager && more?.log && html`<div class="card"><h3>Console</h3><pre class="p-log" ref=${log}>${more.log.join('\n')}</pre>
      ${s.takesCommands && up(s) && html`<${Line} label="Command" hint="Command, like time set day" button="Run" busy=${!!busy} onSend=${t => act('command', t)} />`}</div>`}`;
}

function Line({ label, hint, button, busy, onSend }) {
  const [t, setT] = useState('');
  return html`<form onSubmit=${async e => { e.preventDefault(); if (t.trim() && await onSend(t.trim())) setT(''); }}>
    <input type="text" maxlength="200" autocapitalize="none" autocomplete="off" aria-label=${label} placeholder=${hint} value=${t} onInput=${e => setT(e.target.value)} />
    <button class="btn" disabled=${busy || !t.trim()}>${button}</button></form>`;
}

render(html`<${App} />`, document.getElementById('phone'));
