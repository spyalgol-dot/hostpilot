namespace HostPilot.Core;

/// <summary>HostPilot's own settings for one server, stored as hostpilot.json in its folder.
/// Port, RCON and gameplay settings live in server.properties, the server's own source of truth.</summary>
public sealed class ServerConfig
{
    public const string FileName = "hostpilot.json";

    public string Name { get; set; } = "";
    /// <summary>"minecraft" (everything below applies) or another game from Games.All. Older files have no value: Minecraft.</summary>
    public string Game { get; set; } = Games.Minecraft;
    /// <summary>Other games: the port friends connect to (Minecraft keeps its port in server.properties).</summary>
    public int GamePort { get; set; }
    /// <summary>Other games: the join password, written into the game's own config.</summary>
    public string? GamePassword { get; set; }
    /// <summary>Custom servers (Game = "custom"): the program, command line, ports and folders the host chose.</summary>
    public CustomServer? Custom { get; set; }
    public int MaxPlayers { get; set; } = 10;
    /// <summary>7 Days to Die: the localhost-only telnet port HostPilot sends commands to.</summary>
    public int ConsolePort { get; set; }
    /// <summary>What HostPilot shows a game's own console to be let in (Project Zomboid, Rust). Made at the first start.</summary>
    public string? ConsoleSecret { get; set; }
    /// <summary>How friends reach this server: tailscale, playit, zerotier, radmin or router (see Connections).</summary>
    public string Connection { get; set; } = "tailscale";
    /// <summary>The address playit.gg gave this server's tunnel, pasted from playit's dashboard.</summary>
    public string? PublicAddress { get; set; }
    /// <summary>True while HostPilot has this server's ports open on the router (UPnP), so they can be closed again.</summary>
    public bool RouterPortsOpen { get; set; }
    /// <summary>The extras this server offers (phones, voice chat, live map) and the port each uses. See Extras.</summary>
    public Dictionary<string, int> ExtraPorts { get; set; } = [];
    /// <summary>The address a tunnel gave an extra, where it needs one of its own.</summary>
    public Dictionary<string, string> ExtraAddresses { get; set; } = [];
    /// <summary>The lobby this Minecraft server is behind, by server ID. See <see cref="Core.Lobby"/>.</summary>
    public string? Lobby { get; set; }
    /// <summary>What "server-ip" said before the lobby, for when it leaves.</summary>
    public string? LobbyWasIp { get; set; }
    /// <summary>A lobby's servers, by ID: friends arrive on the first one that's on.</summary>
    public List<string> LobbyServers { get; set; } = [];
    /// <summary>Ranks, top one first. See <see cref="Core.Ranks"/>.</summary>
    public List<Rank> Ranks { get; set; } = [];
    public RanksDone RanksDone { get; set; } = new();
    /// <summary>The leaderboard at the side of everyone's screen (an id from Leaderboards), or null.</summary>
    public string? Board { get; set; }
    public bool BoardWeekly { get; set; }
    /// <summary>The game still has a board on screen that HostPilot put there.</summary>
    public bool BoardShown { get; set; }
    /// <summary>The fingerprint friends' games check before they take mods from this server (see <see cref="ModSync"/>).</summary>
    public string? ModSyncPin { get; set; }
    /// <summary>What a friend needs besides the address, per way of connecting: Tailscale's share link, ZeroTier's network ID or Radmin VPN's network name.</summary>
    public Dictionary<string, string> InviteKeys { get; set; } = [];
    public string McVersion { get; set; } = "";
    public string Loader { get; set; } = "fabric";
    public string? LoaderVersion { get; set; }
    public int RamMb { get; set; } = 4096;
    /// <summary>Full path to java.exe; null picks the right version automatically.</summary>
    public string? JavaPath { get; set; }
    /// <summary>Everything after the JVM flags: "-jar x.jar nogui" or "@libraries/.../win_args.txt nogui".</summary>
    public List<string> LaunchArgs { get; set; } = ["-jar", "server.jar", "nogui"];
    public string ExtraJvmArgs { get; set; } = "";
    public bool AutoRestart { get; set; } = true;
    public List<string> Owners { get; set; } = [];
    public string? ImportedFrom { get; set; }
    /// <summary>The name of the server this one was copied from, or null when it isn't a copy.</summary>
    public string? CopyOf { get; set; }
    /// <summary>It was made out of a backup, so it holds the world as it was then.</summary>
    public bool FromBackup { get; set; }
    /// <summary>A <see cref="Core.Trial"/>: HostPilot made it to try something, and deletes it by itself.</summary>
    public bool Trial { get; set; }
    /// <summary>Shared secret the Link mod presents when it connects back to the app.</summary>
    public string? LinkToken { get; set; }
    /// <summary>With TLauncher players allowed: only Tailscale and this PC may join (when friends connect over Tailscale).</summary>
    public bool TailscaleOnly { get; set; } = true;
    /// <summary>Lock each player name to the Tailscale account it first joined from.</summary>
    public bool LockNames { get; set; } = true;
    /// <summary>Lower-case player name → Tailscale user ID.</summary>
    public Dictionary<string, string> NameLocks { get; set; } = [];
    /// <summary>Stop the server after this many minutes with nobody online; the first join wakes it. 0 = never.</summary>
    public int SleepAfterMinutes { get; set; }
    /// <summary>True while asleep, so an app restart keeps listening for players.</summary>
    public bool Asleep { get; set; }
    /// <summary>Automatic backup every N hours while running; 0 = off.</summary>
    public int BackupEveryHours { get; set; } = 12;
    public int BackupKeep { get; set; } = 10;
    /// <summary>Backups only add what changed (see <see cref="BackupStore"/>). Off: every backup is a whole .zip.</summary>
    public bool SmallBackups { get; set; } = true;
    /// <summary>New backups are locked with the password in <see cref="BackupLock"/>.</summary>
    public bool BackupLocked { get; set; }
    /// <summary>A folder that gets a second copy of every backup (a cloud folder, another drive); null = off.</summary>
    public string? BackupCopyTo { get; set; }
    public List<ScheduledTask> Schedule { get; set; } = [];
    /// <summary>Discord webhook URL for up/down/crash/join/death messages; empty = off.</summary>
    public string? DiscordWebhook { get; set; }
    public bool DiscordJoins { get; set; } = true;
    /// <summary>The Discord channel HostPilot's bot links this server to; null = none. While the bot is on, it takes over from the webhook.</summary>
    public DiscordBot.Link? Discord { get; set; }
    /// <summary>With TLauncher players allowed: give everyone their skin back (SkinRestorer mod, set up by HostPilot).</summary>
    public bool Skins { get; set; } = true;
    /// <summary>"tlauncher" tries TLauncher skins first, "official" tries Minecraft accounts first.</summary>
    public string SkinsFirst { get; set; } = "tlauncher";
    /// <summary>Free key from account.mineskin.org; TLauncher skins need it, official skins don't.</summary>
    public string? MineskinKey { get; set; }
    /// <summary>Script files (hostpilot-scripts/*.js) that are switched off.</summary>
    public List<string> DisabledScripts { get; set; } = [];
    /// <summary>Owners' commands aren't announced to other ops ("[Steve: Gave …]"). The host still sees them in the panel.</summary>
    public bool HideOwnerCommands { get; set; } = true;
    /// <summary>Write down starts, stops, joins, leaves, deaths and advancements for the server's story (see <see cref="Core.StoryNotes"/>).</summary>
    public bool StoryNotes { get; set; } = true;
    /// <summary>Players who don't want to be in the story: nothing about them is written down, and what was isn't shown.</summary>
    public List<string> StoryLeftOut { get; set; } = [];
    /// <summary>How the AI on this PC tells each chapter once the server has stopped (see <see cref="Storyteller.Styles"/>). Null: it doesn't.</summary>
    public string? StoryTeller { get; set; }
    /// <summary>No speed checks: fast boats (ice roads), elytra and laggy friends aren't snapped back ("moved too quickly!").</summary>
    public bool AllowFastMovement { get; set; }
    /// <summary>The AI Bot player plays here whenever the server runs (one server at a time, see BotPlayer).</summary>
    public bool Bot { get; set; }
    /// <summary>Put the saved map preset back before every start (MapPreset): each round on a fresh map.</summary>
    public bool ResetMapOnStart { get; set; }

    public static ServerConfig Load(string dir) => Json.Read<ServerConfig>(Path.Combine(dir, FileName)) ?? new ServerConfig();
    public void Save(string dir) => Json.Write(Path.Combine(dir, FileName), this);
}
