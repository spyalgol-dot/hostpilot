// HostPilot's islands: every server gets its own small floating island, built from blocks and drawn as flat SVG.
// The same server always gets the same island. Nothing here moves by itself, and one island is a few dozen shapes.
// Blocks sit on a grid where (1,1,1) points at the viewer, so each spot of the picture shows exactly one block:
// the nearest is found once, and everything of one colour becomes one shape.

const rng = seed => { let a = 2166136261; for (const c of String(seed)) a = Math.imul(a ^ c.charCodeAt(0), 16777619); return () => { a = Math.imul(a ^ (a >>> 15), a | 1); a ^= a + Math.imul(a ^ (a >>> 7), a | 61); return ((a ^ (a >>> 14)) >>> 0) / 4294967296; }; };
const rgb = h => [1, 3, 5].map(i => parseInt(h.slice(i, i + 2), 16));
const hex = c => '#' + c.map(v => Math.max(0, Math.min(255, Math.round(v))).toString(16).padStart(2, '0')).join('');
const mix = (a, b, t) => a.map((v, i) => v + (b[i] - v) * t);

const LOOKS = {
  meadow: { top: '#79b86a', soil: '#8a6548', rock: '#7d7a84', leaf: '#4f9a5c', wood: '#7a5238', wall: '#eadfc8', roof: '#d2694c', light: '#ffd36e' },
  autumn: { top: '#c9a455', soil: '#87603f', rock: '#7f7672', leaf: '#dd7a3c', wood: '#6d4a35', wall: '#e8d9bd', roof: '#7d4d5c', light: '#ffd36e' },
  snow: { top: '#eaf1f6', soil: '#8d9bb0', rock: '#69758c', leaf: '#3f7f78', wood: '#6b4c3b', wall: '#b98457', roof: '#dfe8f0', light: '#ffcf70' },
  desert: { top: '#e9cb8b', soil: '#cf9c63', rock: '#a9705a', leaf: '#5f9a63', wood: '#8a5a3c', wall: '#f0dcb0', roof: '#3f8f98', light: '#ffe08a' },
  blossom: { top: '#8cc07a', soil: '#85604c', rock: '#77748a', leaf: '#f0a3bf', wood: '#5f4140', wall: '#f4ece4', roof: '#a8415a', light: '#ffd98a' },
  lagoon: { top: '#f0dba2', soil: '#cda873', rock: '#6d8794', leaf: '#4aa56c', wood: '#93694a', wall: '#e6c790', roof: '#c2784a', light: '#ffe08a', water: '#5cc3d6' },
  fjord: { top: '#6f9a63', soil: '#6d5a4c', rock: '#5f6a78', leaf: '#2f6b57', wood: '#5b4030', wall: '#8d6242', roof: '#3f5164', light: '#ffb958', water: '#4f8fb0' },
  cave: { top: '#6fae5c', soil: '#8b6047', rock: '#5c5a74', leaf: '#57a05a', wood: '#7b5234', wall: '#b98a5a', roof: '#6d5cae', light: '#ffd36e' },
  works: { top: '#b6a27c', soil: '#93694a', rock: '#6f6a70', leaf: '#8d9a58', wood: '#6d5345', wall: '#a7b0b8', roof: '#d98a3d', light: '#ffc45a' },
  town: { top: '#8aa068', soil: '#7a6250', rock: '#6f7078', leaf: '#5d8050', wood: '#6c5140', wall: '#d8cfc2', roof: '#6b7f96', light: '#ffd36e' },
};
const BY_GAME = { valheim: 'fjord', enshrouded: 'autumn', terraria: 'cave', rust: 'works', satisfactory: 'works', zomboid: 'town', '7dtd': 'town', palworld: 'meadow' };
const MINECRAFT = ['meadow', 'snow', 'desert', 'blossom', 'autumn', 'lagoon'];

/** Which island a server gets: its game's own, and for Minecraft one of six picked by the server's name. */
export function lookOf(id, game) {
  if (game && BY_GAME[game]) return BY_GAME[game];
  return MINECRAFT[Math.floor(rng('look' + id)() * MINECRAFT.length)];
}

