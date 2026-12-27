import { html, Component, dec } from './words.js';
import { Icon } from './icons.js';

// Small things several screens share: names, sizes, a server's picture, the memory slider.

export const fmtGb = mb => `${dec(mb / 1024, mb % 1024 ? 1 : 0)} GB`;
export const isMc = s => !s.game || s.game === 'minecraft';
export const loaderName = l => ({ fabric: 'Fabric', forge: 'Forge', neoforge: 'NeoForge', quilt: 'Quilt', paper: 'Paper', purpur: 'Purpur', spigot: 'Spigot', craftbukkit: 'CraftBukkit', vanilla: 'Vanilla' }[l] || l);
export const kindName = s => isMc(s) ? `${loaderName(s.loader)} ${s.mcVersion}` : s.gameName;
export const STATE_TEXT = { running: 'Online', starting: 'Starting', stopping: 'Stopping', stopped: 'Offline', crashed: 'Crashed', sleeping: 'Sleeping' };
export const isUp = s => s.state === 'running' || s.state === 'starting';

/** Opens the assistant, on a subject if there is one. */
export const askAssistant = about => dispatchEvent(new CustomEvent('hp-ask', { detail: { about } }));

/** A colour of its own for each server without a picture, so a row of letters is still easy to tell apart. */
export const hue = id => [...id].reduce((h, c) => (h * 31 + c.charCodeAt(0)) % 360, 7);

export const SrvIcon = ({ server, big }) => server.icon
  ? html`<img class=${`srv-icon ${big ? 'big' : ''}`} src=${`/api/servers/${server.id}/icon?v=${server.icon}`} alt="" />`
  : html`<span class=${`srv-icon letter ${big ? 'big' : ''}`} style=${`--h:${hue(server.id)}`}>${[...server.name][0]?.toUpperCase()}</span>`;

export const copyText = s => s.copy === 'backup' ? 'Backup copy' : s.copyOf ? `Copy of ${s.copyOf}` : s.copy ? 'Copy' : '';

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

/** The top of a page: its name, what it's for in a line, and what you can do there. */
export function PageHead({ icon, title, text, children }) {
  return html`<header class="page-head">
    ${icon && html`<span class="page-mark"><${Icon} name=${icon} size=${20} /></span>`}
    <div class="grow"><h1>${title}</h1>${text && html`<p>${text}</p>`}</div>
    ${children && html`<div class="page-actions">${children}</div>`}
  </header>`;
}
