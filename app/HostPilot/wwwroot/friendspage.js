import { html, useState, useEffect } from './vendor/preact-htm.js';
import { api } from './api.js';
import { Icon } from './icons.js';
import { Switch, ask, say } from './ui.js';
import { isMc, hue } from './lib.js';
import { HowFriendsJoin } from './games.js';
import { ExtrasCard, JoinRule } from './friends.js';

/** Everything about friends getting in, in one place: the address, who may join, and what else they can use. */
export function FriendsPage({ server, onJob }) {
  if (!isMc(server)) return html`<${HowFriendsJoin} server=${server} />`;
  const tailscale = !server.lobby && (!server.connection || server.connection === 'tailscale');
  return html`<div class="cols">
    <div class="col"><${HowFriendsJoin} server=${server} />${tailscale && html`<${Connection} server=${server} />`}</div>
    <div class="col"><${JoinRule} server=${server} />${!server.lobby && html`<${Accounts} server=${server} onJob=${onJob} />`}<${ExtrasCard} server=${server} onJob=${onJob} /></div>
  </div>`;
}

/** Whether Minecraft accounts are checked, and what keeps names safe when they aren't. Every change counts at once. */
function Accounts({ server, onJob }) {
  const [config, setConfig] = useState(null);
  const [busy, setBusy] = useState(false);
  const [err, setErr] = useState('');
  useEffect(() => { api('GET', `/servers/${server.id}/config`).then(setConfig).catch(e => setErr(e.message)); }, [server.id]);
  const stopped = server.state === 'stopped' || server.state === 'crashed';
  const save = async patch => {
    setErr('');
    try { await api('PUT', `/servers/${server.id}/config`, patch); setConfig(c => ({ ...c, ...patch })); say('Saved.'); } catch (e) { setErr(e.message); }
  };
  const allow = async on => {
    const yes = await ask(on
      ? { title: 'Let TLauncher players in?', yes: 'Let them in', body: "The server stops checking Minecraft accounts, so it only stays safe on a private network like Tailscale.\n\nEveryone gets a new player ID. HostPilot makes a backup and then moves everyone's items, home and progress to it." }
      : { title: 'Only allow Minecraft accounts?', yes: 'Only accounts', body: "Friends who use TLauncher can't join any more.\n\nEveryone gets a new player ID. HostPilot makes a backup and then moves everyone's items, home and progress to it." });
    if (!yes) return;
    setErr(''); setBusy(true);
    try {
      await api('PUT', `/servers/${server.id}/properties`, { 'online-mode': on ? 'false' : 'true' });
      // Without Minecraft logins nobody's skin shows, so letting TLauncher players in brings skins along.
      if (on && server.loader === 'fabric' && !config?.skins) await save({ skins: true });
      onJob(await api('POST', `/servers/${server.id}/migrate-ids`, { toOffline: on }));
    } catch (e) { setErr(e.message); } finally { setBusy(false); }
  };
  return html`<section class="card">
    <h3><${Icon} name="shield" /> Accounts</h3>
    <${Switch} checked=${server.cracked} disabled=${busy || !stopped} onChange=${allow} label="Let TLauncher players in"
      hint=${stopped ? 'Friends without a Minecraft account can join under any name. HostPilot asks before it changes anything.' : 'Stop the server to change this.'} />
    ${server.cracked && config && html`
      <${Switch} checked=${config.tailscaleOnly} onChange=${v => save({ tailscaleOnly: v })} label="Only people on your Tailscale" hint="Keeps strangers out, who could otherwise join under any name." />
      <${Switch} checked=${config.lockNames} onChange=${v => save({ lockNames: v })} label="Lock each name to its owner" hint="The first Tailscale account a name joins from owns it, so nobody can play as you or a friend. Unlock a name on the Players page." />
      <p class="sub" style="margin:8px 0 0">These two work when friends join over Tailscale.${server.fromConsole ? ' On this kind of server HostPilot checks right after someone joins, so a wrong name is in the world for a second or two before it is removed.' : ''}</p>`}
    ${err && html`<div class="err" key="err">${err}</div>`}
  </section>`;
}

