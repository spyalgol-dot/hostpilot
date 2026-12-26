import { html, useState, useEffect } from './vendor/preact-htm.js';
import { api } from './api.js';
import { pc } from './pc.js';
import { Icon } from './icons.js';
import { ThisPcCard } from './thispc.js';
import { DiscordBotCard } from './discord.js';

/**
 * Setup & extras: everything optional HostPilot can use, whether this PC has it, and one button to get it.
 * All of it is free. The AI runs on this PC (Ollama); nothing is sent anywhere.
 */
export function SetupPage({ onJob, onAsk, onChanged }) {
  const [info, setInfo] = useState(null);
  const [err, setErr] = useState('');
  const [busy, setBusy] = useState('');
  const load = () => api('GET', '/setup').then(i => { setInfo(i); onChanged?.(i.missing); }).catch(e => setErr(e.message));
  useEffect(() => { load(); }, []);
  const job = async (key, path, body) => {
    setErr(''); setBusy(key);
    try { onJob(await api('POST', path, body), () => { setBusy(''); load(); }); }
    catch (e) { setErr(e.message); setBusy(''); }
  };
  const act = async (key, f) => {
    setErr(''); setBusy(key);
    try { await f(); await load(); } catch (e) { setErr(e.message); } finally { setBusy(''); }
  };

  return html`<main class="main">
    <header class="head"><div class="head-row">
      <span class="setup-mark"><${Icon} name="toolbox" size=${22} /></span>
      <div class="head-title"><h1>Setup & extras</h1>
        <div class="head-meta"><span class="meta-chip">Everything here is free</span>
          ${info && html`<span class="meta-chip">${info.missing ? `${info.missing} to set up` : 'All set'}</span>`}</div></div>
    </div>
    ${err && html`<div class="alert">${err}</div>`}</header>
    <div class="body setup">
      ${!info ? html`<p class="sub">Checking this PC…</p>` : html`
        <${ThisPcCard} />
        <${AiCard} ai=${info.ai} busy=${busy} job=${job} act=${act} onAsk=${onAsk} />
        ${pc.windows && html`<${BotCard} bot=${info.bot} busy=${busy} act=${act} />`}
        <${FriendsCard} ts=${info.tailscale} />
        <${DiscordBotCard} />
        <${DownloadsCard} java=${info.java} steamCmd=${info.steamCmd} />`}
    </div>
  </main>`;
}

const Step = ({ done, children }) => html`<div class=${`setup-step ${done ? 'done' : ''}`}>
  <span class="setup-tick">${done ? html`<${Icon} name="check" size=${13} />` : ''}</span><span class="grow">${children}</span></div>`;

function AiCard({ ai, busy, job, act, onAsk }) {
  const [custom, setCustom] = useState('');
  const pull = m => job(`pull:${m}`, '/setup/ai/pull', { model: m });
  const pick = m => act(`pick:${m}`, () => api('PUT', '/assistant/settings', { model: m }));
  const downloaded = new Set(ai.models.map(m => m.name));
  return html`<section class="card setup-card">
    <h3><${Icon} name="sparkle" /> Free AI on this PC<span class=${`pill ${ai.assistantReady ? 'running' : ''}`}>${ai.assistantReady ? 'Ready' : ai.running ? 'Needs a model' : ai.installed ? 'Not running' : 'Not set up'}</span></h3>
    <p class="sub">Powers the assistant (it helps you set up and fix servers), the "ai" in scripts, and the Bot's brain.
      It's <a href="https://ollama.com" target="_blank" rel="noreferrer">Ollama</a>, free and open source, and it runs on your own PC, so nothing you ask leaves it.</p>
    <${Step} done=${ai.installed}>Install Ollama${ai.version ? ` (version ${ai.version})` : ''}</${Step}>
    <${Step} done=${ai.running}>Start it (HostPilot starts it when needed)</${Step}>
    <${Step} done=${ai.assistantReady}>Download the assistant's model, ${ai.assistantModel}</${Step}>
    <div class="row" style="margin-top:12px">
      ${!ai.installed && html`<button class="btn primary" disabled=${!!busy} onClick=${() => job('install', '/setup/ai/install')}>
        <${Icon} name="download" /> ${busy === 'install' ? 'Setting up…' : 'Set up free AI'}</button>
        <span class="sub">About 1 GB from ollama.com, then a 1 GB model.</span>`}
      ${ai.installed && !ai.running && html`<button class="btn primary" disabled=${!!busy} onClick=${() => act('start', () => api('POST', '/setup/ai/start'))}>
        <${Icon} name="play" size=${14} /> ${busy === 'start' ? 'Starting…' : 'Start the AI'}</button>`}
      ${ai.running && !ai.assistantReady && html`<button class="btn primary" disabled=${!!busy} onClick=${() => pull(ai.assistantModel)}>
        <${Icon} name="download" /> ${busy === `pull:${ai.assistantModel}` ? 'Downloading…' : `Download ${ai.assistantModel}`}</button>`}
      ${ai.assistantReady && html`<button class="btn primary" onClick=${() => onAsk()}><${Icon} name="sparkle" /> Ask the assistant</button>`}
    </div>
    ${ai.installed && html`<details class="setup-more"><summary>Models (${ai.models.length} downloaded)</summary>
      <div class="setup-models">
        ${ai.suggested.map(m => html`<div class="list-item">
          <div class="grow"><b>${m.name}</b> <span class="sub">${m.size}</span><div class="sub">${m.note}</div></div>
          ${m.downloaded
            ? (m.name === ai.assistantModel ? html`<span class="badge">Assistant</span>`
              : html`<button class="btn small" disabled=${!!busy} onClick=${() => pick(m.name)}>Use for the assistant</button>`)
            : html`<button class="btn small" disabled=${!!busy || !ai.running} onClick=${() => pull(m.name)}>${busy === `pull:${m.name}` ? 'Downloading…' : 'Download'}</button>`}
        </div>`)}
        ${ai.models.filter(m => !ai.suggested.some(s => s.name === m.name)).map(m => html`<div class="list-item">
          <div class="grow"><b>${m.name}</b> <span class="sub">${m.sizeMb >= 1024 ? `${(m.sizeMb / 1024).toFixed(1)} GB` : `${m.sizeMb} MB`}</span></div>
          ${m.name === ai.assistantModel ? html`<span class="badge">Assistant</span>`
            : html`<button class="btn small" disabled=${!!busy} onClick=${() => pick(m.name)}>Use for the assistant</button>`}</div>`)}
        <div class="row">
          <input type="text" placeholder="Any model from ollama.com/library, like llama3.2:3b" value=${custom} onInput=${e => setCustom(e.target.value)} class="grow" />
          <button class="btn" disabled=${!custom.trim() || !!busy || !ai.running} onClick=${() => pull(custom.trim())}>Download</button>
        </div>
        <p class="sub">Scripts use ${ai.scriptModel}${downloaded.has(ai.scriptModel) ? '' : ' (not downloaded yet)'}${ai.botModel ? `. The Bot uses ${ai.botModel}, which its own setup makes` : ''}.</p>
      </div></details>`}
  </section>`;
}

