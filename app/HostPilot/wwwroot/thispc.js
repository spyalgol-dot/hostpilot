import { html, useState, useEffect } from './words.js';
import { api } from './api.js';
import { Icon } from './icons.js';

/** What HostPilot asks of this PC: coming back after a restart, and staying awake while friends play. */
export function ThisPcCard() {
  const [pc, setPc] = useState(null);
  const [err, setErr] = useState('');
  const [hook, setHook] = useState(null);
  useEffect(() => { api('GET', '/this-pc').then(setPc).catch(e => setErr(e.message)); }, []);
  const save = async change => {
    setErr('');
    try { setPc(await api('PUT', '/this-pc', change)); } catch (e) { setErr(e.message); }
  };
  if (!pc && !err) return null;
  return html`<section class="card setup-card">
    <h3><${Icon} name="restart" /> This PC</h3>
    ${err && html`<div class="alert">${err}</div>`}
    ${pc && html`
      <label class="check"><input type="checkbox" checked=${pc.comeBack} onChange=${e => save({ comeBack: e.target.checked })} />
        <span>Bring servers back when this PC restarts
          <small>${pc.windows ? "HostPilot opens with Windows, as an icon by the clock, and starts the servers that were on. That happens once you've signed in to Windows."
            : 'HostPilot starts with this computer, and then the servers that were on when it went down.'}</small></span></label>
      ${pc.blocked && html`<div class="alert">Windows won't open HostPilot: it's switched off in Task Manager, under Startup apps. Turn it on there.</div>`}
      ${pc.windows && html`<label class="check"><input type="checkbox" checked=${pc.notify} onChange=${e => save({ notify: e.target.checked })} />
        <span>Tell me when something goes wrong
          <small>A Windows notification when a server crashes, a backup fails or a drive is nearly full.</small></span></label>
      <label class="check"><input type="checkbox" checked=${pc.alerts || hook !== null} onChange=${e => { setHook(e.target.checked ? '' : null); if (!e.target.checked && pc.alerts) save({ alertHook: '' }); }} />
        <span>Tell me on my phone too
          <small>Sends the same warnings to a Discord channel of yours, so Discord shows them on your phone. Use a channel only you can see.</small></span></label>
      ${hook !== null && !pc.alerts && html`<div class="row"><input type="password" class="grow" aria-label="Discord webhook URL" placeholder="https://discord.com/api/webhooks/…" value=${hook} onInput=${e => setHook(e.target.value)} />
        <button class="btn" disabled=${!hook.trim()} onClick=${() => save({ alertHook: hook })}>Save and send a test</button></div>
        <p class="sub">In Discord: the channel's settings, Integrations, Webhooks, New webhook, Copy URL.</p>`}
      <label class="field" style="margin-top:14px"><span>Keep this PC awake</span>
        <select value=${pc.keepAwake} onChange=${e => save({ keepAwake: e.target.value })}>
          <option value="players">While someone plays on a Minecraft server</option>
          <option value="on">While any server is on, so friends can always join</option>
          <option value="off">Never: Windows decides</option>
        </select></label>
      <p class="sub" style="margin-top:8px">The screen still turns off, and closing the lid or pressing Sleep still works.</p>`}`}
  </section>`;
}
