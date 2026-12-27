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
    ${err && html`<div class="err" key="err">${err}</div>`}
    <button class="btn ghost small" onClick=${() => setOpen(true)}>View crash report</button>
    <button class="btn ghost small" onClick=${() => askAssistant('crash')}>Explain this crash</button>
    ${open && html`<${Backdrop} onClose=${() => setOpen(false)}>
      <div class="modal wide" role="dialog"><h2>${crash.file}</h2><pre class="console" style="max-height:60vh" translate="no">${crash.text}</pre>
        <div class="foot"><button class="btn" onClick=${() => copy(crash.text, () => say('Copied.'))}>Copy</button>
          <button class="btn ghost" onClick=${() => setOpen(false)}>Close</button></div></div><//>`}
  </div>`;
}
