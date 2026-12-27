import { html } from './vendor/preact-htm.js';

// HostPilot's icon set: 24×24, 1.8 stroke, round caps, drawn in currentColor so icons follow the text colour.
const P = {
  play: html`<path d="M7 4.5v15l12.5-7.5z" fill="currentColor" stroke="none" />`,
  stop: html`<rect x="6" y="6" width="12" height="12" rx="2" fill="currentColor" stroke="none" />`,
  restart: html`<path d="M20 12a8 8 0 1 1-2.35-5.66" /><path d="M20 4v5h-5" />`,
  overview: html`<path d="M3 12h4l3-8 4 16 3-8h4" />`,
  console: html`<path d="M5 7l5 5-5 5" /><path d="M12.5 17H19" />`,
  players: html`<circle cx="9" cy="8" r="3.5" /><path d="M2.5 20a6.5 6.5 0 0 1 13 0" /><path d="M16 4.6a3.5 3.5 0 0 1 0 6.8" /><path d="M18 14.2a6.5 6.5 0 0 1 3.5 5.8" />`,
  files: html`<path d="M3 7a2 2 0 0 1 2-2h4l2 2h8a2 2 0 0 1 2 2v8a2 2 0 0 1-2 2H5a2 2 0 0 1-2-2z" />`,
  mods: html`<path d="M12 3l8 4.5v9L12 21l-8-4.5v-9z" /><path d="M4 7.5l8 4.5 8-4.5" /><path d="M12 12v9" />`,
  world: html`<circle cx="12" cy="12" r="9" /><path d="M3 12h18" /><path d="M12 3a14 14 0 0 1 0 18a14 14 0 0 1 0-18" />`,
  settings: html`<path d="M4 6h9M17 6h3M4 12h3M11 12h9M4 18h11M19 18h1" /><circle cx="15" cy="6" r="2" /><circle cx="9" cy="12" r="2" /><circle cx="17" cy="18" r="2" />`,
  search: html`<circle cx="11" cy="11" r="7" /><path d="M16.5 16.5L21 21" />`,
  plus: html`<path d="M12 5v14M5 12h14" />`,
  copy: html`<rect x="8" y="8" width="12" height="12" rx="2" /><path d="M16 8V6a2 2 0 0 0-2-2H6a2 2 0 0 0-2 2v8a2 2 0 0 0 2 2h2" />`,
  check: html`<path d="M5 12.5l4.5 4.5L19 7.5" />`,
  cpu: html`<rect x="6" y="6" width="12" height="12" rx="2" /><rect x="9.5" y="9.5" width="5" height="5" rx="1" /><path d="M9 2.5v3M15 2.5v3M9 18.5v3M15 18.5v3M2.5 9h3M2.5 15h3M18.5 9h3M18.5 15h3" />`,
  memory: html`<rect x="3" y="7" width="18" height="10" rx="2" /><path d="M7 17v3M12 17v3M17 17v3M7.5 10.5v3M12 10.5v3M16.5 10.5v3" />`,
  ticks: html`<path d="M4 16a8 8 0 1 1 16 0" /><path d="M12 16l4-5" /><circle cx="12" cy="16" r="1.2" fill="currentColor" />`,
  link: html`<path d="M4.5 12.5a11 11 0 0 1 15 0" /><path d="M8 16a6 6 0 0 1 8 0" /><circle cx="12" cy="19.5" r="1" fill="currentColor" />`,
  download: html`<path d="M12 4v11" /><path d="M7 10l5 5 5-5" /><path d="M5 20h14" />`,
  upload: html`<path d="M12 15V4" /><path d="M7 9l5-5 5 5" /><path d="M5 20h14" />`,
  bolt: html`<path d="M13 2.5L4.5 14H11l-1 7.5L19.5 10H13z" />`,
  user: html`<circle cx="12" cy="8" r="4" /><path d="M4 21a8 8 0 0 1 16 0" />`,
  x: html`<path d="M6 6l12 12M18 6L6 18" />`,
  shield: html`<path d="M12 3l8 3v6c0 5-3.5 8-8 9-4.5-1-8-4-8-9V6z" />`,
  trash: html`<path d="M4 7h16M9 7V4h6v3M6 7l1 13h10l1-13" />`,
  send: html`<path d="M4 12L20 4l-5 16-3-6z" /><path d="M12 14l8-10" />`,
  moon: html`<path d="M20 14.5A8.5 8.5 0 1 1 9.5 4a6.5 6.5 0 0 0 10.5 10.5z" />`,
  external: html`<path d="M14 4h6v6M20 4l-9 9" /><path d="M18 14v5a1 1 0 0 1-1 1H5a1 1 0 0 1-1-1V7a1 1 0 0 1 1-1h5" />`,
  backup: html`<rect x="3" y="4" width="18" height="5" rx="1.5" /><path d="M5 9v9a2 2 0 0 0 2 2h10a2 2 0 0 0 2-2V9" /><path d="M10 13h4" />`,
  command: html`<path d="M9 6a3 3 0 1 0-3 3h12a3 3 0 1 0-3-3v12a3 3 0 1 0 3-3H6a3 3 0 1 0 3 3z" />`,
  arrow: html`<path d="M5 12h14M13 6l6 6-6 6" />`,
  chat: html`<path d="M4 5h16v11H9l-5 4z" /><path d="M8 9.5h8M8 12.5h5" />`,
  code: html`<path d="M8 7l-5 5 5 5M16 7l5 5-5 5M13.5 4l-3 16" />`,
  lock: html`<rect x="5" y="11" width="14" height="9" rx="2" /><path d="M8 11V8a4 4 0 0 1 8 0v3" />`,
  skull: html`<path d="M12 3a8 8 0 0 0-5 14.2V20h10v-2.8A8 8 0 0 0 12 3z" /><circle cx="9" cy="11.5" r="1.5" fill="currentColor" /><circle cx="15" cy="11.5" r="1.5" fill="currentColor" /><path d="M10.5 20v-2M13.5 20v-2" />`,
  enter: html`<path d="M9 10l-5 5 5 5" /><path d="M20 4v7a4 4 0 0 1-4 4H4" />`,
  leave: html`<path d="M15 4h3a2 2 0 0 1 2 2v12a2 2 0 0 1-2 2h-3" /><path d="M10 17l-5-5 5-5M5 12h11" />`,
  flask: html`<path d="M9 3h6M10 3v6l-5.5 9.5A1.7 1.7 0 0 0 6 21h12a1.7 1.7 0 0 0 1.5-2.5L14 9V3" /><path d="M7.5 15h9" />`,
  book: html`<path d="M4 5a2 2 0 0 1 2-2h13v16H6a2 2 0 0 0-2 2z" /><path d="M4 19V5M8 7h7" />`,
  palette: html`<path d="M12 3a9 9 0 1 0 0 18c1.1 0 1.8-.8 1.8-1.7 0-.5-.2-.9-.5-1.2-.3-.3-.5-.7-.5-1.2 0-1 .8-1.7 1.7-1.7H17a4 4 0 0 0 4-4c0-4.4-4-8.2-9-8.2z" /><circle cx="7.5" cy="11.5" r="1" fill="currentColor" /><circle cx="10.5" cy="7.5" r="1" fill="currentColor" /><circle cx="15" cy="8" r="1" fill="currentColor" />`,
  chevron: html`<path d="M8 10l4 4 4-4" />`,
  sparkle: html`<path d="M12 3l1.9 5.1L19 10l-5.1 1.9L12 17l-1.9-5.1L5 10l5.1-1.9z" /><path d="M19 15l.8 2.2L22 18l-2.2.8L19 21l-.8-2.2L16 18l2.2-.8z" />`,
  community: html`<path d="M7 21V4" /><path d="M7 5c4-2.5 7 2.5 12 0v9c-5 2.5-8-2.5-12 0" />`,
  toolbox: html`<rect x="3" y="8" width="18" height="12" rx="2" /><path d="M9 8V6a2 2 0 0 1 2-2h2a2 2 0 0 1 2 2v2" /><path d="M3 13h18" /><path d="M10 13v2h4v-2" />`,
};

export function Icon({ name, size = 16, label }) {
  return html`<svg class="ic" width=${size} height=${size} viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="1.8"
    stroke-linecap="round" stroke-linejoin="round" role=${label ? 'img' : undefined} aria-label=${label} aria-hidden=${label ? undefined : 'true'}>${P[name]}</svg>`;
}
