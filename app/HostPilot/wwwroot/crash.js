import { html, useState, useEffect, locale } from './words.js';
import { api } from './api.js';
import { Backdrop, ask, say, copy } from './ui.js';
import { askAssistant } from './lib.js';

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
    ${server.addons && html`<${Hunt} server=${server} onJob=${onJob} />`}
    ${err && html`<div class="err" key="err">${err}</div>`}
    <button class="btn ghost small" onClick=${() => setOpen(true)}>View crash report</button>
    <button class="btn ghost small" onClick=${() => askAssistant('crash')}>Explain this crash</button>
    ${open && html`<${Backdrop} onClose=${() => setOpen(false)}>
      <div class="modal wide" role="dialog"><h2>${crash.file}</h2><pre class="console" style="max-height:60vh" translate="no">${crash.text}</pre>
        <div class="foot"><button class="btn" onClick=${() => copy(crash.text, () => say('Copied.'))}>Copy</button>
          <button class="btn ghost" onClick=${() => setOpen(false)}>Close</button></div></div><//>`}
  </div>`;
}

/** "Which mod is it?": HostPilot starts a copy with half of them, then half of the half that crashes, until one is left. */
function Hunt({ server, onJob }) {
  const [hunt, setHunt] = useState(null);
  const [err, setErr] = useState('');
  const mods = server.addons === 'mods';
  const path = `/servers/${server.id}/mod-hunt`;
  const load = () => api('GET', path).then(setHunt).catch(() => {});
  useEffect(() => { load(); }, [server.id]);
  useEffect(() => {
    if (!hunt?.on) return;
    const t = setInterval(load, 5000);
    return () => clearInterval(t);
  }, [hunt?.on]);
  const act = async (fn, after = load) => { setErr(''); try { await fn(); await after(); } catch (e) { setErr(e.message); } };
  const start = async () => {
    if (!await ask({ title: mods ? 'Find the mod that crashes it?' : 'Find the plugin that crashes it?', yes: 'Start looking',
      body: 'HostPilot makes a copy of the server without your world, and starts it again and again with half of them switched off until it knows which one it is. That takes about ten starts. Your server stays as it is, and the copy is deleted afterwards.' })) return;
    act(async () => { onJob(await api('POST', path), load); }, () => setHunt({ on: true }));
  };
  const off = async suspects => {
    const names = suspects.flatMap(x => [x.name, ...x.also]).join(', ');
    if (!await ask({ title: `Switch ${names} off?`, body: "The server starts without it. While it's off, blocks and items it added disappear from the world. A backup is made first.", yes: 'Switch it off and start' })) return;
    act(async () => { onJob(await api('POST', `${path}/off`, { files: suspects.map(x => x.file) }), load); });
  };
  if (!hunt) return null;
  if (hunt.on) return html`<div class="row" style="margin:6px 0"><span class="grow">HostPilot is starting a copy again and again to find out which one it is.</span>
    <button class="btn small" onClick=${() => act(() => api('POST', `${path}/stop`))}>Stop looking</button></div>`;
  const found = hunt.last?.findings || [];
  return html`${hunt.last?.said && html`<div>${hunt.last.said}</div>`}
    ${found.map(f => html`<div class="row" style="margin:6px 0">
      <span class="grow">${f.suspects.length > 1 ? html`<b translate="no">${f.suspects[0].name}</b> and <b translate="no">${f.suspects[1].name}</b> only crash together.` : html`<b translate="no">${f.suspects[0].name}</b> crashes the server.`}
        ${f.suspects[0].also.length > 0 && html` <span>What needs it goes off with it: ${f.suspects[0].also.join(', ')}.</span>`}</span>
      ${found.length === 1 && f.suspects.map(x => html`<button class="btn small" onClick=${() => off([x])}>${f.suspects.length > 1 ? `Switch ${x.name} off` : 'Switch it off and start'}</button>`)}</div>`)}
    ${found.length > 1 && html`<button class="btn small" onClick=${() => off(found.map(f => f.suspects[0]))}>Switch them all off and start</button>`}
    ${hunt.last && !hunt.last.fixed && found.length > 0 && html`<div>There may be more: the copy still crashed without these.</div>`}
    ${err && html`<div class="err" key="err">${err}</div>`}
    <button class="btn ghost small" onClick=${start}>${hunt.last ? 'Look again' : mods ? 'Find the mod by testing halves' : 'Find the plugin by testing halves'}</button>`;
}
