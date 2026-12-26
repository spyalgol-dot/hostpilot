// The app in other languages. Every screen writes its English in html`…` as always; this file looks the text up in
// lang/<code>.json on its way to the page, so nothing else has to know there are languages. In English it does nothing.
//
// A key is the English text, with {0} {1} for the values in it and <0>…</0> for bold, links and icons inside a sentence, both
// counted from its start. A translation may put them in another order. {1?a|b} writes a when value 1 is there and b when
// it's empty, for the "s" of a plural. Whatever has no translation shows in English. build/texts.mjs lists every key.
// An element with translate="no" keeps what's in it: names, chat, the console.
import * as preact from './vendor/preact-htm.js';
export * from './vendor/preact-htm.js';

export const LANGUAGES = [['en', 'English'], ['de', 'Deutsch'], ['es', 'Español'], ['fr', 'Français'], ['pt', 'Português (Brasil)']];
const KEY = 'hp-lang', known = id => LANGUAGES.some(([code]) => code === id);

/** What was picked: a language, or 'auto' for the computer's own. */
export function pickedLanguage() {
  try { const id = localStorage.getItem(KEY); return known(id) ? id : 'auto'; } catch { return 'auto'; }
}
export function pickLanguage(id) {
  try { localStorage.setItem(KEY, id); } catch { }
  location.reload(); // every text on the page changes, and the ones already written too
}
const own = () => (globalThis.navigator?.languages ?? []).map(l => l.slice(0, 2).toLowerCase()).find(known) ?? 'en';
export const language = pickedLanguage() === 'auto' ? own() : pickedLanguage();
/** For dates and numbers: the computer's own way of writing them, unless the app speaks another language. */
export const locale = (globalThis.navigator?.language ?? 'en').toLowerCase().startsWith(language) ? undefined : language === 'pt' ? 'pt-BR' : language;
/** A number with this many decimals, written the way the language does: 8.8 or 8,8. */
export const dec = (n, digits) => n.toLocaleString(locale, { minimumFractionDigits: digits, maximumFractionDigits: digits });

const HOLE = '\u0001';
const INLINE = new Set(['a', 'b', 'br', 'code', 'em', 'i', 'kbd', 'mark', 'strong', 'u']);
/** The parts of a tag that are words for people. */
export const WORDS_IN = new Set(['title', 'text', 'aria-label', 'placeholder', 'label', 'hint', 'sub', 'button', 'note', 'data-tip', 'alt']);

/** A template cut into tags, texts and values, the way htm reads it. */
function tokens(statics) {
  const s = statics.join(HOLE), out = [];
  let at = 0, hole = 0;
  while (at < s.length) {
    if (s[at] === HOLE) { out.push({ kind: 'hole', hole: hole++ }); at++; continue; }
    if (s[at] !== '<') {
      let end = at;
      while (end < s.length && s[end] !== '<' && s[end] !== HOLE) end++;
      // htm drops the line breaks around a text; the ones inside it are only how the source is wrapped.
      const text = s.slice(at, end).replace(/^\s*\n\s*|\s*\n\s*$/g, '').replace(/\s+/g, ' ');
      if (text) out.push({ kind: 'text', text });
      at = end; continue;
    }
    let end = at + 1, quote = '';
    for (; end < s.length; end++) {
      if (quote) { if (s[end] === quote) quote = ''; }
      else if (s[end] === '"' || s[end] === "'") quote = s[end];
      else if (s[end] === '>') break;
    }
    const raw = s.slice(at, end + 1), holes = [...raw].filter(c => c === HOLE).map(() => hole++);
    const kind = raw[1] === '/' ? 'close' : raw.at(-2) === '/' ? 'single' : 'open';
    out.push({ kind, raw, holes, name: raw.slice(1).match(/^\/?([^\s/>]*)/)[1] });
    at = end + 1;
  }
  return out;
}

