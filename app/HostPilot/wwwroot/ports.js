import { html } from './words.js';
import { Icon } from './icons.js';

/** Ports a custom server uses: the main one plus extras, each an offset from it (query ports, RCON and the like). */
export function PortList({ ports, base, onChange }) {
  const set = (i, k, v) => onChange(ports.map((p, j) => j === i ? { ...p, [k]: v } : p));
  return html`<div class="port-list">
    ${ports.map((p, i) => html`<div class="row tight port-row">
      <span class="port-num">${(base || 0) + (+p.offset || 0)}</span>
      <input type="number" aria-label="Distance from the main port" value=${p.offset} disabled=${i === 0} onInput=${e => set(i, 'offset', +e.target.value)} style="width:84px" />
      <select aria-label="Protocol" value=${p.proto} onChange=${e => set(i, 'proto', e.target.value)}><option value="udp">UDP</option><option value="tcp">TCP</option></select>
      <input type="text" class="grow" aria-label="What it's for" maxlength="32" value=${p.what} onInput=${e => set(i, 'what', e.target.value)} />
      ${i > 0 && html`<button class="icon-btn" aria-label="Remove port" onClick=${() => onChange(ports.filter((_, j) => j !== i))}><${Icon} name="x" size=${14} /></button>`}
    </div>`)}
    ${ports.length < 8 && html`<button class="btn ghost small" onClick=${() => onChange([...ports, { offset: ports.length, proto: 'udp', what: 'query' }])}><${Icon} name="plus" size=${13} /> Add a port</button>`}
  </div>`;
}
