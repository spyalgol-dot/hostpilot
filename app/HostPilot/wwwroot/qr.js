// A QR code for a short link, drawn as one SVG path. Byte mode, medium error correction, versions 1 to 10 (213 bytes),
// which is all the links here need.

const EC = [0, 10, 16, 26, 18, 24, 16, 18, 22, 22, 26];      // correction bytes per block, by version
const BLOCKS = [0, 1, 1, 1, 2, 2, 4, 4, 4, 5, 5];
const TOTAL = [0, 26, 44, 70, 100, 134, 172, 196, 242, 292, 346]; // all bytes in the code
const ALIGN = [[], [], [6, 18], [6, 22], [6, 26], [6, 30], [6, 34], [6, 22, 38], [6, 24, 42], [6, 26, 46], [6, 28, 50]];

// Arithmetic in GF(256), as the standard wants it.
const EXP = [], LOG = [];
for (let i = 0, x = 1; i < 255; i++) { EXP[i] = x; LOG[x] = i; x <<= 1; if (x > 255) x ^= 0x11d; }
const mul = (a, b) => a && b ? EXP[(LOG[a] + LOG[b]) % 255] : 0;

function correction(data, n) {
  let gen = [1];
  for (let i = 0; i < n; i++) {
    const next = [...gen, 0];
    gen.forEach((g, j) => { next[j + 1] ^= mul(g, EXP[i]); });
    gen = next;
  }
  const rest = [...data, ...Array(n).fill(0)];
  for (let i = 0; i < data.length; i++) {
    const f = rest[i];
    if (f) gen.forEach((g, j) => { rest[i + j] ^= mul(g, f); });
  }
  return rest.slice(data.length);
}

function bytes(text) {
  const data = new TextEncoder().encode(text);
  let v = 1;
  while (v <= 10 && data.length + (v > 9 ? 3 : 2) > TOTAL[v] - EC[v] * BLOCKS[v]) v++;
  if (v > 10) throw new Error('Too long for a QR code.');
  const room = TOTAL[v] - EC[v] * BLOCKS[v];
  const bits = [];
  const put = (value, n) => { for (let i = n - 1; i >= 0; i--) bits.push(value >> i & 1); };
  put(4, 4); put(data.length, v > 9 ? 16 : 8);
  data.forEach(b => put(b, 8));
  put(0, Math.min(4, room * 8 - bits.length));
  while (bits.length % 8) bits.push(0);
  const all = [];
  for (let i = 0; i < bits.length; i += 8) all.push(parseInt(bits.slice(i, i + 8).join(''), 2));
  for (let pad = 0xec; all.length < room; pad ^= 0xec ^ 0x11) all.push(pad);
  // Split over the blocks (the last ones one byte longer), then woven together.
  const small = Math.floor(room / BLOCKS[v]), long = room % BLOCKS[v];
  const parts = [];
  for (let i = 0, at = 0; i < BLOCKS[v]; i++) {
    const n = small + (i >= BLOCKS[v] - long ? 1 : 0);
    parts.push(all.slice(at, at += n));
  }
  const fix = parts.map(p => correction(p, EC[v]));
  const out = [];
  for (let i = 0; i <= small; i++) parts.forEach(p => i < p.length && out.push(p[i]));
  for (let i = 0; i < EC[v]; i++) fix.forEach(p => out.push(p[i]));
  return { v, out };
}

const MASKS = [(y, x) => (y + x) % 2, y => y % 2, (y, x) => x % 3, (y, x) => (y + x) % 3, (y, x) => (Math.floor(y / 2) + Math.floor(x / 3)) % 2,
  (y, x) => y * x % 2 + y * x % 3, (y, x) => (y * x % 2 + y * x % 3) % 2, (y, x) => ((y + x) % 2 + y * x % 3) % 2];

