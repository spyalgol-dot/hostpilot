// Pictures of the mock-ups, shown inside HostPilot's own window.
import { log, start, wait, window_ } from './lib.mjs';
let failed = 0;
try {
  await start();
  const w = await window_();
  for (let i = 0; i < 40 && await w.run('return typeof window.mock') !== 'function'; i++) await wait(500);
  const shots = [['friend', 'ember', 1280, 900], ['friend', 'linen', 500, 900], ['night', 'ember', 1280, 900], ['season', 'ember', 1280, 900], ['tour', 'ember', 1280, 900]];
  for (const [view, theme, width, height] of shots) {
    await w.size(width, height); await w.run(`document.documentElement.classList.add('bare'); window.mock(${JSON.stringify(view)}, ${JSON.stringify(theme)})`); await wait(700);
    const over = await w.run(`const m = (document.querySelector('.main .body') || document.querySelector('.fp')); return [m.scrollWidth - m.clientWidth, m.scrollHeight, document.querySelectorAll('*').length]`);
    log(view, theme, width, JSON.stringify(over)); await w.shot(`${view}-${theme}-${width}`);
  }
} catch (e) { failed = 1; console.log(e.stack); }
process.exit(failed);
