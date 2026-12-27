import { html, useState, useEffect, useRef, locale } from './words.js';
import { api, reach } from './api.js';
import { openResult } from './pc.js';
import { Icon } from './icons.js';
import { Backdrop, DangerConfirm, Switch, ask, say, copy } from './ui.js';
import { askAssistant } from './lib.js';
import { SharedCard, SendCard } from './shared.js';

/** The world: who shares it, sending it on, making more of it, and swapping it for another one. */
export function WorldTab({ server, lines, onJob }) {
  const [config, setConfig] = useState(null);
  const [err, setErr] = useState('');
  const [radius, setRadius] = useState(2000);
  const [danger, setDanger] = useState(null);
  const running = server.state === 'running';
  const stopped = server.state === 'stopped' || server.state === 'crashed';
  useEffect(() => { api('GET', `/servers/${server.id}/config`).then(setConfig).catch(e => setErr(e.message)); }, [server.id]);

  const job = async (method, path, body, onDone, onResult) => {
    setErr('');
    try { onJob(await api(method, path, body), onDone, onResult); } catch (e) { setErr(e.message); }
  };
  const saveCfg = async patch => {
    setErr('');
    try { await api('PUT', `/servers/${server.id}/config`, patch); setConfig(c => ({ ...c, ...patch })); say('Saved.'); } catch (e) { setErr(e.message); }
  };
  const cmd = async (...list) => {
    setErr('');
    try {
      for (const c of list) {
        const { output } = await api('POST', `/servers/${server.id}/command`, { command: c });
        if (/unknown (or incomplete )?command|<--\[HERE\]/i.test(output)) throw new Error("This server doesn't have Chunky yet. Add it to the server, restart the server, then try again.");
      }
      return true;
    } catch (e) { setErr(e.message); }
  };
  const chunky = [...(lines || [])].reverse().find(l => l.includes('[Chunky]') || l.includes('Task running for') || l.includes('Task finished for'));
  if (!config) return html`<p class="sub">${err || 'Loading…'}</p>`;

  return html`
    ${err && html`<div class="err" key="err">${err}</div>`}
    <div class="wide-cards">
    <${SharedCard} server=${server} stopped=${stopped} onJob=${onJob} />
    <${SendCard} server=${server} stopped=${stopped} onJob=${onJob} />
    <${ImportWorld} server=${server} stopped=${stopped} onAsk=${setDanger} onJob=${onJob} />
    <section class="card"><div class="card-top"><h3><${Icon} name="download" /> Save the world as a file</h3>
      <button class="btn" onClick=${() => job('POST', `/servers/${server.id}/export-world`, undefined, null, openResult)}>Export as .zip</button></div>
      <p class="sub" style="margin:0">A .zip that opens in singleplayer, or on any other server.</p></section>
    <section class="card"><h3><${Icon} name="world" /> Make land ahead of time</h3>
      <p class="sub">New land is what makes a server stutter when friends explore. This makes it before they get there. It needs Chunky, one of the speed-up mods.</p>
      <div class="row">
        <input type="number" class="short" min="100" step="100" value=${radius} onInput=${e => setRadius(+e.target.value)} aria-label="Radius in blocks" />
        <span class="sub">blocks around the middle of the world</span>
        <button class="btn" disabled=${!running || !(radius >= 100)} onClick=${async () => { if (await cmd('chunky center 0 0', `chunky radius ${radius}`, 'chunky start')) say('Started. It goes on in the background.'); }}>Start</button>
        <button class="btn ghost" disabled=${!running} onClick=${() => cmd('chunky pause')}>Pause</button>
        <button class="btn ghost" disabled=${!running} onClick=${() => cmd('chunky continue')}>Go on</button>
      </div>
      ${!running ? html`<p class="sub" style="margin:8px 0 0">Start the server to use this.</p>` : chunky && html`<p class="sub" style="margin:8px 0 0">${chunky.replace(/^\[[^\]]*\] \[[^\]]*\]: /, '')}</p>`}
    </section>
    <${MapPresetCard} server=${server} stopped=${stopped} config=${config} saveCfg=${saveCfg} job=${job} />
    <section class="card danger-zone"><h3><${Icon} name="alert" /> Start a dimension over</h3>
      <p class="sub">HostPilot backs up first, but players lose anything they built there since.${!stopped ? ' Stop the server to use these.' : ''}</p>
      <div class="danger-row">
        <div class="grow"><b>Reset the Nether</b><div class="sub">Every Nether build, portal link and fortress goes. It is made again on the next visit.</div></div>
        <button class="btn danger-solid" disabled=${!stopped} onClick=${() => setDanger({ title: 'Reset the Nether', word: 'nether',
          body: 'Everything built in the Nether is deleted for good (a backup is taken first). Portals lead to a brand-new Nether.',
          go: () => job('POST', `/servers/${server.id}/reset/nether`) })}>Reset the Nether</button>
      </div>
      <div class="danger-row">
        <div class="grow"><b>Reset the End</b><div class="sub">The End islands, builds and the dragon fight start over.</div></div>
        <button class="btn danger-solid" disabled=${!stopped} onClick=${() => setDanger({ title: 'Reset the End', word: 'end',
          body: 'Every End island, build and elytra spot is deleted for good (a backup is taken first). The dragon fight starts over.',
          go: () => job('POST', `/servers/${server.id}/reset/end`) })}>Reset the End</button>
      </div>
    </section>
    </div>
    ${danger && html`<${DangerConfirm} ...${danger} onClose=${() => setDanger(null)} />`}`;
}

