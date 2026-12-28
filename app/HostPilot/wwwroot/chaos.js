// What Chaos, the assistant, understands by itself about places in the app. Plain word work with nothing of the window in it, so
// the tests can run it too.

/** Single settings: what they're called, other words for them, their section, and a piece of the words settings.js finds the row by. */
export const SPOTS = {
  minecraft: [
    ['Most players at once', 'max maximum player limit slots', 'play', 'max-players'],
    ['Difficulty', 'peaceful easy normal hard', 'play', 'difficulty'],
    ['Game mode for new players', 'gamemode survival creative adventure', 'play', 'gamemode'],
    ['Players can hurt each other', 'pvp fighting', 'play', 'pvp'],
    ['Hardcore', 'one life', 'play', 'hardcore'],
    ['Allow flight', 'fly flying kick', 'play', 'allow-flight'],
    ['Protected blocks around spawn', 'spawn protection', 'play', 'spawn-protection'],
    ['World seed', 'level', 'play', 'level-seed'],
    ['Port', 'server number', 'play', 'server-port'],
    ['Allow fast movement', 'rubber banding elytra boats speed', 'play', 'fast movement'],
    ['Name', 'rename server called', 'look', 'name rename'],
    ['Message in the server list', 'motd description', 'look', 'motd'],
    ['Picture', 'icon image logo', 'look', 'icon picture'],
    ['Memory', 'ram gb', 'speed', 'memory ram'],
    ['View distance', 'render chunks far', 'speed', 'view-distance'],
    ['Simulation distance', 'chunks', 'speed', 'simulation-distance'],
    ['Start again after a crash', 'restart automatically', 'speed', 'restart automatically'],
    ['Sleep when nobody is on', 'idle empty', 'speed', 'sleep nobody'],
    ["Hide owners' commands from other players", 'operator log', 'privacy', 'hide owners'],
    ['Java to use', 'path', 'advanced', 'java path'],
    ['Extra Java arguments', 'jvm flags', 'advanced', 'java arguments'],
  ],
  other: [
    ['Name', 'rename server called', 'play', 'name'],
    ['Most players at once', 'max maximum player limit slots', 'play', 'players'],
    ['Password', 'pass', 'play', 'password'],
    ['Memory limit', 'ram gb', 'play', 'memory ram'],
    ['Port', 'number', 'play', 'port'],
    ['Start again after a crash', 'restart automatically', 'play', 'restart crash'],
  ],
};

const LEAD = /^(?:(?:please|pls|hey|hi|ok|okay|so|and|can you|could you|would you)[, ]+)+/;
const ASKS = [
  /^where (?:do|can|could|would|should|must) (?:i|we|you)(?: go)?(?: (?:to )?(?!the\b|my\b)[a-z]+(?: (?:on|off|to|for|at))?)? (.+)$/,
  /^where(?:'s| is| are| did) (.+)$/,
  /^how (?:do|can|would|should) i (?:find|change|open|get to|go to|see|edit|set|turn on|turn off|switch on|switch off)(?! up\b) (.+)$/,
  /^(?:open|show me|show|go to|take me to|bring me to|bring up|find) (.+)$/,
];
const SMALL = new Set('the a an my our your this that these of for on in to at is are it i we me do and or'.split(' '));
const PLAIN = new Set('page setting settings option options screen section tab button menu server servers thing things setup work works'.split(' '));
const split = text => text.toLowerCase().replace(/[’`]/g, "'").match(/[\p{L}\p{N}']+/gu) || [];
const stem = w => w.length > 3 ? w.replace(/(?:'s|s'|s)$/, '') : w;

/** The words someone looks for in "where do I change the difficulty?", or null when that isn't what they ask. */
export function looksFor(text) {
  const said = String(text).slice(0, 200).trim().toLowerCase().replace(/[’`]/g, "'").replace(/[?!.\s]+$/, '').replace(LEAD, '');
  for (const r of ASKS) {
    const m = said.match(r);
    if (m) {
      const words = split(m[1]).filter(w => !SMALL.has(w)), strong = words.filter(w => !PLAIN.has(w));
      return (strong.length ? strong : words).map(stem);
    }
  }
  return null;
}

/**
 * The place in the app someone asks for, out of [{ label, keywords, … }], or null. Every word has to fit: opening the
 * wrong page is worse than letting the AI answer.
 */
export function findPlace(text, places) {
  const words = looksFor(text);
  if (!words?.length || words.length > 6) return null;
  let best = null, top = 0;
  for (const p of places) {
    const label = split(p.label), more = split(p.keywords || '');
    let score = 0;
    for (const w of words) {
      const has = list => list.some(t => t === w || stem(t) === w || w.length > 3 && t.startsWith(w));
      const s = has(label) ? 10 : has(more) ? 4 : 0;
      if (!s) { score = 0; break; }
      score += s;
    }
    // Of two that fit, the one that says little else.
    if (score && (score = score * 10 - label.filter(t => !SMALL.has(t) && !words.includes(stem(t))).length) > top) { best = p; top = score; }
  }
  return best;
}

