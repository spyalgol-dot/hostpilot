import { html, useState, useEffect, locale } from './words.js';
import { api } from './api.js';
import { Icon } from './icons.js';
import { every } from './live.js';
import { ask, Switch, useUnsaved } from './ui.js';
import { Loading } from './lib.js';

const off = server => ['stopped', 'crashed', 'sleeping'].includes(server.state);
const HOURS = { 1: 'the last hour', 3: 'the last 3 hours', 12: 'the last 12 hours', 24: 'the last day', 72: 'the last 3 days', 168: 'the last week' };
const WORLDS = { overworld: '', the_nether: 'the Nether', the_end: 'the End' };

/** Ranks, land, who did what and who's best: what a server with more than a handful of friends needs. */
export function CommunityTab({ server, onJob }) {
  const [c, setC] = useState(null);
  const [err, setErr] = useState('');
  const load = () => api('GET', `/servers/${server.id}/community`).then(r => { setC(r); setErr(''); }).catch(e => setErr(e.message));
  useEffect(() => { load(); }, [server.id, server.state]);
  if (!c) return html`<${Loading} err=${err} />`;
  const has = id => c.addons.find(a => a.id === id)?.on;
  return html`
    ${err && html`<div class="err" key="err">${err}</div>`}
    <div class="ov-grid even">
      <div class="ov-col">
        ${c.newEnough && html`<${FunCard} key=${`fun-${server.id}`} server=${server} />`}
        <${WhoDidIt} key=${`who-${server.id}`} server=${server} addon=${c.addons.find(a => a.id === 'history')} onJob=${onJob} onChanged=${load} />
        <${Addon} server=${server} addon=${c.addons.find(a => a.id === 'claims')} onJob=${onJob} onChanged=${load} icon="shield" />
      </div>
      <div class="ov-col">
        <${RanksCard} key=${`ranks-${server.id}`} server=${server} c=${c} powers=${has('powers')} onJob=${onJob} onChanged=${load} />
        <${Boards} key=${`boards-${server.id}`} server=${server} c=${c} onChanged=${load} />
      </div>
    </div>`;
}

/** Add or take off one of the add-ons. */
function AddonRow({ server, addon, onJob, onChanged, setErr }) {
  const job = async method => { setErr(''); try { onJob(await api(method, `/servers/${server.id}/community/addons/${addon.id}`), onChanged); } catch (e) { setErr(e.message); } };
  const can = off(server);
  const stop = can ? '' : 'Stop the server first';
  return addon.on
    ? html`<span class="badge ok">On</span><button class="btn ghost small" disabled=${!can} title=${stop} onClick=${async () => await ask({ title: `Take ${addon.name} off this server?`, body: "What it saved stays in the server's folder.", yes: 'Take it off' }) && job('DELETE')}>Take off</button>`
    : html`<button class="btn small" disabled=${!can} title=${stop} onClick=${() => job('POST')}>Add</button>`;
}

