# HostPilot

**Download:** [latest release](https://github.com/spyalgol-dot/hostpilot/releases/latest) → run `HostPilot-Setup.exe` (Windows, no admin needed).
For a Linux PC, see [On a spare PC or Linux](#on-a-spare-pc-or-linux).
HostPilot checks for new versions itself and updates in one click; your servers keep running while it does.

Host Minecraft servers for your friends from one desktop app: create Fabric, Paper, Purpur, NeoForge, Forge or
Vanilla servers (or move one in from another host), run them detached with a live console, and, with the HostPilot
Link mod, see and edit every player's inventory (with real item pictures, mods and resource packs included), ender chest, position and stats. HostPilot also hosts a few other games' dedicated servers, and friends
can join over Tailscale or one of the free alternatives below.

- `app/` .NET 8 desktop app (WPF + WebView2) with the backend built in
- `app/HostPilot/wwwroot/` the panel UI (Preact + htm, no build step)
- `link/` the server-side Fabric companion mod (`gradlew jar`, `gradlew runGameTest`; on Linux `build/link-jar.sh`)
- `build/publish.ps1` packages the app folder and `publish/HostPilot-Setup.exe` (per-user installer)

Data lives in `%LOCALAPPDATA%\HostPilot`. `HOSTPILOT_HOME` overrides it (handy for test runs).

## Minecraft server types

**New server** asks what the server should run. HostPilot downloads it from the project's own site and checks the
download against the project's checksum where it publishes one.

| Type | Add-ons | Notes |
| --- | --- | --- |
| Fabric | Mods | The only type with the HostPilot Link mod (Fabric 26.3), so the one with the Bot, scripts that touch blocks and each friend's ping. |
| Paper, Purpur | Plugins | Friends join with the normal game. Newest stable Paper build. |
| NeoForge, Forge | Mods | Friends need the same mods. The installer runs on this PC and takes a few minutes. |
| Vanilla | None | Mojang's own server. |

The Mods page (Plugins on Paper and Purpur) searches Modrinth for what fits the server, and for plugins also Hangar, PaperMC's
own plugin site. Only files with a fingerprint on Hangar itself are installed; a plugin kept on its maker's site has a link. Modpacks can be Fabric, NeoForge
or Forge, and HostPilot installs the one the pack was made for. A pack can't change the server's port, whitelist or
who may join.

Without the Link mod, HostPilot asks the server itself, through its console, every few seconds while someone is looking
(Minecraft 1.13 and later). That covers players' health, place and items (seeing, moving, giving and removing them),
saved copies of what they carried, ticks and lag. Joins, chat and deaths come from the server's log. An item that
holds a lot, like a full shulker box, can be moved but not copied. With the server off, items of people who are away can be
changed too, straight in their save file. The Bot, scripts that touch blocks and each friend's ping still need the mod.

Name locks and "only players on Tailscale" work on every type. With the mod a wrong name is stopped at the door; on
the others HostPilot removes them right after they join, so they're in the world for a second or two.

Minecraft versions older than 1.17 are offered only where the project fixed Log4Shell, the 2021 hole that let a chat
message take over the PC: Paper and Forge 1.12.2 and later (the last patch of each version), and Purpur 1.16.5.

## Ready-made servers, data packs and scripts

**New server** starts with ready-made ones: friends' survival, a big adventure world, hardcore, creative building, party
games, a community server and Cobblemon. Each installs what it needs from Modrinth, sets the rules and adds its scripts.
HostPilot suggests the newest Minecraft version that has every part, and says what is left out on another version.

**New server** → **Describe it** turns words like "hardcore with dungeons and voice chat for 6 friends" into a plan: the
type, the Minecraft version, the settings and the mods. Telling Chaos "make me a … server" opens the same
window. Only add-ons that are on Modrinth for that version are in the plan, and what isn't there is named. It works
without the free AI, which only helps to find mods for words HostPilot doesn't know. Nothing is made before you press
Create server.

**New server** → **From a setup** makes a server like a friend's, from the code or file their HostPilot gives them.
You see every add-on, setting and script in it before anything is made.

**Data packs** (new land, dungeons, recipes) are on the Mods page, called Packs on a Vanilla server: find them on
Modrinth or add a .zip, switch them off or remove them. They live in the world, so the server has to be stopped. A
removed pack goes to the server's `removed-packs` backup folder. One **resource pack** can be offered to everyone who
joins, or required.

The script gallery is sorted by games, everyday, rewards, moderation and upkeep, and has a search.

## Moving in from another host

**Move a server in** takes what you have now and makes a server of it here. Your old server isn't touched.

- **Aternos:** the .zip from its Worlds page. It holds the world and everyone's items; add the mods or plugins again.
- **Another host:** a backup as .zip or .tar.gz, or a folder you copied over FTP. World, players, settings, operators,
  whitelist, mods, plugins and their settings come along.
- **Realms or singleplayer:** pick the world from this PC. A downloaded Realm ends up among them.
- **Auto-MCS:** its servers, copied.

HostPilot shows what it found before it makes anything, and never offers a Minecraft version older than the world, which
would damage it. Start scripts, server jars and proxy settings stay behind. Mods and plugins that Modrinth doesn't know
arrive switched off unless you say otherwise, because they run as programs on your PC.

## Other games

**New server → Game** also offers these dedicated servers. HostPilot downloads each one with Valve's SteamCMD
(anonymous login, no Steam account needed; Terraria from terraria.org) into its own folder, and **Update** in Settings fetches the game's latest patch.

| Game | Default ports | Notes |
| --- | --- | --- |
| Valheim | 2456-2457 UDP | Needs a password (5+ characters, not part of the name). Backs up `saves`. |
| Palworld | 8211 UDP | Name, password, port and players go into `PalWorldSettings.ini`. Backs up `Pal\Saved`. |
| Satisfactory | 7777 UDP+TCP, 8888 TCP | Claim it in the game's Server Manager. The game keeps its own autosaves in `%LOCALAPPDATA%`. |
| Enshrouded | 15637 UDP | Name, port and slots go into `enshrouded_server.json`. Backs up `savegame`. |
| 7 Days to Die | 26900 TCP, 26900-26902 UDP | Console commands work (over the game's localhost-only telnet). Backs up `UserData`. |
| Terraria | 7777 TCP | Makes a medium world on the first start; size and difficulty are in `hostpilot-serverconfig.txt`. Console commands are typed into the server's own hidden window, and answers show in the log. Backs up `worlds`. |
| Project Zomboid | 16261-16262 UDP | Set its memory limit in Settings. Console commands work (RCON, with a random password). Make someone an admin with `setaccesslevel "name" admin`. Backs up `Zomboid`. |
| Rust | 28015-28016 UDP | Needs about 12 GB of free memory and 15 GB of disk. No join password. Console commands work (web RCON on 127.0.0.1 only, with a random password). The map is in `server\hostpilot\cfg\server.cfg`. The Rust+ phone app is off. Backs up `server\hostpilot`. |

These get the basics: start, stop (Ctrl+C or the game's own shutdown, so it saves), crash restarts, the game's log as
the console, backups, a daily schedule, Discord posts and the ways to connect below. Players, chat, mods, scripts,
the Bot and the performance checkup stay Minecraft-only, because they work through the HostPilot Link mod.

### Custom servers

**New server → Another game (custom server)** runs any game's dedicated server: download it from Steam by its app ID,
copy in a folder you already have, or start empty and add files on the Files page. In Settings, under **How it starts**, you
pick the program (`.exe`, `.bat` or `.cmd`), its command line (`{port}`, `{name}`, `{password}`, `{players}` and `{dir}`
are filled in), the ports friends need, an optional log file and "ready" line, and the save folder backups keep.
Everything stays inside the server's folder.

## Setup & extras, and Chaos the assistant

**Setup & extras** in the menu shows what this PC has and sets up what it's missing, all free: the AI (Ollama,
installed per user from ollama.com, plus a model), Java and SteamCMD (downloaded when needed), Tailscale, and the Bot's
folder. The assistant is called **Chaos** (the small ember bottom left, or Ctrl+K → Ask Chaos). It answers hosting questions with that local AI and can
see the selected server's settings, recent console and crash report. Nothing it's asked leaves the PC.

It can also **do things on the open server**: "restart the server", "make a backup", "set the difficulty to hard", "give it
6 GB of memory", "back up every 6 hours", "add Simple Voice Chat". It shows what it would do, and nothing happens until you
press the button. Plain sentences like those work even without the AI. The AI can only pick from HostPilot's own fixed
list, which leaves out anything that hands out power, such as making someone an operator or letting unverified names in,
because the console it reads also holds what players typed.

## Backups

Each server's **Backups** page makes backups by hand, every few hours while it runs, and before anything risky (a restore,
an import, a reset). They stay in `%LOCALAPPDATA%\HostPilot\backups`.

**Only store what changed** (on for every server) splits files into pieces and keeps each piece once. Every backup is still a
full one to restore, but the tenth backup of a big world takes a fraction of the room of the first. Untick it for whole .zip
files, or use **Options → Save as .zip** on any backup.

**Lock backups with a password** encrypts new backups (AES-256), so nobody with access to the cloud folder or USB stick can
open them. The PC that made them opens them by itself; anywhere else needs the password, and without it they can't be opened.

Under **Options** on a backup:

- **Test it** reads the whole backup and checks the world in it: every file, Minecraft's own world file and every piece of the
  map. The newest one is also tested by itself once a week, with a Windows notification if something's wrong.
- **Bring back one area** puts back the land, buildings, chests and animals around a spot (up to 1,024 blocks to each side),
  and leaves the rest of the world and everyone's items alone.
- **Open as a new server** makes a separate server from the backup, to look around in or play on.

**Second copy, somewhere else** also puts every backup in a folder you pick: OneDrive, Google Drive, Dropbox or iCloud's
folder on this PC, a USB stick, another drive or a shared folder. Each copy is read back and compared before it counts,
old ones are cleaned up like the ones on this PC, and Restore works from either place. HostPilot only writes to the folder;
the cloud app uploads it, with its own account and its own space limit.

- A drive that's unplugged never fails a backup: the card says so, and the next backup copies over what was missed.
- A restore is unpacked and checked before anything is replaced, so a damaged backup leaves the server as it was.
- On a new PC, or after a broken disk: **Move a server in → A HostPilot backup** finds the copies on your drives and cloud
  folders and makes the server again, with its world, mods and settings.

## Shared worlds

A world doesn't have to live on one PC. **World** page > **Share this world with friends** keeps it somewhere the whole
group can reach, so whoever has time can host it on their own PC. HostPilot gets the newest version before each start,
saves it back every 30 minutes while people play, and sends it again after each stop. Only changed files travel.

Where it's kept, both free to start with:

- **A cloud folder** (Google Drive, OneDrive, Dropbox, or a shared folder on your network). Share the folder
  `HostPilot shared worlds\<world>` with your friends in that app. Unshare it to keep someone out again.
- **A storage bucket** (Cloudflare R2, Backblaze B2 or anything else that speaks S3). Friends get in with a code from the
  World page. The code holds a key to that storage, so make a separate key for each friend: deleting it keeps them out.

A friend presses **Get a friend's world**, picks it and gets a server of the same type and version. Mods come from
Modrinth by their exact fingerprint; a mod that isn't there has to be added by hand.

What it does when things go wrong:

- **Two people want to host at once.** The second is told who is hosting and where to join. With a cloud folder that news
  travels only as fast as the app syncs, so two starts within the same minute can both go through. Nothing is lost then:
  both copies are kept and you pick which one to go on with.
- **The host's PC crashes or loses its internet.** After 15 minutes someone else can take over, after a warning. What the
  first PC had not sent yet stays there and is kept as a separate copy.
- **An upload stops halfway.** A version only counts once all its files are there and match their checksums.
- **A bad save.** The last 10 versions stay, and any of them can be brought back. The world on your PC is backed up first.

World files from friends are treated as untrusted: HostPilot takes only the world folder and harmless game settings,
never programs, scripts, plugins or passwords, and refuses files that point outside the server's folder.

## Sending a world straight to a friend

**World** page > **Send this world to a friend** gives you a code. Your friend pastes it under **Get a friend's world**, you
press **Yes, send it**, and the world goes from your PC to theirs: free, no account, no size limit, nothing stored in
between. Both PCs need HostPilot and one network they share: Tailscale, ZeroTier, Radmin VPN or the same Wi-Fi.

- The connection is encrypted, and the code names your PC's certificate, so nobody in between can read or change it.
- HostPilot listens only while the code is showing, and never on an address the internet can reach.
- Every file is checked against its fingerprint. After a drop it goes on with what's missing.

You pick what your friend gets:

- **Take turns.** Your friend hosts the world next and your PC waits: the server doesn't start there, and says whose turn it
  is. When your friend presses **Send it back** and you paste their code, your own server gets what was built. Your world is
  backed up first, only changed files travel, and nothing is replaced until all of it has arrived and been checked.
- **Give a copy.** Your friend gets a world of their own, and yours goes on.

HostPilot can only hold back the PCs that took part. If a friend's PC breaks down on their turn, **Go on without them** lets
you go on from the world as it was when it left. If theirs comes back later after all, you're asked which one to keep.
To let a whole group take turns without passing codes around, share the world instead (above).

## Your phone, and helpers

**Phone and helpers** (on the home page's menu, or Ctrl+K) shows a QR code: scan it and your phone can start, stop, back up and chat.
Add helpers the same way and pick what each may do and on which servers.

| Role | Can |
| --- | --- |
| Friend | open a page of their own: who's online, how to join, the next game night, the newest chapter, their own numbers and the week's board |
| Watch | see who's online and read chat |
| Helper | also start, stop, restart, back up, chat, kick and whitelist |
| Manager | also ban, unban and use the console |

- Off until you add someone. Then it listens only on your VPN addresses (Tailscale, ZeroTier, Radmin VPN, Hamachi), and on
  your home network if you tick that. Requests from internet addresses are refused.
- A link works once, for two days. **Sign out** and **Remove** work at once. You can see what each person did.
- A friend's page never shows chat, the console, the list of people with access, other servers, or any address but the one to join with.
  Put in their name in Minecraft and it shows their own numbers.
- Phones get a small panel of their own. Files, scripts, server settings and adding people exist only on this PC.
- HostPilot has to be running on the PC. On your home network the traffic isn't encrypted; over the VPNs it is.

## Playing together

- **Game night** (on Home, or Ctrl+K): pick a server and an evening, once or every Friday. HostPilot makes a backup 15 minutes
  before, starts the server 10 minutes before and keeps it awake, then tells everyone in the game and on Discord. Friends say on their own
  page whether they're coming. The PC has to be on, with HostPilot open. If something goes wrong, Home says what.
- **Seasons** (Minecraft, World page): a fresh world for everyone, with the settings, add-ons and whitelist as they are. The
  old world is backed up first and stays on this PC with its story. **Visit the world** opens a copy as a server of its own.
- **Show me around** (Ctrl+K) opens the short welcome tour again.

## On a spare PC or Linux

HostPilot can run on a computer that stays on in a corner, with its panel open on the one you sit at. In the app: Phone and
helpers → Make a link for my other computer. The link works once, within an hour, and that browser stays signed in until you
sign it out. It opens everything, so it's for your own computers; for a friend, add a helper. It works over Tailscale or
ZeroTier, and on your home network if you allow that there. Nothing is open to the internet.

**On Linux** (64-bit Intel, AMD or ARM: Debian, Ubuntu, Fedora, Raspberry Pi OS and others with systemd), as yourself and
without sudo:

```
curl -fsSL https://github.com/spyalgol-dot/hostpilot/releases/latest/download/install.sh | sh
```

It runs in the background, starts with the computer and brings back the servers that were on. `hostpilot link` prints a link
for your other computer, also one that goes through SSH. Servers keep running while HostPilot restarts or updates itself.
Minecraft of every type and the lobby work there; the other games and the Bot need Windows. A server you delete is kept for
30 days in `~/.local/share/HostPilot/removed`. `hostpilot uninstall` takes the program off and leaves servers and backups.

## Updating mods, and fixing a crash

**Update all** on the Mods (or Plugins) page downloads every newer version from Modrinth, makes a backup, swaps the files and
starts the server to see if it works. If it crashes, everything goes back to how it was, by itself. **Undo that update** puts
the old versions back later too, and leaves the world alone. While the server is on, a copy of it without the world tries the
update first (when there's memory for two servers), so friends keep playing and an update that crashes never reaches them.

When a server crashes, its page says which mod is the likely cause and offers a button: switch that mod off and start, or
download the library it asks for. Blocks and items from a mod that is off disappear from the world, so a backup is made first.

If the report blames nobody, **Find the mod by testing halves** starts a copy with half of the mods, then half of the half
that crashes, until one is left, or two that only crash together. A hundred mods take about ten starts. A mod is never tested
without the ones it needs. Your server and its world aren't touched, and the copy is deleted afterwards; you decide what to
switch off. It finds mods that stop a server from starting, not ones that crash it later while playing.

## Settings of mods and plugins, and friends' mods

**Settings of your mods** on the Mods page shows the settings files (properties, TOML, YAML, HOCON and JSON) as switches,
numbers and texts, with the maker's explanation and limits beside each. Saving changes that one value in the file and
nothing else; lists and anything else that doesn't fit a form are left out. The version from before the last save is kept
for **Undo**. The server has to be stopped, because many mods write their settings again as they close.

**Keep friends' mods current** adds the mod AutoModpack to the server. Friends add that one mod too, join with the address
from the invite and press Install; after that every change to the server's mods reaches them when they join. The address ends
in the server's fingerprint, so their game knows it's the right server. Friends without the mod can still join, if the
server's other mods allow it. The pack from **Make friends' pack** is made from the mods the server has at that moment.

## Another Minecraft version, and copying a server

Settings → **Minecraft version** moves an existing server to a newer version, or to the newest build of the one it has. Before you say yes it shows every mod: ready for that version, no version yet, or unknown. Mods without one are switched off (plugins stay on, they usually keep working), and you can change that per mod. Everything is downloaded first; then HostPilot backs up, swaps the server program and the mods, and starts the server to check. If it doesn't start, the old program, mods, world and settings come back by themselves.

Worlds only go forward, so versions older than the one the world was last played on aren't offered. To go back later, restore the backup from before the change and then pick the old version. Shared worlds have to stop being shared first, because everyone in the group needs the same version.

Settings → **Copy this server** makes a second one with the same world, mods and settings on its own port, for trying things out. The public address, shared world, schedule, Discord messages and console keys stay with the first.

Settings → **Share this setup** gives you a small file or a code with the server type, Minecraft version, Modrinth add-ons and a fixed list of game settings, so a friend can make a new server like yours. Worlds, players, addresses, ports, passwords and add-ons' own settings are never in it. Scripts go along only when you tick them, one with an address, key or place in it stays here, and they arrive switched off.

## When the PC restarts or falls asleep

**Setup & extras** > **This PC** has two switches:

- **Bring servers back when this PC restarts** (off until you turn it on): HostPilot opens with Windows as a tray icon and
  starts the servers that were on. Windows opens programs only after you sign in, so a PC that waits at the
  password screen after a power cut has no servers until someone does. A server you stopped yourself stays off.
- **Keep this PC awake**: while friends play (the start setting), while any server is on, or never. It only stops Windows
  from falling asleep by itself; the screen still turns off, and closing the lid or pressing Sleep still works.

When you shut Windows down, HostPilot saves and stops the servers first. Windows may show "Saving your servers" for a moment.

## Warnings

HostPilot shows a Windows notification when a server crashes, an automatic backup or its second copy fails, a server doesn't
come back after a restart, or a drive with your servers has less than 2 GB left. Click it to open HostPilot. The same
problem isn't repeated for hours. Turn them off under **Setup & extras** > **This PC**. With a Discord channel set for the
server, failed backups are posted there too. **Tell me on my phone too**, in the same place, sends all of these warnings to a
Discord channel of your own (off until you paste its webhook), so the Discord app shows them on your phone.

## When it lags

While a Minecraft server runs, the top of **Overview** says whether it keeps up. When it doesn't, it says whose side it's on:

- **The server:** settings that are too heavy, missing speed-up mods, a backup running, new land being made.
- **This PC:** out of memory, or busy with your own game and other programs.
- **Your internet:** every friend is slow at the same moment.
- **One friend's connection:** slow, or taking a detour through a relay.

The likeliest reason is first, with a button where HostPilot can fix it. Fabric 26.3 servers are measured all the time; on the
others HostPilot asks the server how its ticks are doing and reads the "Can't keep up!" lines in its log, so it sees
freezes but not each friend's ping.

## Performance over time

The Overview page draws players, ticks, CPU and memory for the last hour, day, week or month, with the time the server
was off left blank. HostPilot writes one line a minute to `.hostpilot/performance` in the server's folder, about 60 KB
for a full day, and keeps five weeks.

## How friends join

Each server picks one way on its **Friends** page. All of them are free.

- **Tailscale** (default): a private network. Friends install Tailscale and you share this PC with them. Name locks
  and "only players on Tailscale" only work this way, because Tailscale tells HostPilot who each player is.
- **playit.gg**: a free tunnel, and friends install nothing. Install playit on this PC, add a tunnel and paste its
  address into HostPilot. The free plan has tunnel types for Minecraft Java, Valheim, Palworld, 7 Days to Die, Terraria and Project
  Zomboid; custom TCP/UDP tunnels, which Satisfactory, Enshrouded and Rust would need, are playit Premium
  ([playit.gg](https://playit.gg)).
- **ZeroTier**: a virtual LAN like Tailscale. The free Personal plan is one network of up to 10 devices for
  non-commercial use ([zerotier.com/pricing](https://www.zerotier.com/pricing/)). HostPilot shows this PC's ZeroTier address.
- **Radmin VPN**: a free virtual LAN for Windows. Friends join your Radmin network; HostPilot shows its address.
- **Open ports on my router**: HostPilot asks the router over UPnP to forward the server's ports and shows your
  internet address. It refuses when the internet provider shares one address between homes (carrier-grade NAT),
  where forwarded ports can't reach you. Ports close again when you switch away, change the port or delete the server.

A Minecraft server that allows TLauncher players (`online-mode=false`) can't use playit.gg or router ports:
playit's agent delivers every player from 127.0.0.1, and router ports let in anyone, so nobody could be told apart
from the host and anyone could join under your name. Use Tailscale, ZeroTier or Radmin VPN for those, or require
real Minecraft accounts.

Cloudflare Tunnel and ngrok aren't offered: neither carries UDP (which every game here except Minecraft needs), and
Cloudflare Tunnel makes each friend run `cloudflared` too.

HostPilot doesn't install, sign in to or configure any of these apps; it finds them on this PC and shows the address.

## Inviting a friend

**Invite a friend**, at the top of every server, writes the steps one friend needs, in order: what to install for your way
of connecting, which Minecraft version, the mods if they need any, and the address. Copy it as a message, or make a page:
one file you send in any chat app, with copy buttons and what to do when joining fails. HostPilot sends nothing itself.

- With Tailscale, paste your share link once and every invite has it. With ZeroTier or Radmin VPN it's the network's ID or name.
- A game's join password and the share link are in the invite, so send it only to people you want on the server.
- Friends need mods? The page has one file in it that the free [Modrinth App](https://modrinth.com/app) opens: the right
  Minecraft, the loader, the mods, and your server already in the list. It shows what's in it first. A pack over 7 MB (mods
  Modrinth doesn't have) stays a file next to the page. TLauncher can't open it, so those friends get `mods.zip`.
- If the address or the mods change, make a new invite.
- Once HostPilot's website is online there's also **Copy a link**. The whole invite sits in the link itself, after the `#`,
  which browsers never send to a website, so nobody keeps a copy of it. The link brings the mods too when Modrinth has them all: the
  friend's browser gets them listed by Modrinth and makes the same file. A page is still needed when some come only from you.

## Who can join, phones, voice chat and a live map

On a server's **Overview**:

- **Who can join → Ask me first** turns the whitelist on and puts everyone who has played there before on it. Someone new
  tries to join, is turned away, and shows up as a question in HostPilot (and on helpers' phones): **Let in** or **No**.
- **Phones, tablets and consoles** adds Geyser and Floodgate, so Bedrock Edition players join the same world without a Java
  account. Fabric, NeoForge, Paper and Purpur. Works over Tailscale, ZeroTier, Radmin VPN, the router's ports and your own
  Wi-Fi; not over playit.
- **Voice chat** adds Simple Voice Chat. Friends who want to talk install the same mod. With playit it needs a tunnel of its own.
- **Live map** adds BlueMap. It opens on your PC and for friends on your private network, never on the internet, because it
  shows where everyone is.

Each has a port of its own that HostPilot picks and keeps in the add-on's settings. The invite gets the matching steps.

## The story of your server

Every Minecraft server has a **Story** page: one chapter for each day somebody played. It says who was there, how people died,
who fought whom, and what the group did for the first time, in ready-made sentences and without any AI.

- **Who's in it** leaves players out. Nothing new is written down about them either.
- **Storyteller** (off until you pick one) lets the free AI on this PC retell a day like an old saga, a funny friend, a pirate or
  the news, once, after the server stops. It only gets what's in the chapter, and names or numbers that aren't in it are thrown out.
- The notes stay on this PC. **Settings → Privacy** turns them off or deletes them.

## Bigger groups: the Community page, and one address for several servers

- **Who broke it** remembers every block broken or placed and everything taken from a chest (CoreProtect on Paper and Purpur,
  Ledger on Fabric). Pick a time and a person, see what they did, and undo it. A backup is made first unless you untick it.
  It only knows what happened after it was added.
- **Land claims** let players mark their own land with a golden shovel or hoe (GriefPrevention on Paper and Purpur, Flan on
  Fabric, NeoForge and Forge).
- **Ranks** show in colour in front of a name, given by you or earned by hours played. They need no add-on. With LuckPerms
  (one button, on Paper, Purpur and Fabric) a rank may also do single things, like setting the time.
- **Leaderboards** read Minecraft's own statistics: time played, blocks mined, mobs killed and six more, for all time and per
  week. One of them can stand at the side of everyone's screen in the game.
- **Fun together** starts a game for everyone online with one press: Mayhem (everyone votes for the next surprise), Secret
  roles, Death swap, Item race, Manhunt, or a vote on which of them to play. Bounties, World quests, Trophies and a weekly
  Vote night are switches. None of them breaks a block. They're ready-made scripts, so you can change every one on the Scripts
  page, and Chaos knows them too: "start mayhem".
- **Lobby**: New server → Lobby makes one address for several Minecraft servers (it's the Velocity proxy, downloaded from
  PaperMC). Pick the servers on its Overview. Friends join the lobby and type `/server name` to change servers.
  - Paper and Purpur (1.13 and newer) work as they are. Fabric and newer NeoForge and Forge servers get a small mod for it.
    Vanilla servers can't be behind a lobby.
  - The lobby checks everyone's Minecraft account, so servers in it stop doing that themselves and only listen on this PC.
    HostPilot puts both back when a server leaves the lobby, and refuses to change them while it's in. Servers that let
    TLauncher players in can't join a lobby.

## A Discord bot

**Setup & extras** > **Discord bot** walks through making a bot of your own (free), then you pick a channel per server under
Settings > **Discord**. In that Discord, friends can type `/status`, `/players` and `/start`; `/stop` and `/restart` need Discord's
Manage Server permission, and ask first while people play. The channel's chat and the game's chat become one (whispers stay
private), and the bot posts when a server is up, down or crashed, and who joins.

It runs on this PC and only connects outwards, so no port opens, and it answers only while HostPilot is open. The token stays in
`discord.json` in HostPilot's own folder: the panel never gets it back and problem reports leave it out. The bot only does anything in
a Discord where you linked a server, so somebody adding it elsewhere gets nothing. `/status` leaves the address out unless you
switch it on. Without a bot, a webhook can still post the news.

## Languages

The app and the phone page speak English, German, Spanish, French and Brazilian Portuguese. They follow the language of the
computer or phone, and **Appearance** has a list to pick another. What the server's console, the game's chat, the Discord bot,
invite pages and Windows notifications say is in English.

The translations are in `app/HostPilot/wwwroot/lang`, one file per language: the English text, and what it becomes. `{0}` is a
value, `<0>` a link or bold word, and `{1?s|}` writes the first part when value 1 is there and the second when it isn't.
`node build/texts.mjs` says what each language misses. To add one, copy a file, translate it, and add its code to `LANGUAGES` in
`words.js` and to the pages in `PhonePanel.cs`. A text without a translation shows in English.

## Reporting a problem

**Report a problem**, in the menu of the home page, writes a report: the version, this PC, and if you like one server's type,
mods and last lines. Names, addresses, passwords and keys that HostPilot knows are taken out, and you see and can change all of
it. HostPilot sends nothing: the button copies the report and opens GitHub in your browser, where you paste it.

## Updates

HostPilot updates itself from GitHub's releases. It compares the installer with the fingerprint GitHub publishes for it, and
doesn't run one that differs.

## Releasing

Push a tag like `v0.2.0` and `.github/workflows/release.yml` builds, tests and publishes the release. Or do it from a PC:
commit, then

```
.\build\release.ps1 -Version 0.2.0
```

It runs the tests, builds the versioned installer, tags, and publishes the GitHub release that installed copies
update from. HostPilot checks each update against the SHA-256 GitHub lists for it, and runs nothing that differs.

[docs/ROADMAP.md](docs/ROADMAP.md) has what comes next, step by step. [docs/PUBLISHING.md](docs/PUBLISHING.md) has the
website, winget and signing: ready, and waiting for a decision each.
