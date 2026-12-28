namespace HostPilot.Core;

/// <summary>Ready-made scripts for the Scripts page's gallery (Auto-MCS has a download library; these ship with the app).</summary>
public static class ScriptTemplates
{
    public sealed record Template(string Id, string Title, string Description, string Code, string Kind = "Everyday");

    public static readonly Template[] All =
    [
        new("welcome", "Welcome message", "Greets players by name when they join, and tells everyone.", """
            // Greets each player when they join.
            on('join', player => {
              player.title('Welcome!', `Have fun, ${player.name}`);
              server.say(`${player.name} joined the server`, 'yellow');
            });
            """),
        new("death-coords", "Death coordinates", "Tells a player where they died, so they can get their stuff back.", """
            // Whispers the death spot to the player who died.
            on('death', (player, killer, message) => {
              if (player.x == null) return;
              player.tell(`You died at ${Math.round(player.x)} ${Math.round(player.y)} ${Math.round(player.z)} (${player.dimension})`, 'red');
            });
            """),
        new("homes", "!sethome and !home", "Players save one home each and teleport back to it.", """
            // !sethome saves where you stand; !home takes you back. Stored across restarts.
            command('sethome', player => {
              if (player.x == null) return player.tell('Try again in a second.', 'red');
              store.set('home:' + player.name, { x: player.x, y: player.y, z: player.z, dimension: player.dimension });
              player.tell('Home saved!', 'green');
            }, { help: 'save your home here' });

            command('home', player => {
              const home = store.get('home:' + player.name);
              if (!home) return player.tell('Use !sethome first.', 'red');
              const command = `tp ${player.name} ${home.x} ${home.y} ${home.z}`;
              server.run(home.dimension ? `execute in ${home.dimension} run ${command}` : command);
              player.tell('Welcome home.', 'green');
            }, { help: 'teleport to your home' });
            """),
        new("clear-items", "Clear dropped items", "Every 10 minutes, warns then removes items lying on the ground (less lag).", """
            // Warns 30 seconds ahead, then clears dropped items. Great for busy farms.
            every(10, 'minutes', () => {
              server.say('Clearing dropped items in 30 seconds!', 'gold');
              after(30, () => {
                const result = server.run('kill @e[type=item]');
                server.log(result);
              });
            });
            """, "Upkeep"),
        new("restart-warn", "Restart countdown", "!restartsoon (owners) counts down in chat, then restarts.", """
            // Owners type !restartsoon to warn everyone and restart after a minute.
            command('restartsoon', player => {
              server.say('Server restarts in 60 seconds!', 'red');
              after(30, () => server.say('Restarting in 30 seconds…', 'red'));
              after(50, () => server.say('Restarting in 10 seconds…', 'red'));
              after(60, () => server.restart());
            }, { help: 'restart in a minute with warnings', ownerOnly: true });
            """, "Upkeep"),
        new("playtime", "Playtime rewards", "Gives online players a diamond every hour they play.", """
            // An hour of play = one diamond.
            every(1, 'hours', () => {
              for (const player of server.players) {
                player.give('minecraft:diamond', 1);
                player.tell('Thanks for playing! Here is a diamond.', 'aqua');
              }
            });
            """, "Rewards"),
        new("chat-filter", "Chat filter", "Warns players who use words you list, and kicks after three warnings.", """
            // Put the words you don't want in this list (lower case).
            const banned = ['badword1', 'badword2'];

            on('chat', (player, message) => {
              if (!banned.some(w => message.toLowerCase().includes(w))) return;
              const key = 'warnings:' + player.name;
              const count = (store.get(key, 0)) + 1;
              store.set(key, count);
              if (count >= 3) { store.set(key, 0); player.kick('Please keep the chat friendly.'); }
              else player.tell(`Please keep the chat friendly (warning ${count}/3).`, 'red');
            });
            """, "Moderation"),
        new("starter-kit", "First-join kit", "Gives brand-new players a small starter kit, once.", """
            // Gives each player a starter kit the very first time they join.
            on('join', player => {
              if (store.get('kit:' + player.name)) return;
              store.set('kit:' + player.name, true);
              player.give('minecraft:stone_sword');
              player.give('minecraft:bread', 16);
              player.give('minecraft:torch', 32);
              player.tell('Here is a starter kit. Good luck!', 'green');
            });
            """, "Rewards"),
        new("ai-bot", "AI chat bot", "A small AI on this PC (Ollama) that chats: \"@bot hi\" in chat, or \"!ai …\" for a private answer.", """
            // AI chat bot. It runs a small model on this PC with Ollama (free, no internet needed once downloaded).
            // The model only loads while someone is chatting and unloads a minute later.
            //   In chat:  @bot what should I build?   -> everyone sees the answer
            //   Private:  !ai how do I make a beacon?  -> only you see it
            const NAME = 'Bot';
            const MODEL = 'qwen2.5:0.5b';
            const PERSONALITY = `You are ${NAME}, a friendly helper in a Minecraft server for a group of friends.
            Answer in one or two short, casual sentences (under 200 characters). You know Minecraft well.
            If you don't know something, say so. Never pretend to be a player.`;

            const memory = {};   // the last few messages with each player
            const lastAsk = {};  // a short cooldown per player, so nobody can spam it

            function ask(player, question, reply) {
              const now = Date.now();
              if (now - (lastAsk[player.name] || 0) < 4000) return player.tell('Give me a few seconds…', 'gray');
              lastAsk[player.name] = now;
              const history = memory[player.name] = memory[player.name] || [];
              ai.ask(question, (answer, error) => {
                if (error) return player.tell(`${NAME} can't answer right now: ${error}`, 'red');
                history.push({ role: 'user', content: question }, { role: 'assistant', content: answer });
                while (history.length > 6) history.shift();
                reply(answer);
              }, { model: MODEL, system: PERSONALITY, history: history.slice(), maxWords: 50 });
            }

            on('chat', (player, message) => {
              const m = message.match(/^@bot\b[,:]?\s*(.*)$/i);
              if (m && m[1]) ask(player, m[1], answer => server.sayAs(NAME, answer));
            });

            command('ai', (player, args) => {
              if (args.length === 0) return player.tell('Ask me something: !ai how do I make a beacon?', 'gray');
              ask(player, args.join(' '), answer => player.tell(`[${NAME}] ${answer}`, 'aqua'));
            }, { help: 'ask the AI bot privately' });
            """),
        new("death-swap", "Death swap", "Everyone swaps places every few minutes. Set a trap before you swap. !deathswap starts it.", """
            // !deathswap (or !deathswap 3 for every 3 minutes) starts a round with everyone online. !stopswap ends it.
            // Last one alive wins. Works with Minecraft 1.17 and newer.
            let round = null;
            const alive = () => round.players.filter(name => server.player(name));

            function finish() {
              const left = alive();
              round = null;
              server.say(left.length === 1 ? `${left[0]} wins the death swap!` : 'The death swap is over.', 'gold');
            }

            function swap(mine) {
              if (round !== mine) return; // that round ended meanwhile
              const names = alive();
              if (names.length < 2) return finish();
              // A marker keeps each player's spot, in whichever dimension they are.
              names.forEach((name, i) => server.run(`execute at ${name} run summon minecraft:marker ~ ~ ~ {Tags:["hp_swap","hp_swap_${i}"]}`));
              names.forEach((name, i) => server.run(`tp ${name} @e[type=minecraft:marker,tag=hp_swap_${(i + 1) % names.length},limit=1]`));
              server.run('kill @e[type=minecraft:marker,tag=hp_swap]');
              server.say('Swapped!', 'red');
              plan(mine);
            }

            function plan(mine) {
              const wait = mine.minutes * 60;
              after(wait - 10, () => { if (round === mine) server.say('Swapping in 10 seconds!', 'yellow'); });
              after(wait, () => swap(mine));
            }

            command('deathswap', (player, args) => {
              if (round) return player.tell('A round is already going. !stopswap ends it.', 'red');
              const players = server.players.map(p => p.name);
              if (players.length < 2) return player.tell('You need at least two players.', 'red');
              round = { players, minutes: Math.min(30, Math.max(1, Number(args[0]) || 5)) };
              server.say(`Death swap! Everyone swaps places every ${round.minutes} minutes. Last one alive wins.`, 'gold');
              plan(round);
            }, { help: 'start a death swap (add the minutes, or 5)' });

            command('stopswap', () => { if (round) { round = null; server.say('The death swap was stopped.', 'gray'); } }, { help: 'stop the death swap' });

            on('death', player => {
              if (!round || !round.players.includes(player.name)) return;
              round.players = round.players.filter(name => name !== player.name);
              if (alive().length < 2) finish();
            });
            """, "Games"),
        new("item-race", "Item race", "Be the first to hold the item the game picks. First to three points wins. !itemrace starts it.", """
            // !itemrace starts: a random item is picked and the first player to hold one gets a point. !stoprace ends it.
            const items = ['cobblestone', 'oak_log', 'bread', 'iron_ingot', 'bucket', 'bow', 'feather', 'leather', 'bone', 'string',
              'clock', 'compass', 'shears', 'painting', 'bookshelf', 'campfire', 'flower_pot', 'white_bed', 'cake', 'rail', 'glass_bottle',
              'gold_ingot', 'lapis_lazuli', 'redstone', 'paper', 'item_frame', 'ladder', 'chest', 'bowl', 'flint_and_steel'];
            const goal = 3;
            let race = null;

            function next() {
              let item = race.item;
              while (item === race.item) item = items[Math.floor(Math.random() * items.length)];
              race.item = item;
              server.say(`Find this: ${item.replace(/_/g, ' ')}`, 'aqua');
            }

            command('itemrace', player => {
              if (race) return player.tell(`Already going. Find: ${race.item.replace(/_/g, ' ')}`, 'yellow');
              race = { points: {}, item: null };
              server.say(`Item race! The first to ${goal} points wins.`, 'gold');
              next();
            }, { help: 'start an item race' });

            command('stoprace', () => { if (race) { race = null; server.say('The item race was stopped.', 'gray'); } }, { help: 'stop the item race' });

            every(2, 'seconds', () => {
              if (!race) return;
              for (const player of server.players) {
                // "clear … 0" only counts, it takes nothing away.
                if (!/^Found/.test(server.run(`clear ${player.name} minecraft:${race.item} 0`))) continue;
                const points = race.points[player.name] = (race.points[player.name] || 0) + 1;
                server.say(`${player.name} found it! ${points} of ${goal}.`, 'green');
                if (points >= goal) { race = null; server.say(`${player.name} wins the item race!`, 'gold'); return; }
                return next();
              }
            });
            """, "Games"),
        new("manhunt", "Manhunt", "One player runs and tries to beat the game, the rest hunt them with a live compass. !manhunt Steve starts it.", """
            // !manhunt Steve makes Steve the runner. Hunters see how far away the runner is and in which direction.
            // The runner wins by killing the Ender Dragon; the hunters win when the runner dies. !stophunt ends it.
            // The live compass needs a Fabric server, where HostPilot knows where everyone is.
            let runner = null;
            const ways = ['south', 'south-west', 'west', 'north-west', 'north', 'north-east', 'east', 'south-east'];

            command('manhunt', (player, args) => {
              if (runner) return player.tell(`${runner} is already running. !stophunt ends it.`, 'red');
              const target = server.player(args[0] || player.name);
              if (!target) return player.tell(`${args[0]} isn't online.`, 'red');
              if (server.players.length < 2) return player.tell('You need at least one hunter too.', 'red');
              runner = target.name;
              server.say(`Manhunt! ${runner} has a 30 second head start.`, 'gold');
              for (const p of server.players) if (p.name !== runner) server.run(`effect give ${p.name} minecraft:slowness 30 6 true`);
            }, { help: 'start a manhunt: !manhunt runner' });

            command('stophunt', () => { if (runner) { runner = null; server.say('The manhunt was stopped.', 'gray'); } }, { help: 'stop the manhunt' });

            every(2, 'seconds', () => {
              const target = runner && server.player(runner);
              if (!target || target.x == null) return;
              for (const hunter of server.players) {
                if (hunter.name === runner || hunter.x == null) continue;
                let text = `${runner} is in another dimension`;
                if (hunter.dimension === target.dimension) {
                  const dx = target.x - hunter.x, dz = target.z - hunter.z;
                  const way = ways[Math.round((Math.atan2(-dx, dz) / Math.PI * 4 + 8)) % 8];
                  text = `${runner}: ${Math.round(Math.hypot(dx, dz))} blocks ${way}`;
                }
                server.run(`title ${hunter.name} actionbar ${JSON.stringify({ text, color: 'gold' })}`);
              }
            });

            on('death', player => {
              if (player.name !== runner) return;
              runner = null;
              server.say('The runner is down. The hunters win!', 'gold');
            });
            on('advancement', (player, title) => {
              if (player.name !== runner || title !== 'Free the End') return;
              runner = null;
              server.say(`${player.name} beat the game. The runner wins!`, 'gold');
            });
            """, "Games"),
        new("tpa", "!tpa: teleport to a friend", "Ask to teleport to someone; they answer with !yes. Requests run out after a minute.", """
            // !tpa Alex asks Alex; Alex types !yes to bring you over.
            const asks = {};
            command('tpa', (player, args) => {
              const to = args[0] && server.player(args[0]);
              if (!to || to.name === player.name) return player.tell('Type !tpa and the name of someone who is online.', 'red');
              const ask = asks[to.name] = { from: player.name };
              to.tell(`${player.name} wants to teleport to you. Type !yes to allow it.`, 'yellow');
              player.tell(`Asked ${to.name}.`, 'gray');
              after(60, () => { if (asks[to.name] === ask) delete asks[to.name]; });
            }, { help: 'ask to teleport to a player' });

            command('yes', player => {
              const ask = asks[player.name];
              if (!ask) return player.tell('Nobody is asking right now.', 'gray');
              delete asks[player.name];
              const from = server.player(ask.from);
              if (!from) return player.tell(`${ask.from} left.`, 'gray');
              from.teleportTo(player.name);
            }, { help: 'let someone teleport to you' });
            """, "Everyday"),
        new("warps", "!warp: named places", "Owners save places with !setwarp, everyone goes there with !warp.", """
            // Owners: !setwarp shop, !delwarp shop. Everyone: !warp lists them, !warp shop goes there.
            const key = name => String(name || '').toLowerCase();
            command('setwarp', (player, args) => {
              if (!args[0]) return player.tell('Type !setwarp and a name.', 'red');
              if (player.x == null) return player.tell('Try again in a second.', 'red');
              const warps = store.get('warps', {});
              warps[key(args[0])] = { x: player.x, y: player.y, z: player.z, dimension: player.dimension };
              store.set('warps', warps);
              player.tell(`Saved ${args[0]}.`, 'green');
            }, { help: 'save this place', ownerOnly: true });

            command('delwarp', (player, args) => {
              const warps = store.get('warps', {});
              delete warps[key(args[0])];
              store.set('warps', warps);
              player.tell('Removed.', 'gray');
            }, { help: 'remove a place', ownerOnly: true });

            command('warp', (player, args) => {
              const warps = store.get('warps', {});
              const to = warps[key(args[0])];
              if (!to) return player.tell(Object.keys(warps).length ? `Places: ${Object.keys(warps).join(', ')}` : 'No places yet.', 'yellow');
              const command = `tp ${player.name} ${to.x} ${to.y} ${to.z}`;
              server.run(to.dimension ? `execute in ${to.dimension} run ${command}` : command);
            }, { help: 'go to a saved place' });
            """, "Everyday"),
        new("daily", "Daily reward", "!daily gives a reward once a day, bigger the more days in a row.", """
            // One reward a day; the streak counts days in a row, up to seven.
            const today = () => Math.floor(Date.now() / 86400000);
            command('daily', player => {
              const last = store.get('daily:' + player.name, { day: 0, streak: 0 });
              if (last.day === today()) return player.tell('You already had today\'s reward. Come back tomorrow!', 'yellow');
              const streak = last.day === today() - 1 ? Math.min(last.streak + 1, 7) : 1;
              store.set('daily:' + player.name, { day: today(), streak });
              player.give('minecraft:iron_ingot', streak * 2);
              if (streak === 7) player.give('minecraft:diamond', 2);
              player.tell(`Day ${streak} in a row!`, 'green');
            }, { help: 'your daily reward' });
            """, "Rewards"),
        new("leaderboard", "Leaderboard", "Counts deaths, advancements and time played. !top shows the best, and it says who leads now and then.", """
            // !top shows the board: most time played, most advancements, fewest deaths per hour.
            const change = (name, what, by) => {
              const all = store.get('board', {});
              const mine = all[name] = all[name] || { minutes: 0, deaths: 0, advancements: 0 };
              mine[what] += by;
              store.set('board', all);
            };
            on('death', player => change(player.name, 'deaths', 1));
            on('advancement', player => change(player.name, 'advancements', 1));
            every(1, 'minutes', () => { for (const p of server.players) change(p.name, 'minutes', 1); });

            const best = (what, count) => Object.entries(store.get('board', {})).filter(([, v]) => v[what] > 0)
              .sort((a, b) => b[1][what] - a[1][what]).slice(0, count);
            command('top', player => {
              const show = (title, rows, say) => { player.tell(title, 'gold'); rows.forEach(([name, v], i) => player.tell(`${i + 1}. ${name}: ${say(v)}`, 'white')); };
              show('Time played', best('minutes', 5), v => `${(v.minutes / 60).toFixed(1)} hours`);
              show('Advancements', best('advancements', 5), v => v.advancements);
              show('Deaths', best('deaths', 5), v => v.deaths);
            }, { help: 'the best players' });

            every(1, 'hours', () => {
              const [lead] = best('minutes', 1);
              if (lead && server.players.length) server.say(`${lead[0]} has played the most: ${(lead[1].minutes / 60).toFixed(1)} hours. Type !top for the board.`, 'gold');
            });
            """, "Rewards"),
        new("vote-day", "Vote for day", "Half the players online type !day to skip the night. !sun clears the weather the same way.", """
            // Half of everyone online has to agree within a minute.
            const votes = {};
            function vote(player, what, run, done) {
              const now = votes[what] = votes[what] || { names: [] };
              if (!now.names.length) after(60, () => { if (votes[what] === now) delete votes[what]; });
              if (!now.names.includes(player.name)) now.names.push(player.name);
              const need = Math.ceil(server.players.length / 2);
              if (now.names.length < need) return server.say(`${player.name} votes for ${what}: ${now.names.length} of ${need}. Type !${what} to agree.`, 'yellow');
              delete votes[what];
              server.run(run);
              server.say(done, 'gold');
            }
            command('day', player => vote(player, 'day', 'time set day', 'Good morning!'), { help: 'vote to skip the night' });
            command('sun', player => vote(player, 'sun', 'weather clear', 'The sky clears.'), { help: 'vote for good weather' });
            """, "Everyday"),
        new("afk", "Kick idle players", "Players who stand still for 20 minutes are asked to come back, then make room.", """
            // Needs a Fabric server, where HostPilot knows where everyone stands. Owners are left alone.
            const limit = 20; // minutes
            const still = {};
            every(1, 'minutes', () => {
              for (const p of server.players) {
                if (p.x == null || p.isOwner) continue;
                const spot = `${Math.round(p.x)} ${Math.round(p.y)} ${Math.round(p.z)}`;
                const was = still[p.name];
                const minutes = was && was.spot === spot ? was.minutes + 1 : 0;
                still[p.name] = { spot, minutes };
                if (minutes === limit - 1) p.tell('You have not moved for a while. Move to stay online.', 'yellow');
                if (minutes >= limit) { delete still[p.name]; p.kick('You were away for a while. Come back any time!'); }
              }
            });
            on('leave', p => { delete still[p.name]; });
            """, "Moderation"),
        new("announce", "Announcements", "Says one of your messages every 20 minutes, in turn.", """
            // Write your own messages here.
            const messages = [
              'Type !help to see what you can do here.',
              'Be kind, have fun, and build something great.',
            ];
            let at = 0;
            every(20, 'minutes', () => {
              if (!server.players.length) return;
              server.say(messages[at % messages.length], 'aqua');
              at++;
            });
            """, "Upkeep"),
        new("report", "!report to the owner", "Players report a problem from the chat; owners see it right away, or when they join.", """
            // !report someone broke my house
            command('report', (player, args) => {
              const text = args.join(' ');
              if (!text) return player.tell('Type !report and what happened.', 'red');
              const where = player.x == null ? '' : ` at ${Math.round(player.x)} ${Math.round(player.y)} ${Math.round(player.z)}`;
              const line = `${player.name}${where}: ${text}`;
              const list = store.get('reports', []);
              list.push(line);
              store.set('reports', list.slice(-50));
              server.log(`Report from ${line}`);
              for (const p of server.players) if (p.isOwner) p.tell(`Report from ${line}`, 'red');
              player.tell('Thanks, the owner will see it.', 'green');
            }, { help: 'tell the owner about a problem' });

            command('reports', player => {
              const list = store.get('reports', []);
              player.tell(list.length ? 'Newest reports:' : 'No reports.', 'gold');
              list.slice(-5).forEach(line => player.tell(line, 'white'));
            }, { help: 'read the newest reports', ownerOnly: true });
            command('clearreports', player => { store.set('reports', []); player.tell('Cleared.', 'gray'); }, { help: 'clear the reports', ownerOnly: true });

            on('join', player => {
              const waiting = store.get('reports', []).length;
              if (player.isOwner && waiting) player.tell(`${waiting} reports are waiting. Type !reports to read them.`, 'yellow');
            });
            """, "Moderation"),
        .. FunScripts.All,
        new("blank", "Blank script", "An empty script with every event listed, to write your own.", """
            // HostPilot script. Events: start, ready, stop, join, leave, chat, death, advancement, output.
            // Docs: hover the "?" in the editor. Save with Ctrl+S; the script reloads right away.

            on('join', player => {
              // player.name, player.x/y/z, player.health, player.tell('hi'), player.give('minecraft:apple')
            });

            command('hello', (player, args) => {
              player.tell('Hello ' + player.name + '!');
            }, { help: 'say hello' });
            """, "Your own"),
    ];
}
