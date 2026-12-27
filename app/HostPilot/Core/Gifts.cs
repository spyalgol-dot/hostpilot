using System.Text.Json;
using System.Text.Json.Nodes;

namespace HostPilot.Core;

/// <summary>One line of the give window: an item, how many, and what's special about it (levels by enchantment id, use already taken off a tool).</summary>
public sealed record Gift(string Id, int Count, Dictionary<string, int>? Enchants = null, string? Name = null, int? Damage = null);
public sealed record GiftRequest(List<string>? Players, List<Gift>? Items);

/// <summary>What became of one item for one player. Full: the rest had no room.</summary>
public sealed record GiftResult(string Player, string Id, int Wanted, int Given, bool Full = false, string? Error = null);

/// <summary>
/// Giving items: writes them the way the server's Minecraft version wants them, splits them into stacks and only gives
/// what there's room for, so nothing ends up on the ground.
/// </summary>
public static class Gifts
{
    public const int MostItems = 60, MostPlayers = 500, MostLevel = 255, LongestName = 100;
    const int Slots = 36;

    /// <summary>One piece of a gift as the panel, the Link mod and GameItem.FromRaw read it.</summary>
    public static JsonObject Raw(Gift g, string mc)
    {
        if (!GameItem.IsId(g.Id)) throw new InvalidOperationException("That isn't an item.");
        var id = g.Id.Contains(':') ? g.Id : "minecraft:" + g.Id;
        var enchants = (g.Enchants ?? []).Where(e => e.Value > 0).ToDictionary(e => e.Key.Contains(':') ? e.Key : "minecraft:" + e.Key, e => Math.Min(e.Value, MostLevel));
        if (enchants.Keys.Any(k => !GameItem.IsId(k))) throw new InvalidOperationException("That isn't an enchantment.");
        var name = g.Name?.ReplaceLineEndings(" ").Trim() is { Length: > 0 } n ? n.Length > LongestName ? n[..LongestName] : n : null;
        var damage = Math.Max(0, g.Damage ?? 0);
        var raw = new JsonObject { ["id"] = id, ["count"] = 1 };
        var book = id == "minecraft:enchanted_book"; // it holds them for an anvil, others wear them
        bool From(string v) => ServerTypes.Compare(mc, v) >= 0;
        // A name in slanted letters is what an anvil makes; one the owner gives stands straight.
        JsonObject Text() => new() { ["text"] = name, ["italic"] = false };

        if (GameItem.Components(mc))
        {
            var c = new JsonObject();
            if (enchants.Count > 0)
            {
                var levels = new JsonObject(enchants.Select(e => KeyValuePair.Create(e.Key, (JsonNode?)e.Value)));
                c[book ? "minecraft:stored_enchantments" : "minecraft:enchantments"] = From("1.21.5") ? levels : new JsonObject { ["levels"] = levels };
            }
            if (name != null) c["minecraft:custom_name"] = From("1.21.5") ? Text() : Text().ToJsonString(Json);
            if (damage > 0) c["minecraft:damage"] = damage;
            if (c.Count > 0) raw["components"] = c;
            return raw;
        }
        var tag = Nbt.Map();
        if (enchants.Count > 0)
        {
            if (!From("1.13")) throw new InvalidOperationException("Enchantments need Minecraft 1.13 or newer here.");
            tag.Set(book ? "StoredEnchantments" : "Enchantments", Nbt.List(enchants.Select(e => Nbt.Map(("id", Nbt.Str(e.Key)), ("lvl", Nbt.Num(Nbt.Kind.Short, e.Value))))));
        }
        if (name != null) tag.Set("display", Nbt.Map(("Name", Nbt.Str(From("1.13") ? Text().ToJsonString(Json) : name))));
        if (damage > 0 && From("1.13")) tag.Set("Damage", Nbt.Int(damage));
        if (tag.Entries.Count > 0) raw["snbt"] = Nbt.Map(("id", Nbt.Str(id)), ("tag", tag)).ToString();
        return raw;
    }

