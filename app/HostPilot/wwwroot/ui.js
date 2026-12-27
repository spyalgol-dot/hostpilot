import { html, h, useState, useEffect, useRef } from './words.js';
import { copyText } from './pc.js';

// ---------- themes ----------
// Each theme is a block of colours in style.css (html[data-theme=...]). index.html applies the saved one before
// the first paint, so the window never flashes the wrong colours. The swatches below only draw the picker.
// "Match my computer" is a choice, not a colour block: it shows Ember while the computer is in dark mode and Latte in
// light mode, and switches the moment that does (WebView2 follows the Windows setting for prefers-color-scheme).
export const THEMES = [
  { id: 'auto', name: 'Match my computer', note: 'Ember in dark mode, Latte in light', dark: null, sw: ['#1a1613', '#f5efe6', '#e8955a'] },
  { id: 'ember', name: 'Ember', note: 'Warm charcoal, amber', dark: true, sw: ['#1a1613', '#2a241f', '#e8955a'] },
  { id: 'obsidian', name: 'Obsidian', note: 'Plain dark grey, teal', dark: true, sw: ['#17181b', '#26282d', '#4cc9b8'] },
  { id: 'midnight', name: 'Midnight', note: 'Deep navy, blue', dark: true, sw: ['#0f1420', '#1b2436', '#73abff'] },
  { id: 'moss', name: 'Moss', note: 'Forest green', dark: true, sw: ['#121814', '#1f2a22', '#72d08a'] },
  { id: 'dusk', name: 'Dusk', note: 'Plum, rose', dark: true, sw: ['#19141f', '#2a2133', '#e898ba'] },
  { id: 'latte', name: 'Latte', note: 'Cream, coffee', dark: false, sw: ['#f5efe6', '#fcf9f4', '#8b461e'] },
  { id: 'linen', name: 'Linen', note: 'Soft white, green', dark: false, sw: ['#f3f4f1', '#ffffff', '#266a3f'] },
  { id: 'sky', name: 'Sky', note: 'Cool white, blue', dark: false, sw: ['#f4f6fa', '#ffffff', '#2658b5'] },
];
export const AUTO_DARK = 'ember', AUTO_LIGHT = 'latte';
const KEY = 'hp-theme';
const known = id => THEMES.some(t => t.id === id);
const darkMq = typeof matchMedia === 'function' ? matchMedia('(prefers-color-scheme: dark)') : null;
/** The colour block to show for a choice: "auto" becomes Ember or Latte by the computer's setting. */
export const resolveTheme = id => id === 'auto' ? (darkMq && !darkMq.matches ? AUTO_LIGHT : AUTO_DARK) : id;

/** The saved choice (one of THEMES, "auto" included). */
export function getTheme() {
  try { const t = localStorage.getItem(KEY); if (known(t)) return t; } catch { }
  return 'ember';
}

const listeners = new Set();
/** Shows a theme, and tells the desktop window its colours, so the title bar matches (MainWindow.xaml.cs). */
function show(theme) {
  document.documentElement.dataset.theme = theme;
  const bridge = window.chrome?.webview;
  if (!bridge) return;
  const css = getComputedStyle(document.documentElement), of = name => css.getPropertyValue(name).trim();
  bridge.postMessage({ side: of('--side'), text: of('--text') });
}
export function setTheme(id) {
  if (!known(id)) return;
  try { localStorage.setItem(KEY, id); } catch { }
  show(resolveTheme(id));
  listeners.forEach(f => f(id));
}
// The computer switched between light and dark: follow it, but only while the choice is "Match my computer".
darkMq?.addEventListener?.('change', () => {
  if (getTheme() === 'auto') show(resolveTheme('auto'));
});
show(resolveTheme(getTheme()));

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

const CAN_FOCUS = 'a[href], button:not(:disabled), input:not(:disabled):not([type=hidden]), select:not(:disabled), textarea:not(:disabled), summary, [tabindex="0"]';

/**
 * The dimmed layer behind a dialog: a click on it, or Escape, closes the dialog. Tab stays inside the dialog while it is
 * open, and the focus goes back to what opened it afterwards.
 */
