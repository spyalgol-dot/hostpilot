// Pictures of the mock-ups, shown inside HostPilot's own window.
import { log, start, wait, window_ } from './lib.mjs';
let failed = 0;
try {
  await start();
  const w = await window_();
  for (let i = 0; i < 40 && await w.run('return typeof window.mock') !== 'function'; i++) await wait(500);
  const shots = [['home', 'ember', 1000, 700], ['home', 'ember', 1200, 800], ['home', 'ember', 1920, 1080], ['list', 'ember', 1200, 800], ['overview', 'ember', 1000, 700], ['overview', 'ember', 1200, 800], ['overview', 'ember', 1920, 1080],
    ['give', 'ember', 1000, 700], ['give', 'ember', 1200, 800], ['states', 'ember', 1200, 800], ['home', 'sky', 1200, 800], ['overview', 'linen', 1200, 800], ['give', 'latte', 1200, 800], ['home', 'midnight', 1200, 800], ['home', 'ember', 390, 844]];
  for (const [view, theme, width, height] of shots) {
    await w.size(width, height); await w.run(`document.documentElement.classList.add('bare'); window.mock(${JSON.stringify(view)}, ${JSON.stringify(theme)})`); await wait(700);
    const over = await w.run(`const m = document.querySelector('.main'); return [m.scrollWidth - m.clientWidth, m.scrollHeight, document.querySelectorAll('*').length]`);
    log(view, theme, width, JSON.stringify(over)); await w.shot(`${view}-${theme}-${width}`);
  }
} catch (e) { failed = 1; console.log(e.stack); }
process.exit(failed);
