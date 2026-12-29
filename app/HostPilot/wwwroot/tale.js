import { html, language, locale } from './words.js';

// The ready-made words of the story, for its own page and for the page of a friend.
// The server only sends what happened. These are the sentences for it, in every language. A name says nothing about who
// someone is, so no sentence may guess: no "he" or "she" here, and no word in a translation that only fits one of them.

export const clock = t => new Date(t).toLocaleTimeString(locale, { hour: 'numeric', minute: '2-digit' });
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
export function Beat({ b, opens }) {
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
