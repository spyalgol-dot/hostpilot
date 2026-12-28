import { html, useState, useEffect, useRef } from './words.js';
import { api } from './api.js';
import { Modal } from './ui.js';
import { copyText } from './pc.js';

/** A server's setup as a file or a code: sharing yours, and looking at someone else's before it makes a server. */

const NAMES = {
  difficulty: 'Difficulty', gamemode: 'Game mode for new players', 'level-type': 'Kind of world', 'force-gamemode': 'Everyone keeps that game mode', hardcore: 'Hardcore',
  pvp: 'Players can hurt each other', 'allow-flight': 'Allow flight', 'allow-nether': 'The Nether', 'generate-structures': 'Villages and other structures',
  'spawn-monsters': 'Monsters', 'spawn-animals': 'Animals', 'spawn-npcs': 'Villagers', 'max-players': 'Most players at once', 'view-distance': 'View distance',
  'simulation-distance': 'Simulation distance', 'spawn-protection': 'Protected blocks around spawn', 'player-idle-timeout': 'Minutes until idle players are kicked',
  'entity-broadcast-range-percentage': 'How far creatures show, in %',
};
const SAID = { true: 'Yes', false: 'No', peaceful: 'Peaceful', easy: 'Easy', normal: 'Normal', hard: 'Hard', survival: 'Survival', creative: 'Creative', adventure: 'Adventure', spectator: 'Spectator' };

const Settings = ({ of }) => Object.keys(of).length > 0 && html`<details><summary>Game settings: ${Object.keys(of).length}</summary>
  ${Object.entries(of).map(([k, v]) => html`<div class="sub">${NAMES[k] || k}: <b>${SAID[v] || v}</b></div>`)}</details>`;

export function ShareSetupCard({ server }) {
  const [open, setOpen] = useState(false);
  return html`<div class="card"><h3>Share this setup</h3>
    <p class="sub">A friend makes a new server just like this one from a small file or a code: the same type, version, add-ons and game settings. Your world, your players, addresses and passwords are never in it.</p>
    <div class="row"><button class="btn" onClick=${() => setOpen(true)}>Share setup</button></div>
    ${open && html`<${ShareDialog} server=${server} onClose=${() => setOpen(false)} />`}
  </div>`;
}

function ShareDialog({ server, onClose }) {
  const [look, setLook] = useState(null);
  const [take, setTake] = useState([]);
  const [made, setMade] = useState(null);
  const [said, setSaid] = useState('');
  const [err, setErr] = useState('');
  useEffect(() => { api('GET', `/servers/${server.id}/setup`).then(setLook).catch(e => setErr(e.message)); }, [server.id]);
  // The file and the code go with the ticks: a change makes them again.
  useEffect(() => {
    if (!look) return;
    let stale = false;
    setMade(null); setSaid(''); setErr('');
    api('POST', `/servers/${server.id}/setup`, { scripts: take }).then(m => !stale && setMade(m)).catch(e => !stale && setErr(e.message));
    return () => { stale = true; };
  }, [look, take]);
  const copy = async () => { setErr(''); try { await copyText(made.code); setSaid('Copied. Paste it to your friend in any chat app.'); } catch (e) { setErr(e.message); } };
  const save = () => {
    const a = document.createElement('a');
    a.href = URL.createObjectURL(new Blob([made.text], { type: 'application/json' }));
    a.download = `${made.name.replace(/[^\p{L}\p{N} _-]/gu, '').trim() || 'Server'}.hostpilot.json`;
    a.click();
    setTimeout(() => URL.revokeObjectURL(a.href), 10000);
    setSaid('Saved. Send the file to your friend.');
  };
  return html`<${Modal} title="Share this setup" onClose=${onClose}>
    ${!look ? !err && html`<p class="sub">Looking up the add-ons on Modrinth…</p>` : html`
      <p translate="no">${look.typeName} ${look.minecraft}</p>
      ${look.addons.length > 0 && html`<details><summary>Add-ons in it: ${look.addons.length}</summary><div class="sub" translate="no">${look.addons.join(', ')}</div></details>`}
      <${Settings} of=${look.settings} />
      ${look.left.length > 0 && html`<p class="sub">Not on Modrinth, so your friend adds these by hand: <span translate="no">${look.left.join(', ')}</span>.</p>`}
      ${look.scripts.length > 0 && html`<p>Scripts to send along</p><div class="ticks">${look.scripts.map(s => html`<label class="check"><input type="checkbox" disabled=${!!s.stop} checked=${take.includes(s.file)}
        onChange=${e => setTake(e.target.checked ? [...take, s.file] : take.filter(f => f !== s.file))} />
        <span><span translate="no">${s.file}</span>${s.stop && html`<small>${s.stop}</small>`}</span></label>`)}</div>
        <p class="sub">Your friend can read a script. Look through it first for names or anything else that's only yours.</p>`}
      <p class="sub">Add-ons start with their own standard settings: what you changed inside them stays here.</p>
      ${made?.code.length > 1900 && html`<p class="sub">The code is long for one chat message, so the file is easier here.</p>`}`}
    ${err && html`<div class="err" key="err">${err}</div>`}
    <div role="status" class="sub">${said}</div>
    <div class="foot"><button class="btn ghost" onClick=${onClose}>Close</button>
      <button class="btn" disabled=${!made} onClick=${save}>Save as a file</button>
      <button class="btn primary" disabled=${!made} onClick=${copy}>Copy the code</button></div>
  <//>`;
}

