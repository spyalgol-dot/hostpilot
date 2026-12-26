using System.Text.Json.Nodes;

namespace HostPilot.Core;

/// <summary>
/// Copies of a player's inventory and ender chest, taken on death (before the items drop), on leave,
/// and every 10 minutes while online. The last 50 per player are kept; any of them can be restored.
/// </summary>
public sealed class Snapshots
{
    const int Keep = 50;
    readonly string _root;

    public Snapshots(string serverDir) => _root = Path.Combine(serverDir, ".hostpilot", "snapshots");

    /// <summary>Keeps what a player has right now. A full or locked disk costs this one snapshot, never what the caller was doing.</summary>
    public void Take(string uuid, string name, string reason, JsonObject inv, JsonObject ender, string? note)
    {
        try { Write(uuid, name, reason, inv, ender, note); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    void Write(string uuid, string name, string reason, JsonObject inv, JsonObject ender, string? note)
    {
        if (!Guid.TryParse(uuid, out _) || (inv.Count == 0 && ender.Count == 0)) return;
        var dir = Path.Combine(_root, uuid);
        Directory.CreateDirectory(dir);
        var files = Directory.GetFiles(dir, "*.json").Order().ToList();
        var body = new JsonObject { ["inv"] = inv.DeepClone(), ["ender"] = ender.DeepClone() };
        // The every-10-minutes ones only count when something changed.
        if (reason == "auto" && files.Count > 0 &&
            Json.ReadNode(files[^1]) is JsonObject last &&
            JsonNode.DeepEquals(last["inv"], body["inv"]) && JsonNode.DeepEquals(last["ender"], body["ender"]))
            return;
        var at = DateTime.Now;
        body["time"] = at;
        body["reason"] = reason;
        body["name"] = name;
        if (note != null) body["note"] = note;
        Files.WriteAtomic(Path.Combine(dir, $"{at:yyyyMMdd-HHmmss-fff}-{reason}.json"), body.ToJsonString());
        foreach (var old in files.Take(Math.Max(0, files.Count + 1 - Keep))) File.Delete(old);
    }

    public List<object> List(string uuid)
    {
        var dir = Path.Combine(_root, uuid);
        if (!Guid.TryParse(uuid, out _) || !Directory.Exists(dir)) return [];
        // A snapshot that can't be read (damaged file) is left off the list instead of breaking it.
        var list = new List<object>();
        foreach (var f in Directory.GetFiles(dir, "*.json").OrderDescending())
            if (Json.ReadNode(f) is JsonObject n && n["time"] is JsonValue time && time.TryGetValue(out DateTime at))
                list.Add(new
                {
                    file = Path.GetFileName(f),
                    time = at,
                    reason = (string?)n["reason"],
                    note = (string?)n["note"],
                    items = ((n["inv"] as JsonObject)?.Count ?? 0) + ((n["ender"] as JsonObject)?.Count ?? 0),
                });
        return list;
    }

    public JsonObject Load(string uuid, string file)
    {
        var path = Path.Combine(_root, uuid, file);
        if (!Guid.TryParse(uuid, out _) || Path.GetFileName(file) != file || !File.Exists(path))
            throw new InvalidOperationException("That snapshot doesn't exist.");
        return Json.ReadNode(path) as JsonObject ?? throw new InvalidOperationException("That snapshot file is damaged and can't be read.");
    }
}
