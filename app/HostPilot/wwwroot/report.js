import { html, useState } from './vendor/preact-htm.js';
import { api } from './api.js';
import { copyText } from './pc.js';
import { Icon } from './icons.js';
import { Backdrop } from './ui.js';

/**
 * Report a problem: HostPilot writes down what's needed to find a bug, without names and addresses, and shows all of it.
 * Nothing is sent from here. "Open GitHub" opens the form in the browser, where the user pastes and sends it.
 */
export function ReportDialog({ server, onClose }) {
  const [what, setWhat] = useState('');
  const [about, setAbout] = useState(!!server);
  const [report, setReport] = useState(null);
  const [text, setText] = useState('');
  const [err, setErr] = useState('');
  const [note, setNote] = useState('');
  const run = async f => { setErr(''); setNote(''); try { await f(); } catch (e) { setErr(e.message); } };
  const write = () => run(async () => { const r = await api('POST', '/report', { what, server: about ? server?.id : null }); setReport(r); setText(r.text); });
  const copy = () => copyText(text);
  return html`<${Backdrop} onClose=${onClose}><div class="modal" role="dialog" aria-label="Report a problem"><h2>Report a problem</h2>
    ${!report ? html`
      <label class="field"><span>What happened, and what did you expect?</span>
        <textarea rows="4" maxlength="4000" value=${what} onInput=${e => setWhat(e.target.value)} placeholder="I pressed Start and the server stopped after a few seconds."></textarea></label>
      ${server && html`<label class="check"><input type="checkbox" checked=${about} onChange=${e => setAbout(e.target.checked)} />
        <span>It's about ${server.name}<small>Adds its type, mods and last console lines.</small></span></label>`}
      <p class="sub">You see the whole report before it goes anywhere. HostPilot sends nothing by itself.</p>`
    : html`
      <p class="sub">This is all of it. Names, addresses and keys that HostPilot knows are taken out. Read it over and change what you like: anyone can read it on GitHub.</p>
      <label class="field"><span>The report</span><textarea class="report-text" rows="14" spellcheck="false" value=${text} onInput=${e => setText(e.target.value)}></textarea></label>`}
    ${err && html`<div class="err" key="err">${err}</div>`}
    ${note && html`<div class="ok" key="ok" role="status">${note}</div>`}
    <div class="foot">
      ${report ? html`<button class="btn ghost" onClick=${() => { setReport(null); setNote(''); }}>Back</button>
        <button class="btn" onClick=${() => run(async () => { await copy(); setNote('Copied.'); })}><${Icon} name="copy" size=${14} /> Copy</button>
        <a class="btn primary" href=${report.link} target="_blank" rel="noopener" onClick=${() => run(async () => { await copy(); setNote('Copied, and GitHub is open in your browser. Paste it there with Ctrl+V. You need a free GitHub account.'); })}>Copy and open GitHub</a>`
      : html`<button class="btn ghost" onClick=${onClose}>Cancel</button>
        <button class="btn primary" disabled=${!what.trim()} onClick=${write}>Write the report</button>`}
    </div></div><//>`;
}