function build(id, look, R, grown = 0, who = []) {
  const r = rng(id), at = new Map(), k = (x, y, z) => `${x},${y},${z}`;
  const put = (x, y, z, c, own) => at.set(k(x, y, z), { x, y, z, c, own });
  const L = LOOKS[look], small = R < 4;
  const wob = [r() * 6.28, r() * 6.28], edge = a => R * (1 + (small ? .04 : .1) * Math.sin(3 * a + wob[0]) + (small ? 0 : .06) * Math.sin(5 * a + wob[1]));
  const inside = (x, y) => { const d = Math.hypot(x + .5, y + .5), e = edge(Math.atan2(y, x)); return d <= e ? d / e : null; };
  const N = Math.ceil(R) + 1, deep = R * (small ? 1.7 : 1.25);
  const pondX = small ? 0 : Math.round(R * .45), pondY = small ? 0 : -Math.round(R * .15);
  for (let x = -N; x < N; x++) for (let y = -N; y < N; y++) {
    const d = inside(x, y); if (d === null) continue;
    const depth = Math.max(1, Math.round(deep * Math.pow(1 - d, small ? 1 : .72) + r() * (small ? .5 : 2.2)));
    const wet = L.water && !small && Math.hypot(x - pondX - 1, y - pondY) < R * .42 + r() * .4;
    put(x, y, 0, wet ? 'water' : 'top');
    for (let z = 1; z <= depth; z++) put(x, y, -z, z <= (small ? 1 : 1 + Math.round(r() * .8 + .3)) ? 'soil' : 'rock');
  }
  const box = (x0, y0, z0, w, d, h, c) => { for (let x = 0; x < w; x++) for (let y = 0; y < d; y++) for (let z = 0; z < h; z++) put(x0 + x, y0 + y, z0 + z, c); };
  const ball = (cx, cy, cz, q, c) => { const n = Math.ceil(q); for (let x = -n; x <= n; x++) for (let y = -n; y <= n; y++) for (let z = -n; z <= n; z++) if (Math.hypot(x, y, z * 1.12) <= q) put(cx + x, cy + y, cz + z, c); };
  const round = (x, y, h, q, c = 'leaf') => { box(x, y, 1, 1, 1, h, 'wood'); ball(x, y, h + Math.ceil(q), q, c); };
  const pine = (x, y, h, w) => { box(x, y, 1, 1, 1, 2, 'wood'); for (let i = 0; i < h; i++) { const q = w * (1 - i / h) + (i % 2 ? 0 : .5); for (let a = -3; a <= 3; a++) for (let b = -3; b <= 3; b++) if (Math.abs(a) + Math.abs(b) <= q) put(x + a, y + b, 2 + i, 'leaf'); } put(x, y, 2 + h, look === 'snow' ? 'top' : 'leaf'); };
  const house = (x, y, w, d, h, roof = 'roof') => {
    box(x, y, 1, w, d, h, 'wall');
    for (let i = 0; i <= Math.floor(d / 2); i++) for (let a = -1; a <= w; a++) for (let b = i - 1; b <= d - i; b++) if (b === i - 1 || b === d - i || i >= Math.floor(d / 2) || a >= 0 && a < w) put(x + a, y + b, 1 + h + i, a === -1 || a === w || b === i - 1 || b === d - i || 2 * i >= d - 1 ? roof : 'wall');
    put(x + 1, y + d - 1, 1, 'wood'); if (h > 1) put(x + 1, y + d - 1, 2, 'wood');
    if (w > 3) put(x + w - 2, y + d - 1, 2, 'light');
    put(x + w - 1, y + Math.floor(d / 2), 2, 'light');
  };
  if (small) { // the little one for menus: one clear thing on top
    if (look === 'snow' || look === 'fjord') { box(-1, -1, 1, 1, 1, 1, 'wood'); for (const [z, q] of [[2, 1], [3, 1], [4, 0]]) for (let a = -1; a <= 1; a++) for (let b = -1; b <= 1; b++) if (Math.abs(a) + Math.abs(b) <= q) put(a - 1, b - 1, z, 'leaf'); }
    else if (look === 'desert') { box(-2, -2, 1, 3, 3, 1, 'wall'); box(-1, -1, 2, 1, 1, 1, 'roof'); put(0, 0, 1, 'light'); }
    else if (look === 'works') { box(-2, -2, 1, 2, 2, 2, 'wall'); box(-2, -2, 3, 1, 1, 1, 'roof'); put(-1, -1, 1, 'light'); }
    else if (look === 'town') { box(-2, -2, 1, 2, 2, 2, 'wall'); box(-2, -2, 3, 2, 2, 1, 'roof'); put(-1, -1, 2, 'light'); }
    else { box(-1, -1, 1, 1, 1, 1, 'wood'); box(-2, -2, 2, 2, 2, 2, 'leaf'); put(0, -1, 2, 'leaf'); put(-1, 0, 2, 'leaf'); }
    return at;
  }
  const q = Math.round(R * .5);
  if (look === 'meadow') { house(-4, -3, 5, 4, 3); round(3, -4, 2, 2); round(-3, 4, 1, 1.5); put(1, 3, 1, 'roof'); put(3, 2, 1, 'light'); put(2, 4, 1, 'wall'); }
  else if (look === 'autumn') { round(-3, -3, 4, 2.7); round(3, 1, 2, 1.8); house(-3, 2, 3, 3, 2); put(1, 4, 1, 'leaf'); put(4, -3, 1, 'leaf'); }
  else if (look === 'snow') { pine(-4, -2, 7, 2.6); pine(3, -4, 5, 2); house(-1, 0, 4, 4, 2); put(-4, 3, 1, 'rock'); put(-3, 4, 1, 'top'); }
  else if (look === 'desert') { for (let i = 0; i < 4; i++) box(-5 + i, -5 + i, 1 + i, 7 - 2 * i, 7 - 2 * i, 1, i === 3 ? 'roof' : 'wall'); put(1, -2, 1, 'light'); put(-2, 1, 1, 'light'); box(4, 1, 1, 1, 1, 4, 'leaf'); put(5, 1, 3, 'leaf'); put(3, 1, 2, 'leaf'); box(-3, 4, 1, 1, 1, 2, 'leaf'); }
  else if (look === 'blossom') { round(-3, -3, 4, 2.8); round(4, -2, 2, 1.7); for (const x of [-2, 2]) box(x, 3, 1, 1, 1, 5, 'roof'); box(-3, 3, 5, 7, 1, 1, 'roof'); box(-2, 3, 3, 5, 1, 1, 'roof'); put(0, 1, 1, 'leaf'); put(1, 5, 1, 'leaf'); }
  else if (look === 'lagoon') { box(-4, -2, 1, 1, 1, 6, 'wood'); for (const [a, b, z] of [[0, 0, 7], [1, 0, 7], [2, 0, 7], [3, 0, 6], [-1, 0, 7], [-2, 0, 6], [0, 1, 7], [0, 2, 7], [0, 3, 6], [0, -1, 7], [0, -2, 6]]) put(-4 + a, -2 + b, z, 'leaf'); house(-3, 2, 4, 3, 2); box(2, -4, 1, 2, 1, 1, 'rock'); }
  else if (look === 'fjord') { house(-4, -2, 6, 5, 2); pine(-4, -5, 6, 2); pine(4, 2, 5, 1.8); box(-3, 4, 1, 1, 1, 3, 'rock'); }
  else if (look === 'cave') { round(-2, -2, 5, 3); round(3, -4, 1, 1.4); box(1, 2, 1, 3, 3, 1, 'roof'); box(2, 3, 2, 1, 1, 2, 'light'); }
  else if (look === 'works') { box(-4, -4, 1, 6, 5, 3, 'wall'); box(-4, -4, 4, 6, 5, 1, 'roof'); box(-3, -3, 5, 2, 2, 5, 'rock'); box(-3, -3, 9, 2, 2, 1, 'roof'); box(3, 1, 1, 2, 2, 4, 'roof'); for (const x of [-3, -1, 1]) put(x, 0, 2, 'light'); put(1, -2, 2, 'light'); box(-3, 3, 1, 2, 2, 1, 'wood'); }
  else { box(-4, -4, 1, 4, 4, 7, 'wall'); box(-4, -4, 8, 4, 4, 1, 'roof'); for (const z of [2, 4, 6]) { put(-3, -1, z, 'light'); put(-1, -3, z, 'light'); } house(1, 0, 4, 4, 2); round(-3, 3, 1, 1.4); }
  // What the days played have added. Everything stands on free ground, and what was there stays.
  const r2 = rng('grown' + id), free = (x, y, w, d) => { for (let a = -1; a <= w; a++) for (let b = -1; b <= d; b++) { const g = at.get(k(x + a, y + b, 0)); if ((a < 0 || b < 0 || a === w || b === d) ? at.has(k(x + a, y + b, 1)) : !g || g.c === 'water' || at.has(k(x + a, y + b, 1))) return false; } return true; };
  const spot = (w, d) => { const all = []; for (let x = -N; x < N; x++) for (let y = -N; y < N; y++) if (free(x, y, w, d)) all.push([x, y]); return all[Math.floor(r2() * all.length)]; };
  const add = (w, d, make) => { const p = spot(w, d); if (p) make(...p); };
  const lamp = (x, y) => { put(x, y, 1, 'wood'); put(x, y, 2, 'light'); };
  const field = (x, y) => { for (let a = 0; a < 2; a++) for (let b = 0; b < 2; b++) put(x + a, y + b, 1, (a + b) % 2 ? 'crop' : 'leaf'); };
  const tower = (x, y) => { box(x, y, 1, 2, 2, 7, 'wall'); box(x, y, 8, 2, 2, 1, 'roof'); put(x + 1, y + 1, 9, 'roof'); put(x + 1, y + 1, 4, 'light'); put(x + 1, y, 6, 'light'); put(x, y + 1, 6, 'light'); };
  const hut = (x, y) => { box(x, y, 1, 2, 2, 2, 'wall'); box(x, y, 3, 2, 2, 1, 'roof'); put(x + 1, y + 1, 1, 'wood'); put(x + 1, y, 2, 'light'); };
  const flag = (x, y) => { box(x, y, 1, 1, 1, 5, 'wood'); put(x + 1, y, 5, 'flag'); put(x + 1, y, 4, 'flag'); };
  if (grown >= 2) add(2, 2, tower);
  if (grown >= 1) { add(2, 2, hut); add(1, 1, lamp); }
  if (grown >= 2) { add(2, 2, field); add(1, 1, lamp); }
  if (grown >= 3) { add(2, 2, hut); add(1, 1, flag); add(1, 1, lamp); }
  if (grown >= 3) for (let x = -1; x <= 1; x++) for (let y = -1; y <= 1; y++) { put(x + 11, y - 1, 3, 'top'); if (!x || !y) put(x + 11, y - 1, 2, 'soil'); if (!x && !y) { put(11, -1, 1, 'rock'); put(11, -1, 4, 'wood'); put(11, -1, 5, 'leaf'); } }
  // One small figure for each friend who's on.
  who.slice(0, 5).forEach((h, i) => add(1, 1, (x, y) => { put(x, y, 1, 'body' + i); put(x, y, 2, 'skin'); }));
  return at;
}

