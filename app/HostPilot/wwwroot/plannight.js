import { html, useState } from './words.js';
import { api } from './api.js';
import { Icon } from './icons.js';
import { Modal, say } from './ui.js';
import { Island, isMc } from './lib.js';
import { clock } from './tale.js';

const pad = n => String(n).padStart(2, '0');
const iso = d => `${d.getFullYear()}-${pad(d.getMonth() + 1)}-${pad(d.getDate())}`;
/** The next Friday (5) or Saturday (6) from today on, as a date. */
const next = (weekday, from = new Date()) => { const d = new Date(from); d.setDate(d.getDate() + (weekday - d.getDay() + 7) % 7); return d; };
const soon = () => { const h = new Date().getHours(); return h < 19 ? '20:00' : `${pad(Math.min(23, h + 1))}:00`; };

/** Plans the evening: what, when, and what HostPilot does by itself. `night` is the one that's planned already, if any. */
export function PlanNight({ servers, night, pick, onPeople, onClose }) {
  const old = night && servers.some(s => s.id === night.server) ? night : null, was = old && new Date(old.at), today = new Date().getDay();
  const [id, setId] = useState(old?.server ?? pick ?? servers[0]?.id);
  const [on, setOn] = useState(old ? old.weekly ? 'weekly' : 'other' : today === 5 ? 'tonight' : 'fri');
  const [date, setDate] = useState(iso(was ?? new Date()));
  const [time, setTime] = useState(was ? `${pad(was.getHours())}:${pad(was.getMinutes())}` : today === 5 ? soon() : '20:00');
  const [busy, setBusy] = useState(false);
  const [err, setErr] = useState('');
  const s = servers.find(x => x.id === id);
  const days = [['tonight', 'Tonight'], today !== 5 && ['fri', 'Friday'], today !== 6 && ['sat', 'Saturday'], ['weekly', 'Every Friday'], ['other', 'Another day']].filter(Boolean);
  /** The evening that's picked. */
  const at = () => {
    if (on === 'other') return `${date}T${time}`;
    if (on === 'tonight') return `${iso(new Date())}T${time}`;
    if (on !== 'weekly') return `${iso(next(on === 'fri' ? 5 : 6))}T${time}`;
    const d = next(5);
    if (new Date(`${iso(d)}T${time}`) <= new Date()) d.setDate(d.getDate() + 7);
    return `${iso(d)}T${time}`;
  };
  const start = new Date(at()), good = !isNaN(start), then = m => clock(+start - m * 60000);
  const go = async (work, done) => { setBusy(true); setErr(''); try { await work(); onClose(); say(done); } catch (e) { setErr(e.message); setBusy(false); } };
  const backs = s && (isMc(s) || s.canBackup);
  return html`<${Modal} title=${old ? 'Change the game night' : 'Plan a game night'} onClose=${onClose}>
    <fieldset class="roles"><legend>What are you playing?</legend><div class="picks">${servers.map(x => html`<button type="button" key=${x.id} class=${x.id === id ? 'on' : ''} aria-pressed=${x.id === id} onClick=${() => setId(x.id)}>
      <${Island} server=${x} state="running" /><b translate="no">${x.name}</b></button>`)}</div></fieldset>
    <fieldset class="roles"><legend>When?</legend><div class="row"><div class="seg flat wrap">${days.map(([k, label]) => html`<button type="button" key=${k} class=${on === k ? 'on' : ''} aria-pressed=${on === k} onClick=${() => { setOn(k); if (k === 'tonight' && new Date(`${iso(new Date())}T${time}`) <= new Date()) setTime(soon()); }}>${label}</button>`)}</div>
      ${on === 'other' && html`<input type="date" aria-label="Day" min=${iso(new Date())} value=${date} onInput=${e => setDate(e.target.value)} />`}
      <input type="time" aria-label="Time" value=${time} onInput=${e => setTime(e.target.value)} /></div></fieldset>
    ${s && good && html`<ol class="ready">
      ${backs && html`<li><span class="num">${then(15)}</span><span>Make a backup</span></li>`}
      <li><span class="num">${then(10)}</span><span>${html`Start ${html`<b translate="no">${s.name}</b>`}, and keep it from falling asleep`}</span></li>
      <li><span class="num">${then(0)}</span><span>${isMc(s) ? 'Tell everyone it has started, in the game and on Discord' : 'Tell everyone on Discord that it has started'}</span></li></ol>`}
    <p class="sub">Friends can say whether they're coming, on their own page. <button type="button" class="linkish" onClick=${onPeople}>Give a friend their page</button></p>
    <p class="sub">This PC has to be on, with HostPilot open. It stays awake from an hour before.</p>
    ${err && html`<div class="err" role="alert">${err}</div>`}
    <div class="foot">${old && html`<button class="btn ghost danger" disabled=${busy} onClick=${() => go(() => api('DELETE', '/night'), 'The game night is off.')}>Call it off</button><span class="spacer"></span>`}
      <button class="btn ghost" onClick=${onClose}>Cancel</button>
      <button class="btn primary" disabled=${busy || !s || !good} onClick=${() => go(() => api('PUT', '/night', { server: id, at: at(), weekly: on === 'weekly' }), 'The game night is planned.')}><${Icon} name="moon" size=${15} /> ${old ? 'Save' : 'Plan it'}</button></div><//>`;
}