/** The code as rows of true (dark) and false. `force` picks one of the eight masks instead of the best one. */
export function qr(text, force) {
  const { v, out } = bytes(text);
  const size = 17 + 4 * v;
  const grid = Array.from({ length: size }, () => Array(size).fill(null));
  const set = (y, x, on) => { if (y >= 0 && x >= 0 && y < size && x < size) grid[y][x] = !!on; };
  for (const [cy, cx] of [[3, 3], [3, size - 4], [size - 4, 3]])
    for (let y = -4; y <= 4; y++) for (let x = -4; x <= 4; x++) { const d = Math.max(Math.abs(y), Math.abs(x)); set(cy + y, cx + x, d !== 2 && d !== 4); }
  for (const cy of ALIGN[v]) for (const cx of ALIGN[v])
    if (grid[cy][cx] === null) for (let y = -2; y <= 2; y++) for (let x = -2; x <= 2; x++) set(cy + y, cx + x, Math.max(Math.abs(y), Math.abs(x)) !== 1);
  for (let i = 8; i < size - 8; i++) { if (grid[6][i] === null) set(6, i, i % 2 === 0); if (grid[i][6] === null) set(i, 6, i % 2 === 0); }
  if (v >= 7) {
    let r = v;
    for (let i = 0; i < 12; i++) r = r << 1 ^ (r >> 11) * 0x1f25;
    const info = v << 12 | r;
    for (let i = 0; i < 18; i++) { const a = Math.floor(i / 3), b = size - 11 + i % 3; set(a, b, info >> i & 1); set(b, a, info >> i & 1); }
  }
  const format = (g, mask) => {
    let r = mask; // medium correction is 00
    for (let i = 0; i < 10; i++) r = r << 1 ^ (r >> 9) * 0x537;
    const f = (mask << 10 | r) ^ 0x5412, bit = i => !!(f >> i & 1);
    for (let i = 0; i <= 5; i++) g[i][8] = bit(i);
    g[7][8] = bit(6); g[8][8] = bit(7); g[8][7] = bit(8);
    for (let i = 9; i < 15; i++) g[8][14 - i] = bit(i);
    for (let i = 0; i < 8; i++) g[8][size - 1 - i] = bit(i);
    for (let i = 8; i < 15; i++) g[size - 15 + i][8] = bit(i);
    g[size - 8][8] = true;
  };
  format(grid, 0); // keeps the place; written for real below
  const free = [];
  for (let right = size - 1; right > 0; right -= 2) {
    if (right === 6) right = 5;
    for (let i = 0; i < size; i++)
      for (const x of [right, right - 1]) {
        const y = (right + 1 & 2) === 0 ? size - 1 - i : i;
        if (grid[y][x] === null) free.push([y, x]);
      }
  }
  let best = null, least = Infinity;
  for (let m = 0; m < 8; m++) {
    if (force !== undefined && m !== force) continue;
    const g = grid.map(r => [...r]);
    free.forEach(([y, x], i) => { g[y][x] = !!((i >> 3) < out.length && out[i >> 3] >> (7 - (i & 7)) & 1) !== (MASKS[m](y, x) === 0); });
    format(g, m);
    const p = penalty(g);
    if (p < least) { least = p; best = g; }
  }
  return best;
}

// How hard a pattern is to scan: long runs, solid squares, look-alikes of the corner marks, too dark or too light.
function penalty(g) {
  const n = g.length;
  let p = 0, dark = 0;
  for (const rows of [g, g.map((_, x) => g.map(r => r[x]))])
    for (const row of rows) {
      const line = row.map(d => d ? '1' : '0').join('');
      for (const run of line.match(/0{5,}|1{5,}/g) || []) p += run.length - 2;
      for (let i = 0; i + 11 <= n; i++) if (/^(10111010000|00001011101)$/.test(line.substr(i, 11))) p += 40;
    }
  for (let y = 0; y < n; y++) for (let x = 0; x < n; x++) {
    if (g[y][x]) dark++;
    if (y && x && g[y][x] === g[y - 1][x] && g[y][x] === g[y][x - 1] && g[y][x] === g[y - 1][x - 1]) p += 3;
  }
  return p + Math.floor(Math.abs(dark / n / n * 100 - 50) / 5) * 10;
}

/** An SVG path for the dark squares, and the width of the code with its quiet edge. */
export function qrPath(text) {
  const g = qr(text);
  return { size: g.length + 8, d: g.flatMap((r, y) => r.flatMap((on, x) => on ? [`M${x + 4} ${y + 4}h1v1h-1z`] : [])).join('') };
}
