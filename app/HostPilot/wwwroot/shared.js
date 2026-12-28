import { html, useState, useEffect, locale, dec } from './words.js';
import { api } from './api.js';
import { pc } from './pc.js';
import { Backdrop, ask, copy, say } from './ui.js';

const fmtSize = b => b > 1 << 30 ? `${dec(b / (1 << 30), 1)} GB` : `${Math.max(1, Math.round(b / (1 << 20)))} MB`;
const typeName = t => ({ neoforge: 'NeoForge' })[t] || (t || '').charAt(0).toUpperCase() + (t || '').slice(1);
const when = t => new Date(t).toLocaleString(locale);

/**
 * Above the server's page: what a shared world needs from the host right now. "Start anyway" only shows after a start
 * was refused for a reason the host may know better about (a friend's PC that's off, no internet, a missing mod).
 */
export function SharedAlert({ server, goto }) {
  const w = server.shared;
  const [err, setErr] = useState('');
  if (server.sending?.state === 'asking') return html`<div class="alert">${server.sending.turns ? html`<span><b translate="no">${server.sending.who}</b> wants to host this world next.</span>` : html`<span><b translate="no">${server.sending.who}</b> wants a copy of this world.</span>`} <button class="btn small" onClick=${() => goto('world')}>Answer</button></div>`;
  if (server.turn?.mine === false) return html`<div class="alert info-alert"><span class="grow">It's ${server.turn.friend}'s turn with this world, so it doesn't start here until it comes back.</span>
    <button class="btn small" onClick=${() => goto('world')}>Get it back</button></div>`;
  if (!w) return null;
  const stopped = server.state === 'stopped' || server.state === 'crashed' || server.state === 'sleeping';
  const anyway = () => { setErr(''); api('POST', `/servers/${server.id}/shared/start`, { allow: w.ask }).catch(e => setErr(e.message)); };
  return html`
    ${w.busy && html`<div class="alert info-alert" role="status">Shared world: ${w.busy}…</div>`}
    ${!w.busy && w.conflict && html`<div class="alert">Two PCs played on at the same time, so there are two copies of this world. Nothing is lost.
      <button class="btn small" onClick=${() => goto('world')}>Pick which to go on with</button></div>`}
    ${!w.busy && stopped && w.ask && html`<div class="alert">${{
      stale: 'Only go on if you know that PC isn\'t playing any more.', late: 'If you start now, that play and yours become two copies, and you\'ll have to pick one.',
      offline: 'You can play without it. If a friend plays too, you\'ll have to pick one of the two copies later.', mods: 'You can start without them, but blocks and items from those mods can disappear.',
    }[w.ask]}
      ${w.ask === 'mods' && html`<button class="btn small" onClick=${() => goto('world')}>Get the mods</button>`}
      <button class="btn ghost small" onClick=${anyway}>Start anyway</button></div>`}
    ${!w.busy && w.problem && html`<div class="alert">${w.problem}</div>`}
    ${err && html`<div class="err" key="err">${err}</div>`}`;
}

