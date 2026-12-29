import { html, useState, useEffect } from './words.js';
import { Icon } from './icons.js';
import { island, lookOf } from './islands.js';
import { paragraphs, titleOf } from './chapters.js';
import { Beat, Names, Played, dateOf } from './tale.js';
import { Night } from './night.js';

// The page of a friend who only plays: no app, no hosting, nothing to look after.

const hue = t => [...t].reduce((h, c) => (h * 31 + c.charCodeAt(0)) % 360, 7);
const isUp = s => s.state === 'running';
const Isle = ({ s }) => html`<span class="isle" dangerouslySetInnerHTML=${{ __html: island({ id: s.id, look: lookOf(s.id, s.minecraft ? '' : s.game), state: isUp(s) || s.state === 'starting' ? 'running' : 'stopped', size: 'big' }) }} />`;

/** Browsers only hand out the clipboard on a safe address, and this page often comes over http, inside Tailscale. */
async function copy(text) {
  try { await navigator.clipboard.writeText(text); return true; } catch { /* the old way, then */ }
  const box = document.createElement('textarea');
  box.value = text; box.readOnly = true; box.style.cssText = 'position:fixed;opacity:0';
  document.body.append(box); box.select();
  try { return document.execCommand('copy'); } catch { return false; } finally { box.remove(); }
}

function CopyButton({ text, label, primary }) {
  const [said, setSaid] = useState('');
  const go = async () => { setSaid(await copy(text) ? 'yes' : 'no'); setTimeout(() => setSaid(''), 4000); };
  return html`<button class=${`btn ${primary ? 'primary' : ''}`} onClick=${go}><${Icon} name=${said === 'yes' ? 'check' : 'copy'} size=${16} /> <span role="status">${said === 'yes' ? 'Copied' : said === 'no' ? 'Copy it by hand' : label}</span></button>`;
}

function Now({ s }) {
  if (isUp(s)) return html`${html`<b class="hp-text good">Online</b>`} ${s.players.length === 0 ? 'Nobody is playing right now.' : s.players.length === 1 ? html`${html`<${Names} all=${s.players} />`} is playing now.` : html`${html`<${Names} all=${s.players.slice(0, 8)} />`} are playing now.`}`;
  return html`<b class="hp-text">${s.state === 'starting' ? 'Starting…' : s.state === 'sleeping' ? 'Asleep' : 'Off'}</b> ${s.state === 'sleeping' ? 'It wakes up when a friend joins.' : s.state === 'starting' ? 'One moment.' : 'Friends can join once it is on.'}`;
}

