// The panel talks to HostPilot's backend through this; writes carry the header the backend requires.

export async function api(method, path, body) {
  const r = await fetch('/api' + path, {
    method,
    headers: { 'X-HostPilot': '1', ...(body !== undefined ? { 'Content-Type': 'application/json' } : {}) },
    body: body !== undefined ? JSON.stringify(body) : undefined,
  });
  const text = await r.text();
  const data = text ? JSON.parse(text) : null;
  if (!r.ok) throw new Error(data?.error || data?.title || `${r.status} ${r.statusText}`);
  return data;
}
