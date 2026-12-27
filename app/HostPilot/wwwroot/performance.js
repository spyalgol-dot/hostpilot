import { html, useState, useEffect, locale, dec } from './words.js';
import { api } from './api.js';
import { Icon } from './icons.js';
import { every } from './live.js';

const RANGES = [[1, 'Hour'], [24, 'Day'], [168, 'Week'], [720, 'Month']];
const H = 100; // the charts' own height; the page stretches them

const gb = mb => `${dec(mb / 1024, 1)} GB`;
const clock = t => new Date(t).toLocaleTimeString(locale, { hour: '2-digit', minute: '2-digit' });
const day = t => new Date(t).toLocaleDateString(locale, { weekday: 'short', day: 'numeric', month: 'short' });
const when = (t, hours) => hours <= 24 ? clock(t) : `${day(t)}, ${clock(t)}`;
const span = min => min < 90 ? `${min} minute${min === 1 ? '' : 's'}` : `${Math.round(min / 60)} hours`;

/** Stretches without a gap: the server being off leaves a hole, not a line down to zero. */
export function runs(points, minutes) {
  const out = [];
  for (const p of points) {
    const last = out.at(-1);
    if (last && p.t - last.at(-1).t <= minutes * 60000 * 1.5) last.push(p);
    else out.push([p]);
  }
  return out;
}

/** Lines under a chart at round local times: every few minutes, hours or days, whatever leaves about five. */
export function ticks(from, to, hours) {
  const out = [];
  const d = new Date(from);
  if (hours <= 1) { d.setSeconds(0, 0); d.setMinutes(Math.ceil((d.getMinutes() + 1) / 15) * 15); for (; d < to; d.setMinutes(d.getMinutes() + 15)) out.push([+d, clock(d)]); }
  else if (hours <= 24) { d.setMinutes(0, 0, 0); d.setHours(Math.ceil((d.getHours() + 1) / 4) * 4); for (; d < to; d.setHours(d.getHours() + 4)) out.push([+d, clock(d)]); }
  else { const step = hours <= 168 ? 1 : 5; d.setHours(24, 0, 0, 0); for (; d < to; d.setDate(d.getDate() + step)) out.push([+d, new Date(d).toLocaleDateString(locale, step === 1 ? { weekday: 'short' } : { day: 'numeric', month: 'short' })]); }
  return out;
}

function Chart({ title, data, value, extra, max, color, show, note, at, setAt }) {
  const { from, to, points, minutes, hours } = data;
  const x = t => ((t - from) / (to - from)) * 1000;
  const y = v => H - (Math.min(v, max) / max) * (H - 4);
  const have = points.filter(p => value(p) != null);
  const line = (r, get) => r.map(p => `${x(p.t).toFixed(1)},${y(get(p)).toFixed(1)}`);
  const hit = at != null ? have.find(p => p.t === at) : null;
  return html`<figure class="chart">
    <figcaption><b>${title}</b><span class="chart-value">${hit ? show(hit) : note}</span></figcaption>
    <div class="chart-plot">
      <svg viewBox=${`0 0 1000 ${H}`} preserveAspectRatio="none" role="img" aria-label=${`${title}: ${note}`}
        onMouseMove=${e => { const b = e.currentTarget.getBoundingClientRect(); const t = from + ((e.clientX - b.left) / b.width) * (to - from);
          const near = points.reduce((a, p) => !a || Math.abs(p.t - t) < Math.abs(a.t - t) ? p : a, null);
          setAt(near && Math.abs(near.t - t) <= Math.max(minutes * 60000 * 2, (to - from) / 60) ? near.t : null); }} onMouseLeave=${() => setAt(null)}>
        ${data.ticks.map(([t]) => html`<line x1=${x(t)} x2=${x(t)} y1="0" y2=${H} class="chart-grid" />`)}
        <line x1="0" x2="1000" y1=${H / 2 + 2} y2=${H / 2 + 2} class="chart-grid" /><line x1="0" x2="1000" y1=${H} y2=${H} class="chart-grid" />
        ${runs(have, minutes).map(r => r.length === 1
          ? html`<line x1=${x(r[0].t)} x2=${x(r[0].t)} y1=${y(value(r[0]))} y2=${H} stroke=${color} stroke-width="2" vector-effect="non-scaling-stroke" />`
          : html`<g>
            <polygon points=${`${x(r[0].t).toFixed(1)},${H} ${line(r, value).join(' ')} ${x(r.at(-1).t).toFixed(1)},${H}`} fill=${color} opacity=".12" />
            ${extra && html`<polyline points=${line(r, extra).join(' ')} fill="none" stroke=${color} stroke-width="1" opacity=".45" vector-effect="non-scaling-stroke" />`}
            <polyline points=${line(r, value).join(' ')} fill="none" stroke=${color} stroke-width="1.8" stroke-linejoin="round" vector-effect="non-scaling-stroke" /></g>`)}
        ${at != null && html`<line x1=${x(at)} x2=${x(at)} y1="0" y2=${H} class="chart-cursor" vector-effect="non-scaling-stroke" />`}
      </svg>
      ${hit && html`<i class="chart-dot" style=${`left:${x(hit.t) / 10}%;top:${y(value(hit))}%;background:${color}`}></i>`}
    </div>
    <div class="chart-x" aria-hidden="true">${data.ticks.filter(([t]) => x(t) > 25 && x(t) < 975).map(([t, label]) => html`<span style=${`left:${x(t) / 10}%`}>${label}</span>`)}</div>
  </figure>`;
}