function BotCard({ bot, busy, act }) {
  const [path, setPath] = useState('');
  return html`<section class="card setup-card">
    <h3><${Icon} name="user" /> The Bot player<span class=${`pill ${bot.installed ? 'running' : ''}`}>${bot.installed ? 'Found' : 'Not found'}</span></h3>
    <p class="sub">An AI player that joins your Minecraft server, follows orders in chat ("mine iron", "build a house") and plays with everyone.
      It's a small second copy of Minecraft from the Autopilot project, so it's set up once, outside HostPilot.</p>
    ${bot.installed
      ? html`<p class="sub">Using <code>${bot.folder}</code>. Turn it on for a server from the Bot player button.</p>`
      : html`<${Step}>Build it in the Autopilot project with <code>gradlew botLauncher</code>. That makes a "run-bot" folder.</${Step}>
        <${Step}>HostPilot looks for that folder in Documents by itself. If it's somewhere else, paste it here.</${Step}>`}
    <div class="row" style="margin-top:10px">
      <input type="text" class="grow" placeholder="C:\\Users\\you\\Documents\\Autopilot\\run-bot" value=${path} onInput=${e => setPath(e.target.value)} />
      <button class="btn" disabled=${!path.trim() || !!busy} onClick=${() => act('bot', async () => { await api('POST', '/setup/bot-folder', { path: path.trim() }); setPath(''); })}>
        ${bot.installed ? 'Use this folder' : 'Find the Bot'}</button>
    </div>
  </section>`;
}

function FriendsCard({ ts }) {
  return html`<section class="card setup-card">
    <h3><${Icon} name="link" /> A way for friends to join<span class=${`pill ${ts.installed ? 'running' : ''}`}>${ts.running ? 'Tailscale on' : ts.installed ? 'Tailscale off' : 'Not set up'}</span></h3>
    <p class="sub">Your PC is behind your router, so friends need a way in. Pick one per server under Settings → How friends join.</p>
    <div class="setup-options">
      <div class="list-item"><div class="grow"><b>Tailscale</b> <span class="badge">Recommended</span>
        <div class="sub">Free private network. You and each friend install it once; no router changes.${ts.dnsName ? ` This PC is ${ts.dnsName}.` : ''}</div></div>
        ${!ts.installed && html`<a class="btn small" href="https://tailscale.com/download" target="_blank" rel="noreferrer"><${Icon} name="external" size=${13} /> Get Tailscale</a>`}</div>
      <div class="list-item"><div class="grow"><b>playit.gg</b><div class="sub">Free tunnel: friends need nothing installed. Works for Minecraft and some other games.</div></div>
        <a class="btn small ghost" href="https://playit.gg" target="_blank" rel="noreferrer"><${Icon} name="external" size=${13} /> playit.gg</a></div>
      <div class="list-item"><div class="grow"><b>Open ports on the router</b><div class="sub">Free, nothing to install. HostPilot tries UPnP for you, or shows which ports to forward.</div></div></div>
    </div>
  </section>`;
}

function DownloadsCard({ java, steamCmd }) {
  return html`<section class="card setup-card">
    <h3><${Icon} name="download" /> Downloads HostPilot handles for you</h3>
    <${Step} done=${java.length > 0}>Java for Minecraft${java.length ? `: version ${java.join(', ')} downloaded` : ''}. The right version comes down when a server needs it.</${Step}>
    <${Step} done=${steamCmd}>SteamCMD, Valve's free server downloader, for Valheim, Palworld, Rust and the other games. No Steam account needed.</${Step}>
  </section>`;
}