const DAYS = ['sunday', 'monday', 'tuesday', 'wednesday', 'thursday', 'friday', 'saturday'];

/**
 * "Restore yesterday's backup": { file } of the newest one that fits, { file: null } when they didn't say which,
 * { none: true } when there's no such backup, and null when it's about something else. Only finds it: restoring stays a
 * button on the Backups page, which asks first.
 */
export function backupFrom(text, backups, now = new Date()) {
  const said = String(text).slice(0, 200).trim().toLowerCase().replace(/[’`]/g, "'").replace(/[?!.\s]+$/, '').replace(LEAD, '').replace(/^i (?:want|need) to /, '');
  const m = said.match(/^(?:restore|load|go back to|roll back to|bring back|open|use|put back)(?: (?:the|a|an|my|our))? ?(.*?) ?(?:world )?backups?(?: (?:from|of|made) (.+))?$/);
  if (!m) return null;
  const which = (m[2] || m[1]).replace(/'s$/, '').trim();
  const list = [...(backups || [])].filter(b => b.file && !b.problem).sort((a, b) => new Date(b.time) - new Date(a.time));
  const day = n => { const d = new Date(now); d.setHours(0, 0, 0, 0); d.setDate(d.getDate() - n); return d; };
  const between = (a, b) => list.find(x => new Date(x.time) >= a && new Date(x.time) < b);
  const weekday = DAYS.indexOf(which.replace(/^last /, ''));
  let hit;
  if (!which) return list.length ? { file: null } : { none: true };
  if (/^(?:last|latest|newest|most recent)$/.test(which)) hit = list[0];
  else if (which === 'today' || which === 'this morning') hit = between(day(0), day(-1));
  else if (which === 'yesterday' || which === 'last night') hit = between(day(1), day(0));
  else if (weekday >= 0) { const back = (new Date(now).getDay() - weekday + 7) % 7 || 7; hit = between(day(back), day(back - 1)); }
  else return null;
  return hit ? { file: hit.file } : { none: true };
}

const MAKE = /^(?:(?:hey|hi|ok|okay|please|chaos|can you|could you|would you|i want you to|i'd like you to|let'?s)[\s,]+)*(?:(?:make|create|build|set ?up|host|start|give)(?: me| us)?(?: up)?|i (?:want|need|would like)(?: to (?:make|create|build|host|start|play on))?|i'd like(?: to (?:make|create|build|host|start|play on))?|we (?:want|need))\s+(?:an?|another|some)\s/i;
/** "Make me a hardcore server for 6 friends": what New server starts with, or null when it's about something else. */
export function newServerFrom(text, games) {
  const t = text.trim();
  if (!MAKE.test(t) || !/\b(servers?|smp)\b/i.test(t.split(/\b(?:for|on|in|to|of|from) (?:my|this|the|our|that) (?:\w+ )?server\b/i)[0])) return null;
  if (/^\W*(?:[\w']+ ){0,6}(?:backup|back-up|copy|bot|command|script|link|invite|map|icon|message|list|plan|logo|website)\b(?! server)/i.test(t.replace(MAKE, '').split(/\b(?:server|smp)\b/i)[0])) return null;
  if (/\b(?:server|smp)(?:'s)? (?:backup|copy|bot|icon|name|message|list|link|map|settings?|address)\b/i.test(t)) return null;
  const other = games.find(g => g.id !== 'minecraft' && g.id !== 'custom' && g.id !== 'lobby' && t.toLowerCase().includes(g.name.toLowerCase()));
  return other ? { game: other.id } : { words: t.slice(0, 600) };
}

// ---------- the face ----------
// A small ember on a 12 by 12 grid. It only changes with what happens; nothing in it moves.

const EMBER = ['.....h......', '....hh...h..', '...hoh..hh..', '..hooohhoh..', '.hooooooooh.', '.oooooooooo.', '.oooooooooo.', '.oooooooooo.', '.oooooooooo.', '.oooooooooo.', '..oooooooo..', '...oo..oo...'];
const FACES = {
  calm: '36 37 86 87 49 59 69 78', think: '45 46 95 96 59 69', glad: '27 36 47 77 86 97 49 5a 6a 79', oops: '36 37 86 87 24 94 59 69 5a 6a',
};
const pixel = (x, y, w = 1) => `M${x} ${y}h${w}v1h-${w}z`;

/** The face in one mood, as three paths: the light, the body and what's drawn on it. */
export function face(mood) {
  const part = c => EMBER.map((row, y) => [...row.matchAll(new RegExp(`${c}+`, 'g'))].map(m => pixel(m.index, y, m[0].length)).join('')).join('');
  return { light: part('h'), body: part('o'), ink: (FACES[mood] ?? FACES.calm).split(' ').map(p => pixel(parseInt(p[0], 16), parseInt(p[1], 16))).join('') };
}
