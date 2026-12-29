import { html, useState, locale } from './words.js';
import { Icon } from './icons.js';
import { Names, clock } from './tale.js';

// The planned game night, as a card: for friends on their own page, and as a strip on the host's Home.

const midnight = t => { const d = new Date(t); return Date.UTC(d.getFullYear(), d.getMonth(), d.getDate()) / 864e5; };
const daysTo = at => midnight(at) - midnight(Date.now());

/** The day and the time on a tile. A day that's further off than a week has its date instead. */
const When = ({ at }) => html`<div class="night-when"><b>${new Date(at).toLocaleDateString(locale, daysTo(at) < 7 ? { weekday: 'short' } : { day: 'numeric', month: 'short' })}</b><span>${clock(at)}</span></div>`;
const Title = ({ name }) => html`Game night on ${html`<span translate="no">${name}</span>`}`;

/** Who's coming, who isn't and who hasn't said. */
const Who = ({ all, one, more }) => all.length > 0 && html` ${all.length === 1 ? one(html`<${Names} all=${all} />`) : more(html`<${Names} all=${all} />`)}`;

/** For a friend: when it is, who's coming, and whether you are. */
export function Night({ night: n, named, mayAnswer, onAnswer }) {
  const [busy, setBusy] = useState(false);
  const say = async coming => { setBusy(true); await onAnswer(coming); setBusy(false); };
  const left = daysTo(n.at);
  return html`<section class="card night"><${When} at=${n.at} />
    <div class="grow"><h3>${named ? html`<${Title} name=${n.name} />` : 'Game night'}</h3>
      <p class="sub">${n.at <= Date.now() ? 'It has started.' : left === 0 ? 'Today.' : left === 1 ? 'Tomorrow.' : `In ${left} days.`}
        <${Who} all=${n.coming} one=${x => html`${x} is coming.`} more=${x => html`${x} are coming.`} />
        <${Who} all=${n.away} one=${x => html`${x} can't make it this time.`} more=${x => html`${x} can't make it this time.`} />
        <${Who} all=${n.open} one=${x => html`${x} hasn't said yet.`} more=${x => html`${x} haven't said yet.`} /></p>
      ${mayAnswer && html`<div class="row tight" role="group" aria-label="Are you coming?">
        <button class=${`btn ${n.mine === false ? '' : 'primary'}`} aria-pressed=${n.mine === true} disabled=${busy} onClick=${() => say(true)}><${Icon} name=${n.mine === true ? 'check' : 'user'} size=${16} /> ${n.mine === true ? "You're coming" : "I'm coming"}</button>
        <button class=${`btn ${n.mine === false ? 'primary' : ''}`} aria-pressed=${n.mine === false} disabled=${busy} onClick=${() => say(false)}>${n.mine === false ? "You can't make it" : 'Not this time'}</button></div>`}</div></section>`;
}

/** For the host, on Home: what happens by itself, and the ways to change it. */
export function NightStrip({ night: n, server, faces, onChange, onStart, onOpen }) {
  const n1 = n.coming.length, up = server.state === 'running' || server.state === 'starting', backs = !server.game || server.game === 'minecraft' || server.canBackup;
  const start = clock(n.at - 10 * 60000);
  return html`<section class="card night" aria-label="Game night"><${When} at=${n.at} />
    <div class="grow"><h3><${Title} name=${n.name} /></h3>
      <p class="sub">${n1 === 0 ? 'Nobody has said they are coming yet.' : n1 === 1 ? '1 friend is coming.' : `${n1} friends are coming.`} ${
        n.problem ? '' : n.at <= Date.now() && up ? 'It has started.' : up ? 'The server is on already.' : n.done > 0 ? `HostPilot starts the server at ${start}.` : backs ? `HostPilot makes a backup and starts the server at ${start}.` : `HostPilot starts the server at ${start}.`}${n.weekly && html` It comes back every week.`}</p>
      ${n.problem && html`<p class="warn-text" role="alert">${n.problem}</p>`}</div>
    ${faces}<button class="btn" onClick=${onChange}>Change</button>
    ${up ? html`<button class="btn" onClick=${onOpen}>Open</button>` : html`<button class="btn primary" onClick=${onStart}><${Icon} name="play" size=${14} /> Start it now</button>`}</section>`;
}