function Addon({ server, addon, icon, onJob, onChanged }) {
  const [err, setErr] = useState('');
  return html`<section class="card">
    <div class="row card-head"><h3 class="grow"><${Icon} name=${icon} /> ${addon.name}</h3>
      ${(addon.fits || addon.on) && html`<${AddonRow} server=${server} addon=${addon} onJob=${onJob} onChanged=${onChanged} setErr=${setErr} />`}</div>
    <p class="sub">${addon.about}</p>
    ${!addon.fits && !addon.on ? html`<p class="sub">This kind of server can't have it.</p>`
      : !addon.on && !off(server) ? html`<p class="sub">Stop the server to add it.</p>`
      : addon.on && html`<p class="note">${addon.use}</p>`}
    ${err && html`<div class="err" key="err">${err}</div>`}
  </section>`;
}

// ---------- who did it ----------

const count = (n, one, many = one + 's') => `${n.toLocaleString(locale)} ${n === 1 ? one : many}`;
const summary = p => [p.broke && `broke ${count(p.broke, 'block')}`, p.placed && `placed ${count(p.placed, 'block')}`,
  p.took && `took ${count(p.took, 'item')}`, p.putIn && `put in ${count(p.putIn, 'item')}`, p.killed && `killed ${count(p.killed, 'animal or mob', 'animals and mobs')}`].filter(Boolean).join(', ');
const time = at => { const d = new Date(at), t = d.toLocaleTimeString(locale, { hour: '2-digit', minute: '2-digit' }); return d.toDateString() === new Date().toDateString() ? t : `${d.toLocaleDateString(locale, { weekday: 'short', day: 'numeric', month: 'short' })}, ${t}`; };

function WhoDidIt({ server, addon, onJob, onChanged }) {
  const [hours, setHours] = useState(24);
  const [page, setPage] = useState(null);
  const [who, setWho] = useState('');
  const [backup, setBackup] = useState(true);
  const [asking, setAsking] = useState('');
  const [err, setErr] = useState('');
  const [again, setAgain] = useState(0);
  useEffect(() => {
    let on = true; // a slow answer for the last person picked must not replace this one's
    api('GET', `/servers/${server.id}/changes?hours=${hours}${who ? `&who=${encodeURIComponent(who)}` : ''}`).then(p => { if (on) { setPage(p); setErr(''); } }).catch(e => on && setErr(e.message));
    return () => { on = false; };
  }, [server.id, hours, who, addon.on, server.state, again]);
  const shown = page?.kept || addon.on;
  const person = page?.people.find(p => p.who === who);
  const pick = w => { setWho(w === who ? '' : w); setAsking(''); };
  const undo = async restore => {
    setErr(''); setAsking('');
    try { onJob(await api('POST', `/servers/${server.id}/changes/undo`, { who, hours, restore, backup }), () => setAgain(n => n + 1)); } catch (e) { setErr(e.message); }
  };
  const place = c => `${WORLDS[c.world] === undefined ? `${c.world}, ` : WORLDS[c.world] && `${WORLDS[c.world]}, `}${c.x} ${c.y} ${c.z}`;

  return html`<section class="card">
    <div class="row card-head"><h3 class="grow"><${Icon} name="search" /> ${addon.name}</h3>
      ${(addon.fits || addon.on) && html`<${AddonRow} server=${server} addon=${addon} onJob=${onJob} onChanged=${onChanged} setErr=${setErr} />`}</div>
    ${!shown ? html`<p class="sub">${addon.about}</p>
        <p class="sub">${!addon.fits ? 'This needs a Paper, Purpur or Fabric server.' : off(server) ? 'It only knows what happens after you add it, so add it before you need it.' : 'Stop the server to add it. It only knows what happens after that.'}</p>`
      : html`
      <label class="rule-num"><span>Look at</span>
        <select value=${hours} aria-label="How far back" onChange=${e => { setHours(+e.target.value); setAsking(''); }}>
          ${(page?.hours || [24]).map(h => html`<option value=${h}>${HOURS[h] || `${h} hours`}</option>`)}</select></label>
      ${page && !page.people.length && html`<p class="sub">${page.kept ? `Nobody changed anything in ${HOURS[hours]}.` : 'Nothing yet. Start the server, and what players do shows here.'}</p>`}
      <div class="who-list">
        ${page?.people.map(p => html`<button key=${p.who} class=${`who-row ${p.who === who ? 'on' : ''}`} aria-pressed=${p.who === who} onClick=${() => pick(p.who)}>
          <span class="avatar">${p.player ? p.who.replace('.', '')[0]?.toUpperCase() : '•'}</span>
          <span class="grow"><b translate="no">${p.who}</b>${p.undone ? html` <span class="badge">undone</span>` : ''}<small>${summary(p)}</small></span>
          <small>${time(p.last)}</small></button>`)}
      </div>
      ${who && person && html`<div class="who-detail">
        <div class="who-changes" tabindex="0" aria-label=${`What ${who} did`}>
          ${page.changes.map(x => html`<div class=${`who-change ${x.undone ? 'undone' : ''}`}><time>${time(x.at)}</time><span class="grow">${x.did} ${x.count > 1 ? `${x.count.toLocaleString(locale)} × ` : ''}${x.what}</span><code>${place(x)}</code></div>`)}
          ${page.more && html`<p class="sub">Only the newest ones are listed.</p>`}
        </div>
        ${asking ? html`<div class="note">
            <p>${asking === 'undo' ? `Put back everything ${who} changed in ${HOURS[hours]}? Blocks they broke come back, and blocks they placed go.` : `Do again what was undone for ${who} in ${HOURS[hours]}?`}</p>
            <label class="check"><input type="checkbox" checked=${backup} onChange=${e => setBackup(e.target.checked)} /><span>Make a backup first</span></label>
            <div class="row"><button class="btn primary small" onClick=${() => undo(asking !== 'undo')}>${asking === 'undo' ? 'Undo it' : 'Bring it back'}</button>
              <button class="btn ghost small" onClick=${() => setAsking('')}>Cancel</button></div></div>`
          : html`<div class="row">
            <button class="btn small" disabled=${server.state !== 'running'} onClick=${() => setAsking('undo')}><${Icon} name="restart" size=${13} /> Undo what ${who} did</button>
            <button class="btn ghost small" disabled=${server.state !== 'running'} onClick=${() => setAsking('restore')}>Bring back an undo</button>
            ${server.state !== 'running' && html`<small class="sub">Start the server to undo.</small>`}</div>`}
      </div>`}
      ${addon.on && html`<p class="sub">${addon.use}</p>`}`}
    ${err && html`<div class="err" key="err">${err}</div>`}
  </section>`;
}

// ---------- ranks ----------

const RGB = { gold: '#ffaa00', yellow: '#ffff55', green: '#55ff55', dark_green: '#00aa00', aqua: '#55ffff', dark_aqua: '#00aaaa', blue: '#5555ff', light_purple: '#ff55ff',
  dark_purple: '#aa00aa', red: '#ff5555', dark_red: '#aa0000', white: '#ffffff', gray: '#aaaaaa' };
const colorName = c => c.replace('_', ' ').replace(/^./, x => x.toUpperCase());

function RanksCard({ server, c, powers, onJob, onChanged }) {
  const [ranks, setRanks] = useState(null);
  const [open, setOpen] = useState(-1);
  const [adding, setAdding] = useState('');
  const [err, setErr] = useState('');
  const [ok, setOk] = useState('');
  const [busy, setBusy] = useState(false);
  const addon = c.addons.find(a => a.id === 'powers');
  const list = ranks || c.ranks;
  useUnsaved(!!ranks);
  const change = (i, patch) => { setOk(''); setRanks(list.map((r, n) => n === i ? { ...r, ...patch } : r)); };
  const given = (i, name) => list.map((r, n) => ({ ...r, players: [...r.players.filter(p => p.toLowerCase() !== name.toLowerCase()), ...(n === i ? [name] : [])] }));
  const give = (i, name) => {
    name = name.trim();
    if (!name) return;
    setOk(''); setAdding('');
    setRanks(given(i, name));
  };
  const save = async () => {
    setErr(''); setBusy(true);
    const name = adding.trim(), all = name && list[open] ? given(open, name) : list; // a name typed without pressing Add counts too
    if (all !== list) { setRanks(all); setAdding(''); }
    try { await api('PUT', `/servers/${server.id}/ranks`, { ranks: all }); await onChanged(); setRanks(null); setOk(server.state === 'running' ? 'Saved. Everyone has their rank now.' : 'Saved. Ranks show from the next start.'); }
    catch (e) { setErr(e.message); } finally { setBusy(false); }
  };
  const add = () => { setOk(''); setRanks([...list, { id: null, name: '', color: c.colors.find(x => list.every(r => r.color !== x)) || c.colors[0], powers: [], players: [], afterHours: 0 }]); setOpen(list.length); setAdding(''); };
  if (!c.newEnough) return html`<section class="card"><h3><${Icon} name="players" /> Ranks</h3><p class="sub">Ranks need Minecraft 1.13 or newer.</p></section>`;

  return html`<section class="card">
    <div class="row card-head"><h3 class="grow"><${Icon} name="players" /> Ranks</h3><button class="btn small" disabled=${list.length >= 20} onClick=${add}><${Icon} name="plus" size=${13} /> New rank</button></div>
    ${!list.length && html`<p class="sub">A rank shows in colour in front of a name, in chat and on the player list. Give it to people yourself, or let them earn it by playing.</p>`}
    ${list.map((r, i) => html`<div class="rank" key=${r.id || `new-${i}`}>
      <button class="rank-row" aria-expanded=${open === i} onClick=${() => { setOpen(open === i ? -1 : i); setAdding(''); }}>
        <span class="rank-name" style=${`color:${RGB[r.color]}`}>${r.name || 'New rank'}</span>
        <span class="grow sub">${[r.players.length && count(r.players.length, 'player'), r.afterHours > 0 && `earned after ${count(r.afterHours, 'hour')}`, r.powers.length && count(r.powers.length, 'power')].filter(Boolean).join(', ') || 'Nobody yet'}</span>
        <${Icon} name="chevron" size=${14} /></button>
      ${open === i && html`<div class="rank-edit">
        <label class="field"><span>Name</span><input type="text" maxlength="16" value=${r.name} placeholder="Builder" onInput=${e => change(i, { name: e.target.value })} /></label>
        <div class="field"><span>Colour</span><div class="swatches" role="radiogroup" aria-label="Colour">
          ${c.colors.map(x => html`<button role="radio" aria-checked=${r.color === x} aria-label=${colorName(x)} title=${colorName(x)} class=${r.color === x ? 'on' : ''} style=${`background:${RGB[x]}`} onClick=${() => change(i, { color: x })}></button>`)}</div></div>
        <div class="field"><span>Players</span>
          ${r.players.length > 0 && html`<div class="chips tight">${r.players.map(p => html`<span class="chip" key=${p}>${p} <button aria-label=${`Take ${p} out`} onClick=${() => change(i, { players: r.players.filter(x => x !== p) })}><${Icon} name="x" size=${11} /></button></span>`)}</div>`}
          <div class="row"><input type="text" class="grow" list=${`people-${server.id}`} aria-label="Player to add" placeholder="Player name" value=${adding} onInput=${e => setAdding(e.target.value)} onKeyDown=${e => e.key === 'Enter' && give(i, adding)} />
            <button class="btn small" disabled=${!adding.trim()} onClick=${() => give(i, adding)}>Add</button></div></div>
        <label class="rule-num"><span>Earned after this many hours played (0: only by hand)</span><input type="number" min="0" max="10000" value=${r.afterHours} onInput=${e => change(i, { afterHours: Math.max(0, Math.round(+e.target.value || 0)) })} /></label>
        ${(addon.fits || powers) && html`<div class="field"><span>What it may do</span>
          ${!powers && html`<div class="note"><div class="row"><span class="grow">Add "${addon.name}" first, or these do nothing.${off(server) ? '' : ' Stop the server to add it.'}</span><${AddonRow} server=${server} addon=${addon} onJob=${onJob} onChanged=${onChanged} setErr=${setErr} /></div></div>`}
          <div class="power-list">${c.powers.map(p => html`<label class="check"><input type="checkbox" checked=${r.powers.includes(p.id)}
            onChange=${e => change(i, { powers: e.target.checked ? [...r.powers, p.id] : r.powers.filter(x => x !== p.id) })} /><span>${p.name}</span></label>`)}</div></div>`}
        <button class="btn ghost small danger-text" onClick=${() => { setRanks(list.filter((_, n) => n !== i)); setOpen(-1); setOk(''); }}><${Icon} name="trash" size=${13} /> Remove this rank</button>
      </div>`}
    </div>`)}
    <datalist id=${`people-${server.id}`}>${c.players.map(p => html`<option value=${p} />`)}</datalist>
    ${ranks && html`<div class="row save-bar"><button class="btn primary" disabled=${busy} onClick=${save}>Save ranks</button><button class="btn ghost" onClick=${() => { setRanks(null); setOpen(-1); setErr(''); }}>Discard</button></div>`}
    ${ok && html`<div class="ok" key="ok">${ok}</div>`}
    ${err && html`<div class="err" key="err">${err}</div>`}
  </section>`;
}

// ---------- games ----------

// What the trophies script gives out; one with another id was added by the owner and shows as it is.
const TROPHIES = { first: 'First steps', back: 'Regular', owl: 'Night owl', house: 'Full house', ouch: 'Ouch', lives: 'Nine lives', duel: 'Duelist',
  curious: 'Curious', explorer: 'Explorer', five: 'Settled in', fifty: 'Part of the furniture' };

/** Games to start and extras to switch on: ready-made scripts, no typing. */
function FunCard({ server }) {
  const [fun, setFun] = useState(null);
  const [busy, setBusy] = useState('');
  const [ok, setOk] = useState('');
  const [err, setErr] = useState('');
  useEffect(() => { let on = true; api('GET', `/servers/${server.id}/fun`).then(f => on && setFun(f)).catch(e => on && setErr(e.message)); return () => { on = false; }; }, [server.id, server.state]);
  const send = async (what, body, said) => {
    setBusy(body.id); setErr(''); setOk('');
    try { setFun(await api('POST', `/servers/${server.id}/fun/${what}`, body)); setOk(said); } catch (e) { setErr(e.message); }
    setBusy('');
  };
  const up = server.state === 'running';
  const extra = g => !g.starts || g.id === 'vote-night';
  return html`<section class="card" id="fun">
    <h3><${Icon} name="play" /> Fun together</h3>
    <p class="sub">${up ? 'Start a game for everyone who is online. These games break no blocks, but players can die in some of them.' : 'Start the server to play these games. They break no blocks, but players can die in some of them.'}</p>
    ${!fun ? !err && html`<div class="skeleton"></div>` : html`
      <ul class="rows">${fun.games.filter(g => g.starts).map(g => html`<li key=${g.id}>
        <span class="grow"><b>${g.title}</b><span class="sub" style="display:block">${g.about}</span></span>
        ${g.stops && g.on && html`<button class="btn ghost small" disabled=${!up || !!busy} onClick=${() => send('stop', { id: g.id }, 'Stopped.')}>Stop</button>`}
        <button class="btn small" disabled=${!up || !!busy} onClick=${() => send('start', { id: g.id }, 'It has started. Have fun!')}>Start</button>
      </li>`)}</ul>
      <div class="side-label" style="padding:14px 0 6px">Always on</div>
      ${fun.games.filter(extra).map(g => html`<${Switch} key=${g.id} checked=${g.on} disabled=${!!busy} label=${g.id === 'vote-night' ? 'Vote night, every Friday at 20:00' : g.title} hint=${g.id === 'vote-night' ? 'The day and time are at the top of its script, on the Scripts page.' : g.about}
        onChange=${on => send('switch', { id: g.id, on }, '')} />`)}
      ${fun.trophies.length > 0 && html`<div class="side-label" style="padding:14px 0 6px">Trophy room</div>
        <ul class="rows">${fun.trophies.map(p => html`<li key=${p.name}><span class="grow"><b translate="no">${p.name}</b>
          <span class="sub" style="display:block">${p.won.map((id, i) => html`${i > 0 && ', '}${TROPHIES[id] ? html`<span>${TROPHIES[id]}</span>` : html`<span translate="no">${id}</span>`}`)}</span></span>
          <b translate="no">${p.won.length}</b></li>`)}</ul>`}`}
    ${ok && html`<div class="ok" key="ok">${ok}</div>`}
    ${err && html`<div class="err" key="err">${err}</div>`}
  </section>`;
}

// ---------- leaderboards ----------

function Boards({ server, c, onChanged }) {
  const [boards, setBoards] = useState(null);
  const [id, setId] = useState(c.board || 'time');
  const [week, setWeek] = useState(false);
  const [err, setErr] = useState('');
  useEffect(() => { let on = true; const get = () => api('GET', `/servers/${server.id}/leaderboards`).then(b => on && setBoards(b)).catch(e => on && setErr(e.message));
    get(); const stop = every(60000, get); return () => { on = false; stop(); }; }, [server.id, server.state]);
  const show = async (board, weekly) => { setErr(''); try { await api('PUT', `/servers/${server.id}/leaderboards/show`, { board, weekly }); await onChanged(); } catch (e) { setErr(e.message); } };
  const b = boards?.find(x => x.id === id);
  const rows = b ? (week ? b.week : b.ever) : [];
  const inGame = c.board === id && c.boardWeekly === week;
  return html`<section class="card">
    <h3><${Icon} name="ticks" /> Leaderboards</h3>
    <div class="row">
      <select class="grow" value=${id} aria-label="Leaderboard" onChange=${e => setId(e.target.value)}>${(boards || [{ id, name: 'Loading…' }]).map(x => html`<option value=${x.id}>${x.name}</option>`)}</select>
      <div class="seg flat" role="tablist" aria-label="Since when">${[[false, 'All time'], [true, 'This week']].map(([v, l]) => html`<button role="tab" aria-selected=${week === v} class=${week === v ? 'on' : ''} onClick=${() => setWeek(v)}>${l}</button>`)}</div>
    </div>
    ${b && (rows.length ? html`<ol class="board">${rows.slice(0, 10).map(p => html`<li key=${p.uuid}><b class="grow">${p.name}</b><span>${p.text}</span></li>`)}</ol>`
      : html`<p class="sub">${week ? 'Nobody is on this board yet this week.' : 'Nobody is on this board yet. Minecraft writes these down every few minutes while people play.'}</p>`)}
    ${b?.lastWeek && html`<p class="sub">Last week's winner: <b translate="no">${b.lastWeek.name}</b>, ${b.lastWeek.text}.</p>`}
    ${c.newEnough && b && html`<label class="check"><input type="checkbox" checked=${inGame} onChange=${e => e.target.checked ? show(id, week) : show(null, false)} />
      <span>Show this one in the game<small>${c.board && !inGame ? 'This takes the place of the board that shows now.' : "It stands at the side of everyone's screen."}</small></span></label>`}
    ${err && html`<div class="err" key="err">${err}</div>`}
  </section>`;
}
