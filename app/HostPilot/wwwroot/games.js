import { html, useState, useEffect } from './words.js';
import { api } from './api.js';
import { copy as copyIt } from './ui.js';
import { pc } from './pc.js';
import { Icon } from './icons.js';
import { PartOfLobby } from './lobby.js';

const portList = ports => ports.map(p => `${p.port} ${p.proto.toUpperCase()}`).join(', ');
const ext = (href, text) => html`<a href=${href} target="_blank" rel="noopener">${text}</a>`;

/** The address to give friends, as a button that copies it. */
export function CopyAddress({ address, title }) {
  const [copied, setCopied] = useState(false);
  const copy = () => { copyIt(address, () => { setCopied(true); setTimeout(() => setCopied(false), 1500); }); };
  return html`<button class="address" onClick=${copy} title=${title || 'Copy the address friends join with'}>
    <${Icon} name="link" size=${14} /><code>${address}</code><span class="address-copy">${copied ? html`<${Icon} name="check" size=${14} /> Copied` : html`<${Icon} name="copy" size=${14} /> Copy`}</span></button>`;
}

/** What the host does for each way of connecting. HostPilot finds the apps; signing up and signing in happen in their own windows. */
function Steps({ c, server, opt, address, setAddress, save, busy, open, close }) {
  const port = c.port;
  switch (c.connection) {
    case 'playit': return html`<ol class="conn-steps">
      <li>Install ${ext('https://playit.gg/download', 'playit.gg')} on this PC and sign in to it in its own window.${opt.running ? html` <span class="badge">running</span>` : ''}</li>
      <li>${c.playitTunnel
        ? html`In playit, add a tunnel of type <b>${c.playitTunnel}</b> with local port <b>${port}</b>.`
        : html`playit's free plan has no tunnel type for this game. A custom tunnel for ${portList(c.ports)} needs playit Premium, so ZeroTier or Radmin VPN may suit better.`}</li>
      <li>Paste the address playit shows for the tunnel:
        <div class="row" style="margin-top:6px">
          <input type="text" placeholder="name.joinmc.link or 147.185.221.1:12345" value=${address} onInput=${e => setAddress(e.target.value)} style="flex:1" />
          <button class="btn" disabled=${busy} onClick=${save}>Save</button></div></li>
      <li>Friends join that address. They don't install anything.</li></ol>`;
    case 'zerotier': return html`<ol class="conn-steps">
      <li>Install ${ext('https://www.zerotier.com/download/', 'ZeroTier')} on this PC, make a free network at ${ext('https://my.zerotier.com', 'my.zerotier.com')} and join it.${opt.ip ? html` <span class="badge">connected</span>` : ''}</li>
      <li>Each friend installs ZeroTier and joins with your network ID.</li>
      <li>On my.zerotier.com, tick <b>Auth</b> next to each friend's device.</li>
      <li>${opt.ip ? 'Friends join the address below.' : "Once ZeroTier is connected on this PC, the address to give friends shows here."}</li></ol>`;
    case 'radmin': return html`<ol class="conn-steps">
      <li>Install ${ext('https://www.radmin-vpn.com/', 'Radmin VPN')} on this PC and create a network with a name and password.${opt.ip ? html` <span class="badge">connected</span>` : ''}</li>
      <li>Each friend installs Radmin VPN and joins that network.</li>
      <li>${opt.ip ? 'Friends join the address below.' : "Once Radmin VPN is connected on this PC, the address to give friends shows here."}</li></ol>`;
    case 'router': return html`<ol class="conn-steps">
      <li>HostPilot asks your router to forward ${portList(c.ports)} to this PC (UPnP must be on in the router's settings).
        <div class="row" style="margin-top:6px">
          ${server.routerPortsOpen
            ? html`<button class="btn" disabled=${busy} onClick=${close}>Close the ports</button>`
            : html`<button class="btn primary" disabled=${busy} onClick=${open}>${busy ? 'Asking the router…' : 'Open the ports'}</button>`}</div></li>
      ${pc.windows && html`<li>If Windows asks whether the server may use the network, allow it.</li>`}
      <li>Friends join your internet address below. It can change when the router restarts, so open the ports again then.</li></ol>`;
    default: return html`<ol class="conn-steps">
      <li>Install ${ext('https://tailscale.com/download', 'Tailscale')} on this PC and sign in.${opt.running ? html` <span class="badge">connected</span>` : ''}</li>
      <li>Each friend installs Tailscale, and you share this PC with them from Tailscale's admin page.</li>
      <li>Friends join the address below.</li></ol>`;
  }
}

/** Picks how friends reach this server: Tailscale, playit.gg, ZeroTier, Radmin VPN or the router's ports. */
export function HowFriendsJoin({ server }) {
  return server.lobby ? html`<${PartOfLobby} server=${server} />` : html`<${Ways} server=${server} />`;
}

function Ways({ server }) {
  const [c, setC] = useState(null);
  const [err, setErr] = useState('');
  const [busy, setBusy] = useState(false);
  const [address, setAddress] = useState('');
  const load = () => api('GET', `/servers/${server.id}/connection`)
    .then(r => { setC(r); setAddress(r.connection === 'playit' ? server.publicAddress || '' : ''); })
    .catch(e => setErr(e.message));
  useEffect(() => { load(); }, [server.id, server.port, server.connection, server.publicAddress, server.routerPortsOpen]);
  const run = async f => { setErr(''); setBusy(true); try { await f(); await load(); } catch (e) { setErr(e.message); } finally { setBusy(false); } };
  if (!c) return html`<section class="card"><h3><${Icon} name="link" /> How friends join</h3><p class="sub" style="margin:0">${err || 'Loading…'}</p></section>`;
  const opt = c.options.find(o => o.id === c.connection) || c.options[0];
  return html`<section class="card">
    <h3><${Icon} name="link" /> How friends join</h3>
    <div class="conn-options" role="radiogroup" aria-label="How friends join">
      ${c.options.map(o => html`<label class=${`conn-option ${o.id === c.connection ? 'on' : ''}`}>
        <input type="radio" name=${`conn-${server.id}`} checked=${o.id === c.connection} disabled=${busy || !!o.blocked}
          onChange=${() => run(() => api('PUT', `/servers/${server.id}/config`, { connection: o.id }))} />
        <span class="grow"><b>${o.name}</b>${o.id !== 'router' && o.running ? html` <span class="badge">on this PC</span>` : o.id !== 'router' && o.installed ? html` <span class="badge">installed</span>` : ''}
          <small class=${o.blocked ? 'warn-text' : ''}>${o.blocked || o.free}</small></span></label>`)}
    </div>
    <${Steps} c=${c} server=${server} opt=${opt} address=${address} setAddress=${setAddress} busy=${busy}
      save=${() => run(() => api('PUT', `/servers/${server.id}/config`, { publicAddress: address }))}
      open=${() => run(() => api('POST', `/servers/${server.id}/router/open`))}
      close=${() => run(() => api('POST', `/servers/${server.id}/router/close`))} />
    ${c.address && html`<div class="row"><span class="sub">Give friends:</span><${CopyAddress} address=${c.address} /></div>`}
    ${err && html`<div class="err" style="margin-top:8px">${err}</div>`}
  </section>`;
}
