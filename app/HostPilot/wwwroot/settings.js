import { html, useState, useEffect, useRef } from './words.js';
import { api, reach } from './api.js';
import { asIcon, pc } from './pc.js';
import { Icon } from './icons.js';
import { Row, SaveBar, Switch, DangerConfirm, ask, say, useUnsaved } from './ui.js';
import { RamSlider, SECTIONS, SrvIcon, askAssistant, isUp, want, Loading } from './lib.js';
import { configOf, saveConfig } from './live.js';
import { PortList } from './ports.js';
import { VersionCard, CopyCard } from './version.js';
import { ShareSetupCard } from './setupfile.js';
import { DiscordCard } from './discord.js';

/** How a custom server starts: the program, its command line, ports, log, ready line and saves. */
function CustomCard({ server, custom, onSaved }) {
  const [c, setC] = useState(custom);
  const clean = useRef(JSON.stringify(custom));
  const [programs, setPrograms] = useState(null);
  const [msg, setMsg] = useState('');
  const [err, setErr] = useState('');
  // Saving anything else on this page loads this again: keep what's being typed here.
  useEffect(() => {
    const was = clean.current;
    clean.current = JSON.stringify(custom);
    setC(now => JSON.stringify(now) === was ? custom : now);
  }, [custom]);
  useUnsaved(JSON.stringify(c) !== clean.current);
  useEffect(() => { api('GET', `/servers/${server.id}/programs`).then(setPrograms).catch(() => setPrograms([])); }, [server.id]);
  const set = (k, v) => { setC(x => ({ ...x, [k]: v })); setMsg(''); };
  const up = server.state !== 'stopped' && server.state !== 'crashed';
  const save = async () => {
    setErr(''); setMsg('');
    try { await api('PUT', `/servers/${server.id}/custom`, c); clean.current = JSON.stringify(c); setMsg('Saved.'); onSaved(); } catch (e) { setErr(e.message); }
  };
  const list = programs || [];
  return html`<div class="card"><h3><${Icon} name="code" /> Custom server</h3>
    <div class="grid2">
      <label class="field"><span>Game</span><input type="text" maxlength="64" value=${c.title} onInput=${e => set('title', e.target.value)} /></label>
      <label class="field"><span>Program that starts it</span>
        <select value=${c.exe || ''} onChange=${e => set('exe', e.target.value)}>
          <option value="">${list.length ? 'Pick one…' : 'No programs in the folder yet'}</option>
          ${[...new Set([c.exe, ...list].filter(Boolean))].map(p => html`<option value=${p}>${p}</option>`)}</select>
        <small>${list.length ? 'Likeliest first.' : 'Add the server files on the Files page.'}</small></label>
    </div>
    <label class="field"><span>Command line</span>
      <input type="text" maxlength="1000" value=${c.args || ''} onInput=${e => set('args', e.target.value)} />
      <small>{port}, {name}, {password}, {players} and {dir} are filled in. Check the game's server guide for its options.</small></label>
    <div class="field"><span>Ports friends need</span><${PortList} ports=${c.ports || []} base=${server.port} onChange=${v => set('ports', v)} /></div>
    <div class="grid2">
      <label class="field"><span>Save folder</span><input type="text" value=${c.saveDir || ''} onInput=${e => set('saveDir', e.target.value)} /><small>Backups copy this folder.</small></label>
      <label class="field"><span>"Ready" line</span><input type="text" maxlength="200" value=${c.readyText || ''} onInput=${e => set('readyText', e.target.value)} /><small>When it shows in the console, the server counts as online.</small></label>
    </div>
    <label class="field"><span>Log file</span><input type="text" value=${c.logFile || ''} onInput=${e => set('logFile', e.target.value)} />
      <small>Leave empty and HostPilot shows what the program prints.</small></label>
    ${err && html`<div class="err" key="err">${err}</div>`}
    <div class="row">
      <button class="btn primary" disabled=${up} title=${up ? 'Stop the server first' : ''} onClick=${save}>Save how it starts</button>
      <button class="btn ghost" onClick=${() => askAssistant('custom')}><${Icon} name="sparkle" size=${14} /> Help me fill this in</button>
      <span class="sub">${msg}</span>
    </div>
  </div>`;
}

