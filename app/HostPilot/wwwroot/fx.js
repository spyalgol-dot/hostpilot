// The panel's 3D effects. "full": cards and tiles tilt toward the pointer and windows rise in with depth.
// "lite": the same 3D look, standing still. Lite is the default when Windows asks for less motion.
// The window draws without the GPU (see MainWindow.LightArgs), so every effect here is a cheap transform on a
// small element, worked out at most once per frame, and nothing animates on its own.
import { useState, useEffect } from './vendor/preact-htm.js';

const KEY = 'hp-fx';
const reduce = matchMedia('(prefers-reduced-motion: reduce)');
const saved = () => { try { return localStorage.getItem(KEY); } catch { return null; } };
let mode = saved() || (reduce.matches ? 'lite' : 'full');

// What tilts: small things only, because a big card would be redrawn on every mouse move.
const TILT = '.stat, .gallery-card, .lag-tip, .conn-option, .hit, .pick, .save, .empty .btn, .srv-icon.big, .update-card';
const MAX_AREA = 420 * 260;
const MAX_DEG = 7;

let el = null, x = 0, y = 0, queued = false;
function draw() {
  queued = false;
  if (!el) return;
  const r = el.getBoundingClientRect();
  const px = (x - r.left) / r.width - 0.5, py = (y - r.top) / r.height - 0.5;
  el.style.transform = `perspective(700px) rotateX(${(-py * MAX_DEG).toFixed(2)}deg) rotateY(${(px * MAX_DEG).toFixed(2)}deg) translateZ(6px)`;
  el.style.setProperty('--mx', `${((px + 0.5) * 100).toFixed(1)}%`);
  el.style.setProperty('--my', `${((py + 0.5) * 100).toFixed(1)}%`);
}
function release() {
  if (!el) return;
  el.style.transform = '';
  el.classList.remove('tilting');
  el = null;
}
function move(e) {
  const t = e.target.closest?.(TILT);
  if (t !== el) {
    release();
    if (t && t.offsetWidth * t.offsetHeight <= MAX_AREA && !t.disabled) { el = t; el.classList.add('tilting'); }
  }
  if (!el) return;
  x = e.clientX; y = e.clientY;
  if (!queued) { queued = true; requestAnimationFrame(draw); }
}

function apply() {
  document.documentElement.dataset.fx = mode;
  removeEventListener('pointermove', move);
  document.removeEventListener('pointerleave', release);
  release();
  if (mode === 'full') {
    addEventListener('pointermove', move, { passive: true });
    document.addEventListener('pointerleave', release);
  }
}
apply();

export const getFx = () => mode;
export function setFx(m) {
  mode = m === 'lite' ? 'lite' : 'full';
  try { localStorage.setItem(KEY, mode); } catch { }
  apply();
  dispatchEvent(new Event('hp-fx'));
}

/** [mode, setFx] for components that show the switch. */
export function useFx() {
  const [m, setM] = useState(mode);
  useEffect(() => {
    const on = () => setM(mode);
    addEventListener('hp-fx', on);
    return () => removeEventListener('hp-fx', on);
  }, []);
  return [m, setFx];
}
