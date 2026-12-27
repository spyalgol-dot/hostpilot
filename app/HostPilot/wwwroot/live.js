// What the pages share instead of each fetching its own: console lines, a server's settings, and looking again now and then.
import { useState, useEffect } from './words.js';
import { api } from './api.js';

/**
 * Looks again every so often while the window shows. Hidden (minimised, or another tab in front) nothing runs at all;
 * shown again, it catches up straight away if it's due. Gives back how to stop.
 */
export function every(ms, look) {
  let timer = 0, last = Date.now();
  const go = () => { last = Date.now(); look(); };
  const set = () => {
    clearInterval(timer);
    if (document.hidden) return;
    if (Date.now() - last >= ms) go();
    timer = setInterval(go, ms);
  };
  set();
  document.addEventListener('visibilitychange', set);
  return () => { clearInterval(timer); document.removeEventListener('visibilitychange', set); };
}

// ---------- the console ----------
// Kept outside the app's own state: a busy server writes many lines a second, and only a page that shows them has to draw.

const LOG_MAX = 2000;
const logs = new Map(); // server id -> { lines, base, watching }, while a page shows them

/** base counts lines dropped off the front, so the console knows which old lines are unchanged. */
export function addLines(id, lines) {
  const log = logs.get(id);
  if (!log?.lines) return; // nobody looks, or not loaded yet: the load brings these too
  const all = log.lines.concat(lines), extra = Math.max(0, all.length - LOG_MAX);
  log.lines = extra ? all.slice(extra) : all;
  log.base += extra;
  for (const draw of log.watching) draw({});
}

const load = id => api('GET', `/servers/${id}/log`).then(lines => {
  const log = logs.get(id);
  if (!log) return;
  Object.assign(log, { lines, base: 0 });
  for (const draw of log.watching) draw({});
}).catch(() => {});

/** After HostPilot was out of reach: what was written meanwhile isn't in these lists, and settings may be others. */
export function startOver() {
  for (const id of logs.keys()) load(id);
  configs.clear();
}

/** A server's console lines (undefined until they're here). Only the component that asks draws again when more come in. */
export function useLog(id) {
  const [, draw] = useState(null);
  useEffect(() => {
    const log = logs.get(id) || { lines: undefined, base: 0, watching: new Set() };
    log.watching.add(draw);
    if (!logs.has(id)) { logs.set(id, log); load(id); } else draw({});
    return () => { log.watching.delete(draw); if (!log.watching.size && logs.get(id) === log) logs.delete(id); };
  }, [id]);
  return logs.get(id) || { lines: undefined, base: 0 };
}

// ---------- a server's settings ----------

const configs = new Map(); // server id -> { at, asked }

/** What's set for a server. Fetched once and shared by every page, until the server says (configAt) that something changed. */
export function configOf(server) {
  const known = configs.get(server.id);
  if (known && server.configAt && known.at === server.configAt) return known.asked;
  const mine = { at: server.configAt, asked: api('GET', `/servers/${server.id}/config`) };
  configs.set(server.id, mine);
  mine.asked.catch(() => { if (configs.get(server.id) === mine) configs.delete(server.id); });
  return mine.asked;
}

/** Saves settings of a server. The next look at them is a fresh one. */
export const saveConfig = (server, patch) => api('PUT', `/servers/${server.id}/config`, patch).finally(() => configs.delete(server.id));

/** For a page: { config, err, save(patch), put(patch), which only shows what another call saved }. It follows changes made elsewhere, such as on a phone or by the assistant. */
export function useConfig(server) {
  const [now, set] = useState({ config: null, err: '' });
  useEffect(() => {
    let here = true;
    configOf(server).then(config => here && set({ config, err: '' })).catch(e => here && set(n => ({ ...n, err: e.message })));
    return () => { here = false; };
  }, [server.id, server.configAt]);
  const put = patch => set(n => ({ ...n, config: { ...n.config, ...patch } }));
  const save = async patch => { await saveConfig(server, patch); put(patch); };
  return { ...now, put, save };
}