/** Can friends reach this PC directly (low ping), or only through a Tailscale relay, and what helps either way. */
function Connection({ server }) {
  const [ts, setTs] = useState(null);
  const [check, setCheck] = useState(null);
  const [busy, setBusy] = useState(false);
  const [tuned, setTuned] = useState(null);
  const load = async fresh => {
    setBusy(true);
    try {
      const t = await api('GET', '/tailscale');
      setTs(t);
      if (t.installed) setCheck(await api('GET', `/tailscale/check${fresh ? '?fresh=true' : ''}`));
    } catch { /* shown as unknown */ } finally { setBusy(false); }
  };
  useEffect(() => { load(false); }, []);
  const tune = async () => { setTuned('working'); setTuned(await api('POST', `/servers/${server.id}/relay-tune`).catch(e => [e.message])); };
  if (!ts) return null;
  return html`<section class="card">
    <h3><${Icon} name="link" /> Friends' connection</h3>
    ${!ts.installed ? html`<p class="sub" style="margin:0">Install <a href="https://tailscale.com/download" target="_blank" rel="noopener">Tailscale</a> so friends can join with low ping and no port forwarding.</p>`
      : !ts.running ? html`<p class="sub">Tailscale isn't connected, so friends can't reach this PC right now.</p>
          <button class="btn primary" onClick=${() => api('POST', '/tailscale/open').then(() => setTimeout(() => load(true), 8000))}>Open Tailscale</button>`
      : html`
        ${!check && html`<div class="skeleton" aria-busy="true" aria-label="Checking the connection"></div>`}
        ${check && html`<div class=${`conn-verdict ${check.good ? 'good' : 'warn'}`}>${check.verdict}</div>`}
        ${check?.sharedAddress && html`<details class="conn-more"><summary>What can I do?</summary>
          <ul>
            <li><b>Keep the relay</b> (now): it works; friends just have more ping. "Smooth over relay" below makes it steadier.</li>
            <li><b>Your own relay</b> (free): a Tailscale "peer relay" on a free Oracle Cloud server in Johannesburg. Steadier than the shared one.</li>
            <li><b>Ask your internet provider</b> for a public IPv4 address, or IPv6: then friends connect directly.</li>
          </ul></details>`}
        ${check?.nearestRelay && html`<p class="sub" style="margin:8px 0 0">Relayed friends go through Tailscale's ${check.nearestRelay} relay${check.relayMs ? ` (${Math.round(check.relayMs)} ms from you)` : ''}. HostPilot keeps nudging them onto a direct path while they play.</p>`}
        ${check && !check.good && html`<div class="tune">
          <button class="btn" disabled=${tuned === 'working'} onClick=${tune}><${Icon} name="bolt" /> ${tuned === 'working' ? 'Tuning…' : 'Smooth over relay'}</button>
          <span class="sub">Sends less data per player, so the relay stutters less. Only lowers settings; restart to apply.</span>
          ${Array.isArray(tuned) && html`<ul class="tune-list">${tuned.length ? tuned.map(t => html`<li>${t}</li>`) : html`<li>Already tuned: nothing to change.</li>`}</ul>`}
        </div>`}
        <${Friends} firewall=${check?.firewall} />
        <button class="btn ghost small" style="margin-top:10px" disabled=${busy} onClick=${() => load(true)}><${Icon} name="restart" size=${14} /> ${busy ? 'Checking…' : 'Check again'}</button>`}
  </section>`;
}

/** Friends online on Tailscale, direct or relayed, with a button that keeps trying until it's direct. */
function Friends({ firewall }) {
  const [peers, setPeers] = useState(null);
  const [tries, setTries] = useState({}); // ip → 'trying' | { direct, via }
  const [all, setAll] = useState(false);
  const load = () => api('GET', '/tailscale/peers').then(setPeers).catch(() => {});
  useEffect(() => { load(); }, []);
  const force = async ip => {
    setTries(t => ({ ...t, [ip]: 'trying' }));
    const r = await api('POST', '/tailscale/direct', { path: ip }).catch(() => ({ direct: false }));
    setTries(t => ({ ...t, [ip]: r }));
    load();
  };
  if (!peers?.length) return null;
  const failed = Object.values(tries).some(r => r && r !== 'trying' && !r.direct);
  return html`<div class="friends">
    <div class="mini-label">On Tailscale now</div>
    ${(all ? peers : peers.slice(0, 4)).map(p => { const t = tries[p.ip]; return html`<div class="friend">
      <span class="avatar small" style=${`--h:${hue(p.user)}`}>${p.user[0]?.toUpperCase()}</span>
      <span class="grow">${p.user}<div class="sub">${t === 'trying' ? 'Trying to connect directly… (up to 30 s)'
        : t ? (t.direct ? `Direct now: ${t.via}` : `Still relayed${t.via ? `: ${t.via}` : ''}`)
        : p.direct ? 'Direct' : `Relayed through ${p.relay || 'Tailscale'}`}</div></span>
      ${!p.direct && html`<button class="btn small" disabled=${t === 'trying'} onClick=${() => force(p.ip)}>Connect directly</button>`}
    </div>`; })}
    ${peers.length > 4 && html`<button class="btn ghost small" style="justify-self:start" onClick=${() => setAll(a => !a)}>${all ? 'Show fewer' : `Show all ${peers.length}`}</button>`}
    ${failed && html`<div class="conn-verdict warn" style="margin-top:8px">
      Direct didn't work. ${firewall ? html`If <b>${firewall}</b>'s firewall is on, allow <code>tailscaled.exe</code> in it.` : ''}
      With a shared internet address (above), a direct path only works to friends whose own internet isn't shared.</div>`}
  </div>`;
}
