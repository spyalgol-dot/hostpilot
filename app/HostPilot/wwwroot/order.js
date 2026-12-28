// Plain list work with nothing of the window in it, so the tests can run it too.

/**
 * The servers by name, and by folder where names are the same. Those get `twin`: which one of them they are, so every
 * list can show the folder that tells them apart.
 */
export function inOrder(servers, compare) {
  const key = s => s.name.trim().toLowerCase(), seen = Object.create(null);
  for (const s of servers) seen[key(s)] = (seen[key(s)] || 0) + 1;
  const n = Object.create(null);
  return [...servers].sort((a, b) => compare(a.name, b.name) || compare(a.id, b.id))
    .map(s => seen[key(s)] > 1 ? { ...s, twin: n[key(s)] = (n[key(s)] || 0) + 1 } : s);
}

/**
 * Where to start drawing a long list so that its last `part` lines show, or up to twice as many: whole parts, so that one
 * more line doesn't take one away at the top each time. Reading back, it starts at `first` and stays there; when that
 * line has gone from the list itself, at the oldest one left.
 */
export function older(list, first, part) {
  return first ? Math.max(0, list.indexOf(first)) : Math.max(0, Math.floor(list.length / part) * part - part);
}

/** Whether a box is scrolled to its end, or close enough to keep following what's new in it. */
export const atEnd = box => box.scrollHeight - box.scrollTop - box.clientHeight < 40;
