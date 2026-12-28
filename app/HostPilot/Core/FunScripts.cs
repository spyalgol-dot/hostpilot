namespace HostPilot.Core;

/// <summary>
/// The ready-made scripts for playing together: they're in the gallery like the others, and <see cref="Fun"/> can switch
/// them on and start them with one press. None of them breaks a block. An id is also its file's name.
/// </summary>
public static class FunScripts
{
    public static readonly ScriptTemplates.Template[] All =
    [
        new("mayhem", "Mayhem", "Every few minutes everyone votes for a surprise: moon jumps, chicken rain, cake. Nothing breaks a block.", """
            // !mayhem starts: three surprises are put to a vote, again and again. Type 1, 2 or 3 in the chat. !stopmayhem ends it.
            // None of them breaks a block or brings anything dangerous. Works with Minecraft 1.13 and newer.
            const minutes = 4;  // between two votes
            const voting = 30;  // seconds to vote

            const everyone = command => { for (const p of server.players) server.run(command.replace('@', p.name)); };
            const effect = (name, seconds, power) => everyone(`effect give @ minecraft:${name} ${seconds} ${power} true`);
            const sweep = () => server.run('kill @e[type=minecraft:chicken,tag=hp_mayhem]');
            const surprises = [
              { name: 'Moon jumps', run: () => { effect('jump_boost', 60, 4); effect('slow_falling', 80, 0); } },
              { name: 'Super speed', run: () => effect('speed', 60, 4) },
              { name: 'Float away', run: () => { effect('levitation', 6, 1); effect('slow_falling', 45, 0); } },
              { name: 'Everyone glows', run: () => effect('glowing', 90, 0) },
              { name: 'Everyone is invisible', run: () => effect('invisibility', 45, 0) },
              { name: 'Slow motion', run: () => { effect('slowness', 20, 3); effect('resistance', 20, 3); } },
              { name: 'Nothing can hurt you', run: () => effect('resistance', 45, 4) },
              { name: 'Wobbly world', run: () => effect('nausea', 12, 0) },
              { name: 'Cake for everyone', run: () => everyone('give @ minecraft:cake 1') },
              { name: 'Free levels', run: () => everyone('xp add @ 5 levels') },
              { name: 'Chicken rain', run: () => {
                // They drop nothing and are gone after a minute.
                for (const p of server.players.slice(0, 10))
                  for (const [x, z] of [[2, 0], [-2, 0], [0, 2], [0, -2]])
                    server.run(`execute at ${p.name} run summon minecraft:chicken ~${x} ~12 ~${z} {Tags:["hp_mayhem"],DeathLootTable:"minecraft:empty"}`);
                after(60, sweep);
              } },
            ];

            let game = null, vote = null;

            function open(mine) {
              if (game !== mine) return;
              if (!server.players.length) { game = null; return; } // everyone went home
              const left = surprises.filter(s => s !== mine.last), choices = [];
              while (choices.length < 3) choices.push(left.splice(Math.floor(Math.random() * left.length), 1)[0]);
              vote = { choices, by: {} };
              server.say('What happens next? Type a number in the chat:', 'gold');
              choices.forEach((c, i) => server.say(`${i + 1}. ${c.name}`, 'yellow'));
              after(voting, () => close(mine));
            }

            function close(mine) {
              if (game !== mine || !vote) return;
              const votes = vote.choices.map((_, i) => Object.values(vote.by).filter(v => v === i).length);
              const best = vote.choices.filter((_, i) => votes[i] === Math.max(...votes)); // a tie is drawn
              const won = best[Math.floor(Math.random() * best.length)];
              vote = null;
              mine.last = won;
              server.say(`${won.name}!`, 'light_purple');
              won.run();
              after(minutes * 60, () => open(mine));
            }

            on('chat', (player, message) => {
              const n = Number(message.trim());
              if (!vote || !vote.choices[n - 1]) return;
              vote.by[player.name] = n - 1;
              player.tell(`You voted for: ${vote.choices[n - 1].name}`, 'green');
            });

            command('mayhem', player => {
              if (game) return player.tell('Mayhem is already on. !stopmayhem ends it.', 'red');
              if (!server.players.length) return player.tell('Nobody is online to play.', 'red');
              server.say('Mayhem is on!', 'light_purple');
              open(game = { last: null });
            }, { help: 'start mayhem: vote for surprises', ownerOnly: true });

            command('stopmayhem', () => { if (game) { game = vote = null; sweep(); server.say('Mayhem is over.', 'gray'); } }, { help: 'stop mayhem', ownerOnly: true });

            on('stop', () => { game = vote = null; });
            """, "Games"),
        new("secret-roles", "Secret roles", "One player is the traitor and only they know it. The others find out who, and vote. For three or more.", """
            // !secretroles starts with everyone online. One is the traitor, and only they know it.
            // The traitor wins by taking out the others; they win by voting the traitor out with !accuse Steve.
            // With four or more there's also a detective, who can !check one player. !stoproles ends it.
            const minutes = 20; // then the others win
            let round = null;

            const alive = name => round.alive.find(n => n.toLowerCase() === String(name || '').toLowerCase());

            function finish(text) {
              server.say(`${text} The traitor was ${round.traitor}.`, 'gold');
              round = null;
            }

            function out(name) {
              if (!round || !round.on || !alive(name)) return;
              round.alive = round.alive.filter(n => n !== name);
              delete round.votes[name];
              if (name === round.traitor) finish('The traitor is out. Everyone else wins!');
              else if (round.alive.length <= 2) finish('The traitor wins!');
              else server.say(`${round.alive.length} players are left.`, 'gray');
            }

            command('secretroles', player => {
              if (round) return player.tell('A round is already going. !stoproles ends it.', 'red');
              const names = server.players.map(p => p.name);
              if (names.length < 3) return player.tell('You need at least three players.', 'red');
              for (let i = names.length - 1; i > 0; i--) { const j = Math.floor(Math.random() * (i + 1)); [names[i], names[j]] = [names[j], names[i]]; }
              const mine = round = { alive: names, traitor: names[0], detective: names.length > 3 ? names[1] : null, votes: {}, on: false };
              server.say('Secret roles! One of you is the traitor. Put your best things in a chest: it counts in 60 seconds.', 'gold');
              for (const name of names) {
                const p = server.player(name);
                if (!p) continue;
                if (name === mine.traitor) { p.title('Traitor', 'Take out the others'); p.tell('You are the traitor. Take out the others without being caught.', 'red'); }
                else if (name === mine.detective) { p.title('Detective', 'Find the traitor'); p.tell('You are the detective. !check and a name tells you, once, if that player is the traitor.', 'aqua'); }
                else { p.title('Villager', 'Find the traitor'); p.tell('You are a villager. !accuse and a name votes a player out.', 'green'); }
              }
              after(60, () => { if (round === mine) { mine.on = true; server.say('The round is on. Trust nobody.', 'gold'); } });
              after(60 + minutes * 60, () => { if (round === mine) finish('Time is up. Everyone else wins!'); });
            }, { help: 'start a round of secret roles', ownerOnly: true });

            command('accuse', (player, args) => {
              if (!round || !round.on) return player.tell('There is no round right now.', 'gray');
              if (!alive(player.name)) return player.tell('You are out of this round.', 'gray');
              const who = alive(args[0]);
              if (!who || who === player.name) return player.tell('Type !accuse and the name of a player who is still in.', 'red');
              round.votes[player.name] = who;
              const votes = Object.values(round.votes).filter(v => v === who).length;
              const need = Math.floor(round.alive.length / 2) + 1;
              server.say(`${player.name} accuses ${who}: ${votes} of ${need} votes.`, 'yellow');
              if (votes < need) return;
              if (who !== round.traitor) server.say(`${who} was not the traitor, and is out.`, 'red');
              round.votes = {};
              out(who);
            }, { help: 'vote a player out (secret roles)' });

            command('check', (player, args) => {
              if (!round || !round.on || player.name !== round.detective || !alive(player.name)) return player.tell('Only the detective can do that, once, during a round.', 'gray');
              const who = alive(args[0]);
              if (!who || who === player.name) return player.tell('Type !check and the name of a player who is still in.', 'red');
              round.detective = null;
              player.tell(who === round.traitor ? `${who} is the traitor!` : `${who} is not the traitor.`, 'aqua');
            }, { help: 'the detective checks a player (secret roles)' });

            command('stoproles', () => { if (round) { round = null; server.say('The round was stopped.', 'gray'); } }, { help: 'stop the round of secret roles', ownerOnly: true });

            on('death', player => out(player.name));
            on('leave', player => out(player.name));
            on('stop', () => { round = null; });
            """, "Games"),
        new("vote-night", "Vote night", "Once a week, at your time, everyone votes for the game of the night and it starts by itself.", """
            // On this day at this time everyone votes for a game, and it starts by itself. !votenight does it right now.
            const day = 5;         // 0 is Sunday, 5 is Friday, 6 is Saturday. 7 is every day.
            const time = '20:00';  // this PC's clock
            // What can be voted for: the !command that starts it, and its name. Only the scripts you have switched on are offered.
            const games = [['mayhem', 'Mayhem'], ['secretroles', 'Secret roles'], ['deathswap', 'Death swap'], ['itemrace', 'Item race']];
            let vote = null;

            function open(tell) {
              const choices = games.filter(([name]) => server.commands.includes(name));
              if (vote) return tell('A vote is already going.');
              if (!choices.length) return tell('Switch on a game first, like Mayhem.');
              if (!server.players.length) return tell('Nobody is online to vote.');
              const mine = vote = { choices, by: {} };
              server.say('Vote night! What do we play? Type a number in the chat:', 'gold');
              choices.forEach(([, name], i) => server.say(`${i + 1}. ${name}`, 'yellow'));
              after(60, () => {
                if (vote !== mine) return;
                vote = null;
                const votes = choices.map((_, i) => Object.values(mine.by).filter(v => v === i).length);
                const best = choices.filter((_, i) => votes[i] === Math.max(...votes)); // a tie is drawn
                const [name, title] = best[Math.floor(Math.random() * best.length)];
                server.say(`Tonight we play: ${title}!`, 'light_purple');
                server.command(name);
              });
            }

            on('chat', (player, message) => {
              const n = Number(message.trim());
              if (!vote || !vote.choices[n - 1]) return;
              vote.by[player.name] = n - 1;
              player.tell(`You voted for: ${vote.choices[n - 1][1]}`, 'green');
            });

            command('votenight', player => open(text => player.tell(text, 'red')), { help: 'vote for a game now', ownerOnly: true });

            const [hour, minute] = time.split(':').map(Number);
            every(1, 'minutes', () => {
              const now = new Date();
              if (day !== 7 && now.getDay() !== day) return;
              const left = hour * 60 + minute - (now.getHours() * 60 + now.getMinutes());
              const once = (what, run) => { const key = `votenight:${what}`; if (store.get(key) !== now.toDateString()) { store.set(key, now.toDateString()); run(); } };
              if (left > 5 && left <= 15 && server.players.length) once('soon', () => server.say(`Vote night starts at ${time}. Tell your friends!`, 'gold'));
              if (left <= 0 && left > -5 && server.players.length) once('done', () => open(text => server.log(text)));
            });
            on('stop', () => { vote = null; });
            """, "Games"),
        new("bounties", "Bounties", "Players put diamonds on each other's heads. Whoever takes that player out gets them.", """
            // !bounty Steve 5 puts 5 of your diamonds on Steve. Whoever takes Steve out gets them.
            // !bounties lists them all, !nobounty Steve takes yours back.
            const item = 'diamond', most = 64;
            const plural = n => `${n} ${item}${n === 1 ? '' : 's'}`;

            command('bounty', (player, args) => {
              const target = args[0] && server.player(args[0]);
              const count = Number(args[1] || 1);
              if (!target || target.name === player.name) return player.tell('Type !bounty, the name of another player who is online, and how many.', 'red');
              if (!Number.isInteger(count) || count < 1 || count > most) return player.tell(`Put 1 to ${most} on somebody.`, 'red');
              const list = store.get('bounties', []);
              if (list.filter(b => b.by === player.name).length >= 5) return player.tell('You already have five bounties. !nobounty takes one back.', 'red');
              // "clear … 0" only counts.
              const has = /^Found (\d+)/.exec(server.run(`clear ${player.name} minecraft:${item} 0`));
              if (!has || Number(has[1]) < count) return player.tell(`You don't have ${plural(count)}.`, 'red');
              const took = /^Removed (\d+)/.exec(server.run(`clear ${player.name} minecraft:${item} ${count}`));
              if (!took) return player.tell('That did not work. Nothing was taken.', 'red');
              list.push({ on: target.name, by: player.name, count: Number(took[1]) });
              store.set('bounties', list);
              const total = list.filter(b => b.on === target.name).reduce((sum, b) => sum + b.count, 0);
              server.say(`${player.name} put a bounty on ${target.name}. It is worth ${plural(total)} now!`, 'gold');
            }, { help: 'put diamonds on a player: !bounty Steve 5' });

            command('bounties', player => {
              const totals = {};
              for (const b of store.get('bounties', [])) totals[b.on] = (totals[b.on] || 0) + b.count;
              const rows = Object.entries(totals).sort((a, b) => b[1] - a[1]).slice(0, 10);
              player.tell(rows.length ? 'Bounties:' : 'No bounties right now.', 'gold');
              rows.forEach(([name, count]) => player.tell(`${name}: ${plural(count)}`, 'white'));
            }, { help: 'who has a bounty' });

            command('nobounty', (player, args) => {
              const list = store.get('bounties', []);
              const mine = b => b.by === player.name && b.on.toLowerCase() === String(args[0] || '').toLowerCase();
              const back = list.filter(mine).reduce((sum, b) => sum + b.count, 0);
              if (!back) return player.tell('Type !nobounty and the name you put one on.', 'red');
              store.set('bounties', list.filter(b => !mine(b)));
              player.give(`minecraft:${item}`, back);
              player.tell(`You have your ${plural(back)} back.`, 'green');
            }, { help: 'take your bounty back' });

            on('death', (player, killer) => {
              if (!killer || killer.name === player.name) return;
              const list = store.get('bounties', []);
              const won = list.filter(b => b.on === player.name).reduce((sum, b) => sum + b.count, 0);
              if (!won) return;
              store.set('bounties', list.filter(b => b.on !== player.name));
              killer.give(`minecraft:${item}`, won);
              server.say(`${killer.name} collected the bounty on ${player.name}: ${plural(won)}!`, 'gold');
            });
            """, "Together"),
        new("world-quests", "World quests", "A goal for everyone together, like catching 40 fish. A new one comes the day after, and everyone who helped gets a diamond.", """
            // Minecraft itself counts what everyone does, and HostPilot looks once a minute. !quest shows how far you are.
            // Everyone who helped gets the prize, also those who come back later. Owners can skip one with !newquest.
            const prize = 'diamond';
            const quests = [ // what Minecraft counts, how it's said (# is the number), and how many for each player online
              ['minecraft.custom:minecraft.fish_caught', 'Catch # fish', 8],
              ['minecraft.custom:minecraft.mob_kills', 'Defeat # mobs', 40],
              ['minecraft.custom:minecraft.animals_bred', 'Breed # animals', 10],
              ['minecraft.custom:minecraft.traded_with_villager', 'Trade # times with villagers', 10],
              ['minecraft.custom:minecraft.jump', 'Jump # times', 500],
              ['minecraft.custom:minecraft.enchant_item', 'Enchant # items', 3],
              ['minecraft.crafted:minecraft.bread', 'Bake # loaves of bread', 24],
              ['minecraft.crafted:minecraft.torch', 'Make # torches', 64],
              ['minecraft.mined:minecraft.stone', 'Mine # blocks of stone', 300],
            ];
            const today = () => new Date().toDateString();
            const sum = quest => Object.values(quest.by).reduce((all, n) => all + n, 0);

            function begin() {
              const last = store.get('quest');
              const left = quests.filter(q => !last || q[0] !== last.kind);
              const [kind, text, each] = left[Math.floor(Math.random() * left.length)];
              const goal = each * Math.max(2, server.players.length);
              server.run('scoreboard objectives remove hp_quest');
              server.run(`scoreboard objectives add hp_quest ${kind}`);
              store.set('quest', { kind, text: text.replace('#', goal), goal, by: {}, half: false, done: null });
              server.say(`New world quest: ${text.replace('#', goal)}, all together. !quest shows how far you are.`, 'gold');
            }

            function look() {
              if (!server.players.length) return;
              const quest = store.get('quest');
              if (!quest || quest.done) { if (!quest || quest.done !== today()) begin(); return; }
              for (const p of server.players) {
                const has = / has (\d+) /.exec(server.run(`scoreboard players get ${p.name} hp_quest`));
                if (has) quest.by[p.name] = Number(has[1]);
              }
              const now = sum(quest);
              if (now >= quest.goal) {
                quest.done = today();
                const helped = Object.keys(quest.by).filter(name => quest.by[name] > 0);
                store.set('questprizes', [...store.get('questprizes', []), ...helped].slice(-200));
                server.say(`World quest done: ${quest.text}! Thanks to ${helped.join(', ')}.`, 'gold');
                for (const p of server.players) pay(p);
              } else if (!quest.half && now * 2 >= quest.goal) {
                quest.half = true;
                server.say(`Halfway there: ${quest.text}.`, 'yellow');
              }
              store.set('quest', quest);
            }

            function pay(player) {
              const owed = store.get('questprizes', []);
              const count = owed.filter(name => name === player.name).length;
              if (!count) return;
              store.set('questprizes', owed.filter(name => name !== player.name));
              player.give(`minecraft:${prize}`, count);
              player.tell('Your prize for the world quest. Thank you!', 'green');
            }

            every(1, 'minutes', look);
            on('join', player => after(5, () => { const back = server.player(player.name); if (back) pay(back); }));

            command('quest', player => {
              const quest = store.get('quest');
              if (!quest) return player.tell('The first quest comes in a minute.', 'gray');
              if (quest.done) return player.tell(`Done: ${quest.text}. The next one comes tomorrow.`, 'green');
              player.tell(`${quest.text}: ${sum(quest)} of ${quest.goal}. You did ${quest.by[player.name] || 0}.`, 'yellow');
            }, { help: 'the world quest and how far you are' });
            command('newquest', player => { if (server.players.length) begin(); else player.tell('Nobody is online to play.', 'red'); }, { help: 'skip to another world quest', ownerOnly: true });
            """, "Together"),
        new("trophies", "Trophies", "Your server's own achievements: Nine lives, Night owl, Full house. !trophies shows them, and the panel has a trophy room.", """
            // !trophies shows yours, !trophies Steve shows Steve's. HostPilot's Fun box lists everyone's.
            const trophies = {
              first: ['First steps', 'join for the first time'],
              back: ['Regular', 'play on seven different days'],
              owl: ['Night owl', 'play between 2 and 5 in the night'],
              house: ['Full house', 'be online with three others'],
              ouch: ['Ouch', 'die for the first time'],
              lives: ['Nine lives', 'die nine times'],
              duel: ['Duelist', 'win a fight against a player'],
              curious: ['Curious', 'earn 10 advancements'],
              explorer: ['Explorer', 'earn 40 advancements'],
              five: ['Settled in', 'play for 5 hours'],
              fifty: ['Part of the furniture', 'play for 50 hours'],
            };

            function change(name, run) {
              const all = store.get('trophies', {});
              const p = all[name] = all[name] || { days: 0, day: '', minutes: 0, deaths: 0, wins: 0, advancements: 0, won: {} };
              const win = id => {
                if (p.won[id]) return;
                p.won[id] = new Date().toISOString().slice(0, 10);
                server.say(`${name} won a trophy: ${trophies[id][0]} (${trophies[id][1]})`, 'gold');
              };
              run(p, win);
              store.set('trophies', all);
            }

            on('join', player => change(player.name, (p, win) => win('first')));
            on('death', (player, killer) => {
              change(player.name, (p, win) => { p.deaths++; win('ouch'); if (p.deaths >= 9) win('lives'); });
              if (killer && killer.name !== player.name) change(killer.name, (p, win) => { p.wins++; win('duel'); });
            });
            on('advancement', player => change(player.name, (p, win) => {
              p.advancements++;
              if (p.advancements >= 10) win('curious');
              if (p.advancements >= 40) win('explorer');
            }));
            every(1, 'minutes', () => {
              const online = server.players, now = new Date(), day = now.toDateString(), hour = now.getHours();
              for (const player of online) change(player.name, (p, win) => {
                p.minutes++;
                if (p.day !== day) { p.day = day; p.days++; }
                if (p.days >= 7) win('back');
                if (hour >= 2 && hour < 5) win('owl');
                if (online.length >= 4) win('house');
                if (p.minutes >= 300) win('five');
                if (p.minutes >= 3000) win('fifty');
              });
            });

            command('trophies', (player, args) => {
              const all = store.get('trophies', {});
              const name = Object.keys(all).find(n => n.toLowerCase() === String(args[0] || player.name).toLowerCase());
              const won = name ? Object.keys(all[name].won).filter(id => trophies[id]) : [];
              player.tell(won.length ? `${name} has ${won.length} of ${Object.keys(trophies).length} trophies:` : 'No trophies yet.', 'gold');
              won.forEach(id => player.tell(`${trophies[id][0]}: ${trophies[id][1]}`, 'white'));
              const next = Object.keys(trophies).find(id => !won.includes(id));
              if (next && name === player.name) player.tell(`Still to win: ${trophies[next][0]} (${trophies[next][1]})`, 'gray');
            }, { help: 'your trophies, or those of a player' });
            """, "Together"),
    ];
}
