import { html, useState } from './words.js';
import { useEscape } from './ui.js';
import { Chaos, TOUR } from './lib.js';

const seen = () => { try { localStorage.setItem(TOUR, 'seen'); } catch { /* then it comes back next time */ } };

const STOPS = [
  ['glad', "Hi, I'm Chaos. This is home.", 'Every server you make gets its own island. Press Start on one and your friends can join.', 'Next: invite a friend'],
  ['glad', 'One link brings a friend in', 'Press the little person next to a server. You get one link to send, and it helps your friend get the right version, the mods and the address.', 'Next: play together'],
  ['glad', 'Pick an evening together', 'Game night makes a backup, starts the server on time and tells everyone. Friends can even get a page of their own, without this app.', 'Next: ask me things'],
  ['calm', "I'm always in the corner", "Press my face on the left when something's wrong or you want something changed. I show you what I'd do, and nothing happens before you say yes.", 'Got it'],
];

/** Chaos shows the way: four short stops in the corner. The page behind it keeps working. */
export function Tour({ onClose }) {
  const [at, setAt] = useState(0);
  const close = () => { seen(); onClose(); };
  useEscape(close);
  const [mood, title, text, next] = STOPS[at], last = at === STOPS.length - 1;
  return html`<div class="tour" role="dialog" aria-label="Welcome tour"><div class="tour-face"><${Chaos} mood=${mood} size=${44} /></div>
    <div class="grow"><div aria-live="polite" key=${at}><h2>${title}</h2><p>${text}</p></div>
      <div class="row"><span class="dots" role="img" aria-label=${`Stop ${at + 1} of ${STOPS.length}`}>${STOPS.map((_, i) => html`<i class=${i === at ? 'on' : ''}></i>`)}</span><span class="grow"></span>
        ${!last && html`<button class="btn ghost" onClick=${close}>Skip</button>`}<button class="btn primary" onClick=${() => last ? close() : setAt(at + 1)}>${next}</button></div></div></div>`;
}
