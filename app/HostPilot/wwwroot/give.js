// The give window: a picture grid of everything the server knows, a list of what's picked, and who gets it.
import { html, useState, useMemo, useRef, useLayoutEffect, locale } from './words.js';
import { api } from './api.js';
import { Backdrop, memo } from './ui.js';
import { Icon } from './icons.js';
import { ItemIcon, KINDS, spaceOf } from './items.js';
import { Loading } from './lib.js';

const SLOTS = 36, MOST = 60, AMOUNTS = [1, 16, 32, 64]; // as in Core/Gifts.cs
const EVERYONE = '*';
const isId = id => /^([a-z0-9_.-]+:)?[a-z0-9_./-]+$/.test(id);
const nice = id => { const n = id.slice(id.indexOf(':') + 1).replace(/[_/]/g, ' '); return n[0].toUpperCase() + n.slice(1); };

// ---------- what this browser remembers ----------
const RECENT = 'hp-give-recent', FAVOURITES = 'hp-give-favourites', MOST_RECENT = 60;
const read = key => { try { const l = JSON.parse(localStorage.getItem(key)); return Array.isArray(l) ? l.filter(x => typeof x === 'string') : []; } catch { return []; } };
const write = (key, list) => { try { localStorage.setItem(key, JSON.stringify(list)); } catch { } return list; };

// ---------- the grid ----------
const WIDTH = 104, HEIGHT = 98, GAP = 6, SPARE = 2; // one picture's box, and rows drawn above and below what shows

const Cell = memo(function Cell({ items, item, at, cols, picked, favourite, stop, onPick, onStar, onFocus }) {
  return html`<div class="give-cell" style=${`left:calc(${at % cols} * (100% + ${GAP}px) / ${cols});top:${Math.floor(at / cols) * (HEIGHT + GAP)}px;width:calc((100% - ${(cols - 1) * GAP}px) / ${cols});height:${HEIGHT}px`}>
    <button class="give-item" data-at=${at} tabindex=${stop ? 0 : -1} aria-pressed=${picked} title=${item.id} onClick=${() => onPick(item)} onFocus=${() => onFocus(at)}>
      <${ItemIcon} items=${items} item=${item} size=${40} /><span translate="no">${item.name}</span>
      ${picked && html`<i class="give-tick"><${Icon} name="check" size=${12} /></i>`}</button>
    <button class=${`give-star ${favourite ? 'on' : ''}`} tabindex="-1" aria-pressed=${favourite} aria-label=${favourite ? 'Remove from favourites' : 'Add to favourites'} title=${favourite ? 'Remove from favourites' : 'Add to favourites'}
      onClick=${() => onStar(item.id)}><${Icon} name="star" size=${14} /></button>
  </div>`;
});