const MORE = { crop: '#e3c04f', flag: '#e8604c', skin: '#e9b98f' };
/** Colours a block's three sides. `state` dims a stopped server and dirties a crashed one. */
function paint(L, c, v, state) {
  let col = rgb(L[c] || MORE[c] || '#888888');
  const off = state !== 'running';
  if (c === 'light' && off) col = mix(rgb(L.wall), [20, 20, 30], .55);
  const shade = (n, t) => mix(col, t < 0 ? [24, 22, 48] : [255, 250, 230], Math.abs(t) + v * .035);
  let sides = [shade(0, .07), shade(1, -.13), shade(2, -.3)];
  if (c === 'light' && !off) sides = [col, col, mix(col, [255, 140, 40], .25)];
  if (off) sides = sides.map(s => { const g = s[0] * .3 + s[1] * .59 + s[2] * .11; return mix(s, [g, g, g], state === 'crashed' ? .45 : .72); });
  return sides.map(hex);
}

/** From blocks to shapes: [colour, path]. */
function shapes(blocks, L, state, seed) {
  const near = new Map(), r = rng('tint' + seed);
  for (const b of blocks) {
    const X = b.x - b.y, Y = (b.x + b.y) / 2 - (b.z + 1), sum = b.x + b.y + b.z;
    b.c3 ||= paint(L, b.c, b.c === 'light' ? 0 : Math.floor(r() * 3), state);
    const set = (c, side, y, f) => { const key = `${c}|${side}|${y}`, o = near.get(key); if (!o || o.sum < sum) near.set(key, { sum, col: b.c3[f], c, side, y }); };
    set(X - 1, 1, Y, 0); set(X, 0, Y, 0);
    set(X - 1, 0, Y + .5, 1); set(X - 1, 1, Y + 1, 1);
    set(X, 1, Y + .5, 2); set(X, 0, Y + 1, 2);
  }
  const by = new Map();
  for (const t of near.values()) (by.get(t.col) || by.set(t.col, []).get(t.col)).push(t);
  return [...by].map(([col, ts]) => {
    const edges = new Map();
    for (const { c, side, y } of ts) {
      const p = side ? [[c + 1, y], [c + 1, y + 1], [c, y + .5]] : [[c, y], [c + 1, y + .5], [c, y + 1]];
      for (let i = 0; i < 3; i++) { const a = p[i].join(), b = p[(i + 1) % 3].join(); if (edges.get(b)?.delete(a)) continue; (edges.get(a) || edges.set(a, new Set()).get(a)).add(b); }
    }
    let d = '';
    for (const [from, tos] of edges) while (tos.size) {
      let a = from, loop = [];
      do { loop.push(a.split(',').map(Number)); const s = edges.get(a), b = s.values().next().value; s.delete(b); a = b; } while (a !== from);
      loop = loop.filter((p, i) => { const q = loop[(i + loop.length - 1) % loop.length], n = loop[(i + 1) % loop.length]; return Math.abs((p[0] - q[0]) * (n[1] - p[1]) - (p[1] - q[1]) * (n[0] - p[0])) > 1e-6; });
      d += 'M' + loop.map(p => p.join(' ')).join('L') + 'z';
    }
    return [col, d];
  });
}