/** Minigame maps (Lucky Block Bedwars, Hunger Games…): keep the ready-to-play world and put it back after every game. */
function MapPresetCard({ server, stopped, config, saveCfg, job }) {
  const [savedAt, setSavedAt] = useState(undefined);
  const load = () => api('GET', `/servers/${server.id}/map`).then(r => setSavedAt(r.savedAt)).catch(() => {});
  useEffect(() => { load(); }, [server.id]);
  const run = async (action, q) => (!q || await ask(q)) && job('POST', `/servers/${server.id}/map/${action}`, undefined, load);
  return html`<section class="card"><h3><${Icon} name="restart" /> Fresh map for every game</h3>
    <p class="sub">For minigame maps: save the world while it's ready to play, then get a fresh copy back after every game.</p>
    <div class="row" style="margin-bottom:10px">
      <span class="grow sub">${savedAt === undefined ? '' : savedAt ? `Saved ${new Date(savedAt).toLocaleString(locale)}.` : 'Nothing saved yet.'}</span>
      <button class="btn" disabled=${!stopped} title=${stopped ? '' : 'Stop the server first'}
        onClick=${() => run('save', savedAt && { title: 'Replace the saved map?', body: 'The map as it is now becomes the one you go back to.', yes: 'Replace it' })}>Save this map</button>
      <button class="btn primary" disabled=${!stopped || !savedAt} title=${stopped ? '' : 'Stop the server first'}
        onClick=${() => run('reset', { title: 'Put the fresh map back?', body: 'Everything that changed since you saved it is replaced.', yes: 'Put it back', danger: true })}>Put the saved map back</button>
    </div>
    <${Switch} checked=${config.resetMapOnStart} disabled=${!savedAt} onChange=${v => saveCfg({ resetMapOnStart: v })} label="Put it back every time the server starts" hint="Each round begins fresh. Players' items and levels go back too." />
  </section>`;
}

const ago = t => {
  const d = (Date.now() - new Date(t)) / 86400000;
  return d < 1 ? 'today' : d < 2 ? 'yesterday' : d < 30 ? `${Math.floor(d)} days ago` : new Date(t).toLocaleDateString(locale);
};

