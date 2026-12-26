import { html, useState, useEffect } from './words.js';
import { api } from './api.js';
import { Icon } from './icons.js';
import { CopyAddress } from './games.js';
import { ask } from './ui.js';

const off = server => ['stopped', 'crashed', 'sleeping'].includes(server.state);

/** People the server turned away because they aren't on its list. Shown on every tab: they're waiting. */
export function JoinAsks({ server }) {
  const [busy, setBusy] = useState('');
  const [err, setErr] = useState('');
  const asks = server.asks || [];
  if (!asks.length) return null;
  const answer = async (what, name) => {
    setErr(''); setBusy(name);
    try { await api('POST', `/servers/${server.id}/asks/${what}`, { name }); } catch (e) { setErr(e.message); } finally { setBusy(''); }
  };
  return html`<div class="asks" role="status">
    ${asks.map(a => html`<div class="ask" key=${a.name}>
      <span class="avatar">${a.name.replace('.', '')[0]?.toUpperCase()}</span>
      <span class="grow"><b translate="no">${a.name}</b> wants to join${a.name[0] === '.' ? ' from a phone, tablet or console' : ''}.
        <small>${a.name[0] === '.' || !server.cracked ? 'Let them in only if you know who this is.' : "This server doesn't check accounts, so anyone can use this name. Ask your friend first."}</small></span>
      <button class="btn primary small" disabled=${!!busy} onClick=${() => answer('let-in', a.name)}>Let in</button>
      <button class="btn ghost small" disabled=${!!busy} onClick=${() => answer('no', a.name)}>No</button>
    </div>`)}
    ${err && html`<div class="err" key="err">${err}</div>`}
  </div>`;
}

/** Anyone with the address, or only people the host has said yes to. */
export function JoinRule({ server }) {
  const [busy, setBusy] = useState(false);
  const [err, setErr] = useState('');
  const [ok, setOk] = useState('');
  const pick = async askFirst => {
    if (askFirst === server.asksFirst) return;
    setBusy(true); setErr(''); setOk('');
    try { setOk((await api('PUT', `/servers/${server.id}/join-rule`, { askFirst })).output); } catch (e) { setErr(e.message); } finally { setBusy(false); }
  };
  const row = (value, title, text) => html`<label class=${`conn-option ${server.asksFirst === value ? 'on' : ''}`}>
    <input type="radio" name=${`rule-${server.id}`} checked=${server.asksFirst === value} disabled=${busy} onChange=${() => pick(value)} />
    <span class="grow"><b>${title}</b><small>${text}</small></span></label>`;
  return html`<section class="card">
    <h3><${Icon} name="players" /> Who can join</h3>
    <div class="conn-options" role="radiogroup" aria-label="Who can join">
      ${row(false, 'Anyone with the address', "Friends join straight away. So does anyone they pass the address on to.")}
      ${row(true, 'Ask me first', "Someone new tries to join once and you get a question here. Say yes and they join on their next try.")}
    </div>
    ${ok && html`<div class="ok" key="ok">${ok}</div>`}
    ${err && html`<div class="err" key="err">${err}</div>`}
  </section>`;
}