/** The sentences of a template: runs of text and values, with the inline tags in them. from and to are places in the tokens. */
function sentences(list) {
  // An inline tag only belongs to a sentence when there's nothing but text in it.
  const partner = new Map(), open = [];
  list.forEach((t, at) => {
    if (t.kind === 'open') open.push({ at, plain: true });
    else if (t.kind === 'close') {
      const o = open.pop();
      if (!o) return;
      if (o.plain && INLINE.has(list[o.at].name)) { partner.set(o.at, at); partner.set(at, o.at); }
      else if (open.length) open.at(-1).plain = false;
    }
  });
  // A quiet block is no sentence at all; a quiet name inside one stays in it, untranslated.
  const quiet = new Set(), block = new Set(), stack = [];
  list.forEach((t, at) => {
    if (t.kind === 'open') { const up = stack.at(-1) ?? [], own = /\stranslate="no"/.test(t.raw); stack.push([up[0] || own, up[1] || own && !partner.has(at)]); }
    if (stack.at(-1)?.[0] && (t.kind !== 'open' || stack.at(-2)?.[0])) quiet.add(at); // its own hover text is still ours
    if (stack.at(-1)?.[1]) block.add(at);
    if (t.kind === 'close') stack.pop();
  });
  const inside = (t, at) => !block.has(at) && (t.kind === 'text' || t.kind === 'hole' || t.kind === 'single' || partner.has(at));
  const found = [];
  for (let at = 0; at < list.length; at++) {
    if (!inside(list[at], at)) continue;
    let end = at;
    while (end + 1 < list.length && inside(list[end + 1], end + 1)) end++;
    let from = at, to = end;
    at = end;
    for (let again = true; again && from <= to;) {
      again = false;
      if (list[from].kind === 'single' || list[from].text === ' ') { from++; again = true; }
      else if (list[to].kind === 'single' || list[to].text === ' ') { to--; again = true; }
      else if (partner.get(from) === to) { from++; to--; again = true; }
    }
    if (from <= to) found.push({ from, to });
  }
  return { found, quiet };
}

/** A sentence as a key, and what its numbers stand for. */
function keyOf(list, { from, to }) {
  const holes = [], tags = [], stack = [];
  let key = '';
  for (const t of list.slice(from, to + 1)) {
    if (t.kind === 'text') key += t.text;
    else if (t.kind === 'hole') { key += `{${holes.length}}`; holes.push(t); }
    else if (t.kind === 'close') { const n = stack.pop(); tags[n].close = t; key += `</${n}>`; }
    else { key += t.kind === 'single' ? `<${tags.length}/>` : `<${tags.length}>`; if (t.kind === 'open') stack.push(tags.length); tags.push({ open: t }); }
  }
  return { key: key.trim(), before: key.match(/^\s*/)[0], after: key.match(/\s*$/)[0], holes, tags };
}
const wordy = key => /\p{L}{2}/u.test(key.replace(/\{\d+\}|<[^>]*>/g, ''));
const attributes = /\s([\w-]+)=(?:"([^"]*)"|\u0001)/g;

/** Every key a template has, for build/texts.mjs. */
export function keysOf(statics) {
  const list = tokens(statics), { found, quiet } = sentences(list), keys = found.map(f => keyOf(list, f).key);
  list.forEach((t, at) => {
    if ((t.kind === 'open' || t.kind === 'single') && !quiet.has(at))
      for (const [, name, value] of t.raw.matchAll(attributes)) if (value && WORDS_IN.has(name)) { let n = 0; keys.push(value.replace(/\u0001/g, () => `{${n++}}`)); }
  });
  return keys.filter(wordy);
}

const PART = /\{(\d+)(?:\?([^|}]*)(?:\|([^}]*))?)?\}|<(\/?)(\d+)(\/?)>/g;

