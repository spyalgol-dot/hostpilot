// Lists every English text the panel can show, for the translations in app/HostPilot/wwwroot/lang.
//   node build/texts.mjs             what each language still misses, and what it has too much
//   node build/texts.mjs --list      every text, with the file it's in
//   node build/texts.mjs --missing de   what German misses, as JSON to fill in
// Needs acorn (npm install --no-save acorn), or ACORN set to where it is.
import fs from 'node:fs';
import path from 'node:path';
import { createRequire } from 'node:module';
import { fileURLToPath } from 'node:url';

const root = path.join(path.dirname(fileURLToPath(import.meta.url)), '..'), panel = path.join(root, 'app/HostPilot/wwwroot');
const acorn = createRequire(import.meta.url)(process.env.ACORN || 'acorn');
const { keysOf, WORDS_IN } = await import(path.join(panel, 'words.js'));

const skip = new Set(fs.readFileSync(path.join(root, 'build/texts-skip.txt'), 'utf8').split(/\r?\n/));
const texts = new Map();
const add = (key, file) => {
  key = key.replace(/\s+/g, ' ').trim();
  const bare = key.replace(/\{\d+\}|<[^>]*>/g, '');
  if (!/\p{L}{2}/u.test(bare) || texts.has(key) || skip.has(key)) return;
  texts.set(key, file);
};
/** Text for people rather than a file name, an address, a class or a command. */
const forPeople = s => {
  const t = s.replace(/\{\d+\}/g, 'X').trim();
  return /^(\+ )?[\p{Lu}“"'(…X]/u.test(t) && !/^[A-Z][A-Za-z]*([.:\/_][A-Za-z]|-[A-Z])|^[A-Z0-9_]+$|https?:|^[A-Za-z]+\/|[{}\\]|=>|;$/.test(t) && (/\s/.test(t) || /^[A-Z][a-z]+(-[a-z]+)*[.!?…]?$/.test(t))
    || /^[a-z]+(,? [\p{L}\d'X’%]+)+[.!?…]?$/u.test(t);
};

// ---- the panel's own files ----
const QUIET = new Set(['class', 'style', 'key', 'href', 'src', 'd', 'id', 'name', 'type', 'icon', 'value', 'transform', 'points', 'viewBox', 'width', 'height', 'role', 'inputmode', 'tone', 'color', 'fill']);
/** The text a piece of code makes, with numbers for what isn't known, or null when it isn't a text at all. */
function made(n, holes) {
  if (n.type === 'Literal') return typeof n.value === 'string' ? n.value : null;
  if (n.type === 'TemplateLiteral') return n.quasis.map((q, i) => q.value.cooked + (i < n.expressions.length ? `{${holes.n++}}` : '')).join('');
  if (n.type === 'BinaryExpression' && n.operator === '+') {
    const l = made(n.left, holes) ?? `{${holes.n++}}`, r = made(n.right, holes) ?? `{${holes.n++}}`;
    return /^\{\d+\}$/.test(l) && /^\{\d+\}$/.test(r) ? null : l + r;
  }
  return null;
}
/** Only the html`…` in a piece of code: that's for people wherever it's put. */
function templates(n, file) {
  if (!n || typeof n !== 'object') return;
  if (n.type === 'TaggedTemplateExpression') read(n, file); else for (const k in n) templates(n[k], file);
}
function read(n, file) {
  if (!n || typeof n !== 'object') return;
  if (Array.isArray(n)) { n.forEach(x => read(x, file)); return; }
  if (n.type === 'ImportDeclaration' || n.type === 'ExportAllDeclaration') return;
  if (n.type === 'TaggedTemplateExpression' && n.tag.name === 'html') {
    const statics = n.quasi.quasis.map(q => q.value.cooked);
    keysOf(statics).forEach(k => add(k, file));
    n.quasi.expressions.forEach((e, i) => {
      const attr = statics[i].match(/([\w-]+)=(?:"[^"]*)?$/)?.[1];
      if (!attr || !QUIET.has(attr)) read(e, file); else templates(e, file);
    });
    return;
  }
  if (n.type === 'Property') { if (n.computed) read(n.key, file); if (!QUIET.has(n.key.name) || n.key.name === 'name') read(n.value, file); return; }
  if (n.type === 'BinaryExpression' && n.operator !== '+' || n.type === 'SwitchCase' && n.test) {
    if (n.type === 'SwitchCase') read(n.consequent, file); else { if (n.left.type !== 'Literal') read(n.left, file); if (n.right.type !== 'Literal') read(n.right, file); }
    return;
  }
  if (n.type === 'CallExpression' && /^(get|post|put|del|api|fetch|querySelector|querySelectorAll|getElementById|addEventListener|removeEventListener|getItem|setItem|matchMedia|includes|startsWith|endsWith|split|join|createElement|match|test|getPropertyValue)$/.test(n.callee.name ?? n.callee.property?.name ?? '')) {
    if (n.callee.type === 'MemberExpression') read(n.callee.object, file);
    n.arguments.forEach(a => { if (a.type !== 'Literal' && a.type !== 'TemplateLiteral') read(a, file); });
    return;
  }
  const text = made(n, { n: 0 });
  if (text !== null && forPeople(text)) add(text, file);
  if (n.type === 'Literal') return;
  for (const k in n) if (k !== 'type' && k !== 'quasis') {
    if (text !== null && n.type === 'BinaryExpression' && (n[k]?.type === 'Literal')) continue;
    read(n[k], file);
  }
}
const own = fs.readdirSync(panel).filter(f => f.endsWith('.js') && !['words.js', 'icons.js', 'qr.js', 'owner.js'].includes(f));
const js = file => read(acorn.parse(fs.readFileSync(path.join(panel, file), 'utf8'), { ecmaVersion: 'latest', sourceType: 'module' }), file);

// ---- what the program behind it says: errors, progress, warnings ----
// Left out: texts that go to Discord, to a friend's invite, to the AI, to a log or to a terminal.
const ELSEWHERE = /DiscordBot|Discord\.cs|Invite|Assistant\.cs|ScriptAi|Storyteller|Linux|Program|Templates?Data|BotPlayer|ServerPack|Site|Rcon|NbtFile|Protocol/;
function csharp(file) {
  const s = fs.readFileSync(path.join(root, 'app/HostPilot', file), 'utf8'), name = path.basename(file), found = [];
  const string = at => { // returns [text, end], reading the values in it on the way
    let dollars = 0, verbatim = false, from = at;
    for (; '$@'.includes(s[at]); at++) if (s[at] === '$') dollars++; else verbatim = true;
    let quotes = 0;
    while (s[at + quotes] === '"') quotes++;
    if (quotes === 2) return ['', at + 2];
    const close = quotes >= 3 ? '"'.repeat(quotes) : '"';
    at += close.length;
    let out = '', holes = 0;
    while (at < s.length) {
      if (s.startsWith(close, at)) { if (verbatim && close === '"' && s[at + 1] === '"') { out += '"'; at += 2; continue; } return [out, at + close.length, from]; }
      if (close === '"' && !verbatim && s[at] === '\\') { out += s[at + 1] === 'n' ? ' ' : s[at + 1] === 'u' ? String.fromCharCode(parseInt(s.slice(at + 2, at + 6), 16)) : s[at + 1]; at += s[at + 1] === 'u' ? 6 : 2; continue; }
      if (dollars && s[at] === '{') {
        if (close === '"' && s[at + 1] === '{') { out += '{'; at += 2; continue; }
        if (dollars > 1 && !s.startsWith('{'.repeat(dollars), at)) { out += '{'; at++; continue; }
        at += dollars;
        for (let deep = 0; at < s.length; at++) {
          if (/[$@"]/.test(s[at]) && /^[$@]*"/.test(s.slice(at, at + 4))) { const [t, end] = string(at); found.push({ text: t, from: -1, end: -1 }); at = end - 1; continue; }
          if ('([{'.includes(s[at])) deep++; else if (')]}'.includes(s[at])) { if (!deep) break; deep--; }
        }
        at += dollars; out += `{${holes++}}`; continue;
      }
      if (dollars && s.startsWith('}}', at)) { out += '}'; at += 2; continue; }
      out += s[at++];
    }
    return [out, at];
  };
  for (let at = 0; at < s.length; at++) {
    if (s.startsWith('//', at)) { at = s.indexOf('\n', at); if (at < 0) break; continue; }
    if (s.startsWith('/*', at)) { at = s.indexOf('*/', at) + 1; continue; }
    if (s[at] === "'") { at += s[at + 1] === '\\' ? s.indexOf("'", at + 3) - at : 2; continue; }
    if (!/[$@"]/.test(s[at]) || !/^[$@]*"/.test(s.slice(at, at + 5))) continue;
    const [text, end] = string(at), last = found.at(-1);
    if (last && last.end > 0 && /^\s*\+\s*$/.test(s.slice(last.end, at))) {
      const n = (last.text.match(/\{\d+\}/g) ?? []).length;
      last.text += text.replace(/\{(\d+)\}/g, (_, i) => `{${+i + n}}`); last.end = end;
    } else found.push({ text, from: at, end });
    at = end - 1;
  }
  for (const f of found) if (forPeople(f.text)) add(f.text, name);
}

own.forEach(js);
// Pieces of a text that the code puts together, which nothing above can see.
fs.readFileSync(path.join(root, 'build/texts-more.txt'), 'utf8').split(/\r?\n/).forEach(t => t && add(t, 'more'));
const inPanel = texts.size;
const cs = ['.', 'Core', 'Web'].flatMap(d => fs.existsSync(path.join(root, 'app/HostPilot', d)) ? fs.readdirSync(path.join(root, 'app/HostPilot', d)).filter(f => f.endsWith('.cs')).map(f => path.join(d, f)) : []);
cs.filter(f => !ELSEWHERE.test(f)).forEach(csharp);

const [what, which] = process.argv.slice(2);
if (what === '--list') for (const [k, f] of texts) console.log(`${f}\t${k}`);
else {
  for (const file of fs.existsSync(path.join(panel, 'lang')) ? fs.readdirSync(path.join(panel, 'lang')) : []) {
    const words = JSON.parse(fs.readFileSync(path.join(panel, 'lang', file), 'utf8')), missing = [...texts.keys()].filter(k => !(k in words));
    if (what === '--missing') { if (file === `${which}.json`) console.log(JSON.stringify(Object.fromEntries(missing.map(k => [k, ''])), null, 1)); }
    else console.log(`${file}: ${texts.size - missing.length} of ${texts.size} (panel ${inPanel}), ${Object.keys(words).filter(k => !texts.has(k)).length} no longer used`);
  }
}
