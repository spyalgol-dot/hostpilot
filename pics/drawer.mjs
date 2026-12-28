// The Assistant's drawer with a long chat in an 800 pixel tall window: its height, and where the chat stays when an answer comes in.
import fs from 'node:fs';
import path from 'node:path';
import { log, OUT, seed, start, stop, wait, window_ } from './lib.mjs';
seed('smp', { name: 'SMP', loader: 'paper', mcVersion: '1.21.8', ramMb: 4096 }, { 'server.properties': 'server-port=25570\n' });
let failed = 0;
try {
  await start();
  const w = await window_(), found = {};
  await w.size(1200, 800); await wait(2500);
  await w.run(`location.hash = '#smp/overview'`); await wait(1500);
  await w.run(`const real = window.fetch; window.fetch = async (u, o) => { if (o?.method !== 'POST' || !String(u).endsWith('/assistant')) return real(u, o);
    await new Promise(r => setTimeout(r, 700)); return new Response(JSON.stringify({ reply: 'Open the Settings page and look for Port. '.repeat(9) }), { headers: { 'Content-Type': 'application/json' } }); };
    document.querySelector('.rail-tool[aria-label=Assistant]').click();`); await wait(1200);
  const ask = `const t = document.querySelector('.drawer textarea'); Object.getOwnPropertyDescriptor(HTMLTextAreaElement.prototype, 'value').set.call(t, 'How do I change the port?'); t.dispatchEvent(new Event('input', { bubbles: true }));
    await new Promise(r => setTimeout(r, 150)); document.querySelector('.drawer [aria-label=Send]').click();`;
  const read = `const l = document.querySelector('.drawer-log'), d = document.querySelector('.drawer').getBoundingClientRect(), s = document.querySelector('.drawer [aria-label=Send]').getBoundingClientRect();
    return { window: innerHeight, drawer: Math.round(d.height), sendButtonBottom: Math.round(s.bottom), chat: l.scrollHeight, seen: l.clientHeight, top: Math.round(l.scrollTop), atEnd: l.scrollHeight - l.scrollTop - l.clientHeight < 2 };`;
  found.empty = await w.run(read);
  for (let i = 0; i < 12; i++) { await w.run(ask); await wait(1200); }
  found.long = await w.run(read); await w.shot('drawer-long');
  await w.run(ask); await wait(250); await w.run(`document.querySelector('.drawer-log').scrollTop = 300;`); await wait(150); found.reading = await w.run(read);
  await wait(1500); found.answerCame = await w.run(read); await w.shot('drawer-reading');
  await w.run(ask); await wait(1500); found.askedAgain = await w.run(read);
  for (const [width, height] of [[1000, 700], [1920, 1080]]) { await w.size(width, height); await wait(500); found[width] = await w.run(read); }
  fs.writeFileSync(path.join(OUT, 'drawer.json'), JSON.stringify(found, null, 1)); log(JSON.stringify(found));
} catch (e) { failed = 1; log('FAILED', e.stack); }
await stop().catch(e => log(e.message));
process.exit(failed);
