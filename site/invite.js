// The invite page behind a HostPilot link. The invite is in the part of the address after the #, which browsers never send
// to a website, so this page is the only one that reads it. The words are written here and not taken from the link: a link
// can only fill in names, addresses and keys, so nobody can make this site say something else.
// The steps are the same as Invite.cs in the app; SiteTests compares the two.
var HostPilotInvite = (() => {
  const GAMES = { minecraft: 'Minecraft', valheim: 'Valheim', palworld: 'Palworld', satisfactory: 'Satisfactory', enshrouded: 'Enshrouded', terraria: 'Terraria', zomboid: 'Project Zomboid', rust: 'Rust', '7dtd': '7 Days to Die' };
  const VPN = { tailscale: 'Tailscale', zerotier: 'ZeroTier', radmin: 'Radmin VPN' };

  const text = (v, max = 80) => typeof v === 'string' ? v.replace(/[\u0000-\u001f\u007f-\u009f\u200b-\u200f\u2028-\u202e\u2066-\u2069]/g, '').trim().slice(0, max) : '';
  const url = v => { const m = /^(https?):\/\/([a-z0-9.-]+|\[[0-9a-f:]+\])(:\d{1,5})?(\/[\w\-./?=&%~+]*)?$/i.exec(typeof v === 'string' ? v : ''); return m && { all: m[0], scheme: m[1].toLowerCase(), host: m[2].toLowerCase(), port: m[3] }; };
  /** An address without its port. */
  const host = a => a.replace(/(.):\d*$/, '$1');

  /** What the link holds, or null when it isn't an invite. Everything is checked again here: a link can come from anyone. */
  function read(d) {
    if (!d || d.v !== 1) return null;
    const has = c => typeof d.f === 'string' && d.f.includes(c);
    const address = /^[\w.\-:[\]]{3,120}$/.test(d.a || '') ? d.a : '';
    const conn = ['tailscale', 'zerotier', 'radmin', 'playit', 'router'].includes(d.c) ? d.c : '';
    if (!address || !conn || !text(d.n)) return null;
    const mc = d.g === 'minecraft';
    const share = conn === 'tailscale' && url(d.k), map = url(d.m);
    const key = conn === 'tailscale' ? (share && share.scheme === 'https' && !share.port && (share.host === 'tailscale.com' || share.host.endsWith('.tailscale.com')) ? share.all : '')
      : conn === 'zerotier' ? (/^[0-9a-f]{16}$/.test(d.k || '') ? d.k : '') : conn === 'radmin' ? text(d.k, 64) : '';
    return {
      name: text(d.n), game: d.g, gameName: mc ? 'Minecraft' : GAMES[d.g] || text(d.gn, 60) || 'the game', conn, address, mc: text(d.mc, 20), loader: text(d.l, 20),
      cracked: has('t'), whitelist: has('w'), sleeps: has('s'), needsMods: has('m'), voice: has('v'),
      sync: /^[\w.\-:[\]#+/=]{3,250}$/.test(d.s || '') ? d.s : '', key, password: text(d.p, 64),
      bedrockPort: Number.isInteger(d.b) && d.b > 0 && d.b < 65536 ? d.b : 0, home: /^[\d.]{7,15}$/.test(d.h || '') ? d.h : '',
      file: file(d),
      map: map && map.host === host(address).toLowerCase() ? map.all : '', // only the server's own map, never another site
      others: Array.isArray(d.o) ? d.o.slice(0, 20).filter(o => Array.isArray(o) && /^[\w-]{1,40}$/.test(o[1] || '')).map(o => ({ name: text(o[0]), command: o[1] })) : [],
    };
  }

  /** The game file: which loader, and which files on Modrinth. Only Modrinth's own short ids, so a link can't name another site. */
  function file(d) {
    const loader = /^(fabric-loader|neoforge|forge):([\w.+-]{1,40})$/.exec(typeof d.q === 'string' ? d.q : ''), ids = typeof d.i === 'string' && /^(?:[A-Za-z0-9]{8}){1,100}$/.test(d.i) ? d.i.match(/.{8}/g) : null;
    return loader && ids && /^[\w.-]{1,20}$/.test(d.mc || '') ? { loader: loader[1], build: loader[2], ids } : null;
  }

  /** Modrinth's answer, checked: every mod is there, comes from Modrinth itself and has its checksums. Null when it isn't so. */
  function mods(f, answer) {
    if (!Array.isArray(answer)) return null;
    const list = f.file.ids.map(id => {
      const v = answer.find(v => v && v.id === id), files = v && Array.isArray(v.files) ? v.files : [], x = files.find(x => x && x.primary) || files[0];
      return x && /^https:\/\/cdn\.modrinth\.com\/data\/[\w\-./%+~!()',[\]@ ]+$/.test(x.url || '') && !/[\\/:*?"<>|\u0000-\u001f]/.test(x.filename) && /^.{1,150}\.jar$/.test(x.filename) && x.hashes
        && /^[0-9a-f]{40}$/.test(x.hashes.sha1) && /^[0-9a-f]{128}$/.test(x.hashes.sha512) && Number.isInteger(x.size) && x.size > 0
        ? { name: text(v.name, 100) || x.filename, file: x.filename, size: x.size, url: x.url, sha1: x.hashes.sha1, sha512: x.hashes.sha512 } : null;
    });
    return list.every(Boolean) ? list : null;
  }

  const utf8 = s => { const out = []; for (const c of encodeURIComponent(s).match(/%..|./g) || []) out.push(c.length === 3 ? parseInt(c.slice(1), 16) : c.charCodeAt(0)); return out; };

  /** Minecraft's list of servers with this one in it: the same bytes as Mods.ServerList in the app. */
  function serverList(f) {
    // Minecraft writes emoji its own way, so they are left out of the name here.
    const word = s => { const b = utf8(s.replace(/[\ud800-\udfff]/g, '')); return [b.length >> 8, b.length & 255, ...b]; };
    return [10, ...word(''), 9, ...word('servers'), 10, 0, 0, 0, 1, 8, ...word('name'), ...word(f.name), 8, ...word('ip'), ...word(f.sync || f.address), 0, 0];
  }

  /** The files of a .mrpack, the format the Modrinth App opens. */
  const pack = (f, list) => [
    ['modrinth.index.json', utf8(JSON.stringify({
      formatVersion: 1, game: 'minecraft', versionId: '1', name: f.name.replace(/[\ud800-\udfff]/g, ''),
      files: list.map(m => ({ path: `mods/${m.file}`, hashes: { sha1: m.sha1, sha512: m.sha512 }, env: { client: 'required', server: 'required' }, downloads: [m.url], fileSize: m.size })),
      dependencies: { minecraft: f.mc, [f.file.loader]: f.file.build },
    }))],
    ['client-overrides/servers.dat', serverList(f)],
  ];

  /** A plain zip, nothing in it squeezed. */
  function zip(files) {
    const table = Array.from({ length: 256 }, (_, n) => { for (let k = 0; k < 8; k++) n = n & 1 ? 0xedb88320 ^ (n >>> 1) : n >>> 1; return n >>> 0; });
    const crc = b => { let c = 0xffffffff; for (const x of b) c = table[(c ^ x) & 255] ^ (c >>> 8); return (c ^ 0xffffffff) >>> 0; };
    const two = n => [n & 255, n >> 8 & 255], four = n => [...two(n & 0xffff), ...two(n >>> 16)], out = [], end = [], add = (to, b) => { for (const x of b) to.push(x); };
    for (const [name, bytes] of files) {
      const n = utf8(name), about = [...two(20), 0, 8, 0, 0, 0, 0, 33, 0, ...four(crc(bytes)), ...four(bytes.length), ...four(bytes.length), ...two(n.length), 0, 0], at = out.length;
      add(out, [80, 75, 3, 4, ...about, ...n]); add(out, bytes);
      add(end, [80, 75, 1, 2, 20, 0, ...about, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, ...four(at), ...n]);
    }
    const at = out.length, size = end.length;
    add(out, end); add(out, [80, 75, 5, 6, 0, 0, 0, 0, ...two(files.length), ...two(files.length), ...four(size), ...four(at), 0, 0]);
    return out;
  }

  function steps(f) {
    const list = [], add = (title, text, more) => list.push({ title, text, ...more }), mc = f.game === 'minecraft';
    if (f.conn === 'tailscale') {
      add('Install Tailscale', "It's free and connects your PC to the host's PC privately. Sign in with your own Google, Microsoft or Apple account.", { linkName: 'Get Tailscale', link: 'https://tailscale.com/download' });
      if (f.key) add('Accept the share', "Open this link and accept, signed in with the same account. The host's PC then shows up in your Tailscale.", { linkName: 'Accept the share', link: f.key });
      else add('Ask for the share', 'Tell the host the email you signed in with. They send you a link back: open it and accept.');
    } else if (f.conn === 'zerotier') {
      add('Install ZeroTier', "It's free and puts you and the host on one private network.", { linkName: 'Get ZeroTier', link: 'https://www.zerotier.com/download/' });
      add('Join the network', f.key ? 'Click the ZeroTier icon next to the clock, choose Join New Network and paste this ID. Then tell the host, who has to let you in.'
        : 'Ask the host for the network ID. Click the ZeroTier icon next to the clock, choose Join New Network and paste it. Then tell the host, who has to let you in.', { copy: f.key });
    } else if (f.conn === 'radmin') {
      add('Install Radmin VPN', "It's free, for Windows, and puts you and the host on one private network.", { linkName: 'Get Radmin VPN', link: 'https://www.radmin-vpn.com/' });
      add('Join the network', `In Radmin VPN, choose Network, then Join Network. ${f.key ? 'Paste this name, and ask the host for the password.' : 'Ask the host for the name and password.'}`, { copy: f.key });
    }
    if (mc) {
      if (f.file) add('Get the game file', `Install the free Modrinth App. Then download this file, open it with that app and press Play. It has Minecraft ${f.mc}, ${f.loader} and ${f.sync ? 'the mod AutoModpack, which brings the other mods by itself' : "the server's mods"}, and the server is already in its list.${!f.cracked ? '' : f.sync ? ` On TLauncher, install ${f.loader} ${f.mc} and put AutoModpack's .jar in its mods folder.` : ` On TLauncher, install ${f.loader} ${f.mc} and ask the host for mods.zip: its jars go in the mods folder.`}`,
        { linkName: 'Get the Modrinth App', link: 'https://modrinth.com/app', file: true });
      else if (f.sync) add('Add one mod: AutoModpack', `In the free Modrinth App, make a new instance with Minecraft ${f.mc} and ${f.loader}, add the mod AutoModpack to it and start it.${f.cracked ? ` On TLauncher, install ${f.loader} ${f.mc} and put the mod's .jar in its mods folder.` : ''} It brings all the other mods by itself.`,
        { linkName: 'See AutoModpack', link: 'https://modrinth.com/mod/automodpack' });
      else if (f.needsMods) add(`Add the mods for Minecraft ${f.mc}`, `The host sends a file ending in .mrpack with this. Install the free Modrinth App, add an instance from that file and start it.${f.cracked ? ` On TLauncher, install ${f.loader} ${f.mc} and put the jars from the host's mods.zip in its mods folder.` : ''}`,
        { linkName: 'Get the Modrinth App', link: 'https://modrinth.com/app' });
      else add(`Start Minecraft ${f.mc}`, `Java Edition, exactly this version. In the Minecraft Launcher: Installations, New installation, pick ${f.mc}, Create, Play.${f.cracked ? ' TLauncher works too.' : ''}`);
      if (f.voice) add('Voice chat, if you want to talk', `Add the mod Simple Voice Chat for Minecraft ${f.mc}, with ${f.needsMods ? f.loader : 'Fabric'}. In the game, press V to pick your microphone. You can join without it.`,
        { linkName: 'Get Simple Voice Chat', link: 'https://modrinth.com/plugin/simple-voice-chat' });
      if (f.whitelist) add('Knock first', 'The server only lets in people the host said yes to. Your first try is turned away and the host gets a question with your name. After their yes, join again.');
    }
    add(mc ? 'Join the server' : `Join in ${f.gameName}`, join(f) + (f.sleeps && mc ? ' If it says the server is waking up, wait a minute and join again.' : '')
      + (f.sync ? " It asks to install the server's mods: press Install, then Close game, start it again and join. After that, changes come by themselves." : ''), { copy: f.sync || f.address });
    if (f.others.length) add('Go to another server', `You arrive on the first one. Press T, type one of these and press Enter: ${f.others.map(o => `/server ${o.command} for ${o.name}`).join(', ')}.`);
    if (f.map) add('See the world in your browser', 'A live map of the world with everyone on it, while the server is on.', { linkName: 'Open the map', link: f.map });
    if (f.password) add('Type the password', 'The server asks for it when you join.', { copy: f.password });
    return list;
  }

  const join = f => ({
    minecraft: f.file ? `Choose Multiplayer and pick ${f.name}. If it isn't there, choose Add Server and paste this address.` : "Choose Multiplayer, then Add Server, paste this address and press Done. Next time it's still in your list.",
    valheim: 'Pick your character, choose Join Game, then add a server by its address (called Join IP or Add server) and paste this.',
    palworld: 'Choose Join Multiplayer Game, paste this in the address box at the bottom and connect.',
    satisfactory: 'Open Server Manager, choose Add Server and fill in this address. The number after the colon is the port.',
    enshrouded: `Choose Play, then Join, and look for "${f.name}", or add it by this address.`,
    terraria: 'Choose Multiplayer, then Join via IP, pick your character, type this address, then the port: the number after the colon.',
    zomboid: 'Choose Join, add a server with this address and the port after the colon, and make up a name and a password of your own for it.',
    rust: `Press F1, type client.connect ${f.address} and press Enter.`,
    '7dtd': 'Choose Join a Game, then Connect to IP. The number after the colon is the port.',
  })[f.game] || 'Join by address in the game. The number after the colon is the port.';

  function phone(f) {
    if (!f.bedrockPort) return [];
    const list = [], app = f.conn === 'tailscale' ? 'Tailscale' : f.conn === 'zerotier' ? 'ZeroTier' : '';
    if (app) list.push({ title: `Install ${app} on it`, text: `The same as step 1 and 2, with the ${app} app from your phone's app store. ${f.home ? ` On the host's own Wi-Fi you can skip this: the server address is ${f.home} there.` : ''}` });
    list.push({ title: 'Add the server', text: 'In Minecraft choose Play, then Servers, then Add Server. This is the server address.', copy: host(f.address) });
    list.push({ title: 'Fill in the port', text: `Type this over the number that's there, then save and join.${f.whitelist ? ' The host gets a question with your name first.' : ''}`, copy: String(f.bedrockPort) });
    list.push({ title: 'On an Xbox, PlayStation or Switch', text: "Consoles can't type an address. Install a free app like MCCompanion or BridgePlay on a phone on the same Wi-Fi and give it the address and port. The server then shows up under Friends or LAN games." });
    return list;
  }

  function troubles(f) {
    const app = VPN[f.conn], mc = f.game === 'minecraft', list = [], add = (sees, todo) => list.push({ sees, do: todo });
    add(mc ? 'Connection timed out, or Unknown host' : "It can't find the server",
      app ? `Check that ${app} is on and connected. Then ask the host whether their PC and the server are on.` : 'Ask the host whether the server is on, and copy the address again.');
    if (!mc) return list;
    add('Outdated server, Outdated client or Incompatible', `You started another Minecraft version. Pick ${f.mc}.`);
    if (f.sync) add('Missing or mismatched mods', 'Close the game, start it again and join: the new mods come by themselves.');
    else if (f.needsMods) add('Missing or mismatched mods', f.file ? 'The host changed the mods. Ask for a new invite and get its file.' : 'Ask the host for a new mod file and add it again.');
    if (f.whitelist) add('You are not whitelisted', 'The host has a question with your name now. Once they say yes, join again.');
    if (!f.cracked) add('Failed to verify username, or Invalid session', 'Close the game and the launcher, open the launcher again and sign in.');
    return list;
  }

  const what = f => f.game !== 'minecraft' ? f.gameName : f.needsMods ? `Minecraft ${f.mc} with ${f.loader} mods` : `Minecraft ${f.mc}`;
  return { read, steps, phone, troubles, what, mods, pack, zip };
})();

if (typeof document !== 'undefined') {
  const el = (tag, cls, text) => { const e = document.createElement(tag); if (cls) e.className = cls; if (text != null) e.textContent = text; return e; };
  const parse = hash => {
    try {
      const bytes = Uint8Array.from(atob(hash.replace(/-/g, '+').replace(/_/g, '/')), c => c.charCodeAt(0));
      return HostPilotInvite.read(JSON.parse(new TextDecoder().decode(bytes)));
    } catch { return null; }
  };
  const copyButton = value => {
    const b = el('button', 'copy'), code = el('code', '', value), word = el('span', '', 'Copy');
    b.type = 'button'; b.append(code, word);
    b.onclick = async () => {
      let ok = true;
      try { await navigator.clipboard.writeText(value); }
      catch { getSelection().selectAllChildren(code); ok = document.execCommand('copy'); }
      word.textContent = ok ? 'Copied' : 'Press and hold to copy';
      setTimeout(() => word.textContent = 'Copy', 2500);
    };
    return b;
  };
  /** First what's in the file, then the file. Modrinth only hears which mods, and only once someone presses. */
  const gameFile = f => {
    const box = el('div', 'file'), b = el('button', 'btn', 'See the mods in it'), I = HostPilotInvite;
    b.type = 'button'; box.append(b);
    b.onclick = async () => {
      b.disabled = true; b.textContent = 'Asking Modrinth…';
      let list = null;
      try {
        const r = await fetch(`https://api.modrinth.com/v2/versions?ids=${encodeURIComponent(JSON.stringify(f.file.ids))}`, { credentials: 'omit' });
        list = r.ok ? I.mods(f, await r.json()) : null;
      } catch { /* offline, or Modrinth is away */ }
      if (!list) { b.disabled = false; b.textContent = 'Try again'; box.querySelector('p')?.remove(); box.append(el('p', '', "Modrinth didn't have all of the mods just now. Try again, or ask your friend for the invite as a page: that one has them in it.")); return; }
      const ul = el('ul'), get = el('a', 'btn', 'Download the game file');
      for (const m of [...list].sort((a, b) => a.name.localeCompare(b.name))) ul.append(el('li', '', `${m.name} (${m.size < 1e5 ? '0.1' : (m.size / 1e6).toFixed(1)} MB)`));
      get.href = URL.createObjectURL(new Blob([new Uint8Array(I.zip(I.pack(f, list)))], { type: 'application/x-modrinth-modpack+zip' }));
      get.download = `${f.name.replace(/[\u0000-\u001f<>:"/\\|?*]+/g, ' ').replace(/^[ .]+|[ .]+$/g, '') || 'server'}.mrpack`;
      box.replaceChildren(el('p', '', 'All of these come straight from Modrinth, and the Modrinth App checks each one:'), ul, get);
      get.focus();
    };
    return box;
  };
  const list = (steps, key, f) => {
    const ol = el('ol', 'steps');
    steps.forEach((s, i) => {
      const li = el('li'), label = el('label'), box = el('input');
      box.type = 'checkbox';
      // Ticks stay on this PC, so a friend can close the page to restart the launcher and go on where they were.
      const id = `${key}:${i}`;
      try { box.checked = localStorage.getItem(id) === '1'; } catch { /* private window: ticks last until it closes */ }
      box.onchange = () => { try { box.checked ? localStorage.setItem(id, '1') : localStorage.removeItem(id); } catch { /* same */ } };
      label.append(box, el('b', '', s.title)); li.append(label, el('p', '', s.text));
      if (s.copy) li.append(copyButton(s.copy));
      if (s.file) li.append(gameFile(f));
      if (s.link) { const a = el('a', s.file ? 'btn quiet' : 'btn', s.linkName); a.href = s.link; a.target = '_blank'; a.rel = 'noopener noreferrer'; li.append(a); }
      ol.append(li);
    });
    return ol;
  };
  const draw = () => {
    const main = document.getElementById('invite'), f = parse(location.hash.slice(1));
    main.replaceChildren();
    if (!f) {
      document.title = 'Invite not readable';
      main.append(el('h1', '', "This invite can't be read"), el('p', 'lead', 'Part of the link is missing, which happens when an app cuts it in two. Ask your friend to send it again, or to send the invite as a message instead.'));
      return;
    }
    const I = HostPilotInvite, key = `${f.name}:${f.address}`;
    document.title = `Join ${f.name}`;
    main.append(el('h1', '', `Join ${f.name}`), el('p', 'lead', I.what(f)), list(I.steps(f), key, f));
    const phone = I.phone(f);
    if (phone.length) main.append(el('h2', '', 'On a phone, tablet or console instead'), el('p', 'lead', 'That\'s Minecraft without "Java Edition" in its name.'), list(phone, `${key}:phone`));
    const dl = el('dl');
    for (const t of I.troubles(f)) dl.append(el('dt', '', t.sees), el('dd', '', t.do));
    main.append(el('h2', '', "If it doesn't work"), dl,
      el('p', 'fine', 'Your friend made this invite with HostPilot on their own PC. Follow it only if you know who sent it. The link itself holds the invite, so this website never sees it.'));
  };
  addEventListener('hashchange', draw);
  draw();
}
