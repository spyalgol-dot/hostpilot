using System.Text.Json.Nodes;

namespace HostPilot.Core;

/// <summary>Everyone who has ever joined a server, from its own files, plus their op/whitelist/ban status and saved stats.</summary>
public static class PlayerDirectory
{
    public sealed record Known(string Uuid, string Name, bool Online, bool Op, bool Whitelisted, bool Banned);

    public static List<Known> List(ServerInstance s)
    {
        var names = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var e in ReadArray(Path.Combine(s.Dir, "usercache.json")))
            if ((string?)e?["uuid"] is { } u && (string?)e?["name"] is { } n) names[u] = n;
        foreach (var dir in new[] { Path.Combine(s.WorldDir, "players", "data"), Path.Combine(s.WorldDir, "playerdata") })
            if (Directory.Exists(dir))
                foreach (var f in Directory.GetFiles(dir, "*.dat"))
                    names.TryAdd(Path.GetFileNameWithoutExtension(f), "?");
        if (s.Link != null)
            foreach (var p in s.Link.Players.Values) names[p.Uuid] = p.Name;

        var ops = Uuids(Path.Combine(s.Dir, "ops.json"));
        var white = Uuids(Path.Combine(s.Dir, "whitelist.json"));
        var banned = Uuids(Path.Combine(s.Dir, "banned-players.json"));
        var online = s.Link != null
            ? s.Link.Players.Keys.ToHashSet(StringComparer.OrdinalIgnoreCase)
            : names.Where(kv => s.Players.Contains(kv.Value)).Select(kv => kv.Key).ToHashSet(StringComparer.OrdinalIgnoreCase);
        return names
            .Where(kv => Guid.TryParse(kv.Key, out _))
            .Select(kv => new Known(kv.Key.ToLowerInvariant(), kv.Value, online.Contains(kv.Key), ops.Contains(kv.Key), white.Contains(kv.Key), banned.Contains(kv.Key)))
            .OrderByDescending(k => k.Online).ThenBy(k => k.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    /// <summary>The handful of stats the panel shows, read from the save (26.x players/stats, older stats/).</summary>
    public static JsonObject? SavedStats(ServerInstance s, string uuid)
    {
        if (!Guid.TryParse(uuid, out _)) return null;
        var file = new[] { Path.Combine(s.WorldDir, "players", "stats", uuid + ".json"), Path.Combine(s.WorldDir, "stats", uuid + ".json") }
            .FirstOrDefault(File.Exists);
        if (file == null) return null;
        var stats = Json.ReadNode(file)?["stats"];
        var custom = stats?["minecraft:custom"];
        long C(string key) => (long?)custom?[key] ?? 0;
        long mined = 0;
        if (stats?["minecraft:mined"] is JsonObject m)
            foreach (var (_, v) in m) mined += (long?)v ?? 0;
        return new JsonObject
        {
            ["playTime"] = C("minecraft:play_time") + C("minecraft:play_one_minute") /* its name before 1.17 */,
            ["deaths"] = C("minecraft:deaths"),
            ["mobKills"] = C("minecraft:mob_kills"),
            ["playerKills"] = C("minecraft:player_kills"),
            ["jumps"] = C("minecraft:jump"),
            ["distanceCm"] = C("minecraft:walk_one_cm") + C("minecraft:sprint_one_cm") + C("minecraft:swim_one_cm") + C("minecraft:fly_one_cm") + C("minecraft:aviate_one_cm"),
            ["blocksMined"] = mined,
        };
    }

    static JsonArray ReadArray(string path)
    {
        try { return Json.ReadNode(path) as JsonArray ?? []; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return []; } // the server is just writing it
    }

    static HashSet<string> Uuids(string path) =>
        ReadArray(path).Select(e => (string?)e?["uuid"]).OfType<string>().ToHashSet(StringComparer.OrdinalIgnoreCase);
}