export function Backdrop({ onClose, cls = '', children }) {
  useEscape(onClose);
  const box = useRef(), pressed = useRef(false);
  useEffect(() => {
    const before = document.activeElement;
    if (!box.current.contains(before)) (box.current.querySelector('[autofocus]:not(:disabled)') || box.current.querySelector('input:not(:disabled):not([type=file]), select:not(:disabled)') || box.current.querySelector(CAN_FOCUS))?.focus();
    return () => { if (before?.isConnected && (!document.activeElement || document.activeElement === document.body)) before.focus?.(); };
  }, []);
  const keepIn = e => {
    if (e.key !== 'Tab') return;
    const all = [...box.current.querySelectorAll(CAN_FOCUS)].filter(x => x.offsetParent !== null || x === document.activeElement);
    if (!all.length) return;
    const last = all.length - 1, at = all.indexOf(document.activeElement);
    if (at < 0 || (e.shiftKey ? at === 0 : at === last)) { e.preventDefault(); all[e.shiftKey ? last : 0].focus(); }
  };
  // Only a press that starts on the dimmed part closes it: letting go there after selecting text in a field doesn't.
  return html`<div class=${`backdrop ${cls}`} ref=${box} onKeyDown=${keepIn} onMouseDown=${e => { pressed.current = e.target === e.currentTarget; }}
    onClick=${e => e.target === e.currentTarget && pressed.current && onClose()}>${children}</div>`;
}

export function Modal({ title, onClose, wide, cls = '', children }) {
  return html`<${Backdrop} onClose=${onClose}>
    <div class=${`modal ${wide ? 'wide' : ''} ${cls}`} role="dialog" aria-modal="true" aria-label=${title}><h2>${title}</h2>${children}</div>
  <//>`;
}

// ---------- short messages and questions ----------
// Any screen can say something or ask something without holding the dialog itself: one place in the app draws them.
let notes = [], asks = [], nextId = 1;
const noteSubs = new Set(), askSubs = new Set();
const setNotes = list => { notes = list; noteSubs.forEach(f => f(list)); };
const setAsks = list => { asks = list; askSubs.forEach(f => f(list)); };
const useList = (subs, now) => {
  const [list, set] = useState(now);
  useEffect(() => { subs.add(set); set(now()); return () => subs.delete(set); }, []);
  return list;
};

/** How long a message stays: long enough to read it. */
export const readingTime = text => Math.min(20000, 4500 + (text || '').length * 55);

/** Shows a short message in the corner. kind: 'done' (goes away by itself) or 'error' (stays until it is closed). */
export function say(text, kind = 'done') {
  const id = nextId++;
  setNotes([...notes.filter(n => n.text !== text), { id, text, kind }].slice(-4));
  if (kind !== 'error') setTimeout(() => unsay(id), readingTime(text));
  return id;
}
/** Copies a text; done runs only when it's really on the clipboard, and otherwise a message says so. */
export const copy = (text, done) => copyText(text).then(() => done?.(), e => { say(e.message, 'error'); });
export const unsay = id => setNotes(notes.filter(n => n.id !== id));
export const useNotes = () => useList(noteSubs, () => notes);

/** Asks a yes-or-no question in the app's own window; resolves to true or false. */
export const ask = q => new Promise(done => setAsks([...asks, { id: nextId++, yes: 'Yes', no: 'Cancel', ...q, done }]));

/**
 * Asks for a line of text or a number in the app's own window; resolves to what was typed, or null after Cancel.
 * field: {label, value, type, min, max, maxLength, optional, stem}. stem marks a file name without its ending.
 */
export const askText = q => ask({ yes: 'Save', ...q, field: q.field ?? {} }).then(typed => typed === false ? null : typed);

function AskField({ q, end }) {
  const f = q.field, number = f.type === 'number', box = useRef();
  const [v, setV] = useState(String(f.value ?? ''));
  useEffect(() => { // autofocus doesn't fire for a dialog added after page load
    box.current.focus();
    if (!number) box.current.setSelectionRange(0, f.stem && v.lastIndexOf('.') > 0 ? v.lastIndexOf('.') : v.length); else box.current.select();
  }, []);
  const ok = number ? v.trim() !== '' && Number.isInteger(+v) && +v >= (f.min ?? 0) && +v <= (f.max ?? Infinity) : f.optional || v.trim() !== '';
  return html`<${Backdrop} cls="top" onClose=${() => end(false)}>
    <form class="modal small" role="dialog" aria-modal="true" aria-label=${q.title} onSubmit=${e => { e.preventDefault(); if (ok) end(v.trim()); }}>
      <h2>${q.title}</h2>
      ${q.body && html`<p class="ask-body">${q.body}</p>`}
      <label class="field">${f.label && html`<span>${f.label}</span>`}
        <input ref=${box} type=${f.type ?? 'text'} min=${f.min} max=${f.max} step=${number ? 1 : undefined} maxlength=${f.maxLength} value=${v} aria-label=${f.label ? undefined : q.title}
          onInput=${e => setV(e.target.value)} /></label>
      <div class="foot">
        <button type="button" class="btn ghost" onClick=${() => end(false)}>${q.no}</button>
        <button class=${`btn ${q.danger ? 'danger-solid' : 'primary'}`} disabled=${!ok}>${q.yes}</button>
      </div>
    </form>
  <//>`;
}

