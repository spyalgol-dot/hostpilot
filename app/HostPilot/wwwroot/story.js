import { html, useState, useEffect, language, locale } from './words.js';
import { api } from './api.js';
import { Icon } from './icons.js';
import { saveConfig } from './live.js';
import { Check, Modal, say } from './ui.js';
import { paragraphs, titleOf } from './chapters.js';
import { Island, Loading, Nothing, PageHead, hue, openSection } from './lib.js';

// ---------- the ready-made words ----------
// The server only sends what happened. These are the sentences for it, in every language. A name says nothing about who
// someone is, so no sentence may guess: no "he" or "she" here, and no word in a translation that only fits one of them.

const clock = t => new Date(t).toLocaleTimeString(locale, { hour: 'numeric', minute: '2-digit' });
const dayOf = c => new Date(`${c.day}T12:00`);
export const dateOf = (c, long) => dayOf(c).toLocaleDateString(locale, { weekday: 'long', day: 'numeric', month: 'long', ...long && { year: 'numeric' } });

/** Names with commas and an "and", each one bold and never translated. */
export const Names = ({ all }) => new Intl.ListFormat(locale ?? language, { type: 'conjunction' }).formatToParts(all)
  .map((p, i) => p.type === 'element' ? html`<b key=${i} translate="no">${p.value}</b>` : p.value);
const quiet = text => html`<span translate="no">${text}</span>`;

/** How long people played, in words. */
export const Played = ({ minutes }) => minutes < 60 ? html`${Math.max(1, minutes)} minutes` : minutes % 60 === 0 || minutes >= 600
  ? minutes < 90 ? html`1 hour` : html`${Math.round(minutes / 60)} hours` : html`${Math.floor(minutes / 60)} h ${minutes % 60} min`;

function died(b, who, at) {
  switch (b.what) {
    case 'void': return html`${who} fell out of the world at ${at}.`;
    case 'lava': return html`${who} went swimming in lava at ${at}.`;
    case 'fall': return html`${who} fell from too high at ${at}.`;
    case 'fire': return html`${who} went up in flames at ${at}.`;
    case 'water': return html`${who} ran out of air under water at ${at}.`;
    case 'hunger': return html`${who} starved at ${at}.`;
    case 'cold': return html`${who} froze at ${at}.`;
    case 'thorns': return html`${who} found out at ${at} how sharp a bush can be.`;
    case 'stuck': return html`${who} got stuck in a wall at ${at}.`;
    case 'magic': return html`Magic got the better of ${who} at ${at}.`;
  }
  const by = b.by && quiet(b.by);
  if (b.what === 'blast') return by ? html`${who} was blown up by ${by} at ${at}.` : html`${who} was blown up at ${at}.`;
  return by ? html`${who} lost a fight against ${by} at ${at}.` : html`${who} died at ${at}.`;
}

function reached(b, who, at) {
  switch (b.what) {
    case 'Free the End': return html`At ${at} ${who} freed the End, a first for everyone here.`;
    case 'The End?': return html`At ${at} ${who} stepped into the End, a first for everyone here.`;
    case 'We Need to Go Deeper': return html`At ${at} ${who} went into the Nether, a first for everyone here.`;
    case 'Diamonds!': return html`At ${at} ${who} found the first diamonds.`;
    case 'Withering Heights': return html`At ${at} ${who} called up the Wither, a first for everyone here.`;
    default: return html`At ${at} ${who} got ${quiet(`“${b.what}”`)}, a first for everyone here.`;
  }
}

/** One thing that happened, as a sentence or two. `opens` is the first thing of the day. */
function Beat({ b, opens }) {
  const who = html`<${Names} all=${b.k === 'goal' ? b.who.slice(0, 1) : b.who} />`, at = clock(b.t), one = b.who.length < 2;
  switch (b.k) {
    case 'arrive': return opens ? one ? html`${who} was there first, at ${at}.` : html`The day began at ${at} with ${who}.` : one ? html`${who} joined at ${at}.` : html`Around ${at} came ${who}.`;
    case 'new': return html`At ${at} ${who} played here for the very first time.`;
    case 'back': return html`${who} came back at ${at}, after ${b.count} days away.`;
    case 'pvp': return html`${html`${html`<b translate="no">${b.by}</b>`} beat ${who} in a fight at ${at}.`}${b.first ? html` It was the first fight between two players here.` : ''}${b.count === 2 ? html` Later it happened again.` : b.count > 2 ? html` It happened ${b.count} times in all.` : ''}`;
    case 'death': return html`${died(b, who, at)}${b.first ? html` It was the first death on this server.` : ''}${b.count === 2 ? html` Later it happened again.` : b.count > 2 ? html` It happened ${b.count} times in all.` : ''}`;
    case 'goal': return html`<span class="first">${reached(b, who, at)}</span>${b.who.length > 1 && html` ${html`<${Names} all=${b.who.slice(1)} />`} did it later that day.`}`;
    case 'goals': return b.count === 1 ? html`${who} got ${quiet(`“${b.what}”`)} at ${at}.` : one ? html`${who} got ${b.count} more advancements.` : html`Together, ${who} got ${b.count} more advancements.`;
    case 'crash': return b.count === 1 ? html`The server crashed at ${at}.` : html`The server crashed ${b.count} times, first at ${at}.`;
    case 'end': return html`${who} was the last to leave, at ${at}.`;
  }
}

