import { html, useState, useEffect, useMemo, say, locale, dec } from './words.js';
import { api } from './api.js';
import { Backdrop, memo, ask } from './ui.js';
import { Icon } from './icons.js';

// ---------- item pictures ----------
// The backend maps each item to a flat texture {f} or a block's top/side {t, s}; blocks are drawn as a little cube.

const iconMaps = {};
const iconCache = new Map();
const imgCache = new Map();

function loadIcons(mc) {
  iconMaps[mc] ??= api('GET', `/icons/${mc}`).catch(() => ({}));
  return iconMaps[mc];
}

function img(mc, path) {
  const key = `${mc}/${path}`;
  if (!imgCache.has(key)) imgCache.set(key, new Promise(ok => {
    const i = new Image();
    i.onload = () => ok(i);
    i.onerror = () => ok(null);
    i.src = `/tex/${mc}/${path}`;
  }));
  return imgCache.get(key);
}

// Grass and leaves are stored grey and tinted by the game; give them a plain green.
const TINTED = /(^|\/)(grass_block_top|short_grass|tall_grass|fern|large_fern|vine|lily_pad|(oak|birch|spruce|jungle|acacia|dark_oak|mangrove)_leaves)$/;

function face(ctx, image, tint) {
  const w = image.width; // first frame of animated strips
  ctx.drawImage(image, 0, 0, w, w, 0, 0, 16, 16);
  if (tint) {
    ctx.globalCompositeOperation = 'multiply';
    ctx.fillStyle = '#79c05a';
    ctx.fillRect(0, 0, 16, 16);
    ctx.globalCompositeOperation = 'destination-in';
    ctx.drawImage(image, 0, 0, w, w, 0, 0, 16, 16);
    ctx.globalCompositeOperation = 'source-over';
  }
}

async function render(mc, id) {
  const map = await loadIcons(mc);
  const e = map[id.replace('minecraft:', '')];
  if (!e) return null;
  const c = document.createElement('canvas');
  c.width = c.height = 32;
  const ctx = c.getContext('2d');
  ctx.imageSmoothingEnabled = false;
  if (e.f) {
    const i = await img(mc, e.f);
    if (!i) return null;
    ctx.setTransform(2, 0, 0, 2, 0, 0);
    face(ctx, i, TINTED.test(e.f));
  } else {
    const [top, side] = await Promise.all([img(mc, e.t), img(mc, e.s)]);
    if (!top || !side) return null;
    // Isometric cube: top rhombus, then the two side faces, darker.
    const quads = [[top, 14, -7.5, 14, 7.5, 2, 8.5, 0], [side, 14, 7.5, 0, 15, 2, 8.5, 0.18], [side, 14, -7.5, 0, 15, 16, 16, 0.35]];
    for (const [image, ax, ay, bx, by, ox, oy, dark] of quads) {
      ctx.setTransform(ax / 16, ay / 16, bx / 16, by / 16, ox, oy);
      face(ctx, image, image === top && TINTED.test(e.t));
      if (dark) { ctx.fillStyle = `rgba(0,0,0,${dark})`; ctx.fillRect(0, 0, 16, 16); }
    }
  }
  return c.toDataURL();
}

function useIcon(mc, id) {
  const key = `${mc}|${id}`;
  const [src, setSrc] = useState(iconCache.get(key) ?? null);
  useEffect(() => {
    if (!id || !mc) return;
    if (!iconCache.has(key)) iconCache.set(key, render(mc, id));
    let alive = true;
    Promise.resolve(iconCache.get(key)).then(v => alive && setSrc(v));
    return () => { alive = false; };
  }, [key]);
  return typeof src === 'string' ? src : null;
}

function ItemIcon({ mc, id, size = 32 }) {
  const src = useIcon(mc, id);
  return src
    ? html`<img class="icon" src=${src} width=${size} height=${size} alt="" />`
    : html`<span class="icon letter" style=${`width:${size}px;height:${size}px`}>${id.replace('minecraft:', '')[0]?.toUpperCase()}</span>`;
}

