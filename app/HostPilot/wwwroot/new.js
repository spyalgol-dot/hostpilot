import { html, useState, useEffect } from './words.js';
import { api, parse, reach } from './api.js';
import { Icon } from './icons.js';
import { Modal, Check } from './ui.js';
import { RamSlider, askAssistant } from './lib.js';
import { ModrinthSearch } from './mods.js';
import { SetupPick, PlanPick } from './setupfile.js';

/** New server: Minecraft or one of the other games HostPilot can host. */
export function NewServer(props) {
  const [games, setGames] = useState(null);
  const [game, setGame] = useState(props.start?.game || 'minecraft');
  useEffect(() => { api('GET', '/games').then(setGames).catch(() => setGames([])); }, []);
  const picker = games?.length > 1 && html`<label class="field"><span>Game</span>
    <select value=${game} onChange=${e => setGame(e.target.value)}>
      ${games.map(g => html`<option value=${g.id}>${g.id === 'minecraft' ? 'Minecraft' : g.id === 'custom' ? 'Another game (custom server)' : g.name}</option>`)}</select></label>`;
  const def = games?.find(g => g.id === game);
  return game === 'minecraft' || !def
    ? html`<${NewMinecraftServer} ...${props} picker=${picker} />`
    : game === 'custom'
      ? html`<${NewCustomServer} ...${props} game=${def} picker=${picker} />`
      : html`<${NewGameServer} key=${game} ...${props} game=${def} picker=${picker} />`;
}

function NewGameServer({ game, picker, onClose, onCreated }) {
  const [f, setF] = useState({ name: '', port: game.defaultPort, password: '', maxPlayers: game.id === 'lobby' ? 50 : 10 });
  const [err, setErr] = useState('');
  const [busy, setBusy] = useState(false);
  const set = (k, v) => setF(x => ({ ...x, [k]: v }));
  useEffect(() => { api('GET', `/free-port?game=${game.id}`).then(p => set('port', p)).catch(() => {}); }, []);
  const create = async () => {
    setErr(''); setBusy(true);
    try { onCreated(await api('POST', '/games/servers', { game: game.id, name: f.name.trim(), port: f.port, password: f.password || null, maxPlayers: f.maxPlayers })); }
    catch (e) { setErr(e.message); setBusy(false); }
  };
  const ready = f.name.trim() && (!game.needsPassword || f.password) && !busy;
  const ports = game.ports.map(p => `${f.port + p.offset} ${p.proto.toUpperCase()}`).join(', ');
  return html`<${Modal} title="New server" onClose=${onClose}>
    ${picker}
    ${game.notes && html`<p class="sub" style="margin-top:-4px">${game.notes}</p>`}
    <label class="field"><span>Name</span>
      <input type="text" value=${f.name} placeholder="Friends' ${game.name}" maxlength="64" onInput=${e => set('name', e.target.value)} autofocus /></label>
    <div class="grid2">
      <label class="field"><span>Port</span>
        <input type="number" value=${f.port} onInput=${e => set('port', +e.target.value)} /><small>Uses ${ports}.</small></label>
      <label class="field"><span>Players</span>
        <input type="number" min="1" max=${game.id === 'lobby' ? 500 : 64} value=${f.maxPlayers} onInput=${e => set('maxPlayers', +e.target.value)} /></label>
    </div>
    ${game.id !== 'lobby' && !game.noPassword && html`<label class="field"><span>Password${game.needsPassword ? '' : ' (optional)'}</span>
      <input type="text" value=${f.password} maxlength="64" onInput=${e => set('password', e.target.value)} />
      <small>Friends type it when they join.${game.needsPassword ? ` ${game.name} needs one.` : ''}</small></label>`}
    <p class="sub">${game.id === 'lobby' ? 'One address for several of your Minecraft servers. Friends join it and change servers in the game. After this you pick which servers are in it.' : game.fromSite ? 'HostPilot downloads the server from the game\'s own site. It\'s a small download.' : html`HostPilot downloads the dedicated server with Valve's SteamCMD (no Steam account needed). It's a few GB, so the first download takes a while.`}</p>
    ${err && html`<div class="err" key="err">${err}</div>`}
    <div class="foot">
      <button class="btn ghost" onClick=${onClose}>Cancel</button>
      <button class="btn primary" onClick=${create} disabled=${!ready}>Create server</button>
    </div>
  <//>`;
}

