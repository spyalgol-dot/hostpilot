import { html, useState, useEffect, useRef } from './vendor/preact-htm.js';
import { Icon } from './icons.js';
import { useEscape } from './ui.js';

/**
 * Ctrl+K: type to jump to a server or tab, or run an action. Commands are { label, hint, icon, run, keywords }.
 * Arrow keys move, Enter runs, Esc closes.
 */
export function Palette({ commands, onClose }) {
  const [q, setQ] = useState('');
  const [i, setI] = useState(0);
  const box = useRef();
  const list = useRef();
  useEffect(() => box.current?.focus(), []);
  useEscape(onClose); // only the palette closes when it sits over a dialog

  const words = q.toLowerCase().split(/\s+/).filter(Boolean);
  const shown = commands.filter(c => words.every(w => `${c.label} ${c.hint || ''} ${c.keywords || ''}`.toLowerCase().includes(w))).slice(0, 12);
  const pick = Math.min(i, Math.max(0, shown.length - 1));
  useEffect(() => list.current?.children[pick]?.scrollIntoView({ block: 'nearest' }), [pick]);

  const run = c => { onClose(); c.run(); };
  const key = e => {
    if (e.key === 'ArrowDown') { e.preventDefault(); setI(Math.min(pick + 1, shown.length - 1)); }
    else if (e.key === 'ArrowUp') { e.preventDefault(); setI(Math.max(pick - 1, 0)); }
    else if (e.key === 'Enter' && shown[pick]) { e.preventDefault(); run(shown[pick]); }
  };

  return html`<div class="backdrop palette-back" onClick=${e => e.target === e.currentTarget && onClose()}>
    <div class="palette" role="dialog" aria-label="Command palette">
      <div class="palette-input"><${Icon} name="search" size=${18} />
        <input ref=${box} type="text" placeholder="Go to a server or page, or type what you want to do…" value=${q}
          onInput=${e => { setQ(e.target.value); setI(0); }} onKeyDown=${key}
          role="combobox" aria-expanded="true" aria-controls="palette-list" aria-activedescendant=${shown[pick] ? `pal-${pick}` : undefined} />
        <kbd>Esc</kbd></div>
      <ul class="palette-list" id="palette-list" role="listbox" ref=${list}>
        ${shown.map((c, n) => html`<li id=${`pal-${n}`} role="option" aria-selected=${n === pick} class=${n === pick ? 'on' : ''}
            onMouseMove=${() => n !== pick && setI(n)} onClick=${() => run(c)}>
          <span class="pal-icon"><${Icon} name=${c.icon || 'arrow'} /></span>
          <span class="grow">${c.label}</span>${c.hint && html`<span class="pal-hint">${c.hint}</span>`}</li>`)}
        ${shown.length === 0 && html`<li class="pal-empty">Nothing matches “${q}”.</li>`}
      </ul>
      <div class="palette-foot"><span><kbd>↑</kbd><kbd>↓</kbd> move</span><span><kbd>Enter</kbd> run</span><span><kbd>Ctrl</kbd><kbd>K</kbd> open anywhere</span></div>
    </div></div>`;
}