/** Draws the question on top, if there is one. The app has exactly one of these. */
export function Asker() {
  const q = useList(askSubs, () => asks).at(-1);
  if (!q) return null;
  const end = answer => { setAsks(asks.filter(x => x !== q)); q.done(answer); };
  if (q.field) return html`<${AskField} key=${q.id} q=${q} end=${end} />`;
  return html`<${Backdrop} key=${q.id} cls="top" onClose=${() => end(false)}>
    <div class="modal small" role="alertdialog" aria-modal="true" aria-label=${q.title}>
      <h2>${q.title}</h2>
      ${q.body && html`<p class="ask-body">${q.body}</p>`}
      <div class="foot">
        <button class="btn ghost" autofocus=${!!q.danger} onClick=${() => end(false)}>${q.no}</button>
        <button class=${`btn ${q.danger ? 'danger-solid' : 'primary'}`} autofocus=${!q.danger} onClick=${() => end(true)}>${q.yes}</button>
      </div>
    </div>
  <//>`;
}

/** A red, typed confirmation for things that can't be undone by clicking around. */
export function DangerConfirm({ title, body, word, go, onClose }) {
  const [typed, setTyped] = useState('');
  const box = useRef();
  useEffect(() => box.current?.focus(), []); // autofocus doesn't fire for a dialog added after page load
  const ok = typed.trim().toLowerCase() === word;
  return html`<${Backdrop} onClose=${onClose}>
    <div class="modal danger-modal" role="alertdialog" aria-label=${title}>
      <h2>${title}?</h2>
      <p>${body}</p>
      <label class="field"><span>Type <b>${word}</b> to confirm</span>
        <input ref=${box} type="text" value=${typed} onInput=${e => setTyped(e.target.value)}
          onKeyDown=${e => e.key === 'Enter' && ok && (go(), onClose())} /></label>
      <div class="foot">
        <button class="btn ghost" onClick=${onClose}>Cancel</button>
        <button class="btn danger-solid" disabled=${!ok} onClick=${() => { go(); onClose(); }}>${title}</button>
      </div>
    </div><//>`;
}

// ---------- unsaved changes ----------
const unsaved = new Set();
/** While `dirty`, leaving the page asks first. */
export function useUnsaved(dirty) {
  useEffect(() => {
    if (!dirty) return;
    const mine = {};
    unsaved.add(mine);
    return () => unsaved.delete(mine);
  }, [!!dirty]);
}
/** True when nothing would be lost, or the person says it may be. */
export const mayLeave = async () => !unsaved.size
  || await ask({ title: 'Leave without saving?', body: 'Your changes on this page would be lost.', yes: 'Leave', no: 'Stay here', danger: true });

// ---------- form pieces ----------
/** An on/off setting: the words on the left, a switch on the right. */
export function Switch({ checked, onChange, label, hint, disabled }) {
  return html`<label class=${`toggle ${disabled ? 'off' : ''}`}><span class="grow">${label}${hint && html`<small>${hint}</small>`}</span>
    <span class="switch"><input type="checkbox" role="switch" checked=${!!checked} disabled=${disabled} onChange=${e => onChange(e.target.checked)} /><i></i></span></label>`;
}

/** A real tick box: for saying yes to something, or picking several from a list. */
export function Check({ checked, onChange, label, hint }) {
  return html`<label class="check"><input type="checkbox" checked=${checked} onChange=${e => onChange(e.target.checked)} />
    <span>${label}${hint && html`<small>${hint}</small>`}</span></label>`;
}

/** One setting: what it is on the left, the box or list on the right. `wide` puts the box under the words. */
export const Row = ({ label, hint, wide, children }) => html`<label class=${`set-row ${wide ? 'wide' : ''}`}>
  <span class="grow">${label}${hint && html`<small>${hint}</small>`}</span><span class="set-control">${children}</span></label>`;

/** Sits at the bottom of a page while something isn't saved, or while a saved change waits for a restart. */
export function SaveBar({ dirty, busy, err, restart, onSave, onDiscard, onRestart, onLater }) {
  if (!dirty && !restart && !err) return null;
  return html`<div class="save-bar" role="region" aria-label="Changes">
    <span class="grow">${err ? html`<span class="err" key="err" role="alert">${err}</span>` : dirty ? "You have changes that aren't saved." : 'Saved. It counts from the next start.'}</span>
    ${dirty ? html`<button class="btn ghost" disabled=${busy} onClick=${onDiscard}>Discard</button><button class="btn primary" disabled=${busy} onClick=${onSave}>${busy ? 'Saving…' : 'Save changes'}</button>`
      : restart && html`<button class="btn ghost" onClick=${onLater}>Later</button><button class="btn primary" onClick=${onRestart}>Restart now</button>`}
  </div>`;
}