const hsl = h => { const f = n => { const q = (n + h / 30) % 12; return .55 - .3 * Math.max(-1, Math.min(q - 3, 9 - q, 1)); }; return hex([f(0), f(8), f(4)].map(v => v * 255)); };
const block = (x, y, s, c) => `<path fill="${c}" d="M${x} ${y}h${s}v${s}h${-s}z"/>`;
const SKY = {
  // A blocky cloud with rain: the server is lagging.
  storm: id => { const r = rng('sky' + id); let d = ''; for (const [x, y, w, h] of [[-9, -13, 14, 3], [-6, -15, 8, 2], [-11, -12, 18, 2.4]]) d += `<path fill="#77809a" d="M${x} ${y}h${w}v${h}h${-w}z"/>`; d += '<path fill="#5b637c" d="M-11 -10.4h18v.8h-18z"/><path fill="#ffd257" d="M-1 -9.6h2l-1 2.4h1.6l-3.6 4.4 1-3.2h-1.4z"/>'; for (let i = 0; i < 14; i++) d += `<path fill="#8fb4e8" d="M${(-10.5 + i * 1.25).toFixed(1)} ${(-8.6 + r() * 6).toFixed(1)}h.3v1.6h-.3z"/>`; return d; },
  // Two bursts of blocks: something big just happened.
  fireworks: () => [[-11, -10, '#ffd257'], [9.5, -11.5, '#ff8f6b'], [-3, -14, '#a9c7ff']].map(([x, y, c], i) => { let d = ''; const n = i === 2 ? 8 : 10; for (let a = 0; a < n; a++) for (const q of [1.5, 2.6, 3.5]) { const t = a / n * 6.283 + q * .1, s = .75 - q * .13; d += block((x + Math.cos(t) * q * (i === 2 ? .8 : 1)).toFixed(2), (y + Math.sin(t) * q * (i === 2 ? .8 : 1)).toFixed(2), s.toFixed(2), c); } return d; }).join(''),
};