    static readonly JsonSerializerOptions Json = new() { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    /// <summary>Where a gift goes: the slot and how many it holds afterwards. Fills stacks of the same plain item first.</summary>
    public static List<(int slot, int count, int added)> Places(JsonObject inv, Gift g, int stack, int wanted)
    {
        var places = new List<(int, int, int)>();
        var special = g.Enchants is { Count: > 0 } || !string.IsNullOrWhiteSpace(g.Name) || g.Damage > 0;
        if (!special && stack > 1)
            for (var i = 0; i < Slots && wanted > 0; i++)
                if (inv[i.ToString()] is JsonObject here && (string?)here["id"] == g.Id && IsPlain(here["raw"]) && (int?)GameItem.Number(here["count"]) is { } has && has < stack)
                {
                    var add = Math.Min(stack - has, wanted);
                    places.Add((i, has + add, add));
                    wanted -= add;
                }
        for (var i = 0; i < Slots && wanted > 0; i++)
            if (inv[i.ToString()] == null)
            {
                var add = Math.Min(stack, wanted);
                places.Add((i, add, add));
                wanted -= add;
            }
        return places;
    }

    static bool IsPlain(JsonNode? raw) => raw?["components"] is not JsonObject { Count: > 0 } && ((string?)raw?["snbt"] is not { } s || !s.Contains("tag:"));

    public static async Task<List<GiftResult>> GiveAsync(ServerInstance s, GiftRequest r, Func<string, int> stackOf, Func<string, string> nameOf, Func<JsonObject, Task<JsonNode?>> ask)
    {
        if (r.Players is not { Count: > 0 } players || r.Items is not { Count: > 0 } items) throw new InvalidOperationException("Pick at least one item and one player.");
        if (items.Count > MostItems || players.Count > MostPlayers) throw new InvalidOperationException("That's too much at once.");
        var mc = s.Config.McVersion;
        var ready = items.Select(g => (gift: g with { Id = g.Id.Contains(':') ? g.Id : "minecraft:" + g.Id }, raw: Raw(g, mc))).ToList();
        foreach (var (g, _) in ready)
            if (g.Count < 1 || g.Count > Slots * stackOf(g.Id)) throw new InvalidOperationException($"{nameOf(g.Id)}: pick from 1 to {Slots * stackOf(g.Id)}.");

        var done = new List<GiftResult>();
        foreach (var uuid in players.Distinct())
        {
            JsonObject inv;
            try
            {
                inv = (await ask(new() { ["op"] = "inventory", ["uuid"] = uuid }))?["inv"] as JsonObject
                      ?? throw new InvalidOperationException("They haven't joined this world yet, so there is nothing to change.");
                inv = inv.DeepClone().AsObject();
            }
            catch (Exception e) when (e is InvalidOperationException or IOException or TaskCanceledException)
            {
                done.AddRange(ready.Select(x => new GiftResult(uuid, x.gift.Id, x.gift.Count, 0, false, e.Message)));
                continue;
            }
            foreach (var (g, raw) in ready)
            {
                var places = Places(inv, g, stackOf(g.Id), g.Count);
                var given = 0;
                string? error = null;
                try
                {
                    if (s.Link is { } link && link.Players.ContainsKey(uuid))
                    {
                        var fits = places.Sum(p => p.added);
                        // The console takes any number at once; the Link mod a stack at a time.
                        if (link is ConsoleLink && fits > 0)
                        {
                            await ask(new() { ["op"] = "give", ["uuid"] = uuid, ["item"] = raw.DeepClone(), ["total"] = fits });
                            given = fits;
                        }
                        else
                            foreach (var p in places)
                            {
                                var part = raw.DeepClone().AsObject();
                                part["count"] = p.added;
                                await ask(new() { ["op"] = "give", ["uuid"] = uuid, ["item"] = part });
                                given += p.added;
                            }
                    }
                    else
                        foreach (var p in places)
                        {
                            var part = raw.DeepClone().AsObject();
                            part["count"] = p.count;
                            await ask(new() { ["op"] = "setSlot", ["uuid"] = uuid, ["where"] = "inv", ["slot"] = p.slot, ["item"] = part });
                            given += p.added;
                        }
                }
                catch (Exception e) when (e is InvalidOperationException or IOException or TaskCanceledException) { error = e.Message; }
                // What the next item finds: the slots just used are taken.
                foreach (var p in places) inv[p.slot.ToString()] = new JsonObject { ["id"] = g.Id, ["count"] = p.count, ["raw"] = raw.DeepClone() };
                done.Add(new(uuid, g.Id, g.Count, given, error == null && given < g.Count, error));
            }
        }
        return done;
    }
}
