import { html, useState, useEffect } from './vendor/preact-htm.js';
import { api } from './api.js';
import { Icon } from './icons.js';

const ORDERS = [
  ['come here / follow me', 'comes to you, or follows you around'],
  ['stop', 'stays where it is'],
  ['mine iron', 'any ore: coal, iron, gold, diamonds…'],
  ['chop trees / farm', 'gets wood or harvests crops'],
  ['guard me', 'fights the mobs around you'],
  ['build a house', 'any Autopilot building'],
  ['give me bread', 'hands you something it has'],
  ['go home / leave', 'back to its base, or logs off'],
];

/**
 * The AI Bot player: a tiny second game on this PC that joins as "Bot" and plays with everyone.
 * One Bot, one server at a time: picking a server here is what the per-server "bot" switch in the backend stores.
 */
export function BotDialog({ servers, onClose }) {
  const current = servers.find(s => s.bot);
  const probe = current || servers[0];
  const [info, setInfo] = useState(null);
  const [form, setForm] = useState(null);
  const [busy, setBusy] = useState('');
  const [err, setErr] = useState('');
  const load = () => probe && api('GET', `/servers/${probe.id}/bot`)
    .then(b => { setInfo(b); if (b.installed) setForm(f => f || b.settings); }).catch(e => setErr(e.message));
  useEffect(() => { load(); }, [current?.id, current?.botPlaying, current?.state]);
  useEffect(() => {
    const k = e => e.key === 'Escape' && onClose();
    addEventListener('keydown', k);
    return () => removeEventListener('keydown', k);
  }, []);

  const act = async (what, f) => { setBusy(what); setErr(''); try { await f(); await load(); } catch (e) { setErr(e.message); } finally { setBusy(''); } };
  const pick = id => act('pick', () => id
    ? api('POST', `/servers/${id}/bot`, { on: true })
    : current && api('POST', `/servers/${current.id}/bot`, { on: false }));
  const save = () => act('save', async () => setForm(await api('PUT', '/bot/settings', form)));
  const set = (k, v) => setForm(f => ({ ...f, [k]: v }));
  const name = info?.name || 'Bot';
  const status = !current ? 'Off. Pick a server and the Bot joins whenever someone plays on it.'
    : current.botPlaying ? `${name} is playing on ${current.name}. Its game closes when nobody else is on and reopens when someone joins.`
    : current.state === 'running' ? `${name} joins ${current.name} when someone's online. If it was told to leave, or the PC was short on memory, bring it back.`
    : `${name} joins ${current.name} when it's running and someone's online.`;

  return html`<div class="backdrop" onClick=${e => e.target === e.currentTarget && onClose()}>
    <div class="modal wide" role="dialog" aria-label="Bot player"><h2>Bot player</h2>
      <p class="sub" style="margin-top:-8px">An AI player that does what you ask in chat and builds its own base in between. It runs as a tiny, minimized game on this PC, on the built-in graphics so your own game keeps the graphics card.</p>
      ${info && !info.installed ? html`<div class="conn-verdict warn">The Bot isn't set up on this PC. It comes from the Autopilot project (gradlew botLauncher).</div>` : html`
        <label class="field"><span>Plays on</span>
          <select value=${current?.id || ''} disabled=${!!busy} onChange=${e => pick(e.target.value)}>
            <option value="">Nobody (Bot off)</option>
            ${servers.map(s => html`<option value=${s.id} disabled=${!s.cracked}>${s.name}${s.cracked ? '' : ' (needs Minecraft accounts)'}</option>`)}
          </select>
          <small>${busy === 'pick' ? 'Working…' : status}</small></label>
        ${current && current.state === 'running' && !current.botPlaying && html`<button class="btn small" disabled=${!!busy} onClick=${() => pick(current.id)}><${Icon} name="enter" size=${14} /> Bring it back</button>`}
        ${servers.some(s => !s.cracked) && html`<p class="sub" style="font-size:12.5px">Servers that check Minecraft accounts can't have the Bot: it has no account. Turning on "Allow TLauncher players" in a server's Settings fixes that.</p>`}
        ${current && info?.conflict && html`<div class="conn-verdict warn" style="margin-top:8px">A script on ${current.name} also answers "@bot", so everyone gets two answers. Switch it off on that server's Scripts tab.</div>`}`}
      ${err && html`<div class="err">${err}</div>`}
      ${info?.installed && html`
        <details class="conn-more"><summary>What to say to it</summary>
          <p class="sub" style="margin:6px 0">Start with "bot" or "@bot", like <code>bot mine iron</code>. Anything else gets an answer from the AI.</p>
          <ul>${ORDERS.map(([say, does]) => html`<li><code>bot ${say}</code>: ${does}</li>`)}</ul>
        </details>
        ${form && html`<details class="conn-more"><summary>Bot settings</summary>
          <label class="field" style="margin-top:8px"><span>AI model</span>
            <input type="text" list="bot-models" value=${form.model} onInput=${e => set('model', e.target.value)} />
            <datalist id="bot-models">${info.models.map(m => html`<option value=${m} />`)}</datalist>
            <small>An Ollama model on this PC. qwen2.5:1.5b is light (1 GB) and answers in about 2 s; bigger models are a bit smarter but need 3+ GB free beside your game, or the Bot can't think.</small></label>
          <label class="check"><input type="checkbox" checked=${form.ownThing} onChange=${e => set('ownThing', e.target.checked)} />
            <span>Does its own thing when nobody needs it<small>Gets wood and tools, builds its house, mines iron and diamonds.</small></span></label>
          <label class="check"><input type="checkbox" checked=${form.fast} onChange=${e => set('fast', e.target.checked)} />
            <span>Turbo<small>Mines and builds much faster than a person.</small></span></label>
          <label class="check"><input type="checkbox" checked=${form.gpu} onChange=${e => set('gpu', e.target.checked)} />
            <span>The AI may use the graphics card<small>Only while you're not playing; with your game open it sticks to the processor.</small></span></label>
          <label class="field"><span>Close its game after this many minutes alone</span>
            <input type="number" min="0" max="120" value=${form.leaveAloneMinutes} onInput=${e => set('leaveAloneMinutes', +e.target.value)} />
            <small>Frees about 2.5 GB and lets the server sleep; it comes back when someone joins. 0 = never.</small></label>
          <button class="btn" disabled=${!!busy} onClick=${save}>${busy === 'save' ? 'Saving…' : 'Save'}</button>
          ${current?.botPlaying && html`<span class="sub" style="margin-left:8px">Saving rejoins the Bot with the new settings (about 30 s).</span>`}
        </details>`}`}
      <div class="foot"><button class="btn ghost" onClick=${onClose}>Close</button></div>
    </div></div>`;
}
