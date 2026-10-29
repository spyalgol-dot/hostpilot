namespace HostPilot.Core;

/// <summary>Ready-made scripts for the Scripts tab's gallery (Auto-MCS has a download library; these ship with the app).</summary>
public static class ScriptTemplates
{
    public sealed record Template(string Id, string Title, string Description, string Code);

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
              store.set('home:' + player.name, { x: player.x, y: player.y, z: player.z });
              player.tell('Home saved!', 'green');
            }, { help: 'save your home here' });

            command('home', player => {
              const home = store.get('home:' + player.name);
              if (!home) return player.tell('Use !sethome first.', 'red');
              player.teleport(home.x, home.y, home.z);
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
            """),
        new("restart-warn", "Restart countdown", "!restartsoon (owners) counts down in chat, then restarts.", """
            // Owners type !restartsoon to warn everyone and restart after a minute.
            command('restartsoon', player => {
              server.say('Server restarts in 60 seconds!', 'red');
              after(30, () => server.say('Restarting in 30 seconds…', 'red'));
              after(50, () => server.say('Restarting in 10 seconds…', 'red'));
              after(60, () => server.run('stop'));
            }, { help: 'restart in a minute with warnings', ownerOnly: true });
            """),
        new("playtime", "Playtime rewards", "Gives online players a diamond every hour they play.", """
            // An hour of play = one diamond.
            every(1, 'hours', () => {
              for (const player of server.players) {
                player.give('minecraft:diamond', 1);
                player.tell('Thanks for playing! Here is a diamond.', 'aqua');
              }
            });
            """),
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
            """),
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
            """),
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
        new("blank", "Blank script", "An empty script with every event listed, to write your own.", """
            // HostPilot script. Events: start, ready, stop, join, leave, chat, death, advancement, output.
            // Docs: hover the "?" in the editor. Save with Ctrl+S; the script reloads right away.

            on('join', player => {
              // player.name, player.x/y/z, player.health, player.tell('hi'), player.give('minecraft:apple')
            });

            command('hello', (player, args) => {
              player.tell('Hello ' + player.name + '!');
            }, { help: 'say hello' });
            """),
    ];
}
