import { html, useState, useEffect } from './words.js';
import { api } from './api.js';
import { pc } from './pc.js';
import { Icon } from './icons.js';
import { Switch, ask, copy } from './ui.js';
import { PageHead, Loading, Nothing } from './lib.js';
import { qrPath } from './qr.js';
import { every } from './live.js';

export const ROLES = [
  { id: 'friend', name: 'Friend', can: "A page of their own: who's online, how to join, the next game night, the story and the boards" },
  { id: 'watch', name: 'Watch', can: "See who's online and read chat" },
  { id: 'helper', name: 'Helper', can: 'Also start, stop, back up, chat, kick and whitelist' },
  { id: 'manager', name: 'Manager', can: 'Also ban and use the console. Only for you, or someone you trust like yourself' },
];
const role = id => ROLES.find(r => r.id === id) || ROLES[1];

const ago = at => {
  const m = Math.floor((Date.now() - new Date(at)) / 60000);
  return m < 2 ? 'just now' : m < 60 ? `${m} min ago` : m < 48 * 60 ? `${Math.floor(m / 60)} h ago` : `${Math.floor(m / 1440)} days ago`;
};

/** Your phone, and helpers: who may use HostPilot from another device. Nobody, until you add someone. */
export function PeoplePage({ servers }) {
  const [data, setData] = useState(null);
  const [err, setErr] = useState('');
  const [editing, setEditing] = useState(null); // {} for someone new
  const [link, setLink] = useState(null);       // {name, code}
  const load = () => api('GET', '/people').then(setData).catch(e => setErr(e.message));
  useEffect(() => { load(); return every(5000, load); }, []);
  const go = async (method, path, body) => {
    setErr('');
    try { const r = await api(method, '/people' + path, body); await load(); return r ?? true; } catch (e) { setErr(e.message); }
  };
  const save = async p => {
    const body = { name: p.name, role: p.role, servers: p.servers, player: p.player?.trim() || null };
    if (p.id) { if (await go('PUT', `/${p.id}`, body)) setEditing(null); return; }
    const r = await go('POST', '', body);
    if (r) { setEditing(null); setLink({ name: p.name, code: r.code }); }
  };
  const people = data?.list.people || [];
  const wifiOnly = data && !data.networks.some(n => n.vpn);
  const list = data && !link && !editing;
  return html`<${PageHead} title="Phone and helpers" text="Look after your servers from your phone, let a friend help, or give your friends a page of their own. Free, and with no account.">
      ${list && html`<button class="btn" onClick=${() => setEditing({ name: '', role: 'friend', servers: null })}><${Icon} name="players" size=${15} /> Add a friend</button>
        <button class="btn" onClick=${() => setEditing({ name: '', role: 'helper', servers: null })}><${Icon} name="user" size=${15} /> Add a helper</button>
        <button class="btn primary" onClick=${() => save({ name: 'My phone', role: 'manager', servers: null })}><${Icon} name="phone" size=${15} /> Connect my phone</button>`}<//>
    <div class=${list ? 'wide-cards' : ''}><section class="card">${!data ? html`<${Loading} err=${err} />`
    : link ? html`<${LinkView} link=${link} data=${data} onWifi=${() => go('PUT', '/home-wifi', { on: true })} onDone=${() => setLink(null)} />`
    : editing ? html`<${PersonForm} person=${editing} servers=${servers} onSave=${save} onCancel=${() => { setErr(''); setEditing(null); }} />`
    : html`
      <h3><${Icon} name="players" /> Who can use it</h3><p class="sub">HostPilot has to be running on this PC, and the other device has to be on your Tailscale or ZeroTier network${data.list.homeWifi ? ' or your home network' : ''}. It never opens to the internet.</p>
      ${people.length === 0 ? html`<${Nothing} look="town" title="Only you, on this PC" text="Connect your phone, or add a friend who helps, and they show up here." />`
        : html`<ul class="people">${people.map(p => html`<li key=${p.id}>
          <div class="grow"><b translate="no">${p.name}</b> <span class="tag">${role(p.role).name}</span>
            <div class="sub">${p.servers ? p.servers.map(id => servers.find(s => s.id === id)?.name).filter(Boolean).join(', ') || 'No servers left' : 'All servers'} · ${
              p.devices.length ? p.devices.map(d => `${d.name} (${ago(d.lastSeen)})`).join(', ') : p.linkUntil ? 'Link not used yet' : 'Not signed in'}</div></div>
          <button class="btn small" onClick=${async () => { const r = await go('POST', `/${p.id}/link`); if (r) setLink({ name: p.name, code: r.code }); }}>New link</button>
          <button class="btn small" onClick=${() => setEditing(p)}>Change</button>
          ${(p.devices.length > 0 || p.linkUntil) && html`<button class="btn small ghost" onClick=${() => go('POST', `/${p.id}/sign-out`)}>Sign out</button>`}
          <button class="btn small ghost danger" onClick=${async () => await ask({ title: `Remove ${p.name}?`, body: 'Their devices are signed out at once.', yes: 'Remove', danger: true }) && go('DELETE', `/${p.id}`)}>Remove</button></li>`)}</ul>`}
      ${data.problem && html`<div class="err" role="alert">${data.problem}</div>`}
      <${Switch} checked=${data.list.homeWifi} onChange=${on => go('PUT', '/home-wifi', { on: on })} label="Also allow it on my home network" hint="Handy without Tailscale. Home Wi-Fi traffic isn't encrypted by HostPilot, so only do this on a network where you trust everyone." />
      ${data.list.acts.length > 0 && html`<details><summary>What they did</summary><ul class="acts">${data.list.acts.map(a => html`<li><b translate="no">${a.who}</b> ${a.what} <span class="sub" translate="no">${a.server}, ${ago(a.at)}</span></li>`)}</ul></details>`}
      ${err && html`<div class="err" role="alert">${err}</div>`}
    `}
    ${(editing || link) && err && html`<div class="err" role="alert">${err}</div>`}
    </section>
    ${list && html`<${OtherPcs} onLink=${setLink} />`}</div>`;
}

