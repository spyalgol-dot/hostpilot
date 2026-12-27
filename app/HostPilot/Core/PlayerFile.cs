using System.Text.Json.Nodes;

namespace HostPilot.Core;

/// <summary>
/// A player's items in the world's own save file, for people who aren't online: looked at at any time, changed only while
/// they're away. The file is replaced in one step and the version before stays next to it, like Minecraft does itself.
/// </summary>
public static class PlayerFile
{
    static readonly object Gate = new();

    static string? Find(ServerInstance s, string uuid) => !Guid.TryParse(uuid, out var id) ? null :
        new[] { Path.Combine(s.WorldDir, "players", "data"), Path.Combine(s.WorldDir, "playerdata") }
            .Select(d => Path.Combine(d, id.ToString("D") + ".dat")).FirstOrDefault(File.Exists);

    static Nbt Open(string file)
    {
        try { return Nbt.ReadFile(file); }
        catch (Exception e) when (e is InvalidDataException or IOException or UnauthorizedAccessException)
        { throw new InvalidOperationException("Their save file can't be read right now."); }
    }

    /// <summary>What they carry and what's in their ender chest. Null when they never joined this world.</summary>
    public static (JsonObject inv, JsonObject ender)? Items(ServerInstance s, string uuid)
    {
        if (Find(s, uuid) is not { } file) return null;
        var player = Open(file);
        return (GameItem.Inventory(player["Inventory"], player["equipment"]), GameItem.Ender(player["EnderItems"]));
    }

    /// <summary>Puts <paramref name="item"/> (or nothing) in a slot.</summary>
    public static void Set(ServerInstance s, string uuid, bool ender, int slot, JsonObject? item) =>
        Change(s, uuid, p => Put(p, ender, slot, item == null ? null : GameItem.FromRaw(item, s.Config.McVersion), s.Config.McVersion));

    /// <summary>Swaps two slots, so nothing is lost or doubled.</summary>
    public static void Move(ServerInstance s, string uuid, bool fromEnder, int from, bool toEnder, int to) => Change(s, uuid, p =>
    {
        var mc = s.Config.McVersion;
        var (a, b) = (Take(p, fromEnder, from), Take(p, toEnder, to));
        Put(p, toEnder, to, a, mc);
        Put(p, fromEnder, from, b, mc);
    });

    /// <summary>Everything at once, for putting a saved copy back.</summary>
    public static void SetAll(ServerInstance s, string uuid, JsonObject inv, JsonObject ender) => Change(s, uuid, p =>
    {
        var mc = s.Config.McVersion;
        var items = new List<(bool ender, int slot, Nbt item)>();
        foreach (var (isEnder, from) in new[] { (false, inv), (true, ender) })
            foreach (var (k, v) in from)
                if (int.TryParse(k, out var slot) && v is JsonObject raw) { Check(isEnder, slot); items.Add((isEnder, slot, GameItem.FromRaw(raw, mc))); }
        p.Set("Inventory", Nbt.List());
        p.Set("EnderItems", Nbt.List());
        p.Remove("equipment");
        foreach (var (e, slot, item) in items) Put(p, e, slot, item, mc);
    });

    /// <summary>One of the panel's requests about someone who isn't online, worded like the ones the Link mod gets.</summary>
    public static JsonNode? Do(ServerInstance s, string? op, string uuid, JsonObject m)
    {
        bool Ender(string key) => (string?)m[key] == "ender";
        int Slot(string key) => (int?)GameItem.Number(m[key]) ?? throw new InvalidOperationException("No slot was picked.");
        switch (op)
        {
            case "inventory": return Items(s, uuid) is var (inv, ender) ? new JsonObject { ["inv"] = inv, ["ender"] = ender } : null;
            case "setSlot": Set(s, uuid, Ender("where"), Slot("slot"), m["item"] as JsonObject); return null;
            case "move": Move(s, uuid, Ender("fromWhere"), Slot("from"), Ender("toWhere"), Slot("to")); return null;
            case "setAll": SetAll(s, uuid, m["inv"]!.AsObject(), m["ender"]!.AsObject()); return null;
            default: throw new InvalidOperationException("They're not online.");
        }
    }

    public static void Check(bool ender, int slot)
    {
        if (slot < 0 || slot >= (ender ? 27 : 41)) throw new InvalidOperationException("There's no such slot.");
    }

    static void Change(ServerInstance s, string uuid, Action<Nbt> change)
    {
        lock (Gate)
        {
            var file = Find(s, uuid) ?? throw new InvalidOperationException("They haven't joined this world yet, so there is nothing to change.");
            var player = Open(file);
            change(player);
            byte[] bytes;
            try { bytes = player.ToFile(); }
            catch (InvalidDataException) { throw new InvalidOperationException("That item can't be saved in their file."); }
            // Looked at again at the last moment: the server reads this file when they join and writes it when they leave.
            if (s.PlayerIsOn(uuid)) throw new InvalidOperationException("They just joined. Try again.");
            var fresh = file + ".hostpilot";
            File.WriteAllBytes(fresh, bytes);
            File.Replace(fresh, file, file + "_old");
        }
    }

    static Nbt? Take(Nbt p, bool ender, int slot)
    {
        Check(ender, slot);
        if (!ender && GameItem.WornKey(slot) is { } key && p["equipment"]?[key] is { } worn) return worn;
        var number = ender ? slot : GameItem.FileSlot(slot);
        return p[ender ? "EnderItems" : "Inventory"]?.Items.FirstOrDefault(i => i["Slot"]?.AsInt == number);
    }

    static void Put(Nbt p, bool ender, int slot, Nbt? item, string mc)
    {
        Check(ender, slot);
        var bare = item == null ? null : Nbt.Map(item.Entries.Where(e => e.Key != "Slot").Select(e => (e.Key, (Nbt?)e.Value)).ToArray());
        if (!ender && GameItem.WornKey(slot) is { } key && GameItem.WornApart(mc))
        {
            var worn = p["equipment"];
            if (worn == null) p.Set("equipment", worn = Nbt.Map());
            if (bare == null) worn.Remove(key); else worn.Set(key, bare);
            return;
        }
        var number = ender ? slot : GameItem.FileSlot(slot);
        var name = ender ? "EnderItems" : "Inventory";
        var items = (p[name]?.Items ?? []).Where(i => i["Slot"]?.AsInt != number).ToList();
        if (bare != null)
        {
            var numbered = Nbt.Map(("Slot", Nbt.Num(Nbt.Kind.Byte, (long)number)));
            foreach (var (k, v) in bare.Entries) numbered.Set(k, v);
            items.Add(numbered);
        }
        p.Set(name, Nbt.List(items));
    }
}