/** Phones and consoles, voice chat and a live map: each one button to add, with what friends need to know. */
export function ExtrasCard({ server, onJob }) {
  const [list, setList] = useState(null);
  const [agreed, setAgreed] = useState(false);
  const [voice, setVoice] = useState('');
  const [err, setErr] = useState('');
  const load = () => api('GET', `/servers/${server.id}/extras`).then(l => { setList(l); setVoice(l.find(e => e.id === 'voice')?.pasted || ''); }).catch(e => setErr(e.message));
  useEffect(() => { load(); }, [server.id, server.connection, server.publicAddress, server.routerPortsOpen, server.state]);
  const job = async (method, id, body) => { setErr(''); try { onJob(await api(method, `/servers/${server.id}/extras/${id}`, body), load); } catch (e) { setErr(e.message); } };
  const saveVoice = async () => { setErr(''); try { await api('PUT', `/servers/${server.id}/extras/voice/address`, { address: voice }); await load(); } catch (e) { setErr(e.message); } };
  if (!list) return err ? html`<section class="card"><h3>Phones, voice chat and map</h3><div class="err" key="err">${err}</div></section>` : null;
  if (!list.some(e => e.fits || e.on)) return html`<section class="card">
    <h3><${Icon} name="chat" /> Phones, voice chat and map</h3>
    <p class="sub" style="margin:0">These need a Fabric, NeoForge, Paper or Purpur server. You can make one from this world with New server.</p></section>`;
  const canChange = off(server);

  return html`<section class="card">
    <h3><${Icon} name="chat" /> Phones, voice chat and map</h3>
    ${!canChange && html`<p class="sub">Stop the server to add one of these or take it off.</p>`}
    ${list.filter(e => e.fits || e.on).map(e => html`<div class="extra" key=${e.id}>
      <div class="row"><b class="grow">${e.name}</b>
        ${e.on ? html`<span class="badge ok">On</span><button class="btn ghost small" disabled=${!canChange} onClick=${async () => await ask({ title: `Take ${e.name.toLowerCase()} off this server?`, yes: 'Take it off' }) && job('DELETE', e.id)}>Take off</button>`
          : html`<button class="btn small" disabled=${!canChange || (e.needs && !agreed)} onClick=${() => job('POST', e.id, { agreed: !!e.needs && agreed })}>Add</button>`}</div>
      <p class="sub">${e.about}</p>
      ${!e.on && e.needs && html`<label class="check"><input type="checkbox" checked=${agreed} onChange=${x => setAgreed(x.target.checked)} />
        <span>${e.needs} <a href="https://www.minecraft.net/eula" target="_blank" rel="noopener">Read the licence</a></span></label>`}
      ${e.on && e.problem && html`<p class="warn-note">${e.problem}</p>`}
      ${e.on && e.id === 'bedrock' && !e.problem && (e.address ? html`<div class="row"><span class="sub">Address:</span><${CopyAddress} address=${e.address} /><span class="sub">Port:</span><${CopyAddress} address=${String(e.port)} title="Copy the port" /></div>
          <p class="sub">On a phone, tablet or PC: Play, Servers, Add Server.${server.connection === 'tailscale' || !server.connection ? ' Their phone needs Tailscale too.' : ''}${e.local ? ` On your own Wi-Fi the address is ${e.local}.` : ''} An Xbox, PlayStation or Switch can't type an address: a free app on a phone on the same Wi-Fi, like MCCompanion or BridgePlay, shows your server to it.</p>
          ${server.sleepAfterMinutes > 0 && html`<p class="sub">A sleeping server only wakes for Java players, so start it before friends on phones join.</p>`}`
        : html`<p class="sub">Set up how friends join first, and the address shows here.</p>`)}
      ${e.on && e.id === 'bedrock' && e.problem && e.local && html`<p class="sub">On your own Wi-Fi: address ${e.local}, port ${e.port}.</p>`}
      ${e.on && e.id === 'voice' && html`${server.connection === 'playit' && html`<div class="row"><input type="text" class="grow" aria-label="Voice address from playit" placeholder="name.ply.gg:12345" value=${voice} onInput=${x => setVoice(x.target.value)} />
          <button class="btn" onClick=${saveVoice}>Save</button></div><p class="sub">In playit, the tunnel's local port is ${e.port}. It works from the next start.</p>`}
        ${!e.problem && html`<p class="sub">Friends who want to talk install the mod Simple Voice Chat and press V in the game. It's on their invite.</p>`}`}
      ${e.on && e.id === 'map' && html`<div class="row"><a class="btn small" href=${e.local} target="_blank" rel="noopener"><${Icon} name="world" size=${14} /> Open the map</a>
          ${e.address && html`<${CopyAddress} address=${e.address} title="Copy the map's address for friends" />`}</div>
        <p class="sub">${server.state === 'running' ? 'A new map takes a while to draw. It fills in while you play.' : 'The map is up while the server runs.'}</p>`}
    </div>`)}
    ${err && html`<div class="err" key="err">${err}</div>`}
  </section>`;
}
