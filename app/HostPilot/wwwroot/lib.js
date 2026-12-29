import { html, Component, useState, dec, locale } from './words.js';
import { Icon } from './icons.js';
import { island, lookOf } from './islands.js';
import { face } from './chaos.js';

// Small things several screens share: names, sizes, a server's picture, the memory slider.

export const fmtGb = mb => `${dec(mb / 1024, mb % 1024 ? 1 : 0)} GB`;
export const isMc = s => !s.game || s.game === 'minecraft';
export const loaderName = l => ({ fabric: 'Fabric', forge: 'Forge', neoforge: 'NeoForge', quilt: 'Quilt', paper: 'Paper', purpur: 'Purpur', spigot: 'Spigot', craftbukkit: 'CraftBukkit', vanilla: 'Vanilla' }[l] || l);
export const kindName = s => isMc(s) ? `${loaderName(s.loader)} ${s.mcVersion}` : s.gameName;
export const STATE_TEXT = { running: 'Online', starting: 'Starting', stopping: 'Stopping', stopped: 'Offline', crashed: 'Crashed', sleeping: 'Sleeping' };
export const isUp = s => s.state === 'running' || s.state === 'starting';

const faces = {};
/** The assistant's face: 'calm', 'think', 'glad' or 'oops'. */
export function Chaos({ mood = 'calm', size = 24 }) {
  const f = faces[mood] ??= face(mood);
  return html`<svg class="chaos" width=${size} height=${size} viewBox="0 0 12 12" aria-hidden="true"><path fill="var(--accent-hi)" d=${f.light} /><path fill="var(--accent)" d=${f.body} /><path fill="var(--accent-ink)" d=${f.ink} /></svg>`;
}

/** Opens Chaos, the assistant, on a subject if there is one. */
export const askAssistant = about => dispatchEvent(new CustomEvent('hp-ask', { detail: { about } }));

/** A colour of its own for each server, so a row of servers of the same game is still easy to tell apart. */
export const hue = id => [...id].reduce((h, c) => (h * 31 + c.charCodeAt(0)) % 360, 7);

/** What an island shows: up, down, or broken. */
const mood = s => s.state === 'crashed' ? 'crashed' : isUp(s) || s.state === 'stopping' ? 'running' : 'stopped';

/** A server's floating island. The same server always has the same one; only its state changes it. */
export const Island = ({ server, look, state, size }) => html`<span class=${`isle ${size || 'big'}`}
  dangerouslySetInnerHTML=${{ __html: island({ id: server?.id || look, look: look || lookOf(server.id, isMc(server) ? '' : server.game), state: state || (server ? mood(server) : 'running'), size }) }} />`;

// Icons that didn't come (no internet, say), and when: they're asked for again after a while.
const missed = new Map();
/** A game's own icon, from Mojang or Steam; whatever stands in for it until there is one. */
export function GameIcon({ src, instead }) {
  const [, again] = useState(0);
  if (Date.now() - (missed.get(src) || -1e9) < 600000) return instead;
  return html`<img key=${src} src=${src} alt="" draggable=${false} onError=${() => { missed.set(src, Date.now()); again(n => n + 1); }} />`;
}
export const iconOf = s => s.game === 'custom' ? `/api/servers/${s.id}/game-icon` : `/api/games/${s.game || 'minecraft'}/icon`;

/** The small picture of a server: its own if it has one, otherwise its game's icon on the server's own colour. */
export const SrvIcon = ({ server, big }) => server.icon
  ? html`<img class=${`srv-icon ${big ? 'big' : ''}`} src=${`/api/servers/${server.id}/icon?v=${server.icon}`} alt="" />`
  : html`<span class=${`srv-icon game ${big ? 'big' : ''}`} style=${`--h:${hue(server.id)}`}><${GameIcon} src=${iconOf(server)} instead=${html`<${Island} server=${server} size="small" state="running" />`} /></span>`;

export const copyText = s => s.copy === 'backup' ? 'Backup copy' : s.copyOf ? `Copy of ${s.copyOf}` : s.copy ? 'Copy' : '';

/** A server's state as a coloured dot and a word. */
export const StateText = ({ s }) => html`<span class=${`state ${s.state}`}><i class=${`dot ${s.state}`}></i>${STATE_TEXT[s.state] || s.state}</span>`;

/** Under a server's name: that it's a copy, and its folder when another server has the same name. */
export const SrvMarks = ({ s }) => (s.copy || s.twin) && html`<span class="srv-marks">
  ${s.copy && html`<span class="srv-copy"><${Icon} name="copy" size=${11} /> ${copyText(s)}</span>`}
  ${s.twin && html`<span class="srv-folder" title=${`Its folder is called ${s.id}`} translate="no"><${Icon} name="files" size=${11} /> ${s.id}</span>`}</span>`;