/** The steps to get in. An address or a link stays as the host's PC gave it. */
const HowTo = ({ page }) => html`<section class="card" id="how"><h3><${Icon} name="info" size=${18} /> How to join</h3>
  ${page.steps.length === 0 ? html`<p class="sub">There's no address yet. Ask the host how to join.</p>`
    : html`<ol class="fp-steps">${page.steps.map((st, i) => html`<li key=${i}><b>${st.title}</b><p>${st.text}</p>
      ${st.copy && html`<div class="fp-copy"><code translate="no">${st.copy}</code><${CopyButton} text=${st.copy} label="Copy" /></div>`}
      ${/^https?:\/\//.test(st.link ?? '') && html`<a class="btn" href=${st.link} target="_blank" rel="noopener noreferrer">${st.linkName || 'Open'}</a>`}</li>`)}</ol>`}</section>`;

/** The newest chapter, or the one that was picked from the list. */
function Tale({ s, page, api, failed }) {
  const [list, setList] = useState(false);
  const [picked, setPicked] = useState(null);
  if (!page.last) return html`<section class="card"><h3><${Icon} name="book" size=${18} /> The story</h3><p class="sub">The first chapter isn't written yet. Every day you play together becomes one.</p></section>`;
  const c = picked ?? page.last;
  const open = async day => { try { setPicked(day === page.last.day ? null : await api('GET', `/friend/${s.id}/chapters/${day}`)); setList(false); } catch (e) { failed(e); } };
  return html`<section class="card"><div class="card-top"><h3><${Icon} name="book" size=${18} /> ${picked ? `Chapter ${c.n}` : html`<span>${html`Last time on ${html`<span translate="no">${s.name}</span>`}`}</span>`}</h3>
      ${page.chapters.length > 1 && html`<button class="linkish" aria-expanded=${list} onClick=${() => setList(!list)}>${list ? 'Back to the chapter' : `All ${page.chapters.length} chapters`}</button>`}</div>
    ${list ? html`<div class="fp-list">${page.chapters.toReversed().map(x => html`<button key=${x.day} class=${x.day === c.day ? 'on' : ''} onClick=${() => open(x.day)}><b>${titleOf(x)}</b><small>${dateOf(x)}</small></button>`)}</div>`
      : html`<div class="fp-story"><small>${dateOf(c)}</small><h2>${titleOf(c)}</h2>${paragraphs(c.beats).map((p, i) => html`<p key=${i}>${p.map((b, j) => html`<${Beat} key=${j} b=${b} opens=${!i && !j} />${' '}`)}</p>`)}</div>`}</section>`;
}

const You = ({ page }) => html`<section class="card"><h3><${Icon} name="user" size=${18} /> You</h3>
  ${page.you ? html`<dl class="fp-you"><div><dt>Played</dt><dd><${Played} minutes=${page.you.minutes} /></dd></div><div><dt>Advancements</dt><dd>${page.you.goals}</dd></div><div><dt>Deaths</dt><dd>${page.you.deaths}</dd></div></dl>`
    : html`<p class="sub">${page.player ? 'Your numbers show up here after your first visit.' : 'Tell the host your name in the game, and your numbers show up here.'}</p>`}</section>`;

const Week = ({ week }) => html`<section class="card"><h3><${Icon} name="star" size=${18} /> This week</h3>
  ${week.length === 0 ? html`<p class="sub">Nobody has played this week yet.</p>` : html`<ol class="fp-board">${week.map(p => html`<li key=${p.name} class=${p.me ? 'me' : ''}>
    <span class="avatar small" style=${`--h:${hue(p.name)}`} aria-hidden="true">${[...p.name][0]?.toUpperCase()}</span><b class="grow" translate="no">${p.name}</b><span class="num"><${Played} minutes=${p.minutes} /></span></li>`)}</ol>`}</section>`;

export function FriendPage({ state, api, lost, failed, refresh }) {
  const [at, setAt] = useState(null);
  const [pages, setPages] = useState({});
  const [how, setHow] = useState(false);
  const { me, servers, night } = state;
  // Opens on the evening that's planned, or on what's being played.
  const [first] = useState(() => (servers.find(x => x.id === night?.server) ?? servers.find(isUp) ?? servers[0])?.id);
  const s = servers.find(x => x.id === at) ?? servers.find(x => x.id === first) ?? servers[0];
  useEffect(() => {
    if (!s) return;
    const load = () => api('GET', `/friend/${s.id}`).then(p => setPages(all => ({ ...all, [s.id]: p })), failed);
    load();
    const t = setInterval(() => document.hidden || load(), 60000);
    return () => clearInterval(t);
  }, [s?.id, s?.state]);
  const answer = async coming => { try { await api('POST', '/night', { coming }); await refresh(); } catch (e) { failed(e); } };
  if (!s) return html`<div class="p-door"><img src="icon.png" alt="" width="56" height="56" /><h1>HostPilot</h1><p>No servers to show yet.</p></div>`;
  const page = pages[s.id];
  return html`<div class="fp">
    ${lost && html`<div class="p-note bad" role="alert">${lost}</div>`}
    ${servers.length > 1 && html`<div class="seg wrap" role="group" aria-label="Your servers">${servers.map(x => html`<button key=${x.id} class=${x === s ? 'on' : ''} aria-pressed=${x === s} onClick=${() => { setAt(x.id); setHow(false); }} translate="no">${x.name}</button>`)}</div>`}
    <header class="cover"><div><p>${me.name}, this is your server with friends</p><h1 translate="no">${s.name}</h1><p class="fp-now"><${Now} s=${s} /></p>
      <div class="row tight">${page?.address && html`<${CopyButton} primary text=${page.address} label="Copy the address" />`}
        <button class="btn" aria-expanded=${how} disabled=${!page} onClick=${() => setHow(!how)}><${Icon} name="info" size=${16} /> How to join</button></div></div><${Isle} s=${s} /></header>
    ${how && page && html`<${HowTo} page=${page} />`}
    <div class=${s.minecraft ? 'fp-cols' : ''}><div>
      ${night && html`<${Night} night=${night} named=${servers.length > 1} mayAnswer onAnswer=${answer} />`}
      ${page && s.minecraft && html`<${Tale} key=${s.id} s=${s} page=${page} api=${api} failed=${failed} />`}</div>
      ${page && s.minecraft && html`<div><${You} page=${page} /><${Week} week=${page.week} /></div>`}</div>
    <p class="p-who">Signed in as ${me.name}</p></div>`;
}