/** What the numbers come to, in a sentence or two. */
export function story(sum, hours, minecraft) {
  if (!sum.onMinutes) return '';
  const parts = [`On for ${span(sum.onMinutes)}.`];
  if (minecraft && sum.mostPlayers) parts.push(`Most players: ${sum.mostPlayers}, ${when(sum.mostPlayersAt, hours)}.`);
  if (minecraft && hours > 24 && sum.busiestHour != null) parts.push(`Busiest around ${clock(new Date(2000, 0, 1, sum.busiestHour))}.`);
  if (minecraft) parts.push(sum.slowMinutes ? `Slow for ${span(sum.slowMinutes)}.` : 'Never slow for a whole minute.');
  return parts.join(' ');
}

/** How the server did over the last hour, day, week or month. */
export function Performance({ server }) {
  const [hours, setHours] = useState(24);
  const [raw, setRaw] = useState(null);
  const [err, setErr] = useState('');
  const [at, setAt] = useState(null);
  const minecraft = !server.game || server.game === 'minecraft';
  useEffect(() => {
    let here = true;
    const load = () => api('GET', `/servers/${server.id}/performance?hours=${hours}`).then(r => { if (here) { setRaw(r); setErr(''); } }).catch(e => here && setErr(e.message));
    load();
    const stop = every(60000, load);
    return () => { here = false; stop(); };
  }, [server.id, hours]);
  const ready = raw && raw.hours === hours;
  const data = ready && { ...raw, from: raw.now - hours * 3600000, to: raw.now, ticks: ticks(raw.now - hours * 3600000, raw.now, hours) };
  const pts = ready ? raw.points : [];
  const cpuMax = Math.max(10, ...pts.map(p => p.cpuMax)), ramMax = Math.max(server.ramLimitMb || 0, 512, ...pts.map(p => p.ramMax));
  const most = Math.max(4, ...pts.map(p => p.players));
  const share = { data, at, setAt };
  return html`<section class="card perf">
    <div class="perf-head"><h3><${Icon} name="ticks" /> Performance over time</h3><span class="spacer"></span>
      <div class="seg" role="group" aria-label="How far back">${RANGES.map(([h, label]) => html`<button class=${h === hours ? 'on' : ''} aria-pressed=${h === hours} onClick=${() => { setAt(null); setHours(h); }}>${label}</button>`)}</div></div>
    ${err && html`<div class="err" key="err">${err}</div>`}
    ${ready && !pts.length && html`<p class="sub" style="margin:0">Nothing in this time. HostPilot writes down one line a minute while the server runs, and keeps five weeks.</p>`}
    ${ready && pts.length > 0 && html`
      <p class="sub perf-story">${at != null ? when(at, hours) : story(raw.summary, hours, minecraft)}</p>
      <div class="charts">
        ${minecraft && html`<${Chart} ...${share} title="Players" value=${p => p.players} max=${most} color="var(--info)" show=${p => `${p.players} online`} note=${`Most ${raw.summary.mostPlayers}`} />`}
        ${minecraft && pts.some(p => p.tps != null) && html`<${Chart} ...${share} title="Ticks a second" value=${p => p.tps} extra=${p => p.tpsMin} max=${20} color="var(--good)"
          show=${p => `${p.tps} of 20${p.tpsMin < p.tps - 1 ? `, lowest ${p.tpsMin}` : ''}`} note="20 is full speed" />`}
        <${Chart} ...${share} title="CPU" value=${p => p.cpu} extra=${p => p.cpuMax} max=${cpuMax} color="var(--accent)"
          show=${p => `${Math.round(p.cpu)}%, most ${Math.round(p.cpuMax)}%`} note=${`Most ${Math.round(raw.summary.cpuMax)}% of the PC`} />
        <${Chart} ...${share} title="Memory" value=${p => p.ram} max=${ramMax} color="var(--violet)" show=${p => gb(p.ram)} note=${`Most ${gb(raw.summary.ramMax)}${server.ramLimitMb ? ` of ${gb(server.ramLimitMb)}` : ''}`} />
      </div>`}
  </section>`;
}