/** Draws only the rows that show, however many items there are. The arrow keys walk through all of them. */
function Grid({ items, list, picked, favourites, onPick, onStar }) {
  const box = useRef(), focusNext = useRef(false);
  const [size, setSize] = useState({ w: 640, h: 400 });
  const [row, setRow] = useState(0);
  const [at, setAt] = useState(0);
  useLayoutEffect(() => {
    const el = box.current, look = () => el.clientWidth && setSize({ w: el.clientWidth, h: el.clientHeight });
    look();
    if (typeof ResizeObserver !== 'function') return;
    const o = new ResizeObserver(look);
    o.observe(el);
    return () => o.disconnect();
  }, []);
  useLayoutEffect(() => { box.current.scrollTop = 0; setRow(0); setAt(0); }, [list]);
  const step = HEIGHT + GAP, cols = Math.max(2, Math.floor((size.w + GAP) / (WIDTH + GAP)));
  const from = Math.max(0, row - SPARE) * cols, to = Math.min(list.length, (row + Math.ceil(size.h / step) + 1 + SPARE) * cols);
  const shown = [];
  for (let i = from; i < to; i++) shown.push(i);
  if (at < list.length && (at < from || at >= to)) shown.push(at); // it holds the keyboard's place
  useLayoutEffect(() => {
    if (!focusNext.current) return;
    focusNext.current = false;
    box.current.querySelector(`[data-at="${at}"]`)?.focus({ preventScroll: true });
  }, [at, row]);

  const keys = e => {
    if (e.ctrlKey || e.altKey || e.metaKey) return;
    if (e.key === 'f' && list[at]) { e.preventDefault(); return onStar(list[at].id); }
    const page = Math.max(1, Math.floor(size.h / step)) * cols, last = list.length - 1;
    const to = { ArrowLeft: at - 1, ArrowRight: at + 1, ArrowUp: at - cols, ArrowDown: at + cols, PageUp: at - page, PageDown: at + page, Home: 0, End: last }[e.key];
    if (to === undefined) return;
    e.preventDefault();
    const next = to < 0 ? (e.key === 'PageUp' ? 0 : at) : to > last ? (e.key === 'PageDown' ? last : at) : to;
    if (next === at) return;
    const el = box.current, top = Math.floor(next / cols) * step;
    if (top < el.scrollTop) el.scrollTop = top;
    else if (top + HEIGHT > el.scrollTop + size.h) el.scrollTop = top + HEIGHT - size.h;
    focusNext.current = true;
    setRow(Math.floor(el.scrollTop / step));
    setAt(next);
  };
  return html`<div class="give-grid" ref=${box} role="group" aria-label="Items" onScroll=${e => setRow(Math.floor(e.currentTarget.scrollTop / step))} onKeyDown=${keys}>
    <div style=${`position:relative;height:${Math.max(0, Math.ceil(list.length / cols) * step - GAP)}px`}>
      ${shown.map(i => html`<${Cell} key=${list[i].id} items=${items} item=${list[i]} at=${i} cols=${cols} picked=${picked.has(list[i].id)} favourite=${favourites.has(list[i].id)}
        stop=${i === at} onPick=${onPick} onStar=${onStar} onFocus=${setAt} />`)}
    </div>
  </div>`;
}

// ---------- one picked item ----------
function Picked({ items, item, from, set, remove }) {
  const most = SLOTS * item.stack, level = (id, n) => set({ enchants: { ...item.enchants, [id]: n } });
  const known = items?.enchants ?? [];
  // What can be added opens under the item, one part at a time; for what stacks there's less room, so all of it at once.
  const parts = [known.length > 0 && ['enchants', 'Enchantment', Object.keys(item.enchants).length > 0], ['name', 'Name', !!item.name2.trim()], item.uses > 0 && ['wear', 'Wear', item.left !== '']].filter(Boolean);
  const chip = (id, label, set2) => html`<button key=${id} class=${`opt ${set2 ? 'on' : ''}`} aria-expanded=${item.open === id} onClick=${() => set({ open: item.open === id ? '' : id })}>
    <${Icon} name=${set2 ? 'check' : 'plus'} size=${13} /> ${label}</button>`;
  const open = id => item.open === id || item.open === 'all';
  return html`<li class="give-pick">
    <div class="give-pick-head">
      <${ItemIcon} items=${items} item=${item} />
      <span class="grow" translate="no" title=${item.id}><b>${item.name}</b>${from && html`<small>${from}</small>`}</span>
      <button class="icon-btn" aria-label=${`Remove ${item.name}`} title="Remove" onClick=${remove}><${Icon} name="x" size=${14} /></button>
    </div>
    <div class="give-amount">
      ${item.stack > 1 && html`<span class="opts" role="group" aria-label="Amount">${AMOUNTS.filter(n => n <= item.stack).map(n => html`<button key=${n} class=${`opt ${+item.count === n ? 'on' : ''}`} aria-pressed=${+item.count === n} onClick=${() => set({ count: n })}>${n}</button>`)}</span>`}
      <input type="number" min="1" max=${most} value=${item.count} aria-label="Amount" onInput=${e => set({ count: e.target.value })} />
      ${item.stack > 1 ? chip('all', 'More', parts.some(p => p[2])) : parts.map(p => chip(...p))}
    </div>
    ${!(+item.count >= 1 && +item.count <= most && Number.isInteger(+item.count)) && html`<div class="err">Pick a whole number from 1 to ${most}.</div>`}
    ${item.stack < 64 && +item.count > item.stack && html`<div class="sub">${item.stack === 1 ? 'They don\'t stack, so each takes a slot.' : `They stack to ${item.stack}.`}</div>`}
    ${item.open && html`<div class="give-more">
      ${open('name') && html`<label class="field"><span>Name</span><input type="text" maxlength="100" placeholder=${item.name} value=${item.name2} onInput=${e => set({ name2: e.target.value })} /></label>`}
      ${item.uses > 0 && open('wear') && html`<label class="field"><span>Durability left, of ${item.uses}</span>
        <input type="number" min="1" max=${item.uses} placeholder=${item.uses} value=${item.left} onInput=${e => set({ left: e.target.value })} /></label>`}
      ${known.length > 0 && open('enchants') && html`<div class="field"><span>Enchantments</span>
        ${Object.entries(item.enchants).map(([id, n]) => { const e = known.find(x => x.id === id); return html`<div class="give-ench" key=${id}>
          <span class="grow" translate="no" title=${id}>${e?.name ?? nice(id)}</span>
          <input type="number" min="1" max="255" value=${n} aria-label=${`Level of ${e?.name ?? nice(id)}`} onInput=${x => level(id, x.target.value)} />
          <button class="icon-btn" aria-label=${`Remove ${e?.name ?? nice(id)}`} title="Remove" onClick=${() => { const { [id]: _, ...rest } = item.enchants; set({ enchants: rest }); }}><${Icon} name="x" size=${14} /></button></div>`; })}
        <select value="" aria-label="Add an enchantment" onChange=${e => { const x = known.find(k => k.id === e.target.value); e.target.value = ''; if (x) level(x.id, x.max); }}>
          <option value="">Add an enchantment…</option>
          ${known.filter(e => !(e.id in item.enchants)).map(e => html`<option key=${e.id} value=${e.id} translate="no">${e.name}</option>`)}</select></div>`}
    </div>`}
  </li>`;
}