// ---------- inventory grids ----------

const ARMOR = [[39, 'head'], [38, 'chest'], [37, 'legs'], [36, 'feet']];
const range = (a, b) => Array.from({ length: b - a }, (_, i) => a + i);

function Slot({ mc, where, slot, item, selected, onSelect, onMove, onHover, readOnly, hint }) {
  const drag = e => {
    e.dataTransfer.setData('text/plain', JSON.stringify({ where, slot }));
    e.dataTransfer.effectAllowed = 'move';
  };
  const drop = e => {
    e.preventDefault();
    try { const from = JSON.parse(e.dataTransfer.getData('text/plain')); if (from.where !== where || from.slot !== slot) onMove(from, { where, slot }); } catch { }
  };
  const dmg = item?.maxDamage ? 1 - item.damage / item.maxDamage : null;
  return html`<div class=${`slot ${selected ? 'sel' : ''} ${item?.enchants ? 'ench' : ''}`} title=${item ? '' : hint || ''}
      draggable=${!!item && !readOnly} onDragStart=${drag} onDragOver=${e => !readOnly && e.preventDefault()} onDrop=${drop}
      onClick=${() => onSelect?.({ where, slot, item })}
      onMouseEnter=${e => item && onHover?.({ item, x: e.clientX, y: e.clientY })} onMouseLeave=${() => onHover?.(null)}>
    ${item && html`<${ItemIcon} mc=${mc} id=${item.id} />`}
    ${item?.count > 1 && html`<span class="count">${item.count}</span>`}
    ${dmg !== null && dmg < 1 && html`<span class="dur"><i style=${`width:${Math.max(4, dmg * 100)}%;background:hsl(${dmg * 120},80%,45%)`}></i></span>`}
  </div>`;
}

function Inventory({ mc, inv, ender, sel, setSel, move, readOnly }) {
  const [tip, setTip] = useState(null);
  const S = (where, slot, hint) => html`<${Slot} mc=${mc} where=${where} slot=${slot} item=${(where === 'ender' ? ender : inv)?.[slot]} hint=${hint}
    selected=${sel?.where === where && sel?.slot === slot} onSelect=${setSel} onMove=${move} onHover=${setTip} readOnly=${readOnly} />`;
  return html`<div class="invwrap">
    <div class="inv">
      <div class="gear">${ARMOR.map(([s, h]) => S('inv', s, h))}${S('inv', 40, 'offhand')}</div>
      <div class="inv-main">
        <div class="grid9">${range(9, 36).map(i => S('inv', i))}</div>
        <div class="grid9 hotbar">${range(0, 9).map(i => S('inv', i))}</div>
      </div>
    </div>
    <div class="sub" style="margin:14px 0 6px">Ender chest</div>
    <div class="grid9">${range(0, 27).map(i => S('ender', i))}</div>
    ${tip && html`<div class="tip" style=${`left:${tip.x + 14}px;top:${tip.y + 14}px`}>
      <div class=${tip.item.custom ? 'tip-name custom' : tip.item.enchants ? 'tip-name ench' : 'tip-name'}>${tip.item.name}</div>
      ${tip.item.enchants?.map(e => html`<div class="tip-ench">${e}</div>`)}
      ${tip.item.holds && html`<div class="tip-dim">Holds ${tip.item.holds} stacks</div>`}
      ${tip.item.maxDamage && html`<div class="tip-dim">Durability ${tip.item.maxDamage - tip.item.damage} / ${tip.item.maxDamage}</div>`}
      <div class="tip-id">${tip.item.id}${tip.item.count > 1 ? ` ×${tip.item.count}` : ''}</div>
    </div>`}
  </div>`;
}

// ---------- give picker ----------