/** A template with its words changed: new fixed parts, and for each value where it comes from. */
function translated(statics, words, done) {
  const list = tokens(statics), { found, quiet } = sentences(list), order = [];
  let out = '';
  const value = v => { out += HOLE; order.push(v); };
  const tag = (t, talks) => {
    let n = 0;
    const raw = t.raw.replace(attributes, (all, name, text) => {
      if (!talks || !WORDS_IN.has(name) || !text) return all;
      let k = 0;
      const to = words[text.replace(/\u0001/g, () => `{${k++}}`)];
      if (to && !k) done(to.replaceAll('"', '”'));
      return to && !k ? all.slice(0, all.indexOf('"') + 1) + to.replaceAll('"', '”') + '"' : all;
    });
    const names = [...t.raw.matchAll(/([\w-]+)=\u0001/g)].map(m => [m.index + m[0].length - 1, m[1]]);
    let place = 0;
    for (const c of t.raw) {
      if (c === HOLE) order.push({ from: t.holes[n++], talks: talks && WORDS_IN.has(names.find(([where]) => where === place)?.[1]) });
      place++;
    }
    out += raw;
  };
  const plain = (t, at) => t.kind === 'text' ? out += t.text : t.kind === 'hole' ? value({ from: t.hole, talks: !quiet.has(at) }) : tag(t, !quiet.has(at));
  for (let at = 0; at < list.length; at++) {
    const run = found.find(f => f.from === at), k = run && keyOf(list, run), to = k && words[k.key];
    if (!to) { plain(list[at], at); continue; }
    let past = 0;
    out += k.before;
    for (const m of to.matchAll(PART)) {
      out += to.slice(past, m.index);
      past = m.index + m[0].length;
      if (m[1] !== undefined) value(m[2] === undefined ? { from: k.holes[m[1]].hole, talks: !quiet.has(list.indexOf(k.holes[m[1]])) } : { from: k.holes[m[1]].hole, there: m[2], empty: m[3] ?? '' });
      else tag(k.tags[m[5]][m[4] ? 'close' : 'open'], true);
    }
    out += to.slice(past) + k.after;
    if (!/[{<]/.test(to)) done(to);
    at = run.to;
  }
  return { statics: out.split(HOLE), order };
}

/** Looks a finished text up: as it is, or by a key with values in it ("Updated {0} mods"). */
function finder(words) {
  const starts = new Map(), open = [], known = new Map();
  for (const key of Object.keys(words)) {
    if (!/\{\d+\}/.test(key) || /<\d/.test(key)) continue;
    const parts = key.split(/\{\d+\}/), rule = {
      key, weight: parts.join('').length,
      test: new RegExp(`^${parts.map(p => p.replace(/[.*+?^${}()|[\]\\]/g, '\\$&')).join('([^]*?)')}$`)
    };
    if (parts[0].length < 3) open.push(rule);
    else { const s = key.slice(0, 3); starts.set(s, [...(starts.get(s) ?? []), rule]); }
  }
  const inner = (text, depth) => { const bare = text.trim(); return bare ? text.replace(bare, () => look(bare, depth + 1)) : text; };
  const look = (text, depth) => {
    const same = words[text];
    if (same) return same;
    if (depth > 2) return text;
    for (const rule of [...(starts.get(text.slice(0, 3)) ?? []), ...open].sort((a, b) => b.weight - a.weight)) {
      if (rule.weight < 8 && (text.length > 60 || /[.!?]$/.test(text) && !/[.!?]$/.test(rule.key))) continue; // "{0} on {1}" would fit half of all sentences
      const m = rule.test.exec(text);
      if (m) return words[rule.key].replace(PART, (all, n, there, empty) => n === undefined ? all : there === undefined ? inner(m[+n + 1], depth) : m[+n + 1] ? there : empty ?? '');
    }
    return text;
  };
  const keys = words;
  /** A part that hands its text on to another doesn't get it translated twice. */
  const done = to => { if (!keys[to]) known.set(to.trim(), to.trim()); };
  const say = text => {
    const words = text.trim();
    if (words.length < 2 || words.length > 600) return text;
    let to = known.get(words);
    if (to === undefined) {
      if (known.size > 3000) known.clear();
      known.set(words, to = look(words, 0));
      done(to);
    }
    return to === words ? text : text.replace(words, () => to);
  };
  return { say, done };
}

/** html`…` and a lookup for one language's words. */
export function speak(words) {
  words = Object.assign(Object.create(null), words);
  const { say, done } = finder(words), seen = new Map();
  return {
    say,
    html(statics, ...values) {
      let t = seen.get(statics);
      if (!t) seen.set(statics, t = translated(statics, words, done));
      return preact.html(t.statics, ...t.order.map(o => {
        const v = values[o.from];
        return o.there !== undefined ? v ? o.there : o.empty : o.talks && typeof v === 'string' ? say(v) : v;
      }));
    }
  };
}

let spoken = null;
if (language !== 'en' && globalThis.document) {
  document.documentElement.lang = language;
  try {
    const answer = await fetch(`lang/${language}.json`);
    if (answer.ok) spoken = speak(await answer.json());
  } catch { /* English it is */ }
}
export const html = spoken?.html ?? preact.html;
/** For the few words that don't go through html, like the window's name. */
export const say = spoken?.say ?? (text => text);