const fine = i => Number.isInteger(+i.count) && +i.count >= 1 && +i.count <= SLOTS * i.stack
  && (i.left === '' || Number.isInteger(+i.left) && +i.left >= 1 && +i.left <= i.uses)
  && Object.values(i.enchants).every(n => Number.isInteger(+n) && +n >= 1 && +n <= 255);

/** What the server said, in sentences: what went over, and for whom what didn't. */
function tell(results, picks, people) {
  const name = id => picks.find(p => p.id === id)?.name ?? nice(id), who = id => people.find(p => p.uuid === id)?.name ?? id;
  const bad = [];
  for (const p of people) {
    const mine = results.filter(r => r.player === p.uuid), failed = mine.filter(r => r.error), full = mine.filter(r => r.full);
    // The same trouble for every item is said once.
    for (const error of new Set(failed.map(r => r.error))) bad.push(`${who(p.uuid)}: ${error}`);
    if (full.length) bad.push(`${who(p.uuid)}'s inventory is full. No room for ${full.map(r => `${r.wanted - r.given} × ${name(r.id)}`).join(', ')}.`);
  }
  const gave = results.filter(r => r.given > 0), kinds = new Set(gave.map(r => r.id)), to = new Set(gave.map(r => r.player));
  const good = !gave.length ? ''
    : to.size === 1 ? (kinds.size === 1 ? `Gave ${gave[0].given} × ${name(gave[0].id)} to ${who(gave[0].player)}.` : `Gave ${kinds.size} different items to ${who(gave[0].player)}.`)
      : kinds.size === 1 ? `Gave ${name(gave[0].id)} to ${to.size} players.` : `Gave ${kinds.size} different items to ${to.size} players.`;
  return { good, bad };
}