function PersonForm({ person, servers, onSave, onCancel }) {
  const [p, setP] = useState(person);
  const up = v => setP({ ...p, ...v });
  const toggle = id => up({ servers: p.servers.includes(id) ? p.servers.filter(x => x !== id) : [...p.servers, id] });
  return html`<form onSubmit=${e => { e.preventDefault(); onSave(p); }}>
    <label class="field"><span>Their name</span><input type="text" maxlength="30" value=${p.name} onInput=${e => up({ name: e.target.value })} /></label>
    <fieldset class="roles"><legend>What they can do</legend>${ROLES.map(r => html`<label class="check"><input type="radio" name="role" checked=${p.role === r.id} onChange=${() => up({ role: r.id })} />
      <span><b>${r.name}</b><span class="sub" style="display:block">${r.can}</span></span></label>`)}</fieldset>
    ${p.role === 'friend' && html`<label class="field"><span>Their name in Minecraft</span><input type="text" maxlength="16" spellcheck=${false} autocapitalize="none" value=${p.player ?? ''} onInput=${e => up({ player: e.target.value })} />
      <small>Only for showing them their own numbers. You can leave it empty.</small></label>`}
    <fieldset class="roles"><legend>Which servers</legend>
      <label class="check"><input type="checkbox" checked=${!p.servers} onChange=${e => up({ servers: e.target.checked ? null : servers.map(s => s.id) })} /><span>All of them, new ones too</span></label>
      ${p.servers && servers.map(s => html`<label class="check"><input type="checkbox" checked=${p.servers.includes(s.id)} onChange=${() => toggle(s.id)} /><span translate="no">${s.name}</span></label>`)}</fieldset>
    <div class="foot"><button type="button" class="btn ghost" onClick=${onCancel}>Back</button>
      <button class="btn primary" disabled=${!p.name.trim() || p.servers?.length === 0}>${p.id ? 'Save' : 'Make their link'}</button></div></form>`;
}

