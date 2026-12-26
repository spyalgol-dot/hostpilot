import { html, useState, useEffect } from './words.js';
import { api } from './api.js';
import { Icon } from './icons.js';

const STATES = { on: ['running', 'On'], connecting: ['', 'Connecting…'], stuck: ['stopped', 'Not working'], off: ['', 'Not set up'] };

/** While the bot connects its state changes by itself: asks again every 2 seconds until it's settled. */
function useBot() {
  const [bot, setBot] = useState(null);
  const load = () => api('GET', '/discord').then(setBot).catch(() => {});
  useEffect(() => { load(); }, []);
  const settled = !bot || bot.state !== 'connecting' && (bot.state !== 'on' || bot.guilds.length > 0);
  useEffect(() => {
    if (settled) return;
    const t = setInterval(load, 2000);
    return () => clearInterval(t);
  }, [settled]);
  return [bot, setBot];
}

const Step = ({ done, n, children }) => html`<div class=${`setup-step ${done ? 'done' : ''}`}>
  <span class="setup-tick">${done ? html`<${Icon} name="check" size=${13} />` : n}</span><span class="grow">${children}</span></div>`;

/** Setup page: make the bot once (free), paste its token, add it to your Discord. */
export function DiscordBotCard() {
  const [bot, setBot] = useBot();
  const [token, setToken] = useState('');
  const [busy, setBusy] = useState(false);
  const [err, setErr] = useState('');
  const run = async (how, path, body) => {
    setErr(''); setBusy(true);
    try { setBot(await api(how, path, body)); return true; } catch (e) { setErr(e.message); return false; } finally { setBusy(false); }
  };
  if (!bot) return null;
  const [look, word] = STATES[bot.state] || STATES.off;
  const inside = bot.guilds.length > 0;
  return html`<section class="card setup-card" id="discord-bot">
    <h3><${Icon} name="chat" /> Discord bot<span class=${`pill ${look}`}>${word}</span></h3>
    <p class="sub">Your own bot, for free: friends type /status, /players or /start in Discord, and the game's chat and a channel's chat become one.
      It runs on this PC and only answers while HostPilot is open.</p>
    ${!bot.hasToken ? html`
      <${Step} n="1">Open <a href="https://discord.com/developers/applications" target="_blank" rel="noreferrer">Discord's developer page</a>, press New Application and give it a name, like your server's.</${Step}>
      <${Step} n="2">Open Bot on the left. Turn on Message Content Intent, so it can carry chat into the game, and save.</${Step}>
      <${Step} n="3">On the same page press Reset Token, then Copy, and paste it here. Treat it like a password.</${Step}>
      <form class="row" style="margin-top:10px" onSubmit=${async e => { e.preventDefault(); if (await run('PUT', '/discord', { token })) setToken(''); }}>
        <input type="password" autocomplete="off" class="grow" aria-label="Bot token" placeholder="The bot's token" value=${token} onInput=${e => setToken(e.target.value)} />
        <button class="btn primary" disabled=${busy || !token.trim()}>${busy ? 'Connecting…' : 'Connect'}</button>
      </form>` : html`
      <${Step} done=${bot.state === 'on'} n="1">${bot.state === 'on' ? html`Connected as <b translate="no">${bot.name}</b>` : bot.state === 'stuck' ? 'It could not connect' : 'Connecting to Discord'}</${Step}>
      <${Step} done=${inside} n="2">${inside ? `In ${bot.guilds.map(g => g.name).join(', ')}` : 'Add it to your Discord with the button below'}</${Step}>
      <${Step} done=${bot.linked.length > 0} n="3">${bot.linked.length ? `Follows ${bot.linked.map(l => l.name).join(', ')}` : "Pick a channel in each server's settings, under Discord"}</${Step}>
      ${bot.note && html`<p class="warn-note">${bot.note}</p>`}
      <label class="check"><input type="checkbox" checked=${bot.anyoneStarts} disabled=${busy} onChange=${e => run('PUT', '/discord', { anyoneStarts: e.target.checked })} />
        <span>Everyone in the channel may start a server<small>Stopping and restarting always need the Manage Server permission in Discord.</small></span></label>
      <div class="row">
        ${bot.addLink && html`<a class=${`btn ${inside ? '' : 'primary'}`} href=${bot.addLink} target="_blank" rel="noreferrer"><${Icon} name="external" size=${14} /> ${inside ? 'Add to another Discord' : 'Add to your Discord'}</a>`}
        ${bot.state !== 'on' && html`<button class="btn" disabled=${busy} onClick=${() => run('POST', '/discord/again')}>Try again</button>`}
        <button class="btn ghost" disabled=${busy} onClick=${() => run('DELETE', '/discord')}>${bot.state === 'stuck' ? 'Use another token' : 'Disconnect'}</button></div>`}
    ${err && html`<div class="err" key="err">${err}</div>`}
  </section>`;
}

