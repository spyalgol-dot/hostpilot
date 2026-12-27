using System.Text.Json;
using System.Text.Json.Nodes;

namespace HostPilot.Core;

/// <summary>
/// What a give window wants to know about an item and no file of the game says: its group, how many go in one slot, how
/// much use it takes. By name, which also fits most mods' items; the Link mod tells it exactly (see Learn).
/// </summary>
public static class ItemFacts
{
    /// <summary>The groups of the give window. The panel gets their numbers.</summary>
    public enum Kind { Blocks, Tools, Combat, Food, Redstone, Magic, Eggs, Other }

    static readonly HashSet<string> Sixteen = ["ender_pearl", "snowball", "bucket", "honey_bottle", "written_book", "armor_stand"];
    static readonly string[] Alone =
    [
        "bow", "crossbow", "trident", "shield", "elytra", "fishing_rod", "flint_and_steel", "shears", "carrot_on_a_stick", "warped_fungus_on_a_stick", "brush", "mace",
        "potion", "splash_potion", "lingering_potion", "enchanted_book", "writable_book", "knowledge_book", "debug_stick", "spyglass", "goat_horn", "totem_of_undying", "saddle", "cake",
        "minecart", "shulker_box", "bundle", "mushroom_stew", "rabbit_stew", "beetroot_soup", "suspicious_stew",
    ];
    static readonly string[] AloneEnds =
    [
        "_sword", "_pickaxe", "_axe", "_shovel", "_hoe", "_spear", "_helmet", "_chestplate", "_leggings", "_boots", "_horse_armor", "_nautilus_armor", "_bucket", "_bed", "_boat", "_raft",
        "_minecart", "_shulker_box", "_bundle", "_harness", "_banner_pattern", "_bow", "_crossbow", "_shield", "_paxel", "_hammer", "_wrench", "_dagger", "_knife", "_scythe", "_backpack",
    ];
    static readonly string[] Redstone =
    [
        "redstone", "repeater", "comparator", "piston", "observer", "hopper", "dropper", "dispenser", "lever", "_button", "pressure_plate", "tripwire", "daylight_detector", "sculk_sensor",
        "target", "_rail", "note_block", "crafter", "lightning_rod", "_bulb", "tnt",
    ];
    static readonly string[] Foods =
    [
        "apple", "bread", "beef", "porkchop", "chicken", "mutton", "rabbit", "cod", "salmon", "tropical_fish", "pufferfish", "potato", "carrot", "beetroot", "melon_slice", "sweet_berries",
        "glow_berries", "cookie", "cake", "pie", "stew", "soup", "honey_bottle", "chorus_fruit", "dried_kelp", "rotten_flesh", "spider_eye", "steak", "burger", "sandwich", "pasta", "salad",
        "cheese", "juice", "bacon", "noodles", "rice", "sushi", "pizza", "sausage",
    ];

    static string Bare(string id) => id[(Math.Max(id.IndexOf(':'), id.LastIndexOf('/')) + 1)..];

    static bool Word(string name, string word) =>
        name == word || name.EndsWith("_" + word) || name.StartsWith(word + "_") || name.Contains("_" + word + "_");

    public static Kind Of(string id, bool block)
    {
        var n = Bare(id);
        if (n.EndsWith("_spawn_egg")) return Kind.Eggs;
        if (Redstone.Any(r => r[0] == '_' ? n.EndsWith(r) : Word(n, r)) || n == "rail") return n == "redstone_ore" || n.EndsWith("_redstone_ore") ? Kind.Blocks : Kind.Redstone;
        if (n.EndsWith("potion") || n is "enchanted_book" or "experience_bottle" or "enchanting_table" or "brewing_stand" or "tipped_arrow" or "totem_of_undying") return Kind.Magic;
        if (n.EndsWith("_sword") || n.EndsWith("_spear") || n.EndsWith("_helmet") || n.EndsWith("_chestplate") || n.EndsWith("_leggings") || n.EndsWith("_boots") || n.EndsWith("_armor")
            || Word(n, "bow") || Word(n, "arrow") || Word(n, "dagger") || n.EndsWith("crossbow") || n is "shield" or "trident" or "mace" or "elytra") return Kind.Combat;
        if (n.EndsWith("_pickaxe") || n.EndsWith("_axe") || n.EndsWith("_shovel") || n.EndsWith("_hoe") || n.EndsWith("bucket") || n.EndsWith("_boat") || n.EndsWith("_raft") || n.EndsWith("minecart")
            || Word(n, "hammer") || Word(n, "wrench") || Word(n, "knife") || Word(n, "paxel")
            || n is "shears" or "fishing_rod" or "flint_and_steel" or "brush" or "spyglass" or "compass" or "recovery_compass" or "clock" or "lead" or "name_tag" or "saddle" or "map" or "bundle") return Kind.Tools;
        if (!block && Foods.Any(f => Word(n, f)) && !n.EndsWith("_seeds") && !n.EndsWith("_on_a_stick") && !n.EndsWith("_foot") && !n.EndsWith("_hide")) return Kind.Food;
        return block ? Kind.Blocks : n == "cake" ? Kind.Food : Kind.Other;
    }

