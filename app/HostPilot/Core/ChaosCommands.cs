using System.Text.RegularExpressions;

namespace HostPilot.Core;

/// <summary>
/// The console commands the assistant may suggest. Only what's on this list, and only in a plain form: no data in
/// curly brackets, no quotes, no command blocks. That keeps out every way to hide a second command inside the first one.
/// What a command does is said by HostPilot, never by the AI.
/// </summary>
public static partial class ChaosCommands
{
    /// <summary>Command: exactly what goes to the console. Big: it can change many blocks, so a backup comes first.</summary>
    public sealed record Checked(string Command, string Says, bool Big);

    public const int Longest = 200;

    static readonly Dictionary<string, (string says, bool big)> Allowed = new()
    {
        ["advancement"] = ("Gives a player advancements, or takes them back.", false),
        ["bossbar"] = ("Shows or changes a bar at the top of the screen.", false),
        ["clone"] = ("Copies an area of blocks over another one.", true),
        ["defaultgamemode"] = ("Sets the game mode for new players.", false),
        ["difficulty"] = ("Sets how hard the game is.", false),
        ["effect"] = ("Gives players or mobs a potion effect, or clears it.", false),
        ["enchant"] = ("Puts an enchantment on the item in a player's hand.", false),
        ["experience"] = ("Changes a player's experience.", false),
        ["fill"] = ("Fills a whole area with one kind of block.", true),
        ["fillbiome"] = ("Changes the biome of an area.", true),
        ["gamemode"] = ("Changes a player's game mode.", false),
        ["gamerule"] = ("Shows or changes a rule of the world.", false),
        ["give"] = ("Gives a player items.", false),
        ["kill"] = ("Kills every mob or item that fits, everywhere that's loaded.", false),
        ["list"] = ("Shows who is online.", false),
        ["locate"] = ("Finds the nearest building or biome of a kind.", false),
        ["particle"] = ("Shows particles in the world.", false),
        ["place"] = ("Builds a tree, a building or another piece of the world.", true),
        ["playsound"] = ("Plays a sound to players.", false),
        ["say"] = ("Says something to everyone online.", false),
        ["seed"] = ("Shows the world's seed.", false),
        ["setblock"] = ("Puts one block somewhere.", false),
        ["setworldspawn"] = ("Moves the place where new players start.", false),
        ["spawnpoint"] = ("Moves the place where a player comes back after dying.", false),
        ["stopsound"] = ("Stops a sound that is playing.", false),
        ["summon"] = ("Makes a mob or another thing appear.", false),
        ["teleport"] = ("Moves players or mobs somewhere else.", false),
        ["time"] = ("Changes or shows the time of day.", false),
        ["title"] = ("Shows big letters on players' screens.", false),
        ["tp"] = ("Moves players or mobs somewhere else.", false),
        ["weather"] = ("Changes the weather.", false),
        ["worldborder"] = ("Changes how big the world is.", false),
        ["xp"] = ("Changes a player's experience.", false),
    };

    /// <summary>Said by name when someone asks for one, so it's clear that it's on purpose.</summary>
    static readonly HashSet<string> Never = ["op", "deop", "ban", "ban-ip", "pardon", "pardon-ip", "whitelist", "stop", "restart", "reload", "execute", "function", "lp", "luckperms",
        "pex", "perm", "perms", "permission", "permissions", "manuadd", "mangadd", "sudo", "rcon", "data", "schedule", "transfer", "kick", "debug", "save-off", "publish"];

    static InvalidOperationException No(string why) => new(why);

    /// <summary>Checks a command and tidies it, or says why not.</summary>
    public static Checked Check(string? typed)
    {
        // A line break would start a second command.
        if (typed == null || typed.Any(c => char.IsControl(c) && c != '\t')) throw No("That isn't one plain command.");
        var line = Spaces().Replace(typed, " ").Trim().TrimStart('/', ' ');
        if (line.Length == 0) throw No("Say which command.");
        if (line.Length > Longest) throw No($"That command is too long. I take up to {Longest} letters.");
        var cut = line.IndexOf(' ');
        var root = (cut < 0 ? line : line[..cut]).ToLowerInvariant();
        var rest = cut < 0 ? "" : line[(cut + 1)..];
        if (root.StartsWith("minecraft:", StringComparison.Ordinal)) root = root["minecraft:".Length..];
        var plain = root[(root.LastIndexOf(':') + 1)..].TrimStart('/');
        if (Never.Contains(plain)) throw No($"I never run “{plain}”. Only you can, on the Console page.");
        if (!Allowed.TryGetValue(root, out var is_)) throw No("That command isn't on my list. You can type it yourself on the Console page.");

        // Signs, books and command blocks can carry commands of their own, and they all need one of these.
        if (rest.IndexOfAny(['{', '}', '"', '\'', '\\', '§', '$', ';']) >= 0 && root != "say" || rest.Any(c => c is '{' or '}' or '\\' or '§'))
            throw No("I only run plain commands, without extra data in brackets or quotes.");
        if (root != "say" && Hidden().IsMatch(rest)) throw No("I leave blocks that run commands alone.");
        if (Bracket().Replace(rest, "").Contains('[') && root != "say") throw No("I only run plain commands, without extra data in brackets or quotes.");
        if (root == "kill" && !Mobs().IsMatch(rest)) throw No("I only use “kill” for one kind of mob or item, like kill @e[type=zombie].");
        if (root == "gamerule" && rest.Contains("command", StringComparison.OrdinalIgnoreCase)) throw No("I leave the rules about commands alone.");
        return new(rest.Length == 0 ? root : $"{root} {rest}", is_.says, is_.big);
    }

    /// <summary>Minecraft answers a command it can't do in words. These are the ones that mean nothing happened.</summary>
    public static bool Failed(string reply) =>
        reply.Contains("<--[HERE]") || Regex.IsMatch(reply, @"^(?:Unknown |Incorrect |Expected |Invalid |No (?:player|entity|entities|blocks) |Could not |Can't |Unable |The entity |Nothing changed|That position |Too many )", RegexOptions.IgnoreCase);

    [GeneratedRegex(@"\s+")]
    private static partial Regex Spaces();
    [GeneratedRegex("command_?block|structure_?block|jigsaw|run_?command|click_?event", RegexOptions.IgnoreCase)]
    private static partial Regex Hidden();
    /// <summary>The brackets of a selector, like @e[type=zombie]: only what picks someone, no nbt.</summary>
    [GeneratedRegex(@"@[aenprs]\[[A-Za-z0-9_:=!.,#+\- ]*\]")]
    private static partial Regex Bracket();
    [GeneratedRegex(@"^@e\[(?:[a-z_]+=[A-Za-z0-9_.\-]+,)*type=(?!(?:minecraft:)?player\b)(?:minecraft:)?[a-z_]+(?:,(?!type=)[a-z_]+=[A-Za-z0-9_.\-]+)*\]$")]
    private static partial Regex Mobs();
}
