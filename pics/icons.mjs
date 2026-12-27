// Which addresses give a game's own icon? Writes what each one answers.
import { writeFile, mkdir } from 'node:fs/promises';
await mkdir('out', { recursive: true });
const log = [];
const say = (...a) => { const l = a.join(' '); console.log(l); log.push(l); };
const get = async (u) => { try { const r = await fetch(u, { headers: { 'User-Agent': 'HostPilot' }, signal: AbortSignal.timeout(20000) });
  const b = Buffer.from(await r.arrayBuffer()); return { s: r.status, t: r.headers.get('content-type'), b }; } catch (e) { return { s: 0, t: String(e), b: Buffer.alloc(0) }; } };
const GAMES = { valheim: [892970, 896660], palworld: [1623730, 2394010], satisfactory: [526870, 1690800], enshrouded: [1203620, 2278520], '7dtd': [251570, 294420], terraria: [105600, 105610], zomboid: [108600, 380870], rust: [252490, 258550], ark: [346110, 376030], cs2: [730, 740], garrysmod: [4000, 4020] };
const ids = Object.values(GAMES).flat();
const input = { ids: ids.map(appid => ({ appid })), context: { language: 'english', country_code: 'US' }, data_request: { include_assets: true } };
const items = await get('https://api.steampowered.com/IStoreBrowseService/GetItems/v1?input_json=' + encodeURIComponent(JSON.stringify(input)));
say('GetItems', items.s, items.t, items.b.length);
let list = [];
try { list = JSON.parse(items.b.toString()).response.store_items; } catch (e) { say(items.b.toString().slice(0, 300)); }
say('sample', JSON.stringify(list[0] ?? {}).slice(0, 900));
for (const [g, [app, server]] of Object.entries(GAMES)) {
  const it = list.find(x => x.appid === app), sv = list.find(x => x.appid === server);
  const h = it?.assets?.community_icon;
  say(g, app, it?.name, 'icon', h, '| server', server, sv?.success, sv?.name, sv?.assets?.community_icon);
  for (const [n, u] of [
    ['a', `https://shared.fastly.steamstatic.com/community_assets/images/apps/${app}/${h}.jpg`],
    ['b', `https://cdn.cloudflare.steamstatic.com/steamcommunity/public/images/apps/${app}/${h}.jpg`],
  ]) if (h) { const r = await get(u); say('  ', n, r.s, r.t, r.b.length); if (r.s === 200) await writeFile(`out/${g}-${n}.jpg`, r.b); }
  // what a no-sign-in app lister says of the big .ico
  const info = await get(`https://api.steamcmd.net/v1/info/${app}`);
  let c = {}; try { c = JSON.parse(info.b.toString()).data[app].common; } catch { }
  say('   info', info.s, 'clienticon', c.clienticon, 'icon', c.icon);
  if (c.clienticon) for (const [n, u] of [
    ['ico', `https://shared.fastly.steamstatic.com/community_assets/images/apps/${app}/${c.clienticon}.ico`],
    ['ico2', `https://cdn.cloudflare.steamstatic.com/steamcommunity/public/images/apps/${app}/${c.clienticon}.ico`],
  ]) { const r = await get(u); const cnt = r.s === 200 ? r.b.readUInt16LE(4) : 0;
    const f = []; for (let i = 0; i < Math.min(cnt, 20); i++) { const o = 6 + i * 16; f.push(`${r.b[o] || 256}:${r.b.readUInt16LE(o + 6)}bit:${r.b.readUInt32LE(o + 8)}${r.b.readUInt32BE(r.b.readUInt32LE(o + 12)) === 0x89504e47 ? 'png' : 'bmp'}`); }
    say('  ', n, r.s, r.t, r.b.length, r.b.subarray(0, 4).toString('hex'), f.join(' ')); if (r.s === 200) await writeFile(`out/${g}-${n}.ico`, r.b); }
}
for (const q of ['valheim', 'ARK: Survival Evolved', 'Counter-Strike 2', "Garry's Mod", 'V Rising', 'Core Keeper']) { const s = await get('https://store.steampowered.com/api/storesearch/?l=english&cc=US&term=' + encodeURIComponent(q)); let j = {}; try { j = JSON.parse(s.b.toString()); } catch { } say('storesearch', q, s.s, (j.items ?? []).slice(0, 4).map(x => `${x.id}=${x.name}/${x.type}`).join(' | ')); }
// Minecraft
const man = JSON.parse((await get('https://piston-meta.mojang.com/mc/game/version_manifest_v2.json')).b.toString());
for (const v of ['1.12.2', '1.16.5', '1.21.8', man.latest.release]) {
  const meta = JSON.parse((await get(man.versions.find(x => x.id === v).url)).b.toString());
  const idx = JSON.parse((await get(meta.assetIndex.url)).b.toString()).objects;
  for (const k of Object.keys(idx).filter(k => /icon/i.test(k)).slice(0, 14)) {
    say(v, k, idx[k].size);
    if (k.endsWith('.png')) { const h = idx[k].hash; const r = await get(`https://resources.download.minecraft.net/${h.slice(0, 2)}/${h}`); say('  ', r.s, r.b.length, h); if (r.s === 200) await writeFile(`out/mc-${v}-${k.replace(/\W+/g, '_')}.png`, r.b); }
  }
}
await writeFile('out/log.txt', log.join('\n'));
