// The panel talks to HostPilot's backend through this; writes carry the header the backend requires.

export async function api(method, path, body) {
  const r = await reach('/api' + path, {
    method,
    headers: { 'X-HostPilot': '1', ...(body !== undefined ? { 'Content-Type': 'application/json' } : {}) },
    body: body !== undefined ? JSON.stringify(body) : undefined,
  });
  // Signed out on the PC that runs HostPilot, or the way in ran out: this page has nothing left to show.
  if (r.status === 401 && r.headers.get('X-HostPilot-Door')) location.replace('/owner.html');
  const text = await r.text();
  const data = parse(text);
  if (!r.ok) throw new Error(data?.error || data?.title || errorText(text) || `${r.status} ${r.statusText}`);
  if (data === undefined) throw new Error("HostPilot sent a reply the panel couldn't read. Try again, or restart HostPilot.");
  return data;
}

/** fetch, with its bare "Failed to fetch" in words that say what to do. */
export const reach = (url, how) => fetch(url, how).catch(() => {
  throw new Error("HostPilot isn't answering. If it's restarting or updating, give it a few seconds and try again.");
});

/** The reply as JSON: null for an empty reply, undefined for one that isn't JSON (an error page, say). */
export function parse(text) {
  if (!text) return null;
  try { return JSON.parse(text); } catch { return undefined; }
}

// A short plain-text error is worth showing; an HTML page is not.
const errorText = t => t && t.length < 300 && !/^\s*</.test(t) ? t.trim() : '';
