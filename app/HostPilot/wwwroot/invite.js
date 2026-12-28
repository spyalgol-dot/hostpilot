import { html, useState, useEffect } from './words.js';
import { api } from './api.js';
import { copyText, openResult } from './pc.js';
import { Icon } from './icons.js';
import { Backdrop } from './ui.js';

// What only the host can look up, for the ways of connecting that need more than the address.
const KEYS = {
  tailscale: { label: 'Tailscale share link', placeholder: 'https://login.tailscale.com/admin/invite/…',
    how: html`On <a href="https://login.tailscale.com/admin/machines" target="_blank" rel="noopener">Tailscale's machines page</a>, open the ⋯ menu next to this PC, choose Share and copy the link. Without it, the invite asks your friend for their email instead.` },
  zerotier: { label: 'ZeroTier network ID', placeholder: '16 letters and digits',
    how: html`It's at the top of your network on <a href="https://my.zerotier.com" target="_blank" rel="noopener">my.zerotier.com</a>. Tick Auth there once your friend has joined.` },
  radmin: { label: 'Radmin VPN network name', placeholder: 'my-friends', how: 'Send the password yourself: it stays out of the invite.' },
};

/** Everything a friend has to do to join, as a message to paste or a page to send. Nothing is sent from here. */
export function InviteDialog({ server, onClose, onJob }) {
  const [inv, setInv] = useState(null);
  const [key, setKey] = useState('');
  const [err, setErr] = useState('');
  const [note, setNote] = useState('');
  const [link, setLink] = useState(null), [file, setFile] = useState(false); // null while the project's website isn't there: then nobody hears about links
  const load = () => {
    api('GET', `/servers/${server.id}/invite/link`).then(r => { setLink(r.link); setFile(r.file); }).catch(() => setLink(null));
    return api('GET', `/servers/${server.id}/invite`).then(r => { setInv(r); setKey(r.key || ''); }).catch(e => setErr(e.message));
  };
  useEffect(() => { load(); }, [server.id, server.connection]);
  const run = async f => { setErr(''); setNote(''); try { await f(); } catch (e) { setErr(e.message); } };
  const saveKey = () => run(async () => { await api('PUT', `/servers/${server.id}/invite`, { key }); await load(); });
  const copy = () => run(async () => { await copyText(inv.message); setNote('Copied. Paste it to your friend in any chat app.'); });
  const copyLink = () => run(async () => {
    await copyText(link);
    setNote(inv.needsMods && !file ? 'Link copied. Friends also need the mod file: Make the page gives you that one.' : 'Link copied. Paste it to your friend in any chat app.');
  });
  const page = () => run(async () => { onJob(await api('POST', `/servers/${server.id}/invite`), null, dir => openResult(dir)); onClose(); });
  const ask = inv && KEYS[inv.connection];
  const unsaved = !!ask && key.trim() !== (inv.key || '');
  return html`<${Backdrop} onClose=${onClose}><div class="modal" role="dialog" aria-label="Invite a friend"><h2>Invite a friend</h2>
    ${!inv && !err && html`<div class="skeleton" aria-busy="true" aria-label="Writing the steps"></div>`}
    ${inv && html`
      ${inv.missing && html`<div class="alert">${inv.missing}</div>`}
      ${ask && html`<label class="field"><span>${ask.label}</span><div class="row">
          <input type="text" class="grow" value=${key} placeholder=${ask.placeholder} onInput=${e => setKey(e.target.value)} onKeyDown=${e => e.key === 'Enter' && unsaved && saveKey()} />
          <button class="btn" disabled=${!unsaved} onClick=${saveKey}>Save</button></div>
        <small>${ask.how}</small></label>`}
      <p class="sub" style="margin-bottom:6px">Your friend gets these steps:</p>
      <ol class="conn-steps invite-steps">${inv.steps.map(s => html`<li><b>${s.title}</b><div class="sub">${s.text}</div>
        ${s.copy && html`<code>${s.copy}</code>`}${s.link && html`<code>${s.link}</code>`}</li>`)}</ol>
      ${inv.phone.length > 0 && html`<p class="sub" style="margin-bottom:6px">On a phone, tablet or console instead:</p>
        <ol class="conn-steps invite-steps">${inv.phone.map(s => html`<li><b>${s.title}</b><div class="sub">${s.text}</div>${s.copy && html`<code>${s.copy}</code>`}</li>`)}</ol>`}
      ${(inv.hasPassword || inv.key) && html`<p class="sub">Whoever has this invite can get in, so send it only to people you want on the server.</p>`}
      ${inv.needsMods && (link && file ? html`<p class="sub">Friends need the server's mods. The link and the page both bring them.</p>` : html`<p class="sub">Friends need the server's mods. The page brings them.</p>`)}`}
    ${err && html`<div class="err" key="err">${err}</div>`}
    ${note && html`<div class="ok" role="status">${note}</div>`}
    <div class="foot"><button class="btn ghost" onClick=${onClose}>Close</button>
      <button class="btn" disabled=${!inv || !!inv.missing || unsaved} onClick=${copy}><${Icon} name="copy" size=${14} /> Copy as a message</button>
      <button class=${`btn ${link ? '' : 'primary'}`} disabled=${!inv || !!inv.missing || unsaved} onClick=${page}>Make the page</button>
      ${link && html`<button class="btn primary" disabled=${!inv || !!inv.missing || unsaved} onClick=${copyLink}>Copy a link</button>`}</div>
  </div><//>`;
}
