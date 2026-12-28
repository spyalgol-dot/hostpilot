using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace HostPilot.Core;

/// <summary>
/// Chat, joins and leaves read from the server's own log, for servers the HostPilot Link mod doesn't run on. Gives the
/// same events the mod would send, so the Chat page, Overview, scripts and Discord posts work the same way.
/// </summary>
public static partial class PlayerLines
{
    // Only what the server itself wrote counts: the line has to begin with its [time] [thread] tags and nothing else, so
    // a player can't fake a line by typing one in chat. Names from Bedrock players (Geyser) can start with a dot.
    [GeneratedRegex(@"^\[[^\]]+\](?: \[[^\]]+\])*: (?:\[Not Secure\] )?<([.\w]{1,17})> (.+)$")]
    private static partial Regex Chat();

    [GeneratedRegex(@"^\[[^\]]+\](?: \[[^\]]+\])*: ([.\w]{1,17})(?: \(formerly known as [.\w]{1,17}\))? (joined|left) the game$")]
    private static partial Regex JoinLeave();

    /// <summary>A name the game itself could give a player: safe to put in a command. Bedrock players' names start with a dot.</summary>
    public static bool IsName(string? name) => name != null && Name().IsMatch(name);

    [GeneratedRegex(@"\A\.?[A-Za-z0-9_]{1,16}\z")] private static partial Regex Name();

    // How the game words a death: "Steve was slain by Zombie", "Alex fell from a high place", "Steve tried to swim in lava".
    [GeneratedRegex(@"^\[[^\]]+\](?: \[[^\]]+\])*: ([.\w]{1,17}) ((?:was (?!moved|kicked|banned)|died|drowned|blew up|hit the ground|fell |went up|went off|tried to swim|walked into|walked on|burned|suffocated|starved|withered|froze|experienced|discovered|didn't want|left the confines).*)$")]
    private static partial Regex Death();

    // Paper, Purpur and Spigot write down what players type.
    [GeneratedRegex(@"^\[[^\]]+\](?: \[[^\]]+\])*: ([.\w]{1,17}) issued server command: /(.+)$")]
    private static partial Regex Typed();

    [GeneratedRegex(@"^(?:minecraft:)?(?:msg|tell|w|whisper) ([.\w]{1,17}) (.+)$", RegexOptions.IgnoreCase)]
    private static partial Regex Whisper();

    [GeneratedRegex(@"^\[[^\]]+\](?: \[[^\]]+\])*: (\.?\w{1,16}) has (made the advancement|completed the challenge|reached the goal) \[(.+)\]\s*$")]
    private static partial Regex Made();

    /// <summary>Who made which advancement, and whether it's a challenge, from the server's own line about it.</summary>
    public static (string Who, string What, bool Big)? Advancement(string line) =>
        line.EndsWith(']') && Made().Match(line) is { Success: true } m ? (m.Groups[1].Value, m.Groups[3].Value, m.Groups[2].Value.StartsWith("completed")) : null;

    [GeneratedRegex(@" by (.+?)(?: using .+| whil(?:e|st) .+)?$")] private static partial Regex By();

    /// <param name="online">Who is on: only they can die or be the one who did it.</param>
    public static JsonObject? Read(string line, IReadOnlyCollection<string>? online = null)
    {
        line = line.TrimEnd();
        if (Chat().Match(line) is { Success: true } c)
            return new JsonObject { ["kind"] = "chat", ["name"] = c.Groups[1].Value, ["text"] = c.Groups[2].Value };
        if (JoinLeave().Match(line) is { Success: true } j)
            return new JsonObject { ["kind"] = j.Groups[2].Value == "joined" ? "join" : "leave", ["name"] = j.Groups[1].Value };
        if (Typed().Match(line) is { Success: true } t)
            return Whisper().Match(t.Groups[2].Value) is { Success: true } w
                ? new JsonObject { ["kind"] = "whisper", ["name"] = t.Groups[1].Value, ["to"] = new JsonArray(w.Groups[1].Value), ["text"] = w.Groups[2].Value }
                : new JsonObject { ["kind"] = "command", ["name"] = t.Groups[1].Value, ["text"] = t.Groups[2].Value };
        if (online?.Count > 0 && Death().Match(line) is { Success: true } d && online.Contains(d.Groups[1].Value))
        {
            var death = new JsonObject { ["kind"] = "death", ["name"] = d.Groups[1].Value, ["text"] = $"{d.Groups[1].Value} {d.Groups[2].Value}" };
            if (By().Match(d.Groups[2].Value) is { Success: true } by)
                death[online.Contains(by.Groups[1].Value) ? "killer" : "mob"] = by.Groups[1].Value;
            return death;
        }
        return null;
    }
}