/** Every game rule the running server has. `find` is what's typed in the page's search box. */
function GameRules({ server, find }) {
  const [rules, setRules] = useState(null);
  const [q, setQ] = useState('');
  const [err, setErr] = useState('');
  useEffect(() => { api('GET', `/servers/${server.id}/gamerules`).then(setRules).catch(e => setErr(e.message)); }, [server.id]);
  const set = async (name, value) => {
    setErr('');
    try {
      await api('PUT', `/servers/${server.id}/gamerules`, { name, value: String(value) });
      setRules(rs => rs.map(r => r.name === name ? { ...r, value: String(value) } : r));
    } catch (e) { setErr(e.message); }
  };
  const has = (r, words) => words.trim().toLowerCase().split(/[\s_]+/).every(w => r.name.toLowerCase().includes(w));
  const shown = (rules || []).filter(r => has(r, find || q));
  if (find && !shown.length) return null;
  return html`<section class="card"><h3><${Icon} name="book" /> Game rules</h3>
    <p class="sub" style="margin-top:-6px">Changes apply right away. Keep inventory, PvP, mob griefing and more.</p>
    ${!find && html`<input type="text" placeholder="Filter, e.g. keep" aria-label="Filter the game rules" value=${q} onInput=${e => setQ(e.target.value)} style="margin-bottom:10px" />`}
    ${err && html`<div class="err" key="err">${err}</div>`}
    ${!rules && !err && html`<${Loading} />`}
    <div class="rules">${shown.map(r => r.value === 'true' || r.value === 'false'
      ? html`<${Switch} checked=${r.value === 'true'} onChange=${v => set(r.name, v)} label=${r.name.replace(/_/g, ' ')} />`
      : html`<label class="rule-num"><span>${r.name.replace(/_/g, ' ')}</span>
          <input type="number" value=${r.value} onChange=${e => set(r.name, e.target.value)} /></label>`)}</div>
  </section>`;
}

/** Quick answers to "how far can players see", which is what costs a server most. */
const PRESETS = [
  ['Low-end PC', { 'view-distance': '6', 'simulation-distance': '4', 'entity-broadcast-range-percentage': '75' }],
  ['Balanced', { 'view-distance': '10', 'simulation-distance': '6', 'entity-broadcast-range-percentage': '100' }],
  ['Quality', { 'view-distance': '16', 'simulation-distance': '10', 'entity-broadcast-range-percentage': '100' }],
];

/** What Minecraft goes by until its first start writes the whole file: shown as they are, not as empty or off. */
const UNWRITTEN = { 'max-players': '20', difficulty: 'easy', gamemode: 'survival', pvp: 'true', hardcore: 'false', 'allow-flight': 'false', 'spawn-protection': '16' };

/** Loads and saves the two things a server has: its config here, and (Minecraft) its server.properties. */
function useEdits(server, minecraft) {
  const [props, setProps] = useState(minecraft ? null : {});
  const [config, setConfig] = useState(null);
  const [edits, setEdits] = useState({});
  const [cfgEdits, setCfgEdits] = useState({});
  const [err, setErr] = useState('');
  const [busy, setBusy] = useState(false);
  const [restart, setRestart] = useState(false);
  const load = () => Promise.all([minecraft ? api('GET', `/servers/${server.id}/properties`) : {}, configOf(server)])
    .then(([p, c]) => { setProps(minecraft && !('level-name' in p) ? { ...UNWRITTEN, ...p } : p); setConfig(c); return true; }).catch(e => setErr(e.message));
  useEffect(() => { load(); }, [server.id]);
  useEffect(() => { configOf(server).then(setConfig).catch(() => {}); }, [server.configAt]); // changed elsewhere: what's typed here stays
  useEffect(() => { if (!isUp(server)) setRestart(false); }, [server.state]);
  const dirty = Object.keys(edits).length > 0 || Object.keys(cfgEdits).length > 0;
  useUnsaved(dirty);
  const discard = () => { setEdits({}); setCfgEdits({}); setErr(''); };
  const save = async () => {
    setErr(''); setBusy(true);
    try {
      if (Object.keys(edits).length) await api('PUT', `/servers/${server.id}/properties`, edits);
      if (Object.keys(cfgEdits).length) await saveConfig(server, cfgEdits);
      // These count at once; anything else is read by the game when it starts.
      const later = Object.keys(edits).length > 0 || Object.keys(cfgEdits).some(k => !['name', 'autoRestart', 'sleepAfterMinutes', 'hideOwnerCommands', 'allowFastMovement', 'storyNotes'].includes(k));
      // Only what was sent counts as saved: something typed in the meantime stays.
      const rest = sent => now => Object.fromEntries(Object.entries(now).filter(([k, v]) => !(k in sent) || sent[k] !== v));
      if (await load()) { setEdits(rest(edits)); setCfgEdits(rest(cfgEdits)); }
      if (isUp(server) && later) setRestart(true); else say('Saved.');
    } catch (e) { setErr(e.message); } finally { setBusy(false); }
  };
  // Typing the old value back is no change, so the bar goes away again.
  const put = (list, old, k, v) => { const next = { ...list, [k]: v }; if (`${old[k] ?? ''}` === `${v}`) delete next[k]; return next; };
  return {
    props, config, dirty, err, load,
    val: k => edits[k] ?? props[k] ?? '', set: (k, v) => setEdits(x => put(x, props, k, String(v))),
    cfg: k => cfgEdits[k] ?? config[k], setCfg: (k, v) => setCfgEdits(x => put(x, config, k, v)),
    bar: html`<${SaveBar} dirty=${dirty} busy=${busy} err=${err} restart=${restart} onSave=${save} onDiscard=${discard} onLater=${() => setRestart(false)}
      onRestart=${() => { setRestart(false); api('POST', `/servers/${server.id}/restart`).catch(e => say(e.message, 'error')); }} />`,
  };
}