/** Bring in a singleplayer world from this PC's launchers, or a .zip someone sent. */
function ImportWorld({ server, stopped, onAsk, onJob }) {
  const [saves, setSaves] = useState(null);
  const [err, setErr] = useState('');
  const [msg, setMsg] = useState('');
  const [q, setQ] = useState('');
  const pick = useRef();
  useEffect(() => { api('GET', '/saves').then(setSaves).catch(e => setErr(e.message)); }, []);

  const replace = (what, go) => onAsk({ title: 'Replace the world', word: 'replace',
    body: `${server.name}'s current world is swapped for ${what}. HostPilot backs the current one up first, so you can get it back on the Backups page.`, go });
  const run = async f => { setErr(''); setMsg(''); try { onJob(await f(), () => setMsg('')); setMsg('Importing… watch the progress in the corner.'); } catch (e) { setErr(e.message); } };
  const fromSave = s => replace(`"${s.name}" (${s.launcher})`, () => run(() => api('POST', `/servers/${server.id}/world/import`, { path: s.path })));
  const fromZip = file => replace(`the world in ${file.name}`, () => run(async () => {
    const r = await reach(`/api/servers/${server.id}/world/upload`, { method: 'POST', headers: { 'X-HostPilot': '1' }, body: file });
    if (!r.ok) throw new Error((await r.json().catch(() => null))?.error || 'Upload failed.');
    return r.json();
  }));
  const shown = (saves || []).filter(s => !q || `${s.name} ${s.launcher}`.toLowerCase().includes(q.toLowerCase()));

  return html`<section class="card"><div class="card-top"><h3><${Icon} name="upload" /> Play on another world</h3>
      <button class="btn" disabled=${!stopped} onClick=${() => pick.current.click()}>Upload a .zip</button>
      <input ref=${pick} type="file" accept=".zip" hidden onChange=${e => { e.target.files[0] && fromZip(e.target.files[0]); e.target.value = ''; }} /></div>
    <p class="sub">Play a singleplayer world with friends: pick one from this PC (Minecraft, TLauncher, CurseForge, Modrinth, Prism) or upload a .zip.
      ${!stopped && html` <b>Stop the server first.</b>`}</p>
    ${err && html`<div class="err" key="err">${err}</div>`}${msg && html`<div class="ok" key="ok" style="margin-bottom:8px">${msg}</div>`}
    ${saves?.length > 6 && html`<input type="text" placeholder="Search worlds…" value=${q} onInput=${e => setQ(e.target.value)} style="margin-bottom:8px" />`}
    ${saves?.length === 0 && html`<p class="sub">No singleplayer worlds found on this PC.</p>`}
    <div class="saves">${shown.slice(0, 40).map(s => html`<div class="save">
      ${s.hasIcon ? html`<img src=${`/api/saves/icon?path=${encodeURIComponent(s.path)}`} alt="" width="40" height="40" />` : html`<span class="save-blank"></span>`}
      <div class="grow"><b translate="no">${s.name}</b><div class="sub">${s.launcher} · played ${ago(s.played)}</div></div>
      <button class="btn small" disabled=${!stopped} onClick=${() => fromSave(s)}>Use this world</button>
    </div>`)}</div>
  </section>`;
}

/** Shown when a server crashed: what broke, which mod is to blame, and a button for each thing to try. */
export function CrashBox({ server, onJob }) {
  const [crash, setCrash] = useState(null);
  const [open, setOpen] = useState(false);
  const [err, setErr] = useState('');
  useEffect(() => { setErr(''); if (server.state === 'crashed') api('GET', `/servers/${server.id}/crash`).then(setCrash).catch(() => {}); }, [server.state]);
  if (server.state !== 'crashed' || !crash) return null;
  const fix = async f => {
    if (!f.install && !await ask({ title: `Switch ${f.name} off?`, body: "The server starts without it. While it's off, blocks and items it added disappear from the world. A backup is made first.", yes: 'Switch it off and start' })) return;
    setErr('');
    try { onJob(await api('POST', `/servers/${server.id}/crash/fix`, { file: f.file, install: f.install })); } catch (e) { setErr(e.message); }
  };
  return html`<div class="alert">
    ${crash.file === 'latest.log' ? 'The server closed' : 'Crash report from'} ${new Date(crash.time).toLocaleString(locale)}${crash.cause ? `: ${crash.cause}` : ''}.
    ${crash.hint && html`<div>${crash.hint}</div>`}
    ${crash.fixes.slice(0, 3).map((f, i) => html`<div class="row" style="margin:6px 0">
      <span class="grow">${i === 0 ? 'Likely cause: ' : 'Or: '}<b translate="no">${f.name}</b> ${f.why}.</span>
      <button class="btn small" onClick=${() => fix(f)}>${f.install ? 'Get it and start' : 'Switch it off and start'}</button></div>`)}
    ${err && html`<div class="err" key="err">${err}</div>`}
    <button class="btn ghost small" onClick=${() => setOpen(true)}>View crash report</button>
    <button class="btn ghost small" onClick=${() => askAssistant('crash')}>Explain this crash</button>
    ${open && html`<${Backdrop} onClose=${() => setOpen(false)}>
      <div class="modal wide" role="dialog"><h2>${crash.file}</h2><pre class="console" style="max-height:60vh" translate="no">${crash.text}</pre>
        <div class="foot"><button class="btn" onClick=${() => copy(crash.text, () => say('Copied.'))}>Copy</button>
          <button class="btn ghost" onClick=${() => setOpen(false)}>Close</button></div></div><//>`}
  </div>`;
}
