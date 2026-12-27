import { html, useState, useEffect } from './words.js';
import { api } from './api.js';
import { Icon } from './icons.js';
import { every } from './live.js';
import { ask } from './ui.js';
import { Loading } from './lib.js';

const STATE = { running: 'Online', starting: 'Starting', stopping: 'Stopping', stopped: 'Offline', crashed: 'Crashed', sleeping: 'Sleeping' };

/** On a server that's behind a lobby: friends use the lobby's address, so there's nothing to set up here. */
export function PartOfLobby({ server }) {
  return html`<section class="card">
    <h3><${Icon} name="link" /> How friends join</h3>
    <p class="sub">This server is part of <b translate="no">${server.lobby.name}</b>. Friends join the lobby's address and change servers in the game with <code>/server</code>. The lobby checks their accounts.</p>
    <p class="sub">To give it its own address again, take it out of the lobby on ${server.lobby.name}'s Overview.</p>
  </section>`;
}

/** The servers behind this address: which ones, in what order, and all of them on or off together. */
export function LobbyCard({ server, onJob, onPlayers }) {
  const [l, setL] = useState(null);
  const [draft, setDraft] = useState(null);
  const [err, setErr] = useState('');
  const load = () => api('GET', `/servers/${server.id}/lobby`).then(r => { setL(r); onPlayers?.(r.servers.reduce((n, s) => n + s.players, 0)); }).catch(e => { if (!l) setErr(e.message); });
  useEffect(() => { load(); return every(5000, load); }, [server.id, server.state]);
  if (!l) return html`<section class="card"><h3><${Icon} name="world" /> Servers in this lobby</h3><${Loading} err=${err} /></section>`;
  const all = [...l.servers, ...l.others];
  const now = l.servers.map(s => s.id);
  const ids = (draft || now).filter(id => all.some(s => s.id === id));
  const members = ids.map(id => all.find(s => s.id === id));
  const rest = all.filter(s => !ids.includes(s.id));
  const dirty = ids.join() !== now.join();
  const move = (i, by) => { const d = [...ids]; [d[i], d[i + by]] = [d[i + by], d[i]]; setDraft(d); };
  const job = async (method, path, body) => {
    setErr('');
    try { onJob(await api(method, `/servers/${server.id}/lobby${path}`, body), () => { setDraft(null); load(); }); } catch (e) { setErr(e.message); }
  };
  const running = l.servers.filter(s => s.state === 'running' || s.state === 'starting').length;
  return html`<section class="card">
    <div class="row card-head"><h3 class="grow"><${Icon} name="world" /> Servers in this lobby</h3>
      ${l.servers.length > 0 && !dirty && html`
        <button class="btn small" disabled=${running === l.servers.length && server.state === 'running'} onClick=${() => job('POST', '/start')}>Start all</button>
        <button class="btn ghost small" disabled=${!running && server.state !== 'running'} onClick=${async () => await ask({ title: 'Stop the lobby and every server in it?', body: 'Everyone playing is disconnected.', yes: 'Stop all' }) && job('POST', '/stop')}>Stop all</button>`}</div>
    <p class="sub">${members.length ? 'Friends join this one address and land on the first server that is on. In the game they type the command next to a server to go there.' : 'Pick the servers that friends reach through this one address.'}</p>
    ${l.stale && html`<div class="warn-note">The lobby is still running with the old list. <button class="btn small" onClick=${() => api('POST', `/servers/${server.id}/restart`).catch(e => setErr(e.message))}>Restart the lobby</button></div>`}
    ${l.mixed && html`<p class="warn-note">${l.mixed}</p>`}
    ${members.map((s, i) => html`<div class="list-item" key=${s.id}>
      <b class="lobby-n">${i + 1}</b>
      <div class="grow"><b translate="no">${s.name}</b><div class="sub">${s.command ? html`<code>/server ${s.command}</code> · ${s.type} ${s.mc} · ${STATE[s.state] || s.state}${s.players ? ` · ${s.players} online` : ''}` : 'Added when you save'}</div></div>
      <button class="icon-btn up" aria-label=${`Move ${s.name} up`} title="Move up" disabled=${i === 0} onClick=${() => move(i, -1)}><${Icon} name="chevron" size=${14} /></button>
      <button class="icon-btn" aria-label=${`Move ${s.name} down`} title="Move down" disabled=${i === members.length - 1} onClick=${() => move(i, 1)}><${Icon} name="chevron" size=${14} /></button>
      <button class="icon-btn" aria-label=${`Take ${s.name} out`} title="Take out" onClick=${() => setDraft(ids.filter(x => x !== s.id))}><${Icon} name="x" size=${14} /></button>
    </div>`)}
    ${rest.length > 0 && html`<h4 class="sub-head">Your other Minecraft servers</h4>`}
    ${rest.map(s => { const problem = now.includes(s.id) ? null : s.problem; return html`<div class=${`list-item ${problem ? 'off' : ''}`} key=${s.id}>
      <div class="grow"><b translate="no">${s.name}</b>${problem && html`<div class="sub">${problem}</div>`}</div>
      ${!problem && html`<button class="btn small" onClick=${() => setDraft([...ids, s.id])}><${Icon} name="plus" size=${13} /> Add</button>`}</div>`; })}
    ${!all.length && html`<p class="sub">You have no Minecraft servers yet. Make two with New server, then come back here.</p>`}
    ${dirty && html`<div class="row save-bar"><button class="btn primary" onClick=${() => job('PUT', '', { servers: ids })}>Save</button><button class="btn ghost" onClick=${() => setDraft(null)}>Discard</button>
      <small class="sub">Servers that go in or out have to be stopped.</small></div>`}
    ${err && html`<div class="err" key="err">${err}</div>`}
  </section>`;
}