const kept = new Map();
/**
 * One island as SVG text. `size` is 'big' (Home and empty pages) or 'small' (menus and lists).
 * A stopped one is paler and lets the page through, so it fits every theme.
 */
export function island({ id, look, state = 'running', size = 'big', grown = 0, who = [], sky = '' }) {
  const key = [id, look, state, size, grown, who.join(), sky].join('|');
  if (kept.has(key)) return kept.get(key);
  const R = size === 'small' ? 2.6 : 6.3, L = { ...LOOKS[look] }, all = [...build(id, look, R, grown, who).values()];
  who.forEach((h, i) => { L['body' + i] = hsl(h); });
  const draw = (list, s = state) => shapes(list, L, s, id).map(([c, d]) => `<path fill="${c}" stroke="${c}" d="${d}"/>`).join('');
  const W = size === 'small' ? 5.5 : 18.5, H = size === 'small' ? 5.5 : 15.5, cy = size === 'small' ? -.6 : -.8;
  const rx = size === 'small' ? 0 : 16.6, ry = 4.9, oy = size === 'small' ? 0 : 2.6;
  let back = '', front = '', body;
  if (size !== 'small' && state === 'running') {
    const arc = up => `<path d="M${-rx} ${oy}A${rx} ${ry} 0 0 ${up ? 1 : 0} ${rx} ${oy}" fill="none" stroke="var(--accent)" stroke-width=".5" stroke-linecap="round"${up ? ' opacity=".45"' : ''}/>`;
    back = arc(true); front = arc(false);
    const moon = shapes([0, 1].flatMap(x => [0, 1].flatMap(y => [0, 1].map(z => ({ x, y, z, c: 'light' })))), { ...L, light: '#ffffff' }, 'running', 'm').map(([, d], i) => `<path d="${d}" fill="var(--accent)"${i ? ` style="fill:color-mix(in srgb, var(--accent) ${i === 1 ? 82 : 62}%, #18122a)"` : ''}/>`).join('');
    front += `<g transform="translate(${rx * .72} ${oy + ry * .69}) scale(.72)">${moon}</g>`;
  }
  if (state === 'crashed' && size !== 'small') {
    // The right side has broken off and hangs lower, with a few loose blocks between.
    const off = b => b.x - b.y > 3 + (((b.x * 7 + b.y * 3 + b.z * 5) % 3) + 3) % 3 - 1;
    const loose = [{ x: 9, y: 0, z: 4, c: 'rock' }, { x: 6, y: -5, z: 8, c: 'wall' }, { x: 5, y: 1, z: -9, c: 'soil' }];
    body = `<g transform="translate(-1.2 0)">${draw(all.filter(b => !off(b)))}</g><g transform="translate(2.6 3.2) rotate(7)">${draw(all.filter(off))}</g>${draw(loose)}`;
    back = `<path d="M${-rx} ${oy}A${rx} ${ry} 0 0 1 ${rx} ${oy}" fill="none" stroke="var(--danger)" stroke-width=".5" stroke-dasharray="2.4 2.2" opacity=".5"/>`;
    front = `<path d="M${-rx} ${oy}A${rx} ${ry} 0 0 0 ${-rx * .2} ${oy + ry * .98}" fill="none" stroke="var(--danger)" stroke-width=".5" stroke-dasharray="2.4 2.2"/>`;
  } else body = draw(all);
  if (sky) front += SKY[sky](id);
  const out = `<svg class="island ${state}" viewBox="${-W} ${cy - H} ${2 * W} ${2 * H}" aria-hidden="true">${back}<g stroke-width=".06" stroke-linejoin="round"${state === 'running' ? '' : ` opacity="${state === 'crashed' ? .8 : .64}"`}>${body}</g>${front}</svg>`;
  kept.set(key, out);
  return out;
}
export const looks = Object.keys(LOOKS);
