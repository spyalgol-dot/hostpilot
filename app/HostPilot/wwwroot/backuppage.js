import { html, useState, useEffect } from './vendor/preact-htm.js';
import { api } from './api.js';
import { Icon } from './icons.js';
import { Row, say } from './ui.js';
import { isMc } from './lib.js';
import { BackupCopy, BackupKind, BackupList } from './backups.js';

const EVERY = [[0, 'Off'], [1, 'Every hour'], [3, 'Every 3 hours'], [6, 'Every 6 hours'], [12, 'Every 12 hours'], [24, 'Every day']];

/** Copies of the world (or another game's save), and the things that happen every day. */
export function BackupsPage({ server, onJob }) {
  const minecraft = isMc(server), can = minecraft || server.canBackup;
  const [backups, setBackups] = useState(null);
  const [config, setConfig] = useState(null);
  const [err, setErr] = useState('');
  const stopped = server.state === 'stopped' || server.state === 'crashed';
  const load = () => Promise.all([can ? api('GET', `/servers/${server.id}/backups`) : [], api('GET', `/servers/${server.id}/config`)])
    .then(([b, c]) => { setBackups(b); setConfig(c); }).catch(e => setErr(e.message));
  useEffect(() => { load(); }, [server.id]);
  const job = async (method, path, body, title, done) => {
    setErr('');
    try { onJob(await api(method, path, body), load, done); } catch (e) { setErr(e.message); }
  };
  const saveCfg = async patch => {
    setErr('');
    try { await api('PUT', `/servers/${server.id}/config`, patch); setConfig(c => ({ ...c, ...patch })); say('Saved.'); } catch (e) { setErr(e.message); }
  };
  if (!config) return html`<p class="sub">${err || 'Loading…'}</p>`;
  return html`
    ${err && html`<div class="err" key="err">${err}</div>`}
    ${!can ? html`<section class="card"><h3><${Icon} name="backup" /> Backups</h3>
        <p class="sub" style="margin:0">${server.game === 'lobby' ? 'A lobby has no world of its own. The servers in it have their own backups.' : `${server.gameName} keeps its saves outside the server folder and makes its own autosaves, so HostPilot doesn't back it up.`}</p></section>`
    : html`<section class="card"><div class="card-top"><h3><${Icon} name="backup" /> Backups</h3>
        <button class="btn primary" onClick=${() => job('POST', `/servers/${server.id}/backups`)}>Back up now</button></div>
        <p class="sub">${minecraft ? 'The world, mods and settings, taken while the server runs. Logs and things that can be downloaded again are left out.'
          : "The save folder, taken while the server runs, so a backup can miss the last few minutes before the game's own save."}</p>
        <div class="set-rows">
          <${Row} label="Make one by itself"><select value=${config.backupEveryHours} onChange=${e => saveCfg({ backupEveryHours: +e.target.value })}>
            ${EVERY.map(([v, l]) => html`<option value=${v}>${l}</option>`)}</select><//>
          <${Row} label="Keep the newest" hint="Older ones go when a new one is made. Locked ones always stay."><input type="number" class="short" min="1" max="200" value=${config.backupKeep}
            onChange=${e => { const n = Math.min(200, Math.max(1, Math.round(+e.target.value) || 1)); e.target.value = n; saveCfg({ backupKeep: n }); }} /><//>
        </div>
        <${BackupCopy} server=${server} backups=${backups} onJob=${onJob} onChanged=${load} />
        <${BackupKind} server=${server} config=${config} backups=${backups} onSave=${saveCfg} onChanged=${load} />
        <${BackupList} server=${server} backups=${backups} config=${config} stopped=${stopped} minecraft=${minecraft} job=${job} />
      </section>`}
    <${Schedule} server=${server} minecraft=${minecraft} canBackup=${can} schedule=${config.schedule || []} onSave=${s => saveCfg({ schedule: s })} />`;
}

function Schedule({ server, minecraft, canBackup, schedule, onSave }) {
  const change = (i, patch) => onSave(schedule.map((x, j) => j === i ? { ...x, ...patch } : x));
  return html`<section class="card"><div class="card-top"><h3><${Icon} name="clock" /> Every day</h3>
      <button class="btn" onClick=${() => onSave([...schedule, { time: '05:00', action: 'restart' }])}><${Icon} name="plus" size=${14} /> Add</button></div>
    ${schedule.length === 0 && html`<p class="sub" style="margin:0">Nothing yet. A restart every night keeps a server that's always on running smoothly.</p>`}
    ${schedule.map((t, i) => html`<div class="day-row">
      <input type="time" aria-label="Time" value=${t.time} onChange=${e => e.target.value && change(i, { time: e.target.value })} />
      <select aria-label="What happens" value=${t.action} onChange=${e => change(i, { action: e.target.value })}>
        <option value="restart">${minecraft ? 'Restart (friends are warned at 5 and 1 minutes)' : 'Restart'}</option>${canBackup && html`<option value="backup">Back up</option>`}
        ${(minecraft || server.takesCommands) && html`<option value="command">Run a command</option>`}</select>
      ${t.action === 'command' && html`<input type="text" class="grow" aria-label="Command" placeholder="say Good morning!" value=${t.command || ''} onChange=${e => change(i, { command: e.target.value })} />`}
      <button class="icon-btn" aria-label="Remove" title="Remove" onClick=${() => onSave(schedule.filter((_, j) => j !== i))}><${Icon} name="x" size=${15} /></button>
    </div>`)}
  </section>`;
}