// ---------- the window ----------
export function GiveWindow({ server, items, err, player, others, online, onGiven, onClose }) {
  const [q, setQ] = useState('');
  const [show, setShow] = useState('all'); // all, recent, favourites
  const [kind, setKind] = useState('');
  const [mod, setMod] = useState('');
  const [recent, setRecent] = useState(() => read(RECENT));
  const [stars, setStars] = useState(() => read(FAVOURITES));
  const [picks, setPicks] = useState([]);
  const [to, setTo] = useState(player.uuid);
  const [busy, setBusy] = useState(false);
  const [said, setSaid] = useState(null); // {good, bad, again}

  const all = items?.list;
  const byId = useMemo(() => new Map((all ?? []).map(i => [i.id, i])), [all]);
  const mods = useMemo(() => {
    const spaces = [...new Set((all ?? []).map(i => spaceOf(i.id)))];
    return spaces.map(id => ({ id, name: id === 'minecraft' ? 'Minecraft' : items.mods[id]?.name ?? id })).sort((a, b) => (b.id === 'minecraft') - (a.id === 'minecraft') || a.name.localeCompare(b.name));
  }, [all]);
  const from = show === 'recent' ? recent : show === 'favourites' ? stars : null;
  const list = useMemo(() => {
    const words = q.toLowerCase().split(/\s+/).filter(Boolean), start = words.join(' '), under = words.join('_');
    let found = from ? from.map(id => byId.get(id)).filter(Boolean) : all ?? [];
    if (kind !== '') found = found.filter(i => i.kind === +kind);
    if (mod) found = found.filter(i => spaceOf(i.id) === mod);
    if (!words.length) return found;
    // A name that begins with the words comes first, then one that has them together, then the rest.
    const rank = i => { const name = i.name.toLowerCase(); return name === start ? 0 : name.startsWith(start) ? 1 : name.includes(start) || i.id.includes(under) ? 2 : 3; };
    return found.filter(i => i.id.includes(under) || words.every(w => i.find.includes(w))).map(i => [rank(i), i]).sort((a, b) => a[0] - b[0]).map(x => x[1]);
  }, [all, byId, from, q, kind, mod]);
  const picked = useMemo(() => new Set(picks.map(p => p.id)), [picks]), favourites = useMemo(() => new Set(stars), [stars]);

  // Stable, so that a click draws two boxes again and not all of them.
  const act = useRef({}), stable = useRef({ pick: i => act.current.pick(i), star: id => act.current.star(id) }).current;
  act.current.pick = i => {
    setSaid(null);
    setPicks(now => now.some(p => p.id === i.id) ? now.filter(p => p.id !== i.id)
      : now.length >= MOST ? now : [...now, { id: i.id, name: i.name, stack: i.stack, uses: i.uses, count: 1, enchants: {}, name2: '', left: '', open: '' }]);
  };
  act.current.star = id => setStars(now => write(FAVOURITES, now.includes(id) ? now.filter(x => x !== id) : [id, ...now]));

  const people = to === EVERYONE ? [...(online ? [player] : []), ...others] : [player, ...others].filter(p => p.uuid === to);
  const everyone = others.length + (online ? 1 : 0);
  const typed = q.trim().toLowerCase().replace(/ /g, '_'), ownId = typed && isId(typed) ? (typed.includes(':') ? typed : `minecraft:${typed}`) : '';
  const ready = picks.length > 0 && picks.every(fine) && people.length > 0 && !busy;

  const give = async (what = picks, whom = people) => {
    setBusy(true); setSaid(null);
    try {
      const results = await api('POST', `/servers/${server.id}/give`, {
        players: whom.map(p => p.uuid),
        items: what.map(i => ({
          id: i.id, count: +i.count, name: i.name2.trim() || undefined, damage: i.left === '' ? undefined : i.uses - i.left,
          enchants: Object.keys(i.enchants).length ? Object.fromEntries(Object.entries(i.enchants).map(([id, n]) => [id, +n])) : undefined,
        })),
      });
      const words = tell(results, what, whom);
      setSaid({ ...words, again: words.bad.length ? null : () => give(what, whom) });
      const went = new Set(results.filter(r => r.given > 0).map(r => r.id));
      setRecent(now => write(RECENT, [...what.filter(i => went.has(i.id) && byId.has(i.id)).map(i => i.id), ...now.filter(id => !went.has(id))].slice(0, MOST_RECENT)));
      // What didn't go over stays picked for one player. For several, nobody should get twice what they already have.
      const left = whom.length > 1 ? [] : what.map(i => { const r = results.find(x => x.id === i.id); return { ...i, count: r ? r.wanted - r.given : i.count }; }).filter(i => i.count > 0);
      setPicks(left);
      onGiven();
    } catch (e) { setSaid({ good: '', bad: [e.message] }); }
    setBusy(false);
  };

  return html`<${Backdrop} onClose=${onClose}>
    <div class="modal give" role="dialog" aria-modal="true" aria-label="Give items">
      <div class="give-title"><h2>Give items</h2><button class="icon-btn" aria-label="Close" title="Close" onClick=${onClose}><${Icon} name="x" /></button></div>
      <div class="give-body">
        <section class="give-left">
          <div class="give-find">
            <label class="console-find"><${Icon} name="search" size=${14} />
              <input type="text" placeholder="Search by name, id or mod" aria-label="Search items" value=${q} onInput=${e => setQ(e.target.value)} autofocus /></label>
            <select value=${kind} aria-label="Kind of item" onChange=${e => setKind(e.target.value)}><option value="">Every kind</option>
              ${KINDS.map((k, n) => html`<option key=${n} value=${n}>${k}</option>`)}</select>
            ${mods.length > 1 && html`<select value=${mod} aria-label="Mod" onChange=${e => setMod(e.target.value)}><option value="">Every mod</option>
              ${mods.map(m => html`<option key=${m.id} value=${m.id} translate="no">${m.name}</option>`)}</select>`}
          </div>
          <div class="give-tabs" role="group" aria-label="Which items">
            ${[['all', 'All', all?.length], ['recent', 'Recent', recent.length], ['favourites', 'Favourites', stars.length]].map(([id, label, n]) => html`<button key=${id} aria-pressed=${show === id} onClick=${() => setShow(id)}>${label}${n > 0 && html` <small>${n.toLocaleString(locale)}</small>`}</button>`)}</div>
          ${err && html`<div class="err">${err}</div>`}
          ${!items && !err && html`<${Loading} rows=${6} />`}
          ${list.length > 0 && html`<${Grid} items=${items} list=${list} picked=${picked} favourites=${favourites} onPick=${stable.pick} onStar=${stable.star} />`}
          ${(items || err) && list.length === 0 && html`<div class="empty-mini give-none">
            ${q.trim() || kind !== '' || mod ? html`<p>Nothing matches.</p>` : show === 'recent' ? html`<p>What you give shows up here.</p>` : show === 'favourites' ? html`<p>Press the star on an item to keep it here.</p>` : html`<p>No items to show.</p>`}
            ${ownId && !byId.has(ownId) && !picked.has(ownId) && html`<button class="btn" onClick=${() => stable.pick({ id: ownId, name: nice(ownId), stack: 64, uses: 0 })}>Use the id ${ownId} anyway</button>`}</div>`}
          <div class="give-count sub"><span role="status">${list.length > 0 && html`${list.length.toLocaleString(locale)} item${list.length === 1 ? '' : 's'}`}</span>${items?.note && html`<span>${items.note}</span>`}</div>
        </section>
        <section class="give-right" aria-label="Picked">
          <div class="give-list">
            ${picks.length === 0 && !said && html`<div class="empty-mini">Pick one or more items. They line up here.</div>`}
            ${said && html`<div class="give-said" role="status">
              ${said.good && html`<div class="ok"><${Icon} name="check" size=${15} /><span>${said.good}</span>${said.again && html`<button class="btn small" disabled=${busy} onClick=${said.again}>Again</button>`}</div>`}
              ${said.bad.map(b => html`<div class="err" key=${b}>${b}</div>`)}</div>`}
            ${picks.length > 0 && html`<ul>${picks.map(p => html`<${Picked} key=${p.id} items=${items} item=${p} from=${mods.length > 1 && mods.find(m => m.id === spaceOf(p.id))?.name}
              set=${c => setPicks(now => now.map(x => x.id === p.id ? { ...x, ...c } : x))} remove=${() => stable.pick(p)} />`)}</ul>`}
          </div>
          <div class="give-foot">
            <label class="field"><span>Who gets it</span><select value=${to} onChange=${e => { setTo(e.target.value); setSaid(null); }}>
              <option value=${player.uuid} translate="no">${player.name}</option>
              ${others.map(p => html`<option key=${p.uuid} value=${p.uuid} translate="no">${p.name}</option>`)}
              ${everyone > 1 && html`<option value=${EVERYONE}>Everyone online (${everyone})</option>`}</select></label>
            <div class="row">
              ${picks.length > 1 && html`<button class="btn ghost" onClick=${() => setPicks([])}>Clear</button>`}
              <button class="btn primary big grow" disabled=${!ready} onClick=${() => give()}>${busy ? 'Giving…' : picks.length > 1 ? `Give ${picks.length} items` : 'Give'}</button></div>
          </div>
        </section>
      </div>
    </div><//>`;
}
