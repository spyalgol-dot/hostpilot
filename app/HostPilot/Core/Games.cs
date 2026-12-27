using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace HostPilot.Core;

/// <summary>One port a game listens on: the server's port plus Offset, over "udp" or "tcp".</summary>
public sealed record GamePort(int Offset, string Proto, string What);

/// <summary>What HostPilot needs to set up and run one game. Values come from the server's hostpilot.json.</summary>
public sealed record GameSetup(string Dir, string Name, int Port, string? Password, int MaxPlayers, int ConsolePort);

/// <summary>
/// A game HostPilot can host besides Minecraft. These get the basics: download and update (SteamCMD), start and
/// stop, the console (the game's own log file), backups of the save folder, crash restarts, Discord and the ways
/// for friends to connect. Players, mods, chat, scripts and the Bot stay Minecraft-only.
/// </summary>
public sealed record GameDef(string Id, string Name, int SteamAppId, int DefaultPort, GamePort[] Ports)
{
    /// <summary>Relative to the server folder.</summary>
    public string Exe { get; init; } = "";
    public Func<GameSetup, IEnumerable<string>> Args { get; init; } = _ => [];
    /// <summary>Custom servers: the command line as typed, placeholders filled (CustomServers.FillArgs); used instead of Args.</summary>
    public string? ArgLine { get; init; }
    /// <summary>Custom servers without a log of their own: HostPilot saves what the program prints to LogFile.</summary>
    public bool CaptureOutput { get; init; }
    public Dictionary<string, string> Env { get; init; } = [];
    /// <summary>The log file the console follows (relative), written fresh by the game on every start.</summary>
    public string? LogFile { get; init; }
    /// <summary>A log line that means friends can join; without one the server counts as up once it has run a minute.</summary>
    public string? ReadyText { get; init; }
    /// <summary>The folder backups keep (relative). Null: the game saves outside its folder and keeps its own autosaves.</summary>
    public string? SaveDir { get; init; }
    /// <summary>Commands and stop go over the game's localhost telnet console (7 Days to Die); otherwise stop is Ctrl+C.</summary>
    public bool TelnetConsole { get; init; }
    /// <summary>Writes the game's own config before every start (name, port, password, players).</summary>
    public Action<GameSetup>? Prepare { get; init; }
    /// <summary>Settings the game won't take: returns what's wrong, in words, or null.</summary>
    public Func<GameSetup, string?> Check { get; init; } = _ => null;
    public bool NeedsPassword { get; init; }
    /// <summary>Which playit.gg tunnel to pick for it, or null when playit's free plan has no tunnel type for it.</summary>
    public string? PlayitTunnel { get; init; }
    /// <summary>One or two sentences shown when creating it.</summary>
    public string Notes { get; init; } = "";

    public IEnumerable<(int port, string proto, string what)> PortsFor(int basePort) =>
        Ports.Select(p => (basePort + p.Offset, p.Proto, p.What));
}

public static class Games
{
    public const string Minecraft = "minecraft";
    public const string Custom = "custom";
    /// <summary>One address for several Minecraft servers: <see cref="Core.Lobby"/>.</summary>
    public const string Lobby = "lobby";