/** The owner's other computers, with the whole panel: handy when HostPilot runs on a PC in a cupboard. */
function OtherPcs({ onLink }) {
  const [data, setData] = useState(null);
  const [err, setErr] = useState('');
  const load = () => api('GET', '/owner').then(d => { setData(d); return d; }).catch(e => setErr(e.message));
  useEffect(() => { load(); }, []);
  const go = async (method, path, body) => {
    setErr('');
    try { const r = await api(method, '/owner' + path, body); await load(); return r ?? true; } catch (e) { setErr(e.message); }
  };
  const link = async () => { const r = await go('POST', '/link'); if (r) onLink({ name: 'your other computer', code: r.code, owner: true }); };
  if (!data) return err ? html`<div class="err" role="alert">${err}</div>` : null;
  const { devices, home } = data.list;
  return html`<section class="card"><h3><${Icon} name="overview" /> Your other computers</h3>
    <p class="sub">Open all of HostPilot, everything you see here, on another computer of yours. Only for you: whoever gets in can change and delete every server.</p>
    ${devices.length > 0 && html`<ul class="people">${devices.map(d => html`<li key=${d.id}>
      <div class="grow"><b translate="no">${d.name}</b>${d.this && html` <span class="tag">This one</span>`}<div class="sub" translate="no">${d.from}, ${ago(d.lastSeen)}</div></div>
      <button class="btn small ghost" onClick=${async () => (!d.this || await ask({ title: 'Sign this computer out?', body: 'You need a new link to come back.', yes: 'Sign out' })) && go('DELETE', `/${d.id}`)}>Sign out</button></li>`)}</ul>`}
    ${data.problem && html`<div class="err" role="alert">${data.problem}</div>`}
    <${Switch} checked=${home} onChange=${on => go('PUT', '/home', { on: on })} label="Also over my home network" hint="Without this it needs Tailscale or ZeroTier. Home traffic isn't encrypted by HostPilot, so only where you trust everyone." />
    ${err && html`<div class="err" role="alert">${err}</div>`}
    <button class="btn" onClick=${link}><${Icon} name="link" /> Make a link for my other computer</button></section>`;
}

/** The one-time link, as a QR code for a phone and as text to send. */
function LinkView({ link, data: people, onWifi: peopleOnWifi, onDone }) {
  const [owner, setOwner] = useState(null);
  const [err, setErr] = useState('');
  const load = () => api('GET', '/owner').then(setOwner).catch(e => setErr(e.message));
  useEffect(() => {
    if (!link.owner) return;
    load();
    return every(5000, load);
  }, [link.owner]);
  const data = link.owner ? owner || { addresses: [], problem: err || 'One moment…' } : people;
  const onWifi = link.owner ? () => api('PUT', '/owner/home', { on: true }).then(load).catch(e => setErr(e.message)) : peopleOnWifi;
  const [at, setAt] = useState(0);
  const [copied, setCopied] = useState(false);
  const list = data.addresses;
  const a = list[Math.min(at, list.length - 1)];
  const url = a && `${a.url}${link.owner ? 'owner.html' : ''}#${link.code}`;
  const q = url && qrPath(url);
  return html`<div>
    ${!a ? html`<p><b>One more step.</b> ${data.problem || "This PC isn't on a network that other devices can use safely."}</p>
        ${!data.problem && html`<p class="sub">Install Tailscale on this PC and on the other device (free) and sign in, then come back here: the code shows up by itself. Or use your home Wi-Fi, if you trust everyone on it.</p>
          <button class="btn" onClick=${onWifi}>Use my home network</button>`}`
    : html`<div class="qr-row"><svg class="qr" viewBox=${`0 0 ${q.size} ${q.size}`} role="img" aria-label=${`QR code with the link for ${link.name}`}><path d=${q.d} /></svg>
        <div class="grow"><p style="margin-top:0">${link.owner ? html`<b>Open this link on your other computer.</b> Keep it to yourself.` : html`<b>Scan this with the phone's camera,</b> or send the link.`}</p>
          ${list.length > 1 && html`<div class="seg" role="group" aria-label="Network">${list.map((n, i) => html`<button class=${i === at ? 'on' : ''} onClick=${() => setAt(i)}>${n.network}</button>`)}</div>`}
          <textarea readonly rows="3" aria-label="Link" onFocus=${e => e.target.select()}>${url}</textarea>
          <button class="btn small" onClick=${() => copy(url, () => setCopied(true))}>${copied ? 'Copied' : 'Copy the link'}</button>
          <p class="sub">${a.vpn ? `The other device needs ${a.network} too, on your network.` : 'The other device has to be on the same Wi-Fi.'} The link works once, ${link.owner ? 'within an hour' : 'for two days'}.${pc.windows ? ' If Windows asks about the network, press Allow.' : ''}</p></div></div>`}
    <div class="foot"><button class="btn primary" onClick=${onDone}>Done</button></div></div>`;
}
