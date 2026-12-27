import { api } from './api.js';

/** The computer HostPilot runs on, which isn't always the one this panel is open on. */
export const pc = { windows: true, here: /^(127\.0\.0\.1|localhost|\[::1\])$/.test(location.hostname) };
export const loadPc = () => api('GET', '/system').then(s => { pc.windows = s.windows !== false; }).catch(() => {});

/** Copies text, also where the browser has no clipboard for pages: on a plain http address of another computer. */
export async function copyText(text) {
  // Turned down (the window isn't in front, or the browser says no): the older way below may still work.
  if (navigator.clipboard) try { return await navigator.clipboard.writeText(text); } catch { }
  const box = document.createElement('textarea');
  box.value = text;
  box.style.cssText = 'position:fixed;opacity:0';
  // Inside the open dialog, if there is one: it keeps the focus to itself.
  (document.querySelector('[role=dialog]') || document.body).append(box);
  box.select();
  const done = document.execCommand('copy');
  box.remove();
  if (!done) throw new Error("Couldn't copy it. Select it and press Ctrl+C.");
}

/** What a job made: its folder opens, or the file downloads when HostPilot runs on another computer. */
export function openResult(path) {
  if (pc.windows && pc.here) return api('POST', '/reveal', { path });
  const a = document.createElement('a');
  a.href = `/api/take?path=${encodeURIComponent(path)}`;
  a.download = '';
  document.body.append(a);
  a.click();
  a.remove();
}

/** A picture as Minecraft wants it: 64 by 64, a PNG, cropped square. */
export async function asIcon(file) {
  let img;
  try { img = await createImageBitmap(file); } catch { throw new Error("That isn't a picture HostPilot can use. Try a PNG or JPG."); }
  const side = Math.min(img.width, img.height), c = document.createElement('canvas');
  c.width = c.height = 64;
  const to = c.getContext('2d');
  to.imageSmoothingEnabled = side > 64; // a small pixel picture stays sharp
  to.imageSmoothingQuality = 'high';
  to.drawImage(img, (img.width - side) / 2, (img.height - side) / 2, side, side, 0, 0, 64, 64);
  img.close();
  return new Promise((ok, no) => c.toBlob(b => b ? ok(b) : no(new Error("Couldn't turn that picture into an icon.")), 'image/png'));
}