/** Where a shared world is kept: a folder a sync app keeps the same on everyone's PC, or a storage bucket. */
function Place({ value, onChange }) {
  const [places, setPlaces] = useState(null);
  useEffect(() => { api('GET', '/shared').then(r => setPlaces(r.places)).catch(() => setPlaces([])); }, []);
  const set = patch => onChange({ ...value, ...patch });
  return html`
    <div class="row" role="radiogroup" aria-label="Where to keep it" style="margin-bottom:10px">
      ${[['folder', 'A cloud folder'], ['bucket', 'A storage bucket']].map(([id, label]) => html`<label class="check" style="flex:1">
        <input type="radio" name="shared-kind" checked=${value.kind === id} onChange=${() => set({ kind: id })} /><span>${label}
          <small>${id === 'folder' ? 'Google Drive, OneDrive or Dropbox. Easiest.' : 'Cloudflare R2 or Backblaze B2. For big groups.'}</small></span></label>`)}
    </div>
    ${value.kind === 'folder' ? html`
      ${places?.map(p => html`<div class="list-item"><div class="grow"><b translate="no">${p.name}</b><div class="sub" style="overflow-wrap:anywhere">${p.path}</div></div>
        <button class=${`btn ${value.folder === p.path ? 'primary' : ''}`} onClick=${() => set({ folder: p.path })}>${value.folder === p.path ? 'Picked' : 'Use this'}</button></div>`)}
      ${places?.length === 0 && html`<p class="sub">No cloud folder found on this PC. Install Google Drive for desktop (15 GB free) and sign in, then come back here.</p>`}
      <label class="field"><span>Folder</span><input type="text" value=${value.folder} placeholder="G:\\My Drive" onInput=${e => set({ folder: e.target.value })} />
        <small>It uses the space of whoever's folder it is. Friends you share the folder with can get the world.</small></label>`
    : html`<p class="sub">Make a private bucket at the storage, and a key that can read and write only that bucket. Then paste what it shows.</p>
      ${[['endpoint', 'Endpoint', 'https://….r2.cloudflarestorage.com'], ['bucket', 'Bucket name', 'our-worlds'], ['keyId', 'Key ID', ''], ['secret', 'Secret key', '']].map(([k, label, hint]) => html`
        <label class="field"><span>${label}</span><input type=${k === 'secret' ? 'password' : 'text'} autocomplete="off" value=${value[k]} placeholder=${hint} onInput=${e => set({ [k]: e.target.value })} /></label>`)}
      <p class="sub">The secret stays on this PC, ${pc.windows ? 'locked to your Windows account' : 'where only your account can read it'}.</p>`}`;
}

/** World page: share this server's world, see who hosts it, go back to an older version. */
export function SharedCard({ server, stopped, onJob }) {
  const [r, setR] = useState(null);
  const [open, setOpen] = useState(false);
  const [f, setF] = useState({ kind: 'folder', folder: '', endpoint: '', bucket: '', keyId: '', secret: '' });
  const [name, setName] = useState('');
  const [err, setErr] = useState('');
  const [working, setWorking] = useState(false);
  const load = () => api('GET', `/servers/${server.id}/shared`).then(x => { setR(x); setName(n => n || x.myName); }).catch(e => setErr(e.message));
  const s = server.shared;
  useEffect(() => { setOpen(false); setErr(''); }, [server.id]);
  useEffect(() => { load(); }, [server.id, !!s, s?.busy === null, s?.conflict, s?.hosting]);
  const run = async (path, body) => { setErr(''); try { onJob(await api('POST', `/servers/${server.id}/shared${path}`, body), () => { setWorking(false); load(); }); setWorking(true); setOpen(false); } catch (e) { setErr(e.message); } };
  if (server.game && server.game !== 'minecraft') return null;
  const w = r?.world;
  stopped &&= !working && !s?.busy;

  if (!s) return html`<div class="card"><div class="row"><h3 style="margin:0">Share this world with friends</h3><span class="spacer"></span>
      ${!open && html`<button class="btn" disabled=${!stopped} title=${stopped || working ? '' : 'Stop the server first'} onClick=${() => setOpen(true)}>${working ? 'Setting it up…' : 'Set it up'}</button>`}</div>
    <p class="sub" style="margin:6px 0 10px">Friends you allow can host this world on their own PC when yours is off. HostPilot gets the newest world before each start and sends it back after each stop.</p>
    ${open && html`
      <label class="field"><span>Your name, as friends will see it</span><input type="text" maxlength="30" value=${name} onInput=${e => setName(e.target.value)} /></label>
      <${Place} value=${f} onChange=${setF} />
      <div class="row"><button class="btn primary" disabled=${!name.trim() || (f.kind === 'folder' ? !f.folder.trim() : !(f.endpoint && f.bucket && f.keyId && f.secret))}
          onClick=${() => run('', f.kind === 'folder' ? { myName: name, folder: f.folder } : { myName: name, endpoint: f.endpoint, bucket: f.bucket, keyId: f.keyId, secret: f.secret })}>Share it</button>
        <button class="btn ghost" onClick=${() => setOpen(false)}>Cancel</button></div>`}
    ${err && html`<div class="err" key="err">${err}</div>`}</div>`;

  const older = w?.versions.filter(v => !v.newest) || [];
  const newest = w?.versions.filter(v => v.newest) || [];
  const use = async (id, q) => await ask({ title: 'Use this copy of the world?', body: q, yes: 'Use this one' }) && run('/use', { which: id });
  return html`<div class="card"><div class="row" style="margin-bottom:6px"><h3 style="margin:0">Shared world</h3><span class="spacer"></span>
      <button class="btn" onClick=${load}>Check now</button></div>
    ${!w ? html`<p class="sub">${err || 'Checking with the group…'}</p>` : html`
      <p class="sub" style="margin:0 0 10px;overflow-wrap:anywhere">Kept in ${w.where}.
        ${s.hosting ? (server.state === 'stopped' || server.state === 'crashed' ? s.busy ? '' : ' This PC still has to send its last play.' : ' This PC is hosting it now.')
          : w.hosts.length ? '' : ' Nobody is hosting it right now.'}</p>
      ${w.hosts.map(h => html`<div class="list-item"><div class="grow"><b translate="no">${h.name} ${h.stale ? 'was hosting' : 'is hosting'}</b>
        <div class="sub">${h.stale ? `Last heard from ${h.seen}` : h.address ? `Join at ${h.address}` : `Since ${when(h.since)}`}</div></div></div>`)}
      ${w.missingMods.length > 0 && html`<div class="list-item"><div class="grow"><b>${w.missingMods.length} mod${w.missingMods.length === 1 ? '' : 's'} to get</b><div class="sub">${w.missingMods.join(', ')}</div></div>
        <button class="btn primary" disabled=${!stopped} onClick=${() => run('/mods')}>Get them</button></div>`}
      ${w.conflict || newest.length > 1 ? html`<p><b>Pick the copy everyone goes on with.</b> The others stay in the list below.</p>
          <div class="list-item"><div class="grow"><b>The world on this PC</b><div class="sub">Sent to the group as the newest</div></div>
            <button class="btn" disabled=${!stopped} onClick=${() => use('mine', 'Go on with the world on this PC, for everyone in the group?')}>Use this one</button></div>
          ${newest.map(v => html`<div class="list-item"><div class="grow"><b translate="no">${v.by}'s, from ${when(v.at)}</b><div class="sub">${fmtSize(v.size)}. The world on this PC is backed up first</div></div>
            <button class="btn" disabled=${!stopped} onClick=${() => use(v.id, `Go on with ${v.by}'s copy, for everyone in the group?`)}>Use this one</button></div>`)}`
        : newest.map(v => html`<div class="list-item"><div class="grow"><b>Newest: ${when(v.at)}</b><div class="sub">Saved by ${v.by} · ${fmtSize(v.size)}${v.here ? ' · this PC has it' : ' · comes to this PC when you start'}</div></div>
            <button class="btn" disabled=${!stopped} onClick=${() => run('/send')} title="After importing or restoring a world">Send this PC's world</button></div>`)}
      ${older.length > 0 && html`<details><summary>Older versions (${older.length})</summary>
        ${older.map(v => html`<div class="list-item"><div class="grow"><b>${when(v.at)}</b><div class="sub">Saved by ${v.by} · ${fmtSize(v.size)}</div></div>
          <button class="btn" disabled=${!stopped} onClick=${() => use(v.id, `Bring back the world from ${when(v.at)}, for everyone in the group? What came after it stays in this list.`)}>Bring back</button></div>`)}</details>`}
      <${Invite} server=${server} world=${w} />
      <div class="row" style="margin-top:10px"><span class="spacer"></span><button class="btn ghost" disabled=${!stopped}
        onClick=${async () => await ask({ title: 'Stop sharing on this PC?', body: 'The world stays here and in the group.', yes: 'Stop sharing' }) && api('DELETE', `/servers/${server.id}/shared`).catch(e => setErr(e.message))}>Leave the shared world</button></div>
      ${w.problem && !s.problem && html`<div class="err">${w.problem}</div>`}
      ${err && html`<div class="err" key="err">${err}</div>`}`}
  </div>`;
}

/** World page: send the world straight to a friend's PC, as a copy or as their turn to host it, and get it back. */
export function SendCard({ server, stopped, onJob }) {
  const [name, setName] = useState('');
  const [err, setErr] = useState('');
  const [working, setWorking] = useState(false);
  const [turns, setTurns] = useState(true);
  const [code, setCode] = useState('');
  const s = server.sending, t = server.turn, away = t?.mine === false;
  useEffect(() => { setErr(''); setCode(''); setTurns(true); }, [server.id]);
  useEffect(() => { api('GET', '/shared').then(r => setName(n => n || r.myName)).catch(() => {}); }, []);
  const go = async (method, path, body) => { setErr(''); try { return await api(method, `/servers/${server.id}${path}`, body); } catch (e) { setErr(e.message); } };
  const start = async () => { const j = await go('POST', '/send', { myName: name, turns: give }); if (j) { setWorking(true); onJob(j, () => setWorking(false)); } };
  const give = turns && !away && !server.shared; // a turn to host, not a copy
  const back = async () => {
    setErr('');
    try {
      const [w] = await api('POST', '/shared/look', { code });
      if (w.here !== server.name) { setErr("That code isn't for this world. A new world goes in with Get a friend's world."); return; }
      if (w.both && !await ask({ title: `Take ${w.by}'s version?`, body: 'You both may have played on. Theirs takes the place of the world on this PC, which is backed up first.', yes: 'Take theirs' })) return;
      const j = await api('POST', '/shared/join', { code, myName: name, ramMb: 0, port: 0, allowCracked: false, acceptEula: false, replace: w.both });
      setWorking(true); onJob(j, () => { setWorking(false); setCode(''); });
    } catch (e) { setErr(e.message); }
  };
  const take = async () => await ask({ title: `Go on without ${t.friend}?`, body: `Only do this if ${t.friend} can't send it back. You go on from the world as it was when it left, without what was built since. If it's sent back later, you can still pick that one.`, yes: 'Take it back' }) && go('POST', '/turn/take');
  const stop = async () => await ask({ title: 'Stop taking turns?', body: 'This world stays on this PC, as your own. Nothing is deleted.', yes: 'Stop taking turns' }) && go('DELETE', '/turn');
  if (server.game && server.game !== 'minecraft') return null;
  const part = s?.total ? Math.floor(s.done / s.total * 100) : 100;
  return html`<div class="card"><h3>${t ? `Taking turns with ${t.friend}` : 'Send this world to a friend'}</h3>
    ${t && !s && html`<p role="status" style="margin:0 0 10px"><b>${away ? `It's ${t.friend}'s turn` : "It's your turn"}.</b> <span class="sub">${away
        ? `Since ${when(t.since)}. This PC keeps the world as it was then, and doesn't start it.` : t.taken ? `You took it back on ${when(t.since)}. ${t.friend} may still be playing the other one.` : 'Only you start it now. Send it back when you are done.'}</span></p>`}
    ${t && !s && (away || t.taken) && html`<label class="field"><span>When it comes back, paste the code you get</span><div class="row">
        <input type="text" class="grow" value=${code} placeholder="HPSEND2-…" onInput=${e => setCode(e.target.value)} />
        <button class="btn primary" disabled=${!stopped || working || !code.trim()} onClick=${back}>${working ? 'Getting it…' : 'Get it back'}</button></div></label>`}
    ${!s ? html`<p class="sub" style="margin:0 0 10px">Straight from this PC to theirs: free, no account, no size limit. You both need HostPilot and the same network: Tailscale, ZeroTier, Radmin VPN or the same Wi-Fi.</p>
        ${!away && !server.shared && html`<div class="row" role="radiogroup" aria-label="What your friend gets" style="margin-bottom:10px">
          ${[[true, 'Take turns', 'Your friend hosts it next, then sends it back. Never on two PCs at once.'], [false, 'Give a copy', 'Your friend gets a world of their own. Yours goes on here.']].map(([v, label, text]) => html`<label class="check" style="flex:1">
            <input type="radio" name="send-kind" checked=${turns === v} onChange=${() => setTurns(v)} /><span>${label}<small>${text}</small></span></label>`)}</div>`}
        <div class="row"><input type="text" class="grow" maxlength="30" aria-label="Your name, as your friend will see it" placeholder="Your name" value=${name} onInput=${e => setName(e.target.value)} />
          <button class="btn" disabled=${!stopped || working || !name.trim()} title=${stopped ? '' : 'Stop the server first'} onClick=${start}>${working && !away ? 'Reading the world…' : give && t ? 'Send it back' : away ? 'Make a code for a copy' : 'Make a code'}</button></div>
        ${t && html`<div class="row" style="margin-top:10px"><span class="spacer"></span>${away ? html`<button class="btn ghost" disabled=${working} onClick=${take}>Go on without them</button>` : html`<button class="btn ghost" onClick=${stop}>Stop taking turns</button>`}</div>`}`
      : html`
        ${s.state === 'asking' ? html`<div class="alert" role="alert" style="margin:0 0 12px">${s.turns ? html`<span><b translate="no">${s.who}</b> wants to host this world next (from ${s.from}). Is that your friend? This PC then waits until it comes back.</span>`
              : html`<span><b translate="no">${s.who}</b> wants a copy of this world (from ${s.from}). Is that your friend?</span>`}
            <button class="btn primary small" onClick=${() => go('POST', '/send/answer', { yes: true })}>Yes, send it</button>
            <button class="btn ghost small" onClick=${() => go('POST', '/send/answer', { yes: false })}>No</button></div>`
          : html`<p role="status" style="margin:0 0 10px">${{
              waiting: 'Send this code to your friend. They paste it under Get a friend\'s world in their HostPilot.',
              sending: `Sending to ${s.who}: ${part}% of ${fmtSize(s.total)}`,
              dropped: `The connection to ${s.who} dropped at ${part}%. It goes on by itself when they're back.`,
              sent: `${s.who} has the world. The code still works for another friend, and you'll be asked again.`,
            }[s.state]}</p>`}
        ${s.state === 'sending' && html`<progress max="100" value=${part} style="width:100%" aria-label="Sent"></progress>`}
        ${(s.state === 'waiting' || s.state === 'sent') && html`<textarea readonly rows="3" aria-label="Code for your friend" style="width:100%" onFocus=${e => e.target.select()}>${s.code}</textarea>
          ${pc.windows && html`<p class="sub">If Windows asks whether HostPilot may use the network, press Allow.</p>`}`}
        <div class="row">${(s.state === 'waiting' || s.state === 'sent') && html`<button class="btn" onClick=${() => copy(s.code, () => say('Copied.'))}>Copy the code</button>`}
          <span class="spacer"></span><span class="sub">The server can't start until you stop this.</span>
          <button class="btn ghost" onClick=${() => go('DELETE', '/send')}>${s.state === 'sent' ? 'Done' : 'Stop sending'}</button></div>`}
    ${err && html`<div class="err" key="err">${err}</div>`}</div>`;
}

/** How a friend gets in, and how to keep someone out again. */
function Invite({ server, world }) {
  const [code, setCode] = useState('');
  const [own, setOwn] = useState(null);
  const [err, setErr] = useState('');
  const key = k => { setOwn(k); setCode(''); }; // the code shown is for the key above it
  const make = async () => { setErr(''); try { setCode((await api('POST', `/servers/${server.id}/shared/code`, own || {})).code); } catch (e) { setErr(e.message); } };
  return html`<details><summary>Let a friend host it too</summary>
    ${world.kind === 'folder' ? html`<ol class="sub">
        <li>In your cloud app or its website, share the folder <b style="overflow-wrap:anywhere">${world.where}</b> with your friend, and let them edit it.</li>
        <li>Your friend adds that folder to their own drive (Google Drive: Organise, Add shortcut) and waits until it's on their PC.</li>
        <li>In their HostPilot they press <b>Get a friend's world</b>.</li></ol>
        <p class="sub">To keep someone out again, stop sharing the folder with them. The copy on their PC stays theirs.</p>`
      : html`<p class="sub">Your friend pastes this code under <b>Get a friend's world</b>. It holds a key to your storage: anyone who has it can read, change and delete the shared world, so send it privately.</p>
        ${own ? html`<div class="row"><input type="text" class="grow" autocomplete="off" aria-label="Key ID for this friend" placeholder="Key ID" value=${own.keyId} onInput=${e => key({ ...own, keyId: e.target.value })} />
            <input type="password" class="grow" autocomplete="off" aria-label="Secret key for this friend" placeholder="Secret key" value=${own.secret} onInput=${e => key({ ...own, secret: e.target.value })} />
            <button class="btn ghost small" onClick=${() => key(null)}>Use my own key</button></div>`
          : html`<p class="sub">Make a separate key for each friend, and you can take one friend's access away later by deleting their key at the storage.
              <button class="btn ghost small" onClick=${() => key({ keyId: '', secret: '' })}>Use a separate key</button></p>`}
        <div class="row" style="margin-top:8px"><button class="btn" disabled=${own && !(own.keyId.trim() && own.secret.trim())} onClick=${make}>Make the code</button>
          ${code && html`<button class="btn" onClick=${() => copy(code, () => say('Copied.'))}>Copy</button>`}</div>
        ${code && html`<textarea readonly rows="3" aria-label="Invite code" style="width:100%;margin-top:8px" onFocus=${e => e.target.select()}>${code}</textarea>`}`}
    ${err && html`<div class="err" key="err">${err}</div>`}
  </details>`;
}

/** "Get a friend's world": find it, make a server of the same kind, and download the world into it. */
export function GetSharedWorld({ onClose, onStarted, system }) {
  const [found, setFound] = useState(null);
  const [pick, setPick] = useState(null);
  const [text, setText] = useState('');
  const [busy, setBusy] = useState(true);
  const [err, setErr] = useState('');
  const [f, setF] = useState({ myName: '', ramMb: system?.totalMb > 12000 ? 4096 : 3072, port: 25565, allowCracked: false, acceptEula: false });
  const set = (k, v) => setF(x => ({ ...x, [k]: v }));
  const look = async body => {
    setBusy(true); setErr('');
    try { const l = await api('POST', '/shared/look', body); setFound(l); setPick(l.length === 1 ? l[0] : null); }
    catch (e) { setFound(null); setPick(null); setErr(e.message); }
    setBusy(false);
  };
  useEffect(() => {
    api('GET', '/free-port').then(port => set('port', port)).catch(() => {});
    api('GET', '/shared').then(r => setF(x => ({ ...x, myName: x.myName || r.myName }))).catch(() => {});
    look({});
  }, []);
  const t = text.trim();
  const [going, setGoing] = useState(false);
  const go = async () => {
    setErr(''); setGoing(true);
    try { onStarted(await api('POST', '/shared/join', { ...f, folder: pick.code ? null : pick.folder, code: pick.code, replace: f.replace === pick.code })); } catch (e) { setErr(e.message); } finally { setGoing(false); }
  };
  return html`<${Backdrop} onClose=${onClose}><div class="modal" role="dialog" aria-label="Get a friend's world"><h2>Get a friend's world</h2>
    <p class="sub">${pick?.copy && !pick.turns ? 'You get your own copy of this world. Your friend has to say yes on their PC, so tell them you\'re there.' : pick?.turns ? 'You host this world next. Your friend has to say yes on their PC, and can\'t start it there until you send it back.' : 'Host a world your friend shares, on this PC. You take turns: HostPilot always starts from the newest version.'}</p>
    ${busy ? html`<p class="sub" role="status">Looking for shared worlds…</p>` : html`
      ${(found || []).map(w => html`<div class="list-item"><div class="grow"><b translate="no">${w.name}</b><div class="sub">${w.copy ? `From ${w.by}` : `Saved by ${w.by}, ${when(w.at)}`} · ${typeName(w.type)} ${w.mc} · ${fmtSize(w.size)}${w.mods ? ` · ${w.mods} mods` : ''}</div></div>
        <button class=${`btn ${pick === w ? 'primary' : ''}`} onClick=${() => setPick(w)}>${pick === w ? 'Picked' : 'Pick'}</button></div>`)}
      ${err && !pick && html`<div class="err">${err}</div>`}
      <label class="field"><span>Not there? Paste the code your friend sent, or the shared folder</span><div class="row">
        <input type="text" class="grow" value=${text} placeholder="HPSEND1-… or G:\\My Drive\\…" onInput=${e => setText(e.target.value)} />
        <button class="btn" disabled=${!t} onClick=${() => look(/^HP(WORLD|SEND)/.test(t) ? { code: t } : { folder: t })}>Find</button></div></label>`}
    ${pick && html`
      <label class="field"><span>Your name, as your friends will see it</span><input type="text" maxlength="30" value=${f.myName} onInput=${e => set('myName', e.target.value)} /></label>
      ${pick.here ? html`<p class="sub" style="margin:0 0 10px">This world comes back to <b translate="no">${pick.here}</b> on this PC. The world that's there now is backed up first.</p>
        ${pick.both && html`<label class="check"><input type="checkbox" checked=${f.replace === pick.code} onChange=${e => set('replace', e.target.checked ? pick.code : null)} />
          <span>Take ${pick.by}'s version<small>You both may have played on. Theirs takes the place of the world on this PC.</small></span></label>`}` : html`
      <div class="row"><label class="field" style="flex:1"><span>Memory</span><select value=${f.ramMb} onChange=${e => set('ramMb', +e.target.value)}>
          ${[2048, 3072, 4096, 6144, 8192].map(m => html`<option value=${m}>${m / 1024} GB</option>`)}</select></label>
        <label class="field" style="flex:1"><span>Port</span><input type="number" min="1024" max="65535" value=${f.port} onInput=${e => set('port', +e.target.value)} /></label></div>
      ${pick.cracked && html`<label class="check"><input type="checkbox" checked=${f.allowCracked} onChange=${e => set('allowCracked', e.target.checked)} />
        <span>Let TLauncher players in, like the group does<small>Anyone who can reach this server can join under any name.</small></span></label>`}
      <label class="check"><input type="checkbox" checked=${f.acceptEula} onChange=${e => set('acceptEula', e.target.checked)} />
        <span>I accept the <a href="https://aka.ms/MinecraftEULA" target="_blank" rel="noreferrer">Minecraft EULA</a></span></label>`}
      ${err && html`<div class="err" key="err">${err}</div>`}`}
    <div class="foot"><button class="btn ghost" onClick=${onClose}>Cancel</button>
      <button class="btn primary" disabled=${going || !pick || !f.myName.trim() || (pick.here ? pick.both && f.replace !== pick.code : !f.acceptEula || pick.cracked && !f.allowCracked)} onClick=${go}>Get it</button></div>
  </div><//>`;
}
