import { html, h, useState, useEffect, useRef } from './vendor/preact-htm.js';

// ---------- themes ----------
// Each theme is a block of colours in style.css (html[data-theme=...]). index.html applies the saved one before
// the first paint, so the window never flashes the wrong colours. The swatches below only draw the picker.
// "Match Windows" is a choice, not a colour block: it shows Ember while Windows is in dark mode and Latte in light
// mode, and switches the moment Windows does (WebView2 follows the Windows setting for prefers-color-scheme).
export const THEMES = [
  { id: 'auto', name: 'Match Windows', note: 'Ember in dark mode, Latte in light', dark: null, sw: ['#1a1613', '#f5efe6', '#e8955a'] },
  { id: 'ember', name: 'Ember', note: 'Warm charcoal, amber', dark: true, sw: ['#1a1613', '#2a241f', '#e8955a'] },
  { id: 'moss', name: 'Moss', note: 'Forest green', dark: true, sw: ['#121814', '#1f2a22', '#6fcf85'] },
  { id: 'midnight', name: 'Midnight', note: 'Deep navy, blue', dark: true, sw: ['#0f1420', '#1b2436', '#6ea8ff'] },
  { id: 'dusk', name: 'Dusk', note: 'Plum, rose', dark: true, sw: ['#19141f', '#2a2133', '#e795b8'] },
  { id: 'latte', name: 'Latte', note: 'Cream, coffee', dark: false, sw: ['#f5efe6', '#fbf7f1', '#a35626'] },
  { id: 'linen', name: 'Linen', note: 'Soft white, green', dark: false, sw: ['#f4f5f2', '#ffffff', '#2f7d4f'] },
];
export const AUTO_DARK = 'ember', AUTO_LIGHT = 'latte';
const KEY = 'hp-theme';
const known = id => THEMES.some(t => t.id === id);
const darkMq = typeof matchMedia === 'function' ? matchMedia('(prefers-color-scheme: dark)') : null;
/** The colour block to show for a choice: "auto" becomes Ember or Latte by the Windows setting. */
export const resolveTheme = id => id === 'auto' ? (darkMq && !darkMq.matches ? AUTO_LIGHT : AUTO_DARK) : id;

/** The saved choice (one of THEMES, "auto" included). */
export function getTheme() {
  try { const t = localStorage.getItem(KEY); if (known(t)) return t; } catch { }
  return 'ember';
}

const listeners = new Set();
export function setTheme(id) {
  if (!known(id)) return;
  try { localStorage.setItem(KEY, id); } catch { }
  document.documentElement.dataset.theme = resolveTheme(id);
  listeners.forEach(f => f(id));
}
// Windows switched between light and dark: follow it, but only while the choice is "Match Windows".
darkMq?.addEventListener?.('change', () => {
  if (getTheme() === 'auto') document.documentElement.dataset.theme = resolveTheme('auto');
});

export function useTheme() {
  const [t, set] = useState(getTheme);
  useEffect(() => { listeners.add(set); return () => listeners.delete(set); }, []);
  return [t, setTheme];
}

// ---------- drawing less ----------
/**
 * Wraps a component so it draws again only when one of its props changes (compared with ===), like Preact's memo.
 * The wrapper only decides whether to pass new props down; the wrapped component is its own child, so its own state
 * (a filter box, a menu) still redraws it straight away.
 */
export function memo(fn) {
  function Memo(props) {
    this.shouldComponentUpdate = next => {
      const prev = this.props;
      for (const k in next) if (next[k] !== prev[k]) return true;
      for (const k in prev) if (!(k in next)) return true;
      return false;
    };
    return h(fn, props);
  }
  Memo.displayName = `memo(${fn.name || 'component'})`;
  return Memo;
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