const SOURCES = [['steam', 'Download from Steam'], ['folder', 'Copy a folder I have'], ['empty', 'Start empty']];

function NewCustomServer({ game, picker, onClose, onCreated }) {
  const [f, setF] = useState({ name: '', title: '', source: 'steam', steamAppId: '', folder: '', port: game.defaultPort, password: '', maxPlayers: 10,
    args: '', ports: [{ offset: 0, proto: 'udp', what: 'game' }], logFile: '', readyText: '', saveDir: '' });
  const [err, setErr] = useState('');
  const [busy, setBusy] = useState(false);
  const set = (k, v) => setF(x => ({ ...x, [k]: v }));
  useEffect(() => { api('GET', '/free-port?game=custom').then(p => set('port', p)).catch(() => {}); }, []);
  const create = async () => {
    setErr(''); setBusy(true);
    try {
      onCreated(await api('POST', '/custom/servers', {
        name: f.name.trim(), port: f.port, password: f.password || null, maxPlayers: f.maxPlayers, source: f.source,
        steamAppId: +f.steamAppId || 0, folder: f.folder.trim() || null,
        custom: { title: f.title.trim() || f.name.trim(), exe: '', args: f.args, ports: f.ports, logFile: f.logFile || null, readyText: f.readyText || null, saveDir: f.saveDir || null },
      }));
    } catch (e) { setErr(e.message); setBusy(false); }
  };
  const ready = f.name.trim() && !busy && (f.source !== 'steam' || +f.steamAppId > 0) && (f.source !== 'folder' || f.folder.trim());
  return html`<${Modal} title="New custom server" onClose=${onClose}>
    ${picker}
    <p class="sub" style="margin-top:-4px">For any game with a dedicated server program. HostPilot runs it, shows its console, backs up its saves and helps friends connect.
      <button class="btn ghost small" onClick=${() => askAssistant('custom')}><${Icon} name="sparkle" size=${13} /> Ask the assistant how</button></p>
    <div class="grid2">
      <label class="field"><span>Server name</span>
        <input type="text" value=${f.name} placeholder="Friends' server" maxlength="64" onInput=${e => set('name', e.target.value)} autofocus /></label>
      <label class="field"><span>Game</span>
        <input type="text" value=${f.title} placeholder="Like Project Zomboid" maxlength="64" onInput=${e => set('title', e.target.value)} /></label>
    </div>
    <label class="field"><span>Where the server's files come from</span>
      <div class="seg">${SOURCES.map(([k, label]) => html`<button class=${f.source === k ? 'on' : ''} onClick=${() => set('source', k)}>${label}</button>`)}</div></label>
    ${f.source === 'steam' && html`<label class="field"><span>Steam app ID of the dedicated server</span>
      <input type="number" min="1" value=${f.steamAppId} placeholder="Like 376030" onInput=${e => set('steamAppId', e.target.value)} />
      <small>Search the game's "Dedicated Server" on <a href="https://steamdb.info" target="_blank" rel="noreferrer">steamdb.info</a>. Downloaded with SteamCMD, free, no Steam account needed (a few games do need one).</small></label>`}
    ${f.source === 'folder' && html`<label class="field"><span>The server's folder</span>
      <input type="text" value=${f.folder} placeholder="D:\\Servers\\MyGame" onInput=${e => set('folder', e.target.value)} />
      <small>HostPilot copies it, so the original stays as it is.</small></label>`}
    ${f.source === 'empty' && html`<p class="sub">You'll add the files on the Files page, then pick the program in Settings.</p>`}
    <div class="grid2">
      <label class="field"><span>Main port</span><input type="number" value=${f.port} onInput=${e => set('port', +e.target.value)} /></label>
      <label class="field"><span>Players</span><input type="number" min="1" max="256" value=${f.maxPlayers} onInput=${e => set('maxPlayers', +e.target.value)} /></label>
    </div>
    <label class="field"><span>Password (optional)</span><input type="text" value=${f.password} maxlength="64" onInput=${e => set('password', e.target.value)} /></label>
    <details class="setup-more"><summary>How it starts (you can change all of this later)</summary>
      <label class="field"><span>Command line</span>
        <input type="text" value=${f.args} placeholder=${'-port {port} -servername "{name}"'} maxlength="1000" onInput=${e => set('args', e.target.value)} />
        <small>HostPilot fills in {port}, {name}, {password}, {players} and {dir}. The program is picked after the files arrive.</small></label>
      <div class="field"><span>Ports friends need</span><${PortList} ports=${f.ports} base=${f.port} onChange=${v => set('ports', v)} /></div>
      <div class="grid2">
        <label class="field"><span>Save folder</span><input type="text" value=${f.saveDir} placeholder="Saves" onInput=${e => set('saveDir', e.target.value)} /><small>Inside the server folder. Turns on backups.</small></label>
        <label class="field"><span>"Ready" line in its console</span><input type="text" value=${f.readyText} placeholder="Server started" maxlength="200" onInput=${e => set('readyText', e.target.value)} /></label>
      </div>
      <label class="field"><span>Log file (if it doesn't print to its console)</span><input type="text" value=${f.logFile} placeholder="Logs\\server.log" onInput=${e => set('logFile', e.target.value)} /></label>
    </details>
    ${err && html`<div class="err" key="err">${err}</div>`}
    <div class="foot">
      <button class="btn ghost" onClick=${onClose}>Cancel</button>
      <button class="btn primary" onClick=${create} disabled=${!ready}>Create server</button>
    </div>
  <//>`;
}

const faster = { fabric: 'Lithium, C2ME, FerriteCore, ScalableLux, Krypton, spark and Chunky', neoforge: 'Lithium, FerriteCore, ScalableLux, spark and Chunky', forge: 'FerriteCore, spark and Chunky' };

function NewMinecraftServer({ onClose, onCreated, picker, start }) {
  const [versions, setVersions] = useState(null);
  const [system, setSystem] = useState(null);
  const [types, setTypes] = useState([]);
  const [f, setF] = useState({ name: '', loader: 'fabric', mcVersion: '', ramMb: 4096, port: 25565, allowCracked: true, acceptEula: false, optimize: true });
  const [err, setErr] = useState('');
  const set = (k, v) => setF(x => ({ ...x, [k]: v }));

  useEffect(() => {
    api('GET', '/server-types').then(setTypes).catch(e => setErr(e.message));
    api('GET', '/system').then(s => { setSystem(s); setF(x => ({ ...x, ramMb: Math.max(2048, Math.min(x.ramMb, Math.floor((s.freeCommitMb - 1024) / 512) * 512)) })); }).catch(() => {});
    api('GET', '/free-port').then(p => set('port', p)).catch(() => {}); // keeps 25565
  }, []);

  // Each type runs its own set of Minecraft versions; the one already picked stays when the new type has it too.
  useEffect(() => {
    let stale = false;
    setVersions(null); setErr('');
    api('GET', `/versions?type=${f.loader}`).then(v => {
      if (stale) return;
      setVersions(v);
      setF(x => ({ ...x, mcVersion: v.includes(x.mcVersion) ? x.mcVersion : v[0] }));
    }).catch(e => !stale && setErr(`Couldn't load the Minecraft versions: ${e.message}`));
    return () => { stale = true; };
  }, [f.loader]);
  const type = types.find(t => t.id === f.loader);

  const [mode, setMode] = useState(start?.words ? 'words' : 'ready');
  // Ready-made: the suggested Minecraft version is the newest one that has everything in it.
  const [ready, setReady] = useState([]);
  const [template, setTemplate] = useState(null);
  const [fit, setFit] = useState(null);
  useEffect(() => { api('GET', '/templates').then(setReady).catch(e => setErr(e.message)); }, []);
  const choose = t => {
    setTemplate(t); setFit(null); setErr('');
    setF(x => ({ ...x, loader: t.loader, name: !x.name.trim() || ready.some(r => r.name === x.name) ? t.name : x.name,
      ramMb: system ? Math.max(2048, Math.min(t.ramMb, Math.floor((system.freeCommitMb - 1024) / 512) * 512)) : t.ramMb }));
  };
  useEffect(() => {
    if (!template || template.pack) return;
    let stale = false;
    api('GET', `/templates/${template.id}/versions`).then(r => {
      if (stale) return;
      setFit(r);
      if (r.best) set('mcVersion', r.best);
    }).catch(() => {}); // offline or busy: the newest version stays picked, and creating says what's left out
    return () => { stale = true; };
  }, [template]);
  const lacks = mode === 'ready' && fit?.missing[f.mcVersion] || [];
  const [pack, setPack] = useState(null);
  const [file, setFile] = useState(null);
  const [setup, setSetup] = useState(null); // someone else's, or a plan from the host's words: { text, look }
  const [busy, setBusy] = useState(false);
  const create = async () => {
    if (busy) return; // a second click would make a second server
    setErr(''); setBusy(true);
    try {
      if (mode === 'fresh') return onCreated(await api('POST', '/servers', f));
      if (mode === 'ready' && !template.pack) return onCreated(await api('POST', '/servers', { ...f, template: template.id }));
      if (mode === 'ready') return onCreated(await api('POST', '/modpacks/install', { project: template.pack, mcVersion: '', name: f.name, ramMb: f.ramMb, port: f.port, allowCracked: f.allowCracked, acceptEula: f.acceptEula }));
      if (mode === 'setup') return onCreated(await api('POST', '/servers', { ...f, setup: setup.text }));
      if (mode === 'words') return onCreated(await api('POST', '/servers', { ...f, setup: setup.text, planned: true }));
      if (pack) return onCreated(await api('POST', '/modpacks/install', { project: pack.project_id, mcVersion: '', name: f.name, ramMb: f.ramMb, port: f.port, allowCracked: f.allowCracked, acceptEula: f.acceptEula }));
      const q = new URLSearchParams({ name: f.name, ramMb: f.ramMb, port: f.port, allowCracked: f.allowCracked, acceptEula: f.acceptEula });
      const r = await reach(`/api/modpacks/upload?${q}`, { method: 'POST', headers: { 'X-HostPilot': '1', 'Content-Type': 'application/octet-stream' }, body: file });
      const data = parse(await r.text());
      if (!r.ok) throw new Error(data?.error || `Couldn't upload the modpack (${r.status}).`);
      if (!data) throw new Error("HostPilot sent a reply the panel couldn't read. Try again, or restart HostPilot.");
      onCreated(data);
    } catch (e) { setErr(e.message); setBusy(false); }
  };
  const fresh = mode === 'fresh' || (mode === 'ready' && template && !template.pack); // HostPilot puts it together itself
  const pick = m => { if (m !== mode) { setSetup(null); setMode(m); } };
  const take = s => {
    setSetup(s);
    if (s) setF(x => ({ ...x, name: x.name.trim() || s.look.name, ramMb: system ? Math.max(1024, Math.min(s.look.ramMb, Math.floor((system.freeCommitMb - 1024) / 512) * 512)) : s.look.ramMb }));
  };
  const canCreate = !busy && f.name.trim() && f.acceptEula && (fresh ? versions && f.mcVersion : mode === 'ready' ? template : mode === 'setup' || mode === 'words' ? setup : pack || file);

  return html`<${Modal} title="New server" onClose=${onClose}>
    ${picker}
    <div class="seg">
      <button class=${mode === 'ready' ? 'on' : ''} onClick=${() => pick('ready')}>Ready-made</button>
      <button class=${mode === 'words' ? 'on' : ''} onClick=${() => pick('words')}>Describe it</button>
      <button class=${mode === 'fresh' ? 'on' : ''} onClick=${() => pick('fresh')}>From scratch</button>
      <button class=${mode === 'pack' ? 'on' : ''} onClick=${() => pick('pack')}>From a modpack</button>
      <button class=${mode === 'setup' ? 'on' : ''} onClick=${() => pick('setup')}>From a setup</button>
    </div>
    ${mode === 'ready' && html`<div class="gallery ready">${ready.map(t => html`<button class=${`gallery-card ${template?.id === t.id ? 'on' : ''}`} aria-pressed=${template?.id === t.id} onClick=${() => choose(t)}>
      <b><${Icon} name=${t.icon} size=${16} /> ${t.name}</b><span class="sub">${t.about}</span></button>`)}</div>
      ${template?.parts.length > 0 && html`<div class="sub in-it">What's in it: ${template.parts.map((p, i) => html`${i ? ', ' : ''}<b title=${p.why}>${p.name}</b>`)}.</div>`}
      ${template?.note && html`<div class="sub in-it">${template.note}</div>`}`}
    ${mode === 'setup' && html`<p class="sub">A setup is what a friend's HostPilot saves under Settings, Share this setup. It always makes a new server, and your other servers stay as they are.</p>
      <${SetupPick} picked=${setup} onSetup=${take} />`}
    ${mode === 'words' && html`<${PlanPick} words=${start?.words} picked=${setup} onPlan=${take} />`}
    <label class="field"><span>Name</span>
      <input type="text" value=${f.name} placeholder="Friends SMP" onInput=${e => set('name', e.target.value)} autofocus /></label>
    ${mode === 'fresh' && html`<label class="field"><span>Server type</span>
      <select value=${f.loader} onChange=${e => set('loader', e.target.value)}>
        ${(types.length ? types : [{ id: 'fabric', name: 'Fabric' }]).map(t => html`<option value=${t.id}>${t.name}${t.addons ? ` (${t.addons})` : ''}</option>`)}
      </select>
      ${type && html`<small>${type.about}</small>`}</label>`}
    ${mode === 'pack' && html`<div class="field"><span>Modpack (from Modrinth, for Fabric, NeoForge or Forge)</span>
      <${ModrinthSearch} type="modpack" mc="" picked=${pack?.project_id} onPick=${h => { setPack(h); setFile(null); if (!f.name.trim()) set('name', h.title); }} />
      <small>Or use a .mrpack file: <input type="file" accept=".mrpack" onChange=${e => { setFile(e.target.files[0]); setPack(null); }} /></small></div>`}
    <div class="grid2">
      ${fresh && html`<label class="field"><span>Minecraft version</span>
        <select value=${f.mcVersion} onChange=${e => set('mcVersion', e.target.value)} disabled=${!versions}>
          ${(versions || ['Loading…']).map(v => html`<option value=${v}>${v}</option>`)}
        </select>
        ${lacks.length > 0 && html`<small class="warn-text">Not out for ${f.mcVersion} yet, so left out: ${lacks.join(', ')}.${fit.best && fit.missing[fit.best].length < lacks.length ? ` ${fit.best} has ${fit.missing[fit.best].length ? 'more of them' : 'everything'}.` : ''}</small>`}</label>`}
      <label class="field"><span>Port</span>
        <input type="number" value=${f.port} onInput=${e => set('port', +e.target.value)} /></label>
    </div>
    <${RamSlider} value=${f.ramMb} onChange=${v => set('ramMb', v)} system=${system} />
    <${Check} checked=${f.allowCracked} onChange=${v => set('allowCracked', v)}
      label="Allow TLauncher (non-premium) players" hint=${`Turns off Mojang login checks. Keep the server reachable only over Tailscale, ZeroTier or Radmin VPN.${fresh && f.loader !== 'fabric' ? " Over Tailscale, HostPilot checks each name right after someone joins and removes anyone using a taken one." : ''}`} />
    ${(fresh ? type?.addons === 'mods' : mode === 'words' && faster[setup?.look.type]) && html`<${Check} checked=${f.optimize} onChange=${v => set('optimize', v)}
      label="Add performance mods (recommended)" hint=${`${faster[mode === 'words' ? setup.look.type : f.loader]}, where they exist for this version. Server-side only: players don't need them.`} />`}
    <${Check} checked=${f.acceptEula} onChange=${v => set('acceptEula', v)}
      label=${html`I accept the <a href="https://aka.ms/MinecraftEULA" target="_blank">Minecraft EULA</a>`} />
    ${err && html`<div class="err" key="err">${err}</div>`}
    <div class="foot">
      <button class="btn ghost" onClick=${onClose}>Cancel</button>
      <button class="btn primary" onClick=${create} disabled=${!canCreate}>${busy ? 'Creating…' : 'Create server'}</button>
    </div>
  <//>`;
}
