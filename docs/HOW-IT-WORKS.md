# HostPilot + Scarlett: how it works

**HostPilot** is a Windows app for hosting Minecraft servers for a group of friends. It replaced Auto-MCS for us: create or import a server, start it, and manage everything from one window: players, inventories, mods, backups, chat and performance.

**Scarlett** is an AI player who joins the server and plays with us. She takes orders in chat ("scar chop some trees", "scar come here"), chats like a normal player, and when nobody needs her she lives her own survival life: tools, a house, iron, diamonds.

Both run on the host's PC, and both were built to stay light so the host can play at the same time.

---

## The big picture

```
 HostPilot window (WPF + WebView2)          friends, over Tailscale
          │                                         │
          ▼                                         ▼
 HostPilot backend  ──── RCON + log tail ────►  Minecraft server (Fabric 26.3)
 (ASP.NET Core, 127.0.0.1 only)                     │
          ▲                                         │ HostPilot Link mod
          └────────── WebSocket (live data) ◄───────┘
          │
          ├── starts/stops ──►  Scarlett (a second, minimized Minecraft client)
          │                          │
          └── /bot-ai proxy ◄────────┘──►  Ollama (small AI model on this PC)
```

- The **window** is just a web page (HTML + JavaScript) shown in WebView2. Close it and HostPilot keeps running in the tray as a small background process, about 13 MB.
- The **backend** is a local web server that only listens on this PC. It starts each Minecraft server as its own process and talks to it through RCON (the server's remote console) and its log file.
- **HostPilot Link** is our own server-side mod. It connects back to HostPilot and streams live data: who's online, where they are, their health and inventory, chat, whispers and server performance.
- **Friends connect over Tailscale** by default, a private network between our PCs, so there's no port forwarding and the server isn't open to the internet. Each server can instead use playit.gg, ZeroTier, Radmin VPN or UPnP router ports (see the README).

## HostPilot

**Built with:** C# on .NET 8 (WPF + WebView2 for the window, ASP.NET Core for the backend), Preact for the panel (no build step), Java for the Link mod (Fabric), xUnit for tests, and an NSIS installer. Updates come from GitHub Releases, and the app updates itself.

**Running servers**
- Servers run as separate Java processes. If HostPilot restarts or updates, it re-attaches to them, so friends don't get kicked.
- Crashed servers restart by themselves (up to 3 times in 10 minutes).
- **Sleep when empty:** after a few minutes with nobody online, the server stops to free its memory. A tiny listener answers the server list ("asleep, join to wake it") and starts the server when someone joins.
- Java is tuned for a PC that's also gaming: normal CPU priority, a small starting heap, and unused memory handed back to Windows.

**What it does**
- Create Fabric, Paper, Purpur, NeoForge, Forge or Vanilla servers, or move one in from Aternos, Realms, another host or Auto-MCS; one-click mods, plugins and modpacks from Modrinth. Player data and the performance check need Fabric, because they work through the Link mod; on the others, chat, joins and leaves come from the log.
- Players: live list with ping, see and edit inventories and ender chests, teleport, heal, kick and ban, and inventory snapshots with one-click restore.
- Chat tab with whispers and every command players run, with an option to hide owners' commands from other players.
- Invite a friend: a message or a page with every step for joining that server.
- **Scripts:** small JavaScript scripts (like amscript) for welcome messages, `!home`, playtime rewards, a chat filter and more, run in a sandbox.
- Backups on a schedule with an optional second copy in a cloud folder or on another drive, a daily restart schedule, world import/export, and a red "danger zone" for resetting the Nether/End or deleting a server.
- **Shared worlds:** friends you allow can host the same world on their own PC when yours is off. It is kept in a cloud folder or storage bucket the group brings; HostPilot gets the newest version before a start and sends it back after a stop.
- **Phone and helpers:** a second, much smaller web server for people on your list. It starts only when someone is on it, listens only on VPN addresses (and the home network if you tick it), and offers status, chat and a short list of actions by role. The full panel stays on 127.0.0.1.
- **Why is it laggy?** While a server runs, the top of Overview says in plain words whether it keeps up. If not, it names the likely side (the server, this PC, your internet or one friend's connection), likeliest first, with a button for what HostPilot can fix: heavy settings, speed-up mods, a direct path for relayed friends. Paper, Forge and the rest are judged by the "Can't keep up!" lines in their log.
- **Performance check:** spots settings that cause lag (huge view distance, disk-waiting chunk saves, conflicting mods, too much memory) and fixes each with one click, plus "restart with a 30 s warning".
- **TLauncher players:** offline mode limited to Tailscale, with each name locked to the friend's own Tailscale account so nobody can log in as someone else. Skins still show (SkinRestorer), and switching modes moves everyone's progress to their new player ID.
- **Other games:** Valheim, Palworld, Satisfactory, Enshrouded and 7 Days to Die dedicated servers, downloaded with SteamCMD, with start/stop, crash restarts, the log as console, backups and schedules. The mod-based features stay Minecraft-only.
- **Connection insights:** shows who's connected directly and who goes through a relay, and why.

## Scarlett

**Built on Autopilot**, a client-side Fabric mod (Java) that can play Minecraft by itself:
- its own **A\* pathfinder**: walking, jumping, climbing, ladders, swimming, building steps, digging through;
- a **task runner** for mining, ore hunting, chopping trees, farming, fishing, crafting through the recipe book, smelting, and **building from blueprints**, block by block in survival;
- **combat**: crits, shield blocking, dodging creepers, and a **bow** that predicts the arrow's arc;
- **survival**: eating, healing up, a water-bucket clutch on big falls, a totem in the off hand, and getting itself unstuck.

**Scarlett herself** is a second, separate jar on top of Autopilot, running in her own minimized Minecraft client:
- **Understanding chat:** first a fast rule layer that understands orders anywhere in a sentence, even with typos. Everything else goes to a **small local AI** (Qwen 2.5, 1.5B, through Ollama). It answers in strict JSON (`say`, `action`, `arg`) and can only pick from a fixed list of actions, so it can never run commands.
- **Who's in charge:** only three trusted players can give real orders. Everyone else can chat, play games with her, and ask simple things. She never says coordinates, in chat or in whispers.
- **Her own life:** wood → stone tools → food → her own house → iron gear → a bed → diamonds → chores. She also builds from a library of buildings when asked.
- **Fun:** whispers, jokes, trivia with points, rock-paper-scissors, the 8-ball, a daily challenge, hide and seek, dancing, gifts, and greeting people when they join.
- **Light:** she doesn't draw the world or play sound and runs on the integrated graphics, at about 1.3 GB.

**HostPilot looks after her**
- Her game only runs while a real player is online. It starts when someone joins and closes after a few minutes alone, so the server can still sleep.
- Her AI only loads when the PC has the memory for it. Otherwise she says her brain is busy and still follows plain orders. If memory runs low, the AI is unloaded first and her game is closed before anything else.
- HostPilot tells her where players are, so "come to me" works from anywhere.

## Testing

- **HostPilot:** 32 automated tests covering scripts, the AI bridge, RCON, player-ID moves, the performance check, the Bot rules and more.
- **Autopilot/Scarlett:** automated in-game tests that start a real Minecraft client and check it can swim, chop, mine, build, fight and follow chat orders, plus an AI evaluation set of real chat lines.

## The code

| Project | Language | Size |
|---|---|---|
| HostPilot app + panel | C#, JavaScript | ~11,500 lines |
| HostPilot Link (server mod) | Java (Fabric) | part of the above |
| Autopilot + Scarlett | Java (Fabric) | ~19,700 lines (Scarlett ~3,800) |

- HostPilot builds with `dotnet test`, then `build/release.ps1` for the installer.
- Autopilot builds with `gradlew build`, and Scarlett's jar with `gradlew botJar` (JDK 25).