    static readonly GameDef[] _all =
    [
        new(Minecraft, "Minecraft (Java)", 0, 25565, [new(0, "tcp", "game")])
        {
            PlayitTunnel = "Minecraft Java",
            Notes = "Fabric, Paper, Purpur, NeoForge, Forge and Vanilla servers. Players, items, chat and performance work on all of them; the Bot and scripts that touch blocks need Fabric 26.3.",
        },
        new("valheim", "Valheim", 896660, 2456, [new(0, "udp", "game"), new(1, "udp", "query")])
        {
            Exe = "valheim_server.exe",
            // start_headless_server.bat sets this so the server finds Steam's networking.
            Env = new() { ["SteamAppId"] = "892970" },
            Args = s =>
            [
                "-nographics", "-batchmode", "-name", s.Name, "-port", s.Port.ToString(), "-world", "Dedicated",
                "-password", s.Password ?? "", "-public", "0",
                "-savedir", Path.Combine(s.Dir, "saves"), "-logFile", Path.Combine(s.Dir, "hostpilot-server.log"),
            ],
            LogFile = "hostpilot-server.log",
            ReadyText = "Game server connected",
            SaveDir = "saves",
            NeedsPassword = true,
            Check = s => s.Password is not { Length: >= 5 } ? "Valheim needs a password of at least 5 characters."
                : s.Name.Contains(s.Password, StringComparison.OrdinalIgnoreCase) ? "Valheim won't start if the password is part of the server name." : null,
            PlayitTunnel = "Valheim",
            Notes = "Friends join with Join IP in Valheim's server list. The world saves every 30 minutes and when you stop it here.",
        },
        new("palworld", "Palworld", 2394010, 8211, [new(0, "udp", "game")])
        {
            // What PalServer.exe starts; running it directly lets HostPilot see when it stops.
            Exe = @"Pal\Binaries\Win64\PalServer-Win64-Shipping-Cmd.exe",
            Args = s => ["Pal", $"-port={s.Port}", $"-players={s.MaxPlayers}", "-log"],
            LogFile = @"Pal\Saved\Logs\Pal.log",
            SaveDir = @"Pal\Saved",
            Prepare = PreparePalworld,
            PlayitTunnel = "Palworld",
            Notes = "Friends join with \"Join Multiplayer Game\" and the address. Other settings are in Pal\\Saved\\Config\\WindowsServer\\PalWorldSettings.ini (Files tab).",
        },
        new("satisfactory", "Satisfactory", 1690800, 7777,
            [new(0, "udp", "game"), new(0, "tcp", "server API"), new(1111, "tcp", "reliable messaging")])
        {
            Exe = @"Engine\Binaries\Win64\FactoryServer-Win64-Shipping-Cmd.exe",
            Args = s => ["FactoryGame", $"-Port={s.Port}", $"-ReliablePort={s.Port + 1111}", "-log", "-unattended"],
            LogFile = @"FactoryGame\Saved\Logs\FactoryGame.log",
            // Saves go to %LOCALAPPDATA%\FactoryGame\Saved\SaveGames\server, with the game's own rotating autosaves.
            SaveDir = null,
            Notes = "After the first start, add it in the game's Server Manager to name it and set the admin password.",
        },
        new("enshrouded", "Enshrouded", 2278520, 15637, [new(0, "udp", "query")])
        {
            Exe = "enshrouded_server.exe",
            LogFile = @"logs\enshrouded_server.log",
            ReadyText = "HostOnline",
            SaveDir = "savegame",
            Prepare = PrepareEnshrouded,
            Notes = "Friends find it in the game's server list by name, or join by address. Passwords and roles are in enshrouded_server.json (Files tab).",
        },
        new("7dtd", "7 Days to Die", 294420, 26900,
            [new(0, "tcp", "game"), new(0, "udp", "game"), new(1, "udp", "game"), new(2, "udp", "game")])
        {
            Exe = "7DaysToDieServer.exe",
            Args = s =>
            [
                "-quit", "-batchmode", "-nographics", "-dedicated",
                "-configfile=hostpilot-serverconfig.xml", "-logfile", Path.Combine(s.Dir, "hostpilot-server.log"),
            ],
            LogFile = "hostpilot-server.log",
            ReadyText = "StartGame done",
            SaveDir = "UserData",
            TelnetConsole = true,
            Prepare = PrepareSevenDays,
            Notes = "The Console tab sends commands to the game (say, kick, saveworld…). World settings are in hostpilot-serverconfig.xml (Files tab).",
        },
        new(Lobby, "Lobby", 0, 25565, [new(0, "tcp", "game")])
        {
            LogFile = @"logs\latest.log",
            ReadyText = "Done (",
            PlayitTunnel = "Minecraft Java",
            Notes = "One address for several of your Minecraft servers. Friends join the lobby, arrive on your first server and type /server to go to another one.",
        },
        new(Custom, "Custom server", 0, 27015, [new(0, "udp", "game")])
        {
            LogFile = CustomServers.OutputLog,
            Notes = "Any other game's dedicated server: download it from Steam by its app ID, copy in a folder you already have, or start empty and add files in the Files tab.",
        },
    ];

    public static IReadOnlyList<GameDef> All => _all;

    /// <summary>The game a server's settings describe: a custom server's own definition, else the built-in game.</summary>
    public static GameDef For(ServerConfig c) =>
        string.Equals(c.Game, Lobby, StringComparison.OrdinalIgnoreCase) ? Core.Lobby.Def(Get(Lobby), c)
        : string.Equals(c.Game, Custom, StringComparison.OrdinalIgnoreCase)
            ? CustomServers.Def(Get(Custom), c.Custom ?? new CustomServer())
            : Get(c.Game);

    public static GameDef Get(string? id) =>
        _all.FirstOrDefault(g => string.Equals(g.Id, id, StringComparison.OrdinalIgnoreCase)) ?? _all[0];