/** The picture friends see next to the server in their list. Saved straight away. */
function PictureRow({ server }) {
  const pick = useRef();
  const [busy, setBusy] = useState(false);
  const run = async f => { setBusy(true); try { await f(); } catch (e) { say(e.message, 'error'); } finally { setBusy(false); } };
  const upload = file => run(async () => {
    const r = await reach(`/api/servers/${server.id}/icon`, { method: 'POST', headers: { 'X-HostPilot': '1' }, body: await asIcon(file) });
    if (!r.ok) throw new Error((await r.json().catch(() => null))?.error || "That picture couldn't be used.");
    say('New picture saved. Friends see it after a restart.');
  });
  return html`<div class="set-row"><span class="grow">Picture<small>Shown next to the server in everyone's list. Any picture works; it's cropped square.</small></span>
    <span class="set-control"><${SrvIcon} server=${server} big />
      <button class="btn small" disabled=${busy} onClick=${() => pick.current.click()}><${Icon} name="upload" size=${14} /> ${server.icon ? 'Change' : 'Choose a picture'}</button>
      ${server.icon > 0 && html`<button class="btn small ghost" disabled=${busy} onClick=${() => run(() => api('DELETE', `/servers/${server.id}/icon`))}>Remove</button>`}
      <input ref=${pick} type="file" accept="image/*" aria-label="Server picture" hidden onChange=${e => { if (e.target.files[0]) upload(e.target.files[0]); e.target.value = ''; }} /></span></div>`;
}

/** How much is written down for the story, and forgetting it all. */
function StoryNotesRow({ server }) {
  const [notes, setNotes] = useState(null);
  const load = () => api('GET', `/servers/${server.id}/story-notes`).then(setNotes).catch(() => {});
  useEffect(() => { load(); }, [server.id]);
  const forget = async () => {
    if (!await ask({ title: 'Delete the story notes?', body: `Everything written down for ${server.name}'s story is gone for good. The world, players and backups stay as they are.`, yes: 'Delete them', danger: true })) return;
    try { await api('DELETE', `/servers/${server.id}/story-notes`); say('The story notes are deleted.'); } catch (e) { say(e.message, 'error'); }
    load();
  };
  return html`<${Row} label="Story notes" hint=${notes ? notes.count ? `Lines written down so far: ${notes.count}` : 'Nothing is written down yet.' : ''}>
    <button class="btn small danger" disabled=${!notes?.count} onClick=${forget}><${Icon} name="trash" /> Delete the notes</button><//>`;
}

