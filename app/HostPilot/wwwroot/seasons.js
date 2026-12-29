import { html, useState, useEffect, locale } from './words.js';
import { api } from './api.js';
import { Icon } from './icons.js';
import { Modal } from './ui.js';
import { Island, Loading, want } from './lib.js';

const LOOKS = ['snow', 'blossom', 'meadow', 'autumn', 'lagoon', 'desert', 'fjord'];
const month = (t, year) => new Date(t).toLocaleDateString(locale, { month: 'long', ...year && { year: 'numeric' } });

/** What a season comes down to, in a few short sentences. */
function Facts({ x }) {
  const other = x.from && new Date(x.from).getFullYear() !== new Date().getFullYear();
  return html`<p class="sub">${x.now ? x.from && html`Since ${new Date(x.from).toLocaleDateString(locale, { day: 'numeric', month: 'long', ...other && { year: 'numeric' } })}.`
      : !x.from ? html`Until ${month(x.to, true)}.` : month(x.from, true) !== month(x.to, true) ? html`${month(x.from, new Date(x.from).getFullYear() !== new Date(x.to).getFullYear())} to ${month(x.to, true)}.` : `${month(x.to, true)}.`}
    ${x.chapters === 0 ? x.now ? html` No chapters yet.` : html` No chapters.` : x.chapters === 1 ? html` 1 chapter.` : html` ${x.chapters} chapters.`}
    ${x.players > 0 && html` ${x.players === 1 ? html`1 player.` : html`${x.players} players.`}`}
    ${!x.now && x.most && html` ${html`${html`<b translate="no">${x.most}</b>`} played the most.`}`}</p>`;
}

/** Old worlds stay, a new one starts. */
export function SeasonsCard({ server, stopped, onJob, goto }) {
  const [list, setList] = useState(null);
  const [err, setErr] = useState('');
  const [asking, setAsking] = useState(false);
  const load = () => api('GET', `/servers/${server.id}/seasons`).then(r => setList(r.seasons)).catch(e => setErr(e.message));
  useEffect(() => { load(); }, [server.id, server.state]);
  const job = async (path, body, onResult) => { setErr(''); try { onJob(await api('POST', `/servers/${server.id}/seasons${path}`, body), load, onResult); return true; } catch (e) { setErr(e.message); } };
  const visit = x => job(`/${x.n}/visit`, undefined, id => { location.hash = `#${id}/overview`; });
  const read = x => { want.chapter = x.day; goto('story'); };
  const now = list?.[0];
  return html`<section class="card seasons-card"><div class="card-top"><h3><${Icon} name="book" size=${18} /> Seasons</h3>
      <button class="btn primary" disabled=${!stopped || !list} onClick=${() => setAsking(true)}><${Icon} name="plus" size=${14} /> Start a new season</button></div>
    <p class="sub">${html`A fresh world for everyone, while the old one stays here with its story.`}${!stopped && html` Stop the server to use these.`}</p>
    ${err && html`<div class="err" role="alert">${err}</div>`}
    ${!list ? !err && html`<${Loading} />` : html`<ol class="seasons">${list.map(x => html`<li key=${x.n}>
      <${Island} server=${{ id: `${server.id}-${x.n}`, state: 'running' }} look=${x.now ? undefined : LOOKS[x.n % LOOKS.length]} state=${x.now ? undefined : 'running'} />
      <div class="grow">${(x.name || x.n === 1) && html`<small>Season ${x.n}</small>`}<h4>${x.name ? html`<span translate="no">${x.name}</span>` : x.n === 1 ? 'Where it all began' : `Season ${x.n}`}</h4><${Facts} x=${x} /></div>
      ${x.now ? html`<span class="badge ok">Now</span>` : html`<div class="row">
        ${x.world && html`<button class="btn" disabled=${!stopped} title="Opens it as a server of its own, so nothing happens to the season" onClick=${() => visit(x)}>Visit the world</button>`}
        ${x.day && html`<button class="btn ghost" onClick=${() => read(x)}>Read the story</button>`}</div>`}</li>`)}</ol>`}
    ${asking && html`<${NewSeason} n=${now.n + 1} onClose=${() => setAsking(false)} onGo=${async (name, seed) => { setAsking(false); await job('', { name, seed }); }} />`}</section>`;
}

function NewSeason({ n, onGo, onClose }) {
  const [name, setName] = useState('');
  const [seed, setSeed] = useState('');
  return html`<${Modal} title=${`Start season ${n}?`} onClose=${onClose}>
    <p class="sub">Everyone starts fresh in a new world. Season ${n - 1} is backed up first and stays here, with its story.</p>
    <label class="field"><span>A name for season ${n}</span><input type="text" maxlength="40" value=${name} onInput=${e => setName(e.target.value)} /></label>
    <label class="field"><span>Seed, if you have one</span><input type="text" maxlength="64" spellcheck=${false} placeholder="Leave empty for a surprise" value=${seed} onInput=${e => setSeed(e.target.value)} /></label>
    <div class="keeps"><div><b>Comes along</b><span>Settings and add-ons</span><span>Who may join</span></div>
      <div><b>Starts fresh</b><span>The world</span><span>Items and levels</span><span>The boards</span></div></div>
    <p class="sub">What add-ons keep in their own files, like homes or money, stays as it is.</p>
    <div class="foot"><button class="btn ghost" onClick=${onClose}>Not yet</button><button class="btn primary" onClick=${() => onGo(name, seed)}>Back up and start season ${n}</button></div><//>`;
}