export function RamSlider({ value, onChange, system }) {
  const max = Math.max(4096, Math.min(32768, Math.floor((system?.totalMb || 16384) / 1024) * 1024));
  const tight = system && value > system.freeCommitMb;
  return html`<label class="field"><span>Memory (RAM): <b>${fmtGb(value)}</b></span>
    <input type="range" min="1024" max=${max} step="512" value=${value} onInput=${e => onChange(+e.target.value)} />
    ${system && html`<small class=${tight ? 'warn-text' : ''}>
      ${tight ? 'More than this PC can spare right now; the server may fail to start. ' : ''}
      This PC: ${fmtGb(system.totalMb)} total, ${fmtGb(system.freeCommitMb)} free to use.</small>`}
  </label>`;
}

/** One page failing to draw (an unexpected reply, say) shows a note in its place instead of freezing the whole window. */
export class PageGuard extends Component {
  constructor() { super(); this.state = { error: null }; }
  static getDerivedStateFromError(error) { return { error }; }
  componentDidCatch(error) { this.setState({ error }); }
  render() {
    const e = this.state.error;
    if (!e) return this.props.children;
    return html`<div class="empty-mini tab-error" role="alert">
      <b>This page couldn't be shown.</b>
      <div class="sub">${String(e?.message || e)}</div>
      <button class="btn small" onClick=${() => this.setState({ error: null })}><${Icon} name="restart" size=${13} /> Try again</button>
    </div>`;
  }
}

/** A page with nothing on it yet: an island, what will be here, and how to begin. */
export const Nothing = ({ server, look, title, text, children }) => html`<div class="empty"><${Island} server=${server} look=${look} state="running" /><h2>${title}</h2><p>${text}</p>${children}</div>`;

/** Stands in for what's still being fetched: grey bars where the rows will be, or what went wrong. They only show when it takes a moment. */
export const Loading = ({ err, rows = 3 }) => err ? html`<div class="err" role="alert">${err}</div>`
  : html`<div class="bones" role="status" aria-label="Loading">${Array.from({ length: rows }, () => html`<i></i>`)}</div>`;

/** The top of a page: its name, what it's for in a line, and what you can do there. */
export function PageHead({ title, text, children }) {
  return html`<header class="page-head">
    <div class="grow"><h1>${title}</h1>${text && html`<p>${text}</p>`}</div>
    ${children && html`<div class="page-actions">${children}</div>`}
  </header>`;
}

/**
 * How the server is really doing. Lag is judged against the tick rate it is SET to, so /tick rate,
 * /tick sprint, /tick freeze, /tick step and the empty-server pause read as on purpose, not as lag.
 */
export function health(perf) {
  if (!perf) return null;
  const target = perf.target || 20;
  const budget = Math.round(1000 / target);
  const rate = target !== 20 ? ` Tick rate is set to ${target} (/tick rate).` : '';
  if (perf.stalledMs) return { level: 'bad', label: 'Stuck', note: `No tick for ${Math.round(perf.stalledMs / 1000)} s: something is blocking the server.` };
  if (perf.paused) return { level: 'idle', label: 'Paused', note: 'Nobody is online, so the world is paused until someone joins.' };
  if (perf.sprinting) return { level: 'info', label: 'Sprinting', note: `Racing through ${Math.round(perf.tps).toLocaleString(locale)} ticks a second with /tick sprint. Not lag.` };
  if (perf.frozen) return { level: 'info', label: perf.stepping ? 'Stepping' : 'Frozen', note: perf.stepping ? 'Stepping through frozen ticks (/tick step).' : 'The world is frozen with /tick freeze. Not lag.' };
  const ratio = perf.tps / target;
  if (ratio >= 0.95) return { level: 'good', label: 'Smooth', note: `Uses ${perf.mspt} of its ${budget} ms per tick.${rate}` };
  if (ratio >= 0.8) return { level: 'warn', label: 'Slightly behind', note: `Ticks take ${perf.mspt} ms; the budget is ${budget} ms.${rate}` };
  return { level: 'bad', label: 'Lagging', note: `Ticks take ${perf.mspt} ms; the budget is ${budget} ms, so the world runs slow.${rate}` };
}

/** What the next page opens on, forgotten once used: a section of the settings, or the player who gets items. */
/** What the next page should open with: a settings section and the row to point at, a player to give to, a backup, a day of the story. */
export const want = { section: '', row: '', give: '', backup: '', chapter: '' };
export const openBackup = file => { want.backup = file; dispatchEvent(new CustomEvent('hp-section')); };
export const openSection = (id, row = '') => { want.section = id; want.row = row; dispatchEvent(new CustomEvent('hp-section')); };
export const SECTIONS = [
  ['play', 'Gameplay', 'players'], ['look', 'Name and look', 'image'], ['speed', 'Performance', 'cpu'], ['rules', 'Game rules', 'book'],
  ['privacy', 'Privacy', 'lock'], ['discord', 'Discord', 'chat'], ['version', 'Version and copies', 'copy'], ['advanced', 'Advanced', 'code'], ['remove', 'Delete', 'trash'],
];

/** Where it's kept that the welcome tour was shown on this computer. */
export const TOUR = 'hostpilot-tour';
/** Someone new: the first server is there, and nobody has shown them around yet. */
export const isNew = servers => { try { return servers.length === 1 && !localStorage.getItem(TOUR); } catch { return false; } };
