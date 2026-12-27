// Items: their real names and pictures. HostPilot draws the pictures itself from the game's, the mods' and the resource
// pack's files (Core/ItemArt.cs); an item nobody can draw gets a tile with its first letter and the mod's picture.
import { html, useState, useEffect, language } from './words.js';
import { api } from './api.js';

const kept = {}; // the last answer per server, so going back to a page shows its pictures at once

const shape = (server, r) => ({
  id: server.id, key: r.key, note: r.note, mods: r.mods,
  // kind is one of KINDS, stack how many go in one slot, uses how much use a tool takes (0: it doesn't wear out).
  list: r.items.map(([id, name, kind, stack, uses]) => ({ id, name, kind, stack, uses, find: `${name}\n${id}\n${r.mods[spaceOf(id)]?.name ?? ''}`.toLowerCase() })),
  names: new Map(r.items.map(([id, name]) => [id, name])),
  enchants: (r.enchants ?? []).map(([id, name, max]) => ({ id, name, max })),
});

/** The groups of the give window, in the order of ItemFacts.Kind. */
export const KINDS = ['Blocks', 'Tools', 'Combat', 'Food', 'Redstone', 'Potions and magic', 'Spawn eggs', 'Other'];

/**
 * A server's items: {list: [{id, name, kind, stack, uses}], names, enchants: [{id, name, max}], mods: {namespace: {name, icon}}, note, key}.
 * Null until they're here.
 */
export function useItems(server) {
  const [items, setItems] = useState(kept[server.id] ?? null);
  const [err, setErr] = useState('');
  useEffect(() => {
    let alive = true;
    setItems(kept[server.id] ?? null); setErr('');
    api('GET', `/servers/${server.id}/items?lang=${language}`)
      .then(r => { kept[server.id] = shape(server, r); if (alive) setItems(kept[server.id]); })
      .catch(e => alive && setErr(e.message));
    return () => { alive = false; };
  }, [server.id, server.mcVersion, server.loader, server.linked]);
  return [items, err];
}

export const spaceOf = id => id.includes(':') ? id.slice(0, id.indexOf(':')) : 'minecraft';
const plain = id => id.slice(id.indexOf(':') + 1).replace(/[_/]/g, ' ');

/** An item's name as the game shows it. A stack with a name of its own keeps that. */
export function nameOf(items, item) {
  const own = item.custom || item.raw?.components?.['minecraft:item_name'];
  return own ? item.name : items?.names.get(item.id) ?? item.name ?? plain(item.id);
}

/** What one stack says about its look: another model, what a resource pack picks by, a dye. */
export function lookOf(item) {
  const c = item.raw?.components ?? {}, q = {};
  const model = c['minecraft:item_model'], own = c['minecraft:custom_model_data'], dye = c['minecraft:dyed_color'];
  if (typeof model === 'string') q.model = model;
  if (typeof own === 'number') q.n = own;
  else if (own) {
    if (typeof own.floats?.[0] === 'number') q.n = own.floats[0];
    if (typeof own.strings?.[0] === 'string') q.t = own.strings[0];
    if (own.flags?.[0] === true || own.flags?.[0] === 1) q.f = true;
  }
  const rgb = typeof dye === 'object' && dye ? dye.rgb : dye;
  if (typeof rgb === 'number') q.dye = rgb & 0xffffff;
  return { ...q, ...item.look }; // before 1.20.5 HostPilot reads these itself
}

export function pictureOf(items, item) {
  const q = new URLSearchParams({ v: items.key, lang: language, item: item.id, ...lookOf(item) });
  return `/api/servers/${items.id}/item-picture?${q}`;
}

export function ItemIcon({ items, item, size = 32 }) {
  const [bad, setBad] = useState(null);
  const [plainMod, setPlainMod] = useState(null);
  const src = items && pictureOf(items, item);
  if (src && bad !== src) return html`<img class="icon" src=${src} width=${size} height=${size} alt="" loading="lazy" decoding="async" draggable=${false} onError=${() => setBad(src)} />`;
  const space = spaceOf(item.id), mod = src && items.mods[space]?.icon && `/api/servers/${items.id}/mod-picture?${new URLSearchParams({ v: items.key, lang: language, mod: space })}`;
  return html`<span class="icon letter" style=${`width:${size}px;height:${size}px`} aria-hidden="true" translate="no">${plain(item.id)[0]?.toUpperCase()}
    ${mod && plainMod !== mod && html`<img class="of-mod" src=${mod} alt="" loading="lazy" decoding="async" onError=${() => setPlainMod(mod)} />`}</span>`;
}
