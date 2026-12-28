# Roadmap

Goal: make HostPilot the best way to play with friends. "Your world, your friends, your story."

## Where it stands

- **Built:** steps 1 to 5 and 9 to 12, and from step 13 passing the host to a friend's PC. For 11 and 12, the parts their
  pull requests name.
- **Waitlisted, until the owner picks one:** step 6 (living island), step 7 (story extras), step 8 (share the fun) and the
  rest of step 13 (player page, game night button, seasons, welcome tour).

## How we work

- One step at a time, each as one pull request. The owner decides when to merge, tag, release and start the next step.
- Before each step, check what the app already has and build on it. If a step is too big, do the smallest useful version.
- Anything with a new look gets one quick mock-up first, and waits for an OK.
- Everything runs locally and stays fast: no work while idle, no lag for the game, and it works without AI.
- Chat, console lines, names, mods, setups and links from other people are untrusted: check them, limit their size, show
  them as plain text. Nothing the AI writes may run until the owner has seen it and said yes.
- Anything risky happens on a copy or after a backup. No chat, IP addresses, coordinates or keys in anything shared.
- Add tests, match the app's look, and put new texts in all 4 translations.

## Step 2: Story notes

Save one small line per event for each Minecraft server: start, stop, join, leave, death, advancement.
`ServerInstance.cs` already sees these (around lines 1013-1018), and so does the Link mod: record each only once. One file
per month, damaged lines skipped, never disturb the server. A setting to turn it off, and a delete button that asks first.

## Step 3: History book

A Story page with one chapter per day played, made from ready-made sentences. Merge boring events, highlight firsts. Then
an optional AI storyteller (epic, funny, pirate, news) using the local AI: it writes once after the server stops, and
names, numbers and dates come only from the notes. Players can be left out.

## Step 4: Chaos, the Assistant

The Assistant inside the HostPilot app (sparkle button, bottom left) is now called "Chaos", with a small face and a
slightly cheeky tone. Build on `Core/AssistantActions.cs`: keep its fixed list, its checks and its "nothing runs until the
host presses the button" rule.

- **a) Open things:** "where do I change the difficulty?" opens the right page and highlights the setting. Reuse the Ctrl+K
  command list. No confirmation needed.
- **b) New actions:** give items (reuse `Core/Gifts.cs`), teleport a player to a player or spawn, change the theme, open a
  backup to restore. Common requests must work without AI, like today.
- **c) Other commands:** Chaos may suggest one console command. Show the exact command and what it does, and run it only
  after the host's OK. Check it in code against a list of allowed commands. Refuse op, deop, ban, pardon, whitelist off,
  stop, execute, function and plugin permission commands.
- **d) Several steps** ("get ready for game night"): show the whole plan, one OK, stop at the first error. Back up first if
  it changes many blocks.
- **e) "Always allow"** can be switched on for each safe action, off by default. Never for c).
- **f) A list** of everything Chaos did, with Undo where possible.

Tests: tricks written in chat can't cause an action, forbidden commands are refused in every spelling (minecraft:op, /op,
capitals, extra spaces), and nothing in b), c) or d) runs without an OK or an "always allow" the host switched on.

If it's too big for one pull request, a) and b) come first.

## Step 5: One link to join

A friend opens one link and gets the right game version, mods and address with as few steps as possible. Build on the
existing invite and mod sync. Downloads come only from Modrinth or the host, and are checked and shown first.

## Step 6: Living island

The islands on Home grow with the real world. Weather shows health: storms for lag, fireworks for big moments. Tiny players
while friends are online. No drawing work while hidden, and respect reduced motion.

## Step 7: Story extras

Character pages with titles and rivals, "Previously on...", On this day, chapter covers, legends and named eras, quotes,
bookshelf, final chapter with credits.

## Step 8: Share the fun

Weekly recap and yearly Wrapped as pictures, clip cards for big moments, Discord posts, PDF storybook. Posting anywhere is
off until the owner turns it on.

## Step 9: Share your setup

One file or code with server type, version, Modrinth add-ons, allowed settings and scripts. Never the world, players or
secrets. Scripts arrive switched off. Always makes a new server.

## Step 10: Say it, get it

Describe a server to Chaos in words; it shows a plan with mods and settings, and makes it after an OK. Only add-ons that
really exist on Modrinth for that version.

## Step 11: Hosting that fixes itself

Undo for every change, updates tested on a copy first, find the bad mod by testing halves on a copy, server doctor with
"Fix it", lag detective, phone alerts, practice world.

## Step 12: Fun in the game

Mayhem button with votes (nothing that destroys builds), event nights, vote night, world quests, secret roles, bounties,
achievements and a trophy room.

## Step 13: Play together

Player page for friends who don't host, game night button for all games, pass the host to a friend's PC (never two copies
running at once), seasons, welcome tour.

## Later

- **Chaos:** in-game "!chaos" questions, voice, speaking up first when something is wrong.
- **AI:** Game Master, talking villagers, prophecies, a boss that learns, simple item and rule maker, mod matchmaker.
- **Worlds:** parallel worlds, linked worlds, world time machine, old worlds leaving legends in new ones, dream nights,
  real-world sync, live map.
- **Story:** photo album, newspaper, museum, memorials, time capsules, in-game book, story map, death replays, timelapse,
  trailer, audiobook, friendship graph, cliffhangers, alternate endings.
- **Social:** server vs server, villain of the week, secret achievements, bets with in-game items, "we miss you" messages.
- **App:** 5-minute first start, desktop widget, TV mode, sounds, holiday surprises, Bedrock friends, kid-safe mode, smart
  schedule, one-click PC move, grief detective, community add-ons, public roadmap with votes.