    public static bool Known(string? id) => _all.Any(g => string.Equals(g.Id, id, StringComparison.OrdinalIgnoreCase));

    /// <summary>Text that goes into a game's config file or command line: no quotes or control characters.</summary>
    public static bool SafeText(string? s) => s == null || (s.Length <= 64 && !s.Any(c => c == '"' || char.IsControl(c)));

    // ---------- per-game config files ----------

    /// <summary>Palworld reads its settings from one long OptionSettings=(…) line; HostPilot sets name, password, port and players.</summary>
    static void PreparePalworld(GameSetup s)
    {
        var path = Path.Combine(s.Dir, @"Pal\Saved\Config\WindowsServer\PalWorldSettings.ini");
        var text = File.Exists(path) ? File.ReadAllText(path) : "";
        if (!text.Contains("OptionSettings="))
        {
            var defaults = Path.Combine(s.Dir, "DefaultPalWorldSettings.ini");
            if (!File.Exists(defaults)) return; // an older build: the command line still sets port and players
            text = File.ReadAllText(defaults);
        }
        text = Set(text, "ServerName", $"\"{s.Name}\"");
        text = Set(text, "ServerPassword", $"\"{s.Password ?? ""}\"");
        text = Set(text, "PublicPort", s.Port.ToString());
        text = Set(text, "ServerPlayerMaxNum", s.MaxPlayers.ToString());
        Files.WriteAtomic(path, text);

        static string Set(string ini, string key, string value) =>
            Regex.Replace(ini, $@"(?<=[(,]){key}=(""[^""]*""|[^,)]*)", $"{key}={value.Replace("$", "$$")}");
    }

    /// <summary>enshrouded_server.json: written once, then only name, port and slots are kept in step with HostPilot.</summary>
    static void PrepareEnshrouded(GameSetup s)
    {
        var path = Path.Combine(s.Dir, "enshrouded_server.json");
        var text = File.Exists(path) ? File.ReadAllText(path) : "";
        // A hand-edited file that isn't valid JSON is kept (it may hold the passwords) and named in the error.
        var cfg = string.IsNullOrWhiteSpace(text)
            ? new System.Text.Json.Nodes.JsonObject
            {
                ["saveDirectory"] = "./savegame",
                ["logDirectory"] = "./logs",
                ["ip"] = "0.0.0.0",
            }
            : Json.ParseOrNull(text) as System.Text.Json.Nodes.JsonObject
              ?? throw new InvalidOperationException("enshrouded_server.json in the server folder isn't valid JSON. Fix it, or delete it and HostPilot writes a new one.");
        cfg["name"] = s.Name;
        cfg["queryPort"] = s.Port;
        cfg["slotCount"] = Math.Clamp(s.MaxPlayers, 1, 16);
        Files.WriteAtomic(path, cfg.ToJsonString(new System.Text.Json.JsonSerializerOptions { WriteIndented = true }));
    }

    /// <summary>
    /// A copy of the game's serverconfig.xml (Steam updates overwrite the original) with HostPilot's name, port,
    /// password and players; the world and settings live in UserData here instead of AppData; telnet with no
    /// password, which 7 Days to Die only opens on 127.0.0.1, so only HostPilot can use it.
    /// </summary>
    static void PrepareSevenDays(GameSetup s)
    {
        var ours = Path.Combine(s.Dir, "hostpilot-serverconfig.xml");
        var source = File.Exists(ours) ? ours : Path.Combine(s.Dir, "serverconfig.xml");
        if (!File.Exists(source)) throw new InvalidOperationException("serverconfig.xml is missing. Update the game from its Settings tab.");
        var doc = XDocument.Load(source);
        var root = doc.Root ?? throw new InvalidOperationException("serverconfig.xml is empty.");
        void Set(string name, string value)
        {
            var el = root.Elements("property").FirstOrDefault(e => (string?)e.Attribute("name") == name);
            if (el == null) root.Add(el = new XElement("property", new XAttribute("name", name), new XAttribute("value", "")));
            el.SetAttributeValue("value", value);
        }
        Set("ServerName", s.Name);
        Set("ServerPassword", s.Password ?? "");
        Set("ServerPort", s.Port.ToString());
        Set("ServerMaxPlayerCount", s.MaxPlayers.ToString());
        Set("ServerVisibility", "0"); // not in the public list: friends join by address
        Set("TelnetEnabled", "true");
        Set("TelnetPort", s.ConsolePort.ToString());
        Set("TelnetPassword", "");
        Set("UserDataFolder", Path.Combine(s.Dir, "UserData"));
        doc.Save(ours);
    }
}