    /// <summary>How many of it go in one slot.</summary>
    public static int Stack(string id)
    {
        var n = Bare(id);
        if (Sixteen.Contains(n) || n is "egg" or "blue_egg" or "brown_egg" || n.EndsWith("_sign") || n.EndsWith("_banner")) return 16;
        return Alone.Contains(n) || n.StartsWith("music_disc_") || AloneEnds.Any(n.EndsWith) ? 1 : 64;
    }

    static readonly Dictionary<string, int> Levels = new()
    {
        ["protection"] = 4, ["fire_protection"] = 4, ["feather_falling"] = 4, ["blast_protection"] = 4, ["projectile_protection"] = 4, ["respiration"] = 3, ["aqua_affinity"] = 1, ["thorns"] = 3,
        ["depth_strider"] = 3, ["frost_walker"] = 2, ["binding_curse"] = 1, ["soul_speed"] = 3, ["swift_sneak"] = 3, ["sharpness"] = 5, ["smite"] = 5, ["bane_of_arthropods"] = 5, ["knockback"] = 2,
        ["fire_aspect"] = 2, ["looting"] = 3, ["sweeping"] = 3, ["sweeping_edge"] = 3, ["efficiency"] = 5, ["silk_touch"] = 1, ["unbreaking"] = 3, ["fortune"] = 3, ["power"] = 5, ["punch"] = 2,
        ["flame"] = 1, ["infinity"] = 1, ["luck_of_the_sea"] = 3, ["lure"] = 3, ["loyalty"] = 3, ["impaling"] = 5, ["riptide"] = 3, ["channeling"] = 1, ["multishot"] = 1, ["quick_charge"] = 3,
        ["piercing"] = 4, ["mending"] = 1, ["vanishing_curse"] = 1, ["density"] = 5, ["breach"] = 4, ["wind_burst"] = 3, ["lunge"] = 3,
    };

    /// <summary>The highest level the game itself gives out. More is allowed; a mod's own counts as 5.</summary>
    public static int MaxLevel(string enchantment) => enchantment.StartsWith("minecraft:") && Levels.TryGetValue(enchantment[10..], out var n) ? n : 5;

    // ---------- what the Link mod says ----------

    static string FileOf(string dir) => Path.Combine(Paths.Cache, "items", $"sizes-{Convert.ToHexString(System.Security.Cryptography.SHA1.HashData(System.Text.Encoding.UTF8.GetBytes(dir)))[..16].ToLowerInvariant()}.json");

    /// <summary>
    /// Keeps the Link mod's answer (id: [per slot, use it takes]) for when the server is off. Null, from an older mod, changes nothing.
    /// </summary>
    public static void Learn(string dir, JsonNode? sizes)
    {
        if (sizes is not JsonObject { Count: > 0 } o) return;
        var file = FileOf(dir);
        var text = o.ToJsonString();
        try
        {
            if (File.Exists(file) && File.ReadAllText(file) == text) return;
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            File.WriteAllText(file, text);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { /* only a memory for later */ }
    }

    /// <summary>What was learned about a server's items; empty when nothing was.</summary>
    public static Dictionary<string, (int stack, int uses)> Learned(string dir)
    {
        var known = new Dictionary<string, (int, int)>();
        try
        {
            if (new FileInfo(FileOf(dir)) is { Exists: true, Length: < 8 << 20 } f && JsonNode.Parse(File.ReadAllText(f.FullName)) is JsonObject o)
                foreach (var (id, v) in o)
                    if (v is JsonArray { Count: 2 } a && GameItem.Number(a[0]) is >= 1 and <= 99 and var stack && GameItem.Number(a[1]) is >= 0 and < int.MaxValue and var uses) known[id] = ((int)stack, (int)uses);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException or ArgumentException) { }
        return known;
    }

    public static int Stack(string id, Dictionary<string, (int stack, int uses)> learned) => learned.TryGetValue(id, out var l) ? l.stack : Stack(id);
    public static int Uses(string id, Dictionary<string, (int stack, int uses)> learned) => learned.TryGetValue(id, out var l) ? l.uses : GameItem.Durability(id) ?? 0;
}