function GivePicker({ server, mc, onGive, onClose }) {
  const [ids, setIds] = useState(null);
  const [q, setQ] = useState('');
  const [count, setCount] = useState(1);
  const [err, setErr] = useState('');
  useEffect(() => { api('GET', `/servers/${server.id}/items`).then(setIds).catch(e => setErr(e.message)); }, []);
  const shown = (ids || []).filter(id => id.includes(q.trim().toLowerCase().replace(/ /g, '_'))).slice(0, 120);
  return html`<${Backdrop} onClose=${onClose}>
    <div class="modal wide" role="dialog" aria-label="Give an item"><h2>Give an item</h2>
      <div class="row" style="margin-bottom:10px">
        <input type="text" placeholder="Search, e.g. diamond sword" value=${q} onInput=${e => setQ(e.target.value)} autofocus style="flex:1" />
        <input type="number" min="1" max="99" value=${count} onInput=${e => setCount(Math.max(1, Math.min(99, +e.target.value || 1)))} style="width:80px" aria-label="Count" />
      </div>
      ${err && html`<div class="err" key="err">${err}</div>`}
      <div class="picker">${shown.map(id => html`<button class="pick" title=${id} onClick=${() => onGive(id, count)}>
        <${ItemIcon} mc=${mc} id=${id} /><span>${id.replace('minecraft:', '').replace(/_/g, ' ')}</span></button>`)}</div>
      ${ids && shown.length === 0 && html`<p class="sub">Nothing matches.</p>`}
      <div class="foot"><button class="btn ghost" onClick=${onClose}>Close</button></div>
    </div><//>`;
}

// ---------- player detail ----------

const DIMS = { 'minecraft:overworld': 'Overworld', 'minecraft:the_nether': 'Nether', 'minecraft:the_end': 'End' };
const hours = t => `${Math.floor(t / 72000)}h ${Math.floor(t / 1200) % 60}m`;