/** The last thing on the page: the whole server, gone. */
function RemoveCard({ server }) {
  const [on, setOn] = useState(false);
  const stopped = server.state === 'stopped' || server.state === 'crashed';
  const where = pc.windows ? 'the Recycle Bin' : 'HostPilot\'s "removed" folder, where it stays for 30 days';
  return html`<section class="card danger-zone"><h3><${Icon} name="trash" /> Delete this server</h3>
    <p class="sub">The whole server folder goes to ${where}. Its backups stay in HostPilot's backups folder.${server.shared ? " Friends who share this world keep theirs." : ''}</p>
    <div class="row"><button class="btn danger-solid" disabled=${!stopped} onClick=${() => setOn(true)}>Delete server</button>
      ${!stopped && html`<span class="sub">Stop the server first.</span>`}</div>
    ${on && html`<${DangerConfirm} title="Delete this server" word=${server.name.trim().toLowerCase()} onClose=${() => setOn(false)}
      body=${`${server.name} disappears from HostPilot and its folder goes to ${where}. Friends can't join it any more. Its backups are kept.${server.twin ? ` You have more than one server with this name: this one's folder is ${server.id}.` : ''}`}
      go=${() => api('DELETE', `/servers/${server.id}`).then(() => say(`${server.name} is deleted.`)).catch(e => say(e.message, 'error'))} />`}
  </section>`;
}

/**
 * The page itself: a row of sections and a search box. sections: [id, [[words, row], …], extra]: the rows go together on
 * one card, `extra` (words, element) are cards of their own. While something is typed, every section shows what fits it.
 */
function Sections({ names, parts, bar }) {
  const has = id => parts.some(p => p.id === id && (p.rows?.length || p.cards?.length));
  const list = names.filter(([id]) => has(id));
  const [at, setAt] = useState(list[0][0]);
  const [q, setQ] = useState('');
  const [mark, setMark] = useState(''); // the row someone asked for, until they go elsewhere
  const box = useRef();
  useEffect(() => { if (mark) box.current?.querySelector('.set-mark')?.scrollIntoView({ block: 'center' }); }, [mark]);
  useEffect(() => {
    const go = () => { if (want.section) { setAt(want.section); setQ(''); setMark(want.row); want.section = want.row = ''; } };
    go();
    addEventListener('hp-section', go);
    return () => removeEventListener('hp-section', go);
  }, []);
  const words = q.toLowerCase().split(/\s+/).filter(Boolean);
  const fits = text => words.every(w => text.toLowerCase().includes(w));
  const now = list.some(([id]) => id === at) ? at : list[0][0];
  const shown = list.filter(([id]) => words.length || id === now).map(([id, label, icon]) => {
    const p = parts.find(x => x.id === id), all = !words.length || fits(label);
    return { id, label, icon, note: p.note, foot: p.foot, rows: (p.rows || []).filter(([t]) => all || fits(`${label} ${t}`)), cards: (p.cards || []).filter(([t]) => all || t === '*' || fits(`${label} ${t}`)) };
  }).filter(s => s.rows.length || s.cards.length);
  const marked = mark && !words.length ? parts.find(p => p.id === now)?.rows?.find(([t]) => t.toLowerCase().includes(mark)) : null;
  return html`<div class="settings" ref=${box}>
    <div class="set-top">
      <div class="subtabs" role="group" aria-label="Sections">${list.map(([id, label]) => html`<button key=${id} class=${`subtab ${!words.length && id === now ? 'on' : ''}`} aria-pressed=${!words.length && id === now}
        onClick=${() => { setAt(id); setQ(''); setMark(''); }}>${label}</button>`)}</div>
      <label class="find"><${Icon} name="search" size=${15} /><input type="search" placeholder="Find a setting" aria-label="Find a setting" value=${q} onInput=${e => setQ(e.target.value)} /></label>
    </div>
    ${shown.map(s => html`<div class="set-section" key=${s.id}>
      ${s.rows.length > 0 && html`<section class="card"><h3><${Icon} name=${s.icon} /> ${s.label}</h3>
        ${s.note && html`<p class="sub">${s.note}</p>`}<div class="set-rows">${s.rows.map(r => r === marked ? html`<div class="set-mark" key="mark">${r[1]}</div>` : r[1])}</div>${s.foot}</section>`}
      ${s.cards.map(([, card]) => typeof card === 'function' ? card(words.length ? q : '') : card)}</div>`)}
    ${words.length > 0 && !shown.some(s => s.rows.length || s.cards.some(([t]) => t !== '*')) && html`<p class="sub set-none">No setting is called that. Try another word, like "memory" or "seed".</p>`}
    ${bar}
  </div>`;
}

/** A setting of the game itself (server.properties): [name, words, hint, kind]. */
const PROPS = [
  ['max-players', 'Most players at once', '', 'number'],
  ['difficulty', 'Difficulty', '', [['peaceful', 'Peaceful'], ['easy', 'Easy'], ['normal', 'Normal'], ['hard', 'Hard']]],
  ['gamemode', 'Game mode for new players', '', [['survival', 'Survival'], ['creative', 'Creative'], ['adventure', 'Adventure'], ['spectator', 'Spectator']]],
  ['pvp', 'Players can hurt each other', '', 'switch'],
  ['hardcore', 'Hardcore', 'One life. Players who die can only watch.', 'switch'],
  ['allow-flight', 'Allow flight', 'Stops kicks for "flying", which some mods need.', 'switch'],
  ['spawn-protection', 'Protected blocks around spawn', 'Only operators can build there. 0 turns it off.', 'number'],
  ['level-seed', 'World seed', 'Only counts when a new world is made.', 'text'],
  ['server-port', 'Port', 'Friends need the new one after a change.', 'number'],
];

export function Settings({ server, system, onJob }) {
  const e = useEdits(server, true);
  if (!e.props || !e.config) return html`<${Loading} err=${e.err} />`;
  const { props, val, set, cfg, setCfg } = e;
  // A server that has run once lists every setting it has; hide ones its version dropped (26.x moved pvp to game rules).
  const known = k => !('level-name' in props) || k in props;
  const prop = ([k, label, hint, kind]) => [`${label} ${hint} ${k}`, kind === 'switch'
    ? html`<${Switch} key=${k} checked=${val(k) === 'true'} onChange=${v => set(k, v)} label=${label} hint=${hint} />`
    : html`<${Row} key=${k} label=${label} hint=${hint}>${Array.isArray(kind)
      ? html`<select value=${val(k)} onChange=${x => set(k, x.target.value)}>${kind.map(([v, l]) => html`<option value=${v}>${l}</option>`)}</select>`
      : html`<input type=${kind} class=${kind === 'number' ? 'short' : ''} value=${val(k)} onInput=${x => set(k, x.target.value)} />`}<//>`];
  const offline = props['online-mode'] === 'false';

  const parts = [
    { id: 'play', rows: [...PROPS.filter(([k]) => known(k)).map(prop),
      ['fast movement rubber-banding elytra boats lag', html`<${Switch} key="fast" checked=${cfg('allowFastMovement')} onChange=${v => setCfg('allowFastMovement', v)}
        label="Allow fast movement" hint="No more snapping back on ice roads, with elytra or on a slow connection. It switches Minecraft's speed check off, which is fine among friends. Works right away." />`]],
      foot: html`<p class="sub set-foot">TLauncher players, and who may join, are on the Friends page.</p>` },
    { id: 'look', rows: [
      ['name rename', html`<${Row} key="name" label="Name" hint="In HostPilot and on invites."><input type="text" maxlength="64" value=${cfg('name')} onInput=${x => setCfg('name', x.target.value)} /><//>`],
      ['motd message server list', html`<${Row} key="motd" label="Message in the server list" hint="Minecraft shows it under the server's name."><input type="text" value=${val('motd')} onInput=${x => set('motd', x.target.value)} /><//>`],
      ['icon picture image', html`<${PictureRow} key="icon" server=${server} />`],
      ...(offline && !server.lobby && server.loader === 'fabric' ? [
        ['skins', html`<${Switch} key="skins" checked=${cfg('skins')} onChange=${v => setCfg('skins', v)} label="Show everyone's skins"
          hint="With TLauncher players allowed, nobody's skin shows by default. HostPilot adds the SkinRestorer mod, which looks each player up when they join. Players can change theirs in the game with /skin set." />`],
        ...(cfg('skins') ? [
          ['skins first tlauncher official', html`<${Row} key="first" label="Look for skins first on" hint="Pick TLauncher first if your friends use it: an official account with the same name would win otherwise."><select value=${cfg('skinsFirst')} onChange=${x => setCfg('skinsFirst', x.target.value)}>
            <option value="tlauncher">TLauncher, then official</option><option value="official">Official, then TLauncher</option></select><//>`],
          ['skins mineskin key', html`<${Row} key="mineskin" wide label="MineSkin key, for TLauncher skins" hint=${html`Official skins work without it. For TLauncher's, make a free account at <a href="https://account.mineskin.org/keys" target="_blank" rel="noopener">account.mineskin.org/keys</a> and paste the key here.`}>
            <input type="text" placeholder="Paste your key" value=${cfg('mineskinKey') || ''} onInput=${x => setCfg('mineskinKey', x.target.value)} /><//>`]] : [])] : [])] },
    { id: 'speed', rows: [
      ['memory ram', html`<div class="set-row wide" key="ram"><${RamSlider} value=${cfg('ramMb')} onChange=${v => setCfg('ramMb', v)} system=${system} /></div>`],
      ['view distance simulation distance preset low-end balanced quality', html`<div class="set-row" key="presets"><span class="grow">How far the world is drawn<small>One press sets the distances below to suit this PC.</small></span>
        <span class="set-control">${PRESETS.map(([label, p]) => html`<button class="btn small" onClick=${() => Object.entries(p).forEach(([k, v]) => set(k, v))}>${label}</button>`)}</span></div>`],
      prop(['view-distance', 'View distance', 'How many chunks players see.', 'number']),
      prop(['simulation-distance', 'Simulation distance', 'How many chunks around players keep working. This one costs the most.', 'number']),
      ['restart automatically crash', html`<${Switch} key="auto" checked=${cfg('autoRestart')} onChange=${v => setCfg('autoRestart', v)} label="Start again after a crash" hint="Up to 3 times in 10 minutes." />`],
      ['sleep nobody online', html`<${Row} key="sleep" label="Sleep when nobody is on" hint="Frees its memory. It still shows in the server list, and the first friend to join wakes it in about 30 seconds.">
        <select value=${cfg('sleepAfterMinutes')} onChange=${x => setCfg('sleepAfterMinutes', +x.target.value)}>${[...new Set([0, 5, 10, 30, 60, cfg('sleepAfterMinutes')])].sort((a, b) => a - b).map(v => html`<option value=${v}>${v === 0 ? 'Never' : v === 60 ? 'After 1 hour' : `After ${v} minutes`}</option>`)}</select><//>`]] },
    { id: 'rules', cards: [['*', find => server.state === 'running' ? html`<${GameRules} key="rules" server=${server} find=${find} />`
      : !find && html`<section class="card" key="rules"><h3><${Icon} name="book" /> Game rules</h3><p class="sub" style="margin:0">Start the server to see and change its game rules, like keeping your things when you die.</p></section>`]] },
    { id: 'privacy', rows: [...(server.fromConsole ? [] : [
      ['hide owners commands', html`<${Switch} key="hide" checked=${cfg('hideOwnerCommands')} onChange=${v => setCfg('hideOwnerCommands', v)} label="Hide owners' commands from other players"
        hint="Minecraft tells every operator when someone runs a command. With this on, owners' commands aren't announced. You still see them all on the Chat page. Works right away." />`]]),
      ['story notes history joins deaths', html`<${Switch} key="story" checked=${cfg('storyNotes')} onChange=${v => setCfg('storyNotes', v)} label="Write down what happens, for the server's story"
        hint="One small line for every start, stop, join, leave, death and advancement. Never chat or places, and it stays on this PC." />`],
      ['story notes history delete', html`<${StoryNotesRow} key="story-delete" server=${server} />`]],
      foot: html`<p class="sub set-foot">Owners are picked on the Players page.</p>` },
    { id: 'discord', cards: [['bot channel messages', html`<${DiscordCard} key="discord" server=${server} />`]] },
    { id: 'version', cards: [['update minecraft', html`<${VersionCard} key="version" server=${server} onJob=${onJob} />`], ['copy duplicate', html`<${CopyCard} key="copy" server=${server} onJob=${onJob} />`], ['share setup friend code file', html`<${ShareSetupCard} key="share" server=${server} />`]] },
    { id: 'advanced', note: 'Only change these if you know what they do.', rows: [
      ['java arguments jvm', html`<${Row} key="args" wide label="Extra Java arguments"><input type="text" value=${cfg('extraJvmArgs') || ''} onInput=${x => setCfg('extraJvmArgs', x.target.value)} /><//>`],
      ['java path', html`<${Row} key="java" wide label="Java to use" hint="Empty means HostPilot picks the right one."><input type="text" value=${cfg('javaPath') || ''} onInput=${x => setCfg('javaPath', x.target.value)} /><//>`],
      ...Object.keys(props).sort().map(k => [`${k} server.properties`, html`<${Row} key=${`p-${k}`} label=${html`<code>${k}</code>`}><input type="text" value=${val(k)} disabled=${k.startsWith('rcon.') || k === 'enable-rcon'} onInput=${x => set(k, x.target.value)} /><//>`])] },
    { id: 'remove', cards: [['delete remove server', html`<${RemoveCard} key="remove" server=${server} />`]] },
  ];
  return html`<${Sections} names=${SECTIONS} parts=${parts} bar=${e.bar} />`;
}

const GAME_SECTIONS = [['play', 'Basics', 'settings'], ['custom', 'How it starts', 'code'], ['discord', 'Discord', 'chat'], ['version', 'Updates and copies', 'download'], ['remove', 'Delete', 'trash']];

/** Settings for games other than Minecraft: what the game itself is told on every start. */
export function GameSettings({ server, onJob }) {
  const e = useEdits(server, false);
  if (!e.config) return html`<${Loading} err=${e.err} />`;
  const { cfg, setCfg, config } = e;
  const up = isUp(server), lobby = server.game === 'lobby';
  const update = async () => { try { onJob(await api('POST', `/servers/${server.id}/game-update`)); } catch (x) { say(x.message, 'error'); } };
  const others = server.ports.filter(p => p.port !== server.port).map(p => `${p.port} ${p.proto.toUpperCase()}`).join(', ');
  const parts = [
    { id: 'play', rows: [
      ['name', html`<${Row} key="name" label="Name" hint=${lobby ? "Shown in Minecraft's server list." : "Shown in the game's server list."}><input type="text" maxlength="64" value=${cfg('name')} onInput=${x => setCfg('name', x.target.value)} /><//>`],
      ['players', html`<${Row} key="players" label="Most players at once"><input type="number" class="short" min="1" max=${lobby ? 500 : server.game === 'custom' ? 256 : 64} value=${cfg('maxPlayers')} onInput=${x => setCfg('maxPlayers', +x.target.value)} /><//>`],
      ...(!lobby && !server.noPassword ? [['password', html`<${Row} key="pass" label="Password" hint="Friends type it when they join."><input type="text" maxlength="64" value=${cfg('gamePassword') || ''} onInput=${x => setCfg('gamePassword', x.target.value)} /><//>`]] : []),
      ...(server.takesRam ? [['memory ram', html`<${Row} key="ram" label="Memory limit" hint="More players and mods need more."><select value=${cfg('ramMb')} onChange=${x => setCfg('ramMb', +x.target.value)}>
        ${[...new Set([2048, 3072, 4096, 6144, 8192, 12288, 16384, cfg('ramMb')])].sort((a, b) => a - b).map(mb => html`<option value=${mb}>${mb / 1024} GB</option>`)}</select><//>`]] : []),
      ['port', html`<${Row} key="port" label="Port" hint=${others ? `Also uses ${others}.` : ''}><input type="number" class="short" value=${cfg('gamePort')} onInput=${x => setCfg('gamePort', +x.target.value)} /><//>`],
      ['restart crash', html`<${Switch} key="auto" checked=${cfg('autoRestart')} onChange=${v => setCfg('autoRestart', v)} label="Start again after a crash" hint="Up to 3 times in 10 minutes." />`]] },
    { id: 'custom', cards: config.custom ? [['program command line ports log save folder', html`<${CustomCard} key="custom" server=${server} custom=${config.custom} onSaved=${e.load} />`]] : [] },
    { id: 'discord', cards: [['bot channel messages', html`<${DiscordCard} key="discord" server=${server} />`]] },
    { id: 'version', cards: [
      ...(server.canUpdate ? [['update patch', html`<section class="card" key="update"><h3><${Icon} name="download" /> Updates</h3>
        <p class="sub">When ${server.gameName} gets a patch, friends can't join until the server has it too.</p>
        <button class="btn" disabled=${up} title=${up ? 'Stop the server first' : ''} onClick=${update}>Update ${server.gameName}</button></section>`]] : []),
      ['copy duplicate', html`<${CopyCard} key="copy" server=${server} onJob=${onJob} />`]] },
    { id: 'remove', cards: [['delete remove server', html`<${RemoveCard} key="remove" server=${server} />`]] },
  ];
  return html`<${Sections} names=${GAME_SECTIONS} parts=${parts} bar=${e.bar} />`;
}
