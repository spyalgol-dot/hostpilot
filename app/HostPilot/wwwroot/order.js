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
