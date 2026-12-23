import { html, useState, useEffect, useRef } from './vendor/preact-htm.js';

// ---------- themes ----------
// Each theme is a block of colours in style.css (html[data-theme=...]). index.html applies the saved one before
// the first paint, so the window never flashes the wrong colours. The swatches below only draw the picker.
export const THEMES = [
  { id: 'ember', name: 'Ember', note: 'Warm charcoal, amber', dark: true, sw: ['#1a1613', '#2a241f', '#e8955a'] },
  { id: 'moss', name: 'Moss', note: 'Forest green', dark: true, sw: ['#121814', '#1f2a22', '#6fcf85'] },
  { id: 'midnight', name: 'Midnight', note: 'Deep navy, blue', dark: true, sw: ['#0f1420', '#1b2436', '#6ea8ff'] },
  { id: 'dusk', name: 'Dusk', note: 'Plum, rose', dark: true, sw: ['#19141f', '#2a2133', '#e795b8'] },
  { id: 'latte', name: 'Latte', note: 'Cream, coffee', dark: false, sw: ['#f5efe6', '#fbf7f1', '#a35626'] },
  { id: 'linen', name: 'Linen', note: 'Soft white, green', dark: false, sw: ['#f4f5f2', '#ffffff', '#2f7d4f'] },
];
const KEY = 'hp-theme';
const known = id => THEMES.some(t => t.id === id);

export function getTheme() {
  try { const t = localStorage.getItem(KEY); if (known(t)) return t; } catch { }
  return 'ember';
}

const listeners = new Set();
export function setTheme(id) {
  if (!known(id)) return;
  try { localStorage.setItem(KEY, id); } catch { }
  document.documentElement.dataset.theme = id;
  listeners.forEach(f => f(id));
}

export function useTheme() {
  const [t, set] = useState(getTheme);
  useEffect(() => { listeners.add(set); return () => listeners.delete(set); }, []);
  return [t, setTheme];
}

// ---------- dialogs ----------
// Escape closes only the dialog on top: every open dialog sits on this stack, newest last.
const stack = [];
addEventListener('keydown', e => {
  if (e.key !== 'Escape' || !stack.length || e.defaultPrevented) return;
  e.preventDefault();
  stack[stack.length - 1].current?.();
});

/** Close on Escape while this component is shown, unless a dialog opened on top of it. */
export function useEscape(onClose) {
  const ref = useRef(onClose);
  ref.current = onClose; // always the newest handler, not the one from the first render
  useEffect(() => {
    stack.push(ref);
    return () => { const i = stack.indexOf(ref); if (i >= 0) stack.splice(i, 1); };
  }, []);
}

/** The dimmed layer behind a dialog: a click on it, or Escape, closes the dialog. */
export function Backdrop({ onClose, cls = '', children }) {
  useEscape(onClose);
  return html`<div class=${`backdrop ${cls}`} onClick=${e => e.target === e.currentTarget && onClose()}>${children}</div>`;
}