/** A server's Discord: the channel the bot links it to, or a plain webhook for people without a bot. */
export function DiscordCard({ server }) {
  const [cfg, setCfg] = useState(null);
  const [bot] = useBot();
  const [url, setUrl] = useState('');
  const [msg, setMsg] = useState('');
  const [err, setErr] = useState('');
  useEffect(() => { api('GET', `/servers/${server.id}/config`).then(c => { setCfg(c); setUrl(c.discordWebhook || ''); }).catch(() => {}); }, [server.id]);
  if (!cfg || !bot) return null;
  const run = async (f, done) => {
    setErr(''); setMsg('');
    try { await f(); setMsg(done); } catch (e) { setErr(e.message); }
  };
  const save = patch => run(async () => { await api('PUT', `/servers/${server.id}/config`, patch); setCfg(c => ({ ...c, ...patch })); }, 'Saved.');
  const link = cfg.discord;
  const set = patch => run(async () => { const r = await api('PUT', `/servers/${server.id}/discord-link`, patch); setCfg(c => ({ ...c, discord: r.discord })); }, 'Saved.');
  const pick = v => { const [guild, channel] = v.split('/'); return set(channel ? { ...link, guild, channel } : {}); };
  const known = link && bot.guilds.some(g => g.channels.some(c => c.id === link.channel));
  const minecraft = !server.game || server.game === 'minecraft';
  return html`<div class="card"><h3>Discord</h3>
    ${bot.hasToken ? html`
      <label class="field"><span>Channel for this server</span>
        <select value=${link ? `${link.guild}/${link.channel}` : ''} onChange=${e => pick(e.target.value)}>
          <option value="">None</option>
          ${link && !known && html`<option value=${`${link.guild}/${link.channel}`}>${bot.state === 'on' ? "A channel the bot can't see" : 'The channel you picked'}</option>`}
          ${bot.guilds.map(g => html`<optgroup label=${g.name}>${g.channels.map(c => html`<option value=${`${g.id}/${c.id}`}>#${c.name}</option>`)}</optgroup>`)}
        </select></label>
      ${bot.state === 'on' && bot.guilds.length === 0 && html`<p class="sub">Your bot isn't in a Discord yet. <a href=${bot.addLink} target="_blank" rel="noreferrer">Add it to yours</a>, then pick a channel.</p>`}
      ${bot.state !== 'on' && html`<p class="warn-note">${bot.note || 'The bot is connecting to Discord.'}</p>`}
      ${link && html`<div>
        ${minecraft && html`<label class="check"><input type="checkbox" checked=${link.chat} onChange=${e => set({ ...link, chat: e.target.checked })} />
          <span>Carry chat both ways<small>What's said in the channel shows in the game, and the other way round. Whispers stay private.</small></span></label>
        <label class="check"><input type="checkbox" checked=${link.joins} onChange=${e => set({ ...link, joins: e.target.checked })} />
          <span>Post joins, leaves and deaths</span></label>`}
        <label class="check"><input type="checkbox" checked=${link.address} onChange=${e => set({ ...link, address: e.target.checked })} />
          <span>Show the address in /status<small>Everyone in that Discord can see it. With opened router ports it's your home's own address.</small></span></label>
        <button class="btn" disabled=${bot.state !== 'on'} onClick=${() => run(() => api('POST', `/servers/${server.id}/discord-link/test`), 'Sent a message to the channel.')}>Send a test message</button></div>`}`
    : html`<div class="list-item"><div class="grow"><b>A bot of your own</b><div class="sub">Friends can start the server and chat with the game from Discord. Free, set up once.</div></div>
        <button class="btn small" onClick=${() => dispatchEvent(new CustomEvent('hp-setup'))}>Set it up</button></div>`}
    <details class="setup-more" open=${!!cfg.discordWebhook && !link}><summary>${link ? 'Webhook (used while the bot is off)' : 'Only messages, no bot'}</summary>
      <label class="field"><span>Webhook URL (Discord channel settings → Integrations → Webhooks → Copy URL)</span>
        <div class="row"><input type="text" class="grow" value=${url} onInput=${e => setUrl(e.target.value)} placeholder="https://discord.com/api/webhooks/…" />
          <button class="btn" onClick=${() => save({ discordWebhook: url.trim() })}>Save</button>
          <button class="btn" onClick=${() => run(() => api('POST', `/servers/${server.id}/discord-test`), 'Sent a test message.')}>Test</button></div></label>
      <label class="check"><input type="checkbox" checked=${cfg.discordJoins} onChange=${e => save({ discordJoins: e.target.checked })} />
        <span>Also post joins, leaves and deaths<small>Server up, down and crashes are always posted.</small></span></label></details>
    ${err && html`<div class="err" key="err">${err}</div>`}${msg && html`<div class="ok" key="ok">${msg}</div>`}
  </div>`;
}