function PlayerDetail({ server, player, live, dispatch, refreshList }) {
  const mc = server.mcVersion;
  const [detail, setDetail] = useState(null);
  const [sel, setSel] = useState(null);
  const [msg, setMsg] = useState('');
  const [err, setErr] = useState('');
  const [give, setGive] = useState(false);
  const [preview, setPreview] = useState(null);
  const uuid = player.uuid;
  const info = live.players?.find(p => p.uuid === uuid);
  const online = !!info;

  const load = async () => {
    setErr('');
    try {
      const d = await api('GET', `/servers/${server.id}/players/${uuid}`);
      setDetail(d);
      if (d.online) dispatch({ t: 'invset', id: server.id, uuid, inv: d.inv, ender: d.ender });
    } catch (e) { setErr(e.message); }
  };
  useEffect(() => { setSel(null); setDetail(null); load(); }, [uuid, online, server.linked]);

  const liveInv = online ? live.invs?.[uuid] : null;
  const inv = liveInv?.inv ?? detail?.inv;
  const ender = liveInv?.ender ?? detail?.ender;
  const stats = live.stats?.[uuid] ?? detail?.stats;

  const run = async (body, done) => {
    setErr(''); setMsg('');
    try {
      const r = await api('POST', `/servers/${server.id}/players/${uuid}/do`, body);
      if (!online) await load(); // offline edits: re-read the save file
      setMsg(done || (r?.output ?? 'Done.'));
      return true;
    } catch (e) { setErr(e.message); return false; }
  };
  const move = (from, to) => run({ op: 'move', fromWhere: from.where, from: from.slot, toWhere: to.where, to: to.slot }, 'Moved.');
  const setSlot = (where, slot, item) => run({ op: 'setSlot', where, slot, item }, item ? 'Updated.' : 'Removed.');
  const giveItem = async (id, count) => {
    setGive(false);
    if (online) return run({ op: 'give', item: { id, count } }, `Gave ${count} ${id.replace('minecraft:', '')}.`);
    const free = range(0, 36).find(i => !inv?.[i]);
    if (free === undefined) return setErr('Their inventory is full.');
    return setSlot('inv', free, { id, count });
  };
  const owners = server.owners || [];
  const isOwner = owners.some(o => o.toLowerCase() === player.name.toLowerCase());
  const toggleOwner = async () => {
    try {
      await api('PUT', `/servers/${server.id}/owners`, isOwner ? owners.filter(o => o.toLowerCase() !== player.name.toLowerCase()) : [...owners, player.name]);
      setMsg(isOwner ? `${player.name} is no longer an owner.` : `${player.name} can now use /invsee, /endersee, /whereis and /pstats.`);
    } catch (e) { setErr(e.message); }
  };
  const list = async op => { if (await run({ op })) refreshList(); };
  const restore = async s => {
    if (!await ask({ title: `Give ${player.name} these items back?`, body: `Their inventory and ender chest become the copy from ${new Date(s.time).toLocaleString(locale)}. What they have now is saved first.`, yes: 'Give them back' })) return;
    try { await api('POST', `/servers/${server.id}/players/${uuid}/restore`, { file: s.file }); setMsg('Restored.'); load(); }
    catch (e) { setErr(e.message); }
  };

  const selItem = sel && (sel.where === 'ender' ? ender : inv)?.[sel.slot];
  // Someone away has their items in their save file: changed there while the server is off (`looking` says when not).
  const canEdit = online ? server.linked : !!inv && !detail?.looking;

  return html`<div class="pdetail">
    <div class="head-row">
      <span class="avatar big">${player.name[0]?.toUpperCase()}</span>
      <div><h2 style="margin:0" translate="no">${player.name}</h2>
        <div class="sub">${online ? html`<span style="color:var(--accent)">● Online</span> · ${info.gamemode}${info.ping != null ? ` · ${info.ping} ms` : ''}` : 'Offline'}
          ${player.op ? ' · op' : ''}${isOwner ? ' · owner' : ''}${player.banned ? ' · banned' : ''}</div></div>
    </div>
    ${online && html`<div class="chips">
      <div class="chip"><span>Health</span><b>${info.health}/${info.maxHealth}</b></div>
      <div class="chip"><span>Food</span><b>${info.food}/20</b></div>
      <div class="chip"><span>Level</span><b>${info.xpLevel}</b></div>
      <div class="chip"><span>${DIMS[info.dim] || info.dim}</span><b>${Math.floor(info.x)}, ${Math.floor(info.y)}, ${Math.floor(info.z)}</b></div>
      ${info.effects?.length > 0 && html`<div class="chip"><span>Effects</span>${info.effects.join(', ')}</div>`}
    </div>`}
    ${online && html`<div class="row" style="margin-top:12px">
      <button class="btn" onClick=${() => run({ op: 'heal' }, 'Healed.')}>Heal</button>
      <button class="btn" onClick=${() => run({ op: 'feed' }, 'Fed.')}>Feed</button>
      <button class="btn" onClick=${() => run({ op: 'clearEffects' }, 'Effects cleared.')}>Clear effects</button>
      <select class="btn" value=${info.gamemode} onChange=${e => run({ op: 'gamemode', mode: e.target.value }, 'Game mode changed.')} aria-label="Game mode">
        ${['survival', 'creative', 'adventure', 'spectator'].map(m => html`<option value=${m}>${m}</option>`)}</select>
      <select class="btn" value="" onChange=${e => { const t = e.target.value; e.target.value = ''; if (t) run({ op: 'tpTo', target: t }, 'Teleported.'); }} aria-label="Teleport to player">
        <option value="">Teleport to…</option>
        ${live.players?.filter(p => p.uuid !== uuid).map(p => html`<option value=${p.uuid} translate="no">${p.name}</option>`)}</select>
      <button class="btn" onClick=${() => { const xp = prompt(say('Set XP level to:'), info.xpLevel); if (xp?.trim() && +xp >= 0) run({ op: 'xp', level: Math.floor(+xp) }, 'XP set.'); }}>Set level</button>
      <button class="btn danger" onClick=${() => { const r = prompt(say(`Kick ${player.name}? Reason:`), 'Kicked by the server owner.'); if (r !== null) run({ op: 'kick', reason: r }, 'Kicked.'); }}>Kick</button>
    </div>`}
    <div class="row" style="margin-top:8px">
      ${!server.fromConsole && html`<button class="btn" onClick=${toggleOwner}>${isOwner ? 'Remove owner' : 'Make owner'}</button>`}
      ${server.state === 'running' && html`
        <button class="btn" onClick=${() => list(player.op ? 'deop' : 'op')}>${player.op ? 'Remove op' : 'Make op'}</button>
        <button class="btn" onClick=${() => list(player.whitelisted ? 'unwhitelist' : 'whitelist')}>${player.whitelisted ? 'Remove from whitelist' : 'Whitelist'}</button>
        <button class="btn danger" onClick=${() => list(player.banned ? 'pardon' : 'ban')}>${player.banned ? 'Unban' : 'Ban'}</button>`}
    </div>
    ${(err || msg) && html`<div class=${err ? 'err' : 'ok'} style="margin-top:10px">${err || msg}</div>`}
    <${Network} server=${server} player=${player} online=${online} run=${run} />

    <div class="card" style="margin-top:16px">
      <div class="row" style="margin-bottom:12px"><h3 style="margin:0">Inventory</h3>${!online && inv && html`<span class="badge">from their save file</span>`}
        <span class="spacer"></span>
        ${canEdit && inv && html`<button class="btn" onClick=${() => setGive(true)}>+ Give item</button>`}</div>
      ${detail?.note && !inv && html`<p class="sub">${detail.note}</p>`}
      ${!online && inv && detail?.looking && html`<p class="sub" style="margin-top:-4px">${detail.looking}</p>`}
      ${!detail && !err && html`<p class="sub">Loading…</p>`}
      ${inv && html`<${Inventory} mc=${mc} inv=${inv} ender=${ender} sel=${sel} setSel=${setSel} move=${move} readOnly=${!canEdit} />`}
      ${inv && canEdit && html`<p class="sub" style="margin:10px 0 0">Drag items between slots (including into the ender chest). Click one to change or remove it.</p>`}
      ${selItem && canEdit && html`<div class="row selbar">
        <b>${selItem.name}</b>${selItem.count > 1 ? ` ×${selItem.count}` : ''}<span class="spacer"></span>
        <button class="btn" onClick=${() => { const n = prompt(say('How many?'), selItem.count); if (n && +n >= 1 && +n <= 99) setSlot(sel.where, sel.slot, { ...selItem.raw, count: Math.floor(+n) }); }}>Change count</button>
        <button class="btn danger" onClick=${() => { setSlot(sel.where, sel.slot, null); setSel(null); }}>Remove</button>
      </div>`}
    </div>

    ${stats && html`<div class="card"><h3>Stats</h3><div class="chips" style="margin:0">
      <div class="chip"><span>Played</span><b>${hours(stats.playTime)}</b></div>
      <div class="chip"><span>Deaths</span><b>${stats.deaths}</b></div>
      <div class="chip"><span>Mobs killed</span><b>${stats.mobKills}</b></div>
      <div class="chip"><span>Players killed</span><b>${stats.playerKills}</b></div>
      <div class="chip"><span>Travelled</span><b>${dec(stats.distanceCm / 100000, 1)} km</b></div>
      <div class="chip"><span>Blocks mined</span><b>${stats.blocksMined}</b></div>
      <div class="chip"><span>Jumps</span><b>${stats.jumps}</b></div>
    </div></div>`}

    <div class="card"><h3>Saved copies</h3>
      <p class="sub" style="margin-top:-6px">HostPilot keeps a copy of their items when they die (before anything drops), when they leave, and every 10 minutes if something changed.</p>
      ${detail?.snapshots?.length === 0 && html`<p class="sub">None yet.</p>`}
      ${detail?.snapshots?.slice(0, 15).map(s => html`<div class="list-item">
        <div class="grow"><b>${{ death: '💀 Died', leave: 'Left', auto: 'Auto', 'before-restore': 'Before a restore' }[s.reason] || s.reason}</b>
          <div class="sub">${new Date(s.time).toLocaleString(locale)} · ${s.items} stacks${s.note ? ` · ${s.note}` : ''}</div></div>
        <button class="btn" onClick=${() => api('GET', `/servers/${server.id}/players/${uuid}/snapshots/${s.file}`).then(data => setPreview({ s, data })).catch(e => setErr(e.message))}>View</button>
        ${canEdit && html`<button class="btn" onClick=${() => restore(s)}>Restore</button>`}
      </div>`)}
    </div>

    ${give && html`<${GivePicker} server=${server} mc=${mc} onGive=${giveItem} onClose=${() => setGive(false)} />`}
    ${preview && html`<${Backdrop} onClose=${() => setPreview(null)}>
      <div class="modal wide" role="dialog"><h2>${new Date(preview.s.time).toLocaleString(locale)}</h2>
        <${Inventory} mc=${mc} inv=${preview.data.inv} ender=${preview.data.ender} readOnly=${true} />
        <div class="foot"><button class="btn ghost" onClick=${() => setPreview(null)}>Close</button>
          ${canEdit && html`<button class="btn primary" onClick=${() => { restore(preview.s); setPreview(null); }}>Restore this</button>`}</div>
      </div><//>`}
  </div>`;
}

// ---------- connection ----------

function Network({ server, player, online, run }) {
  const [net, setNet] = useState(null);
  const check = () => { setNet('…'); api('GET', `/servers/${server.id}/players/${player.uuid}/net`).then(setNet).catch(e => setNet({ error: e.message })); };
  useEffect(() => { setNet(null); if (online) check(); }, [player.uuid, online]);
  if (!online && !player.lockedTo) return null;
  return html`<div class="card" style="margin-top:16px"><h3>Connection</h3>
    ${online && net === '…' && html`<p class="sub">Pinging over Tailscale…</p>`}
    ${online && net?.error && html`<p class="sub">${net.error}</p>`}
    ${online && net?.local && html`<p class="sub">Playing on this PC.</p>`}
    ${online && net && !net.local && net !== '…' && !net.error && (net.viaTailscale
      ? html`<p style="margin:0">Tailscale account: <b>${net.user}</b> · ${net.direct
          ? html`<span class="ok">direct</span> · ${net.ms} ms`
          : html`<span style="color:var(--warn)">relayed (${net.via})</span>${net.ms ? ` · ${net.ms} ms` : ''}`}
          <button class="btn ghost small" onClick=${check}>Ping again</button></p>
        ${!net.direct && html`<p class="sub">Relayed traffic goes through a Tailscale server, which adds ping. It usually turns direct by itself after a minute of playing. If it never does, their router or yours is blocking UDP: allow UDP port 41641, or turn on UPnP on the router.</p>`}`
      : html`<p class="sub">Not connected through Tailscale (LAN or direct internet).</p>`)}
    ${player.lockedTo && html`<p class="sub" style="margin:${online ? '8px' : '0'} 0 0">Name locked to ${player.lockedTo}'s Tailscale account.
      <button class="btn ghost small" onClick=${() => run({ op: 'unlock' })}>Unlock</button></p>`}
  </div>`;
}

// ---------- tab ----------

const PLIST_PAGE = 200; // rows drawn at first; "Show more" adds this many again
const PLIST_FIND_FROM = 25; // a list this long gets a filter box

/**
 * The list of everyone who has joined. It draws again only when the list, who's online or the pick changes, not on
 * every inventory, stats or health update for the open player (those arrive many times a second while someone plays).
 */
const PlayerList = memo(function PlayerList({ list, online, selected, onPick }) {
  const [find, setFind] = useState('');
  const [limit, setLimit] = useState(PLIST_PAGE);
  const matches = useMemo(() => {
    const f = find.trim().toLowerCase();
    if (!list) return null;
    const m = f ? list.filter(p => p.name.toLowerCase().includes(f)) : list;
    // Online players first, so a long list never hides who's playing right now.
    return online.size ? [...m].sort((a, b) => (online.has(b.uuid) ? 1 : 0) - (online.has(a.uuid) ? 1 : 0)) : m;
  }, [list, online, find]);
  const shown = matches && matches.length > limit ? matches.slice(0, limit) : matches;
  return html`
    ${list?.length >= PLIST_FIND_FROM && html`<label class="console-find plist-find"><${Icon} name="search" size=${14} />
      <input type="text" placeholder=${`Find among ${list.length}…`} value=${find} onInput=${e => { setFind(e.target.value); setLimit(PLIST_PAGE); }} aria-label="Find a player" /></label>`}
    ${list?.length > 0 && matches.length === 0 && html`<p class="sub">Nobody matches "${find.trim()}".</p>`}
    ${shown?.map(p => {
      const info = online.get(p.uuid);
      return html`<button key=${p.uuid} class=${`prow ${p.uuid === selected ? 'active' : ''}`} onClick=${() => onPick(p.uuid)}>
        <span class="avatar">${p.name[0]?.toUpperCase()}</span>
        <span class="grow"><div translate="no">${p.name}${p.owner ? ' ★' : ''}</div>
          <div class="meta">${info ? html`<span style="color:var(--accent)">online</span>${info.ping != null ? ` · ${info.ping} ms` : ''}${p.relayed ? html` · <span style="color:var(--warn)">relayed</span>` : ''}` : 'offline'}</div></span>
      </button>`;
    })}
    ${matches && matches.length > shown.length && html`<button class="btn ghost small" onClick=${() => setLimit(l => l + PLIST_PAGE)}>
      Show ${Math.min(PLIST_PAGE, matches.length - shown.length)} more of ${matches.length}</button>`}`;
});

export function Players({ server, live, dispatch }) {
  const [list, setList] = useState(null);
  const [selected, setSelected] = useState(null);
  const [err, setErr] = useState('');
  const refresh = () => api('GET', `/servers/${server.id}/players`).then(setList).catch(e => setErr(e.message));
  const onlineKey = (live.players || []).map(p => p.uuid).join();
  useEffect(() => { refresh(); }, [server.id, onlineKey, server.state, (server.owners || []).join()]);
  useEffect(() => { loadIcons(server.mcVersion); }, [server.mcVersion]);
  // Looked up by uuid for each row, instead of searching the online list once per row.
  const online = useMemo(() => new Map((live.players || []).map(p => [p.uuid, p])), [live.players]);

  const player = list?.find(p => p.uuid === selected);
  return html`<div class="players">
    <div class="plist">
      ${!server.linkSupported && html`<p class="sub">Minecraft versions before 1.13 can't tell HostPilot what players carry. You can still op, ban and whitelist here.</p>`}
      ${server.linkSupported && !server.linked && server.state === 'running' && html`<p class="sub">Connecting to the server…</p>`}
      ${err && html`<div class="err" key="err">${err}</div>`}
      ${list?.length === 0 && html`<p class="sub">Nobody has joined yet.</p>`}
      <${PlayerList} list=${list} online=${online} selected=${selected} onPick=${setSelected} />
    </div>
    <div class="pmain">
      ${player
        ? html`<${PlayerDetail} key=${player.uuid} server=${server} player=${player} live=${live} dispatch=${dispatch} refreshList=${refresh} />`
        : html`<p class="sub">${list?.length ? 'Pick a player to see their inventory, ender chest, position and stats.' : ''}</p>`}
    </div>
  </div>`;
}
