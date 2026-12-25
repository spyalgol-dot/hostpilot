using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace HostPilot.Core;

/// <summary>
/// Chat, joins and leaves read from the server's own log, for servers the HostPilot Link mod doesn't run on. Gives the
/// same events the mod would send, so the Chat tab, Overview, scripts and Discord posts work the same way.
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

    public static JsonObject? Read(string line)
    {
        line = line.TrimEnd();
        if (Chat().Match(line) is { Success: true } c)
            return new JsonObject { ["kind"] = "chat", ["name"] = c.Groups[1].Value, ["text"] = c.Groups[2].Value };
        if (JoinLeave().Match(line) is { Success: true } j)
            return new JsonObject { ["kind"] = j.Groups[2].Value == "joined" ? "join" : "leave", ["name"] = j.Groups[1].Value };
        return null;
    }
}