// ---------- the page ----------

const TELLERS = { epic: ['An old saga', 'Grand and a little solemn.'], funny: ['A funny friend', 'Dry jokes from someone who was there.'], pirate: ['A pirate', 'A captain in a harbour tavern.'], news: ['The news', 'Tiny events, reported very seriously.'] };
const BY = { epic: 'Told like an old saga, by the AI on this PC.', funny: 'Told by a funny friend: the AI on this PC.', pirate: 'Told by a pirate: the AI on this PC.', news: 'Told like the news, by the AI on this PC.' };

/** The server's story: one chapter for each day somebody played. */
export function StoryTab({ server, goto }) {
  const [story, setStory] = useState(null);
  const [err, setErr] = useState('');
  const [day, setDay] = useState('');
  const [open, setOpen] = useState('');
  const load = () => api('GET', `/servers/${server.id}/story`).then(r => { setStory(r); setErr(''); }).catch(e => setErr(e.message));
  useEffect(() => { load(); }, [server.id, server.state]);
  if (!story) return html`<${Head} /><${Loading} err=${err} />`;
  const all = story.chapters, chapter = all.find(c => c.day === day) ?? all.at(-1);
  const off = !story.on && html`<div class="alert soft"><span class="grow">Nothing new is written down: the story is switched off for this server.</span>
    <button class="btn small" onClick=${async () => { if (await goto('settings')) openSection('privacy', 'story notes'); }}>Open the setting</button></div>`;
  if (!chapter) return html`<${Head} />${off || html`<${Nothing} server=${server} title="The first chapter isn't written yet"
    text="Play with your friends, and the day turns into a chapter here: who was there, what went wrong and what you did for the first time." />`}`;
  return html`
    <${Head} text=${all.length === 1 ? 'The story so far: 1 chapter' : `${all.length} chapters since ${dateOf(all[0], true)}`}>
      <button class="btn" onClick=${() => setOpen('who')}><${Icon} name="user" size=${15} /> Who's in it</button>
      <button class="btn" onClick=${() => setOpen('teller')}><${Icon} name="sparkle" size=${15} /> Storyteller</button><//>
    ${off}${err && html`<div class="err" key="err">${err}</div>`}
    <div class="book">
      <nav class="book-list" aria-label="Chapters">${all.toReversed().map(c => html`<button key=${c.day} class=${c === chapter ? 'on' : ''} aria-current=${c === chapter ? 'page' : undefined} onClick=${() => setDay(c.day)}>
        <b>${titleOf(c)}</b><small>${dateOf(c)}</small></button>`)}</nav>
      <${Chapter} key=${chapter.day} server=${server} c=${chapter} told=${story.told[chapter.day]} teller=${story.teller} live=${server.state === 'running' && chapter === all.at(-1)} onTold=${load} />
    </div>
    ${open === 'who' && html`<${Who} server=${server} story=${story} onClose=${() => setOpen('')} onSaved=${load} />`}
    ${open === 'teller' && html`<${Teller} server=${server} story=${story} onClose=${() => setOpen('')} onSaved=${load} />`}`;
}

const Head = ({ text, children }) => html`<${PageHead} title="Story" text=${text ?? 'Your days together, as chapters'}>${children}<//>`;

function Chapter({ server, c, told, teller, live, onTold }) {
  const [plain, setPlain] = useState(false);
  const [busy, setBusy] = useState(false);
  const [err, setErr] = useState('');
  const friends = c.players.length;
  const tell = async () => {
    setBusy(true); setErr('');
    try { await api('POST', `/servers/${server.id}/story/tell`, { day: c.day, style: teller }); setPlain(false); await onTold(); } catch (e) { setErr(e.message); }
    setBusy(false);
  };
  return html`<article class="chapter">
    <div class="cover"><div><p>Chapter ${c.n}, ${dateOf(c)}</p><h2>${titleOf(c)}</h2>
      <p>${friends === 1 ? html`1 player` : html`${friends} players`}, ${html`<${Played} minutes=${c.minutes} />`}</p></div><${Island} server=${server} state="running" /></div>
    <div class="prose">${told && !plain ? told.text.split('\n\n').map((p, i) => html`<p key=${i} translate="no">${p}</p>`)
      : paragraphs(c.beats).map((p, i) => html`<p key=${i}>${p.map((b, j) => html`<${Beat} key=${j} b=${b} opens=${!i && !j} />${' '}`)}</p>`)}
      ${live && html`<p class="sub">Still being written: the server is on.</p>`}</div>
    ${(told || teller && !live) && html`<div class="row prose-foot"><span class="sub grow">${told ? BY[told.style] : ''}</span>
      ${told && html`<button class="btn ghost small" onClick=${() => setPlain(!plain)}>${plain ? 'Show the told version' : 'Show what happened'}</button>`}
      ${teller && !live && told?.style !== teller && html`<button class="btn small" disabled=${busy} onClick=${tell}>${busy ? 'Telling it…' : 'Tell this chapter'}</button>`}</div>`}
    ${err && html`<div class="err" key="err">${err}</div>`}
    <${WhoWasOn} c=${c} /></article>`;
}