/** What a setup or a plan holds, before anything is made from it. */
const Look = ({ look }) => html`<div class="setup-in">
  <p><b translate="no">${look.name}</b>: ${look.typeName} ${look.minecraft}</p>
  ${look.addons.length > 0 && html`<details open=${look.addons.length <= 8}><summary>From Modrinth: ${look.addons.length}</summary>
    ${look.addons.map(a => html`<div class="sub"><b translate="no">${a.title}</b> <span translate="no">${a.version}</span>${a.other ? html` (made for another Minecraft version)` : ''}${a.about ? html`<br /><span translate="no">${a.about}</span>` : ''}</div>`)}</details>`}
  ${look.missing > 0 && html`<p class="warn-text">${look.missing === 1 ? "One add-on in it isn't on Modrinth for this kind of server, so it's left out." : `${look.missing} add-ons in it aren't on Modrinth for this kind of server, so they're left out.`}</p>`}
  ${look.notYet?.length > 0 && html`<p class="warn-text">Not out for Minecraft ${look.minecraft} on ${look.typeName}, so left out: <span translate="no">${look.notYet.join(', ')}</span>.</p>`}
  ${look.notFound?.length > 0 && html`<p class="warn-text">Not found on Modrinth for this kind of server: <span translate="no">${look.notFound.join(', ')}</span>.</p>`}
  <${Settings} of=${look.settings} />
  ${look.scripts.map(s => html`<details><summary>Script: <span translate="no">${s.file}</span></summary><pre class="console" style="max-height:220px" translate="no">${s.code}</pre></details>`)}
  ${look.scripts.length > 0 && (look.planned ? html`<p class="sub">These scripts are HostPilot's own, and they're switched on.</p>`
    : html`<p class="sub">Scripts arrive switched off. Read one before you switch it on, on the Scripts page.</p>`)}
</div>`;

/** The host says what they want to play and sees a plan for it. onPlan gets { text, look }, or null while there's none. */
export function PlanPick({ words, onPlan, picked }) {
  const [text, setText] = useState(words || '');
  const [busy, setBusy] = useState(false);
  const [err, setErr] = useState('');
  const now = useRef(text);
  const plan = async () => {
    const asked = text;
    onPlan(null); setErr(''); setBusy(true);
    try {
      const look = await api('POST', '/setups/plan', { text: asked });
      if (now.current === asked) onPlan({ text: look.text, look }); // other words by now need another plan
    } catch (e) { if (now.current === asked) setErr(e.message); }
    setBusy(false);
  };
  useEffect(() => { if (text.trim()) plan(); }, []);
  return html`<label class="field"><span>What do you want to play?</span>
      <textarea rows="3" maxlength="600" value=${text} placeholder="Like: hardcore with dungeons and voice chat for 6 friends, no PvP" onInput=${e => { setText(now.current = e.target.value); onPlan(null); setErr(''); }}></textarea>
      <small>Say it in English. Mods you name are looked up on Modrinth. Nothing is made until you press Create server.</small></label>
    <div class="row"><button class="btn small" disabled=${busy || !text.trim()} onClick=${plan}>${busy ? 'Making a plan…' : 'Make a plan'}</button></div>
    ${err && html`<div class="err" key="err">${err}</div>`}
    ${picked && html`<${Look} look=${picked.look} />`}`;
}

/** Takes a code or a file and shows what's in it. onSetup gets { text, look }, or null while there's nothing to use. */
export function SetupPick({ onSetup, picked }) {
  const [text, setText] = useState('');
  const [busy, setBusy] = useState(false);
  const [err, setErr] = useState('');
  const read = async t => {
    onSetup(null); setErr(''); setBusy(true);
    try { onSetup({ text: t, look: await api('POST', '/setups/read', { text: t }) }); } catch (e) { setErr(e.message); }
    setBusy(false);
  };
  const file = async f => {
    if (!f) return;
    if (f.size > 2 << 20) { onSetup(null); setErr("That's too big to be a setup."); return; }
    setText(''); read(await f.text());
  };
  return html`<label class="field"><span>The setup code</span>
      <textarea rows="3" value=${text} placeholder="HPSETUP1.…" spellcheck=${false} onInput=${e => { setText(e.target.value); onSetup(null); setErr(''); }}></textarea></label>
    <div class="row"><button class="btn small" disabled=${busy || !text.trim()} onClick=${() => read(text)}>${busy ? 'Looking…' : "See what's in it"}</button>
      <small class="sub">Or use a setup file: <input type="file" accept=".json" aria-label="Setup file" onChange=${e => file(e.target.files[0])} /></small></div>
    ${err && html`<div class="err" key="err">${err}</div>`}
    ${picked && html`<${Look} look=${picked.look} />`}`;
}
