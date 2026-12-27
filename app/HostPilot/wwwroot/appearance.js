import { html, LANGUAGES, pickedLanguage, pickLanguage } from './words.js';
import { Icon } from './icons.js';
import { THEMES, useTheme } from './ui.js';
import { PageHead } from './lib.js';

const GROUPS = [['Automatic', t => t.dark == null], ['Dark', t => t.dark === true], ['Light', t => t.dark === false]];

/** A tiny picture of the app in a theme's own colours. */
const Preview = ({ sw: [bg, surface, accent], dark }) => {
  const text = dark === false ? '#0008' : '#fffa';
  return html`<svg viewBox="0 0 160 92" class="theme-pic" aria-hidden="true"><rect width="160" height="92" fill=${bg} />
    <rect x="8" y="10" width="12" height="12" rx="4" fill=${accent} /><rect x="8" y="28" width="12" height="12" rx="4" fill=${surface} /><rect x="8" y="46" width="12" height="12" rx="4" fill=${surface} />
    <rect x="28" y="10" width="34" height="72" rx="5" fill=${surface} /><rect x="33" y="17" width="20" height="4" rx="2" fill=${text} /><rect x="33" y="29" width="24" height="6" rx="3" fill=${accent} opacity=".45" /><rect x="33" y="41" width="18" height="3" rx="1.5" fill=${text} opacity=".5" /><rect x="33" y="50" width="22" height="3" rx="1.5" fill=${text} opacity=".5" />
    <rect x="70" y="10" width="82" height="30" rx="5" fill=${surface} /><rect x="76" y="17" width="34" height="4" rx="2" fill=${text} /><rect x="76" y="28" width="22" height="7" rx="3.5" fill=${accent} />
    <rect x="70" y="46" width="38" height="36" rx="5" fill=${surface} /><rect x="114" y="46" width="38" height="36" rx="5" fill=${surface} /></svg>`;
};

export function AppearancePage() {
  const [id, setTheme] = useTheme();
  return html`<${PageHead} icon="palette" title="Appearance" text="Pick a look and a language. Your phone follows its own settings." />
    <label class="field look-lang"><span>Language</span><select value=${pickedLanguage()} onChange=${e => pickLanguage(e.target.value)}>
      <option value="auto">Same as this computer</option>${LANGUAGES.map(([code, own]) => html`<option key=${code} value=${code} lang=${code} translate="no">${own}</option>`)}</select></label>
    ${GROUPS.map(([name, is]) => html`<h2 class="home-title">${name}</h2><div class="theme-grid" role="group" aria-label=${name}>${THEMES.filter(is).map(t => html`
      <button key=${t.id} class=${`theme-card ${t.id === id ? 'on' : ''}`} aria-pressed=${t.id === id} onClick=${() => setTheme(t.id)}>
        <${Preview} sw=${t.sw} dark=${t.dark} /><span class="theme-name"><b>${t.name}</b><small>${t.note}</small></span>${t.id === id && html`<${Icon} name="check" size=${17} />`}</button>`)}</div>`)}`;
}

const SITE = 'https://github.com/spyalgol-dot/hostpilot';
const Out = ({ href, children }) => html`<a class="btn" href=${href} target="_blank" rel="noopener">${children}</a>`;

/** The version, updates, and where to go with a question. */
export function AboutPage({ update, onOpen }) {
  const { info, status, busy, err } = update, next = info?.available;
  return html`<${PageHead} icon="info" title="About & updates" text="HostPilot is free, and your servers stay on your own computer." />
    <div class="wide-cards"><section class="card"><div class="card-top"><h3><${Icon} name="download" /> ${next ? `Version ${next.version} is ready` : 'Updates'}</h3>
        ${next ? html`<button class="btn primary" disabled=${busy} onClick=${update.install}>${busy ? 'Updating…' : 'Install update'}</button>`
          : html`<button class="btn" disabled=${status === 'checking'} onClick=${() => update.check(true)}>${status === 'checking' ? 'Checking…' : 'Check for updates'}</button>`}</div>
      <p class="sub" style="margin:0">You have version ${info?.current || '…'}. ${next ? 'Servers keep running while HostPilot updates and restarts.' : status === 'latest' ? "That's the newest one." : status === 'offline' ? "Couldn't look for a newer one. Is this computer online?" : 'HostPilot looks for a newer one every few hours, and never installs it without asking.'}</p>
      ${next?.notes && html`<details class="conn-more"><summary>What's new</summary><div class="notes">${next.notes}</div></details>`}
      ${err && html`<div class="err" key="err">${err}</div>`}</section>
    <section class="card"><h3><${Icon} name="chat" /> Something not right?</h3>
      <p class="sub">The assistant can look at your server with you. A report goes to the people who make HostPilot, and you see everything in it first.</p>
      <div class="row"><button class="btn" onClick=${() => onOpen('assist')}><${Icon} name="sparkle" size=${15} /> Ask the assistant</button><button class="btn" onClick=${() => onOpen('report')}>Report a problem</button></div></section>
    <section class="card"><h3><${Icon} name="link" /> On the web</h3>
      <div class="row"><${Out} href=${SITE}>HostPilot on GitHub<//><${Out} href=${`${SITE}/releases`}>All versions<//></div></section></div>`;
}