/** Each player's time that day as a bar, with a skull for a death and a star for something reached. */
function WhoWasOn({ c }) {
  const times = c.players.flatMap(p => p.on.flat().map(t => +new Date(t)));
  const from = Math.min(...times), long = Math.max(60000, Math.max(...times) - from), at = t => Math.max(0, Math.min(100, (new Date(t) - from) / long * 100));
  const marks = name => c.beats.filter(b => b.who[0] === name && ['death', 'pvp', 'goal', 'goals'].includes(b.k));
  return html`<section class="evening"><h3>Who was on</h3>
    ${c.players.slice(0, 12).map(p => html`<span class="who" key=${p.name}><span class="avatar small" style=${`--h:${hue(p.name)}`} aria-hidden="true">${[...p.name][0]?.toUpperCase()}</span><b translate="no">${p.name}</b></span>
      <span class="bar" style=${`--h:${hue(p.name)}`} role="img" aria-label=${p.on.map(x => `${clock(x[0])}–${clock(x[1])}`).join(', ')}>
        ${p.on.map(([a, b]) => html`<i style=${`left:${at(a)}%;right:${100 - at(b)}%`}></i>`)}
        ${marks(p.name).map(b => html`<u class=${b.k.startsWith('goal') ? 'star' : ''} style=${`left:${at(b.t)}%`} title=${`${clock(b.t)}${b.count > 1 ? ` ×${b.count}` : ''}`}><${Icon} name=${b.k.startsWith('goal') ? 'star' : 'skull'} size=${12} /></u>`)}</span>`)}
    <span class="hours" aria-hidden="true">${[0, 1, 2, 3].map(i => html`<span>${clock(from + long * i / 3)}</span>`)}</span>
    ${c.players.length > 12 && html`<p class="sub">and ${c.players.length - 12} more</p>`}</section>`;
}

/** Players who'd rather not be in the book: nothing more is written down about them, and the chapters leave them out. */
function Who({ server, story, onClose, onSaved }) {
  const [out, setOut] = useState(story.leftOut);
  const [err, setErr] = useState('');
  const save = async () => { try { await saveConfig(server, { storyLeftOut: out }); onSaved(); onClose(); say('Saved.'); } catch (e) { setErr(e.message); } };
  return html`<${Modal} title="Who's in the story" onClose=${onClose}>
    <p class="sub">Untick a player and the chapters leave them out. Nothing new is written down about them either.</p>
    <div class="who-list">${story.people.map(n => html`<${Check} key=${n} checked=${!out.some(o => o.toLowerCase() === n.toLowerCase())} label=${html`<b translate="no">${n}</b>`}
      onChange=${on => setOut(on ? out.filter(o => o.toLowerCase() !== n.toLowerCase()) : [...out, n])} />`)}</div>
    ${err && html`<div class="err" key="err">${err}</div>`}
    <div class="foot"><button class="btn ghost" onClick=${onClose}>Cancel</button><button class="btn primary" onClick=${save}>Save</button></div><//>`;
}

function Teller({ server, story, onClose, onSaved }) {
  const [pick, setPick] = useState(story.teller ?? '');
  const [err, setErr] = useState('');
  const save = async () => { try { await saveConfig(server, { storyTeller: pick }); onSaved(); onClose(); say('Saved.'); } catch (e) { setErr(e.message); } };
  return html`<${Modal} title="Who tells the story?" onClose=${onClose}>
    <p class="sub">The free AI on this PC can retell a day in its own way, once, after the server stops. It writes in English and gets only what's in the chapter. Names or numbers that aren't in it are thrown out.</p>
    <div class="who-list" role="radiogroup" aria-label="Who tells the story?">${[['', ['Nobody', 'Just the chapters, without any AI.']], ...Object.entries(TELLERS)].map(([id, [label, hint]]) => html`<label class="check" key=${id}>
      <input type="radio" name="teller" checked=${pick === id} onChange=${() => setPick(id)} /><span>${label}<small>${hint}</small></span></label>`)}</div>
    ${err && html`<div class="err" key="err">${err}</div>`}
    <div class="foot"><button class="btn ghost" onClick=${onClose}>Cancel</button><button class="btn primary" onClick=${save}>Save</button></div><//>`;
}
