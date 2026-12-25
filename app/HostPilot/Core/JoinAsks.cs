using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace HostPilot.Core;

/// <summary>
/// "Ask me first": with the whitelist on, someone who isn't on it tries to join, the server turns them away, and their
/// try shows up here as a question. Read from the server's own log, so it works on every kind of Minecraft server.
/// </summary>
public sealed partial class JoinAsks(ServerInstance s)
{
    public sealed record Ask(string Name, string? Uuid, DateTime At);

    const int Most = 20;
    readonly object _gate = new();
    readonly List<Ask> _asks = [];
    readonly HashSet<string> _no = new(StringComparer.OrdinalIgnoreCase);
    readonly Dictionary<string, string> _uuids = new(StringComparer.OrdinalIgnoreCase);

    public List<Ask> Now { get { lock (_gate) return [.. _asks]; } }

    // As in PlayerLines: the line has to begin with the server's own [time] [thread] tags, so chat can't fake one.
    const string Tags = @"^\[[^\]]+\](?: \[[^\]]+\])*: ";

    [GeneratedRegex(Tags + @"UUID of player ([.\w]{1,17}) is ([0-9a-fA-F-]{36})$")]
    private static partial Regex Known();

    [GeneratedRegex(Tags + @"(?:Disconnecting )?(?:([.\w]{1,17})|\S*GameProfile\S*\[id=([^,\]]*), ?name=([.\w]{1,17})[^\]]*\]\S*) \(/?[^()]*\)(?: lost connection)?: You are not white-?listed on this server!?\s*$")]
    private static partial Regex TurnedAway();

    /// <summary>One line of the log. Returns who is asking when it's someone new.</summary>
    internal string? Read(string line)
    {
        if (!line.StartsWith('[')) return null;
        line = line.TrimEnd();
        if (Known().Match(line) is { Success: true } k)
        {
            lock (_gate)
            {
                if (_uuids.Count > 200) _uuids.Clear();
                _uuids[k.Groups[1].Value] = k.Groups[2].Value.ToLowerInvariant();
            }
            return null;
        }
        if (TurnedAway().Match(line) is not { Success: true } m) return null;
        var name = m.Groups[1].Success ? m.Groups[1].Value : m.Groups[3].Value;
        lock (_gate)
        {
            if (_no.Contains(name)) return null;
            var uuid = Guid.TryParse(m.Groups[2].Value, out var id) ? id.ToString() : _uuids.GetValueOrDefault(name);
            var fresh = _asks.RemoveAll(a => a.Name.Equals(name, StringComparison.OrdinalIgnoreCase)) == 0;
            _asks.Add(new(name, uuid, DateTime.UtcNow));
            if (_asks.Count > Most) _asks.RemoveAt(0);
            if (!fresh) return null; // the server writes two lines for each try, and people try again
        }
        // One notice for a while, however many knock: a public address gets strangers' scanners too.
        Notices.Tell($"ask:{s.Id}", $"{name} wants to join {s.Config.Name}", "Open HostPilot to let them in or say no.", TimeSpan.FromMinutes(5));
        return name;
    }

    Ask Take(string? name)
    {
        lock (_gate)
        {
            var ask = _asks.FirstOrDefault(a => a.Name.Equals(name, StringComparison.OrdinalIgnoreCase))
                ?? throw new InvalidOperationException("They aren't asking any more.");
            _asks.Remove(ask);
            return ask;
        }
    }

    /// <summary>Puts them on the list. They join by trying again.</summary>
    public async Task<string> LetInAsync(string? name)
    {
        var ask = Now.FirstOrDefault(a => a.Name.Equals(name, StringComparison.OrdinalIgnoreCase)) ?? throw new InvalidOperationException("They aren't asking any more.");
        // Without account checks the server gives every name an ID made from the name itself.
        var uuid = ask.Uuid ?? (s.Props().Get("online-mode") == "false" && ask.Name[0] != '.' ? UuidMigration.OfflineUuid(ask.Name) : null);
        if (uuid != null)
        {
            AddToList(s, [(uuid, ask.Name)]);
            if (s.State == ServerState.Running) await s.SendAsync("whitelist reload");
        }
        else if (s.State != ServerState.Running) throw new InvalidOperationException("Start the server first, then let them in.");
        // Bedrock players are on the list under an ID only Floodgate knows.
        else await s.SendAsync(ask.Name[0] == '.' ? $"fwhitelist add {ask.Name[1..]}" : $"whitelist add {ask.Name}");
        Take(ask.Name);
        s.Push();
        return $"{ask.Name} is on the list. They can join now.";
    }

    /// <summary>No for now: they aren't shown again until HostPilot is opened anew.</summary>
    public void SayNo(string? name)
    {
        var ask = Take(name);
        lock (_gate) _no.Add(ask.Name);
        s.Push();
    }

    // ---------- who can join ----------

    public static bool AsksFirst(ServerInstance s) => s.IsMinecraft && s.Props().Get("white-list") == "true";

    /// <summary>
    /// Switches between "anyone with the address" and "ask me first". Everyone who has played here before goes on the list,
    /// so turning it on locks no friend out.
    /// </summary>
    public static async Task<string> SetAsync(ServerInstance s, bool askFirst)
    {
        if (!s.IsMinecraft) throw new InvalidOperationException("Only Minecraft servers have a list of who can join.");
        if (s.State is ServerState.Starting or ServerState.Stopping) throw new InvalidOperationException("Wait until the server has finished starting or stopping.");
        var added = askFirst ? AddToList(s, PlayerDirectory.List(s).Where(p => p.Name != "?" && !p.Banned).Select(p => (p.Uuid, p.Name))) : 0;
        if (s.State == ServerState.Running)
        {
            if (askFirst) await s.SendAsync("whitelist reload");
            await s.SendAsync(askFirst ? "whitelist on" : "whitelist off");
        }
        var props = s.Props(); // the command saves it too, but not on every kind of server
        props.Set("white-list", askFirst ? "true" : "false");
        props.Save(Path.Combine(s.Dir, "server.properties"));
        if (!askFirst) lock (s.Asks._gate) { s.Asks._asks.Clear(); s.Asks._no.Clear(); }
        s.Push();
        return !askFirst ? "Anyone with the address can join." : added switch
        {
            0 => "New people now have to ask.",
            1 => "New people now have to ask. The one player who was here before is on the list.",
            _ => $"New people now have to ask. The {added} players who were here before are on the list.",
        };
    }

    /// <summary>Adds players to whitelist.json by their ID. A damaged file is never written over: it holds the friends.</summary>
    internal static int AddToList(ServerInstance s, IEnumerable<(string uuid, string name)> players)
    {
        var file = Path.Combine(s.Dir, "whitelist.json");
        var text = File.Exists(file) ? File.ReadAllText(file) : "";
        if (!string.IsNullOrWhiteSpace(text) && Json.ParseOrNull(text) is not JsonArray)
            throw new InvalidOperationException("The server's list (whitelist.json) is damaged. Fix or delete it under Files first.");
        var list = Json.ParseOrNull(text) as JsonArray ?? [];
        var have = list.Select(e => (string?)e?["uuid"]).OfType<string>().ToHashSet(StringComparer.OrdinalIgnoreCase);
        var added = 0;
        foreach (var (uuid, name) in players)
            if (have.Add(uuid))
            {
                list.Add(new JsonObject { ["uuid"] = uuid, ["name"] = name });
                added++;
            }
        if (added > 0) Files.WriteAtomic(file, list.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
        return added;
    }
}
