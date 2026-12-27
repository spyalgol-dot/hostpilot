using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace HostPilot.Core;

/// <summary>
/// Items as Minecraft's console and player files write them, turned into what the panel shows and back. Minecraft
/// changed the format twice: "Count" and "tag" up to 1.20.4, "count" and "components" since, and worn items moved out of
/// the inventory list in 1.21.5.
/// </summary>
public static partial class GameItem
{
    /// <summary>Slot numbers the panel uses: 0-8 hotbar, 9-35 inventory, 36-39 feet to head, 40 off hand.</summary>
    public const int Feet = 36, Legs = 37, Chest = 38, Head = 39, OffHand = 40;
    static readonly (string key, int slot)[] Worn = [("feet", Feet), ("legs", Legs), ("chest", Chest), ("head", Head), ("offhand", OffHand)];

    public static bool Components(string mc) => ServerTypes.Compare(mc, "1.20.5") >= 0;
    public static bool WornApart(string mc) => ServerTypes.Compare(mc, "1.21.5") >= 0;

    [GeneratedRegex(@"\A[a-z0-9_.-]+(?::[a-z0-9_./-]+)?\z")] private static partial Regex Id();
    public static bool IsId(string? id) => id != null && Id().IsMatch(id);

    // ---------- lists of slots ----------

    /// <summary>The panel's slot numbers with their items, from an "Inventory" list and (1.21.5 and up) "equipment".</summary>
    public static JsonObject Inventory(Nbt? list, Nbt? equipment)
    {
        var o = new JsonObject();
        foreach (var item in list?.Items ?? [])
            if (Slot(item) is { } slot && View(item) is { } view) o[slot.ToString()] = view;
        foreach (var (key, slot) in Worn)
            if (equipment?[key] is { } item && View(item) is { } view) o[slot.ToString()] = view;
        return o;
    }

    public static JsonObject Ender(Nbt? list)
    {
        var o = new JsonObject();
        foreach (var item in list?.Items ?? [])
            if (item["Slot"]?.AsInt is >= 0 and < 27 and var slot && View(item) is { } view) o[slot.ToString()] = view;
        return o;
    }

    static int? Slot(Nbt item) => item["Slot"]?.AsInt switch
    {
        >= 0 and < 36 and var n => n,
        >= 100 and <= 103 and var n => n - 100 + Feet,
        -106 => OffHand,
        _ => null,
    };

    /// <summary>The number a slot has in the "Inventory" list of a player file, for versions that keep worn items there.</summary>
    public static int FileSlot(int slot) => slot < Feet ? slot : slot == OffHand ? -106 : slot - Feet + 100;
    public static string? WornKey(int slot) => Worn.FirstOrDefault(w => w.slot == slot).key;

    // ---------- one item ----------

    /// <summary>What the panel shows, plus the item itself under "raw" (its exact text too, so nothing is lost on the way back).</summary>
    public static JsonObject? View(Nbt item)
    {
        var id = item["id"]?.AsText;
        var count = (item["count"] ?? item["Count"])?.AsInt ?? 1;
        if (id == null || count < 1 || id is "minecraft:air" or "air") return null;
        if (!id.Contains(':')) id = "minecraft:" + id;
        var (components, tag) = (item["components"], item["tag"]);
        Nbt? C(string key) => components?["minecraft:" + key] ?? components?[key];

        var custom = PlainText(C("custom_name") ?? tag?["display"]?["Name"]);
        var o = new JsonObject
        {
            ["id"] = id, ["count"] = count, ["name"] = custom ?? PlainText(C("item_name")) ?? Nice(id), ["custom"] = custom != null,
        };
        var maxDamage = C("max_damage")?.AsInt ?? Durability(id);
        o["max"] = C("max_stack_size")?.AsInt ?? (maxDamage != null ? 1 : 64);
        if (maxDamage != null)
        {
            o["damage"] = (C("damage") ?? tag?["Damage"])?.AsInt ?? 0;
            o["maxDamage"] = maxDamage;
        }
        var enchants = Enchants(C("enchantments")).Concat(Enchants(C("stored_enchantments")))
            .Concat(OldEnchants(tag?["Enchantments"])).Concat(OldEnchants(tag?["StoredEnchantments"])).ToList();
        if (enchants.Count > 0) o["enchants"] = new JsonArray(enchants.Select(e => (JsonNode)e).ToArray());
        var holds = (C("container") ?? C("bundle_contents") ?? tag?["BlockEntityTag"]?["Items"] ?? tag?["Items"])?.Items.Count ?? 0;
        if (holds > 0) o["holds"] = holds;

        // What a resource pack or a dye changes about its picture. Since 1.20.5 the panel finds these among the components.
        var look = new JsonObject();
        if (tag?["CustomModelData"]?.AsInt is { } model) look["n"] = model;
        if (tag?["display"]?["color"]?.AsInt is { } dye) look["dye"] = dye & 0xFFFFFF;
        if (look.Count > 0) o["look"] = look;

        var raw = new JsonObject { ["id"] = id, ["count"] = count };
        if (components?.ToJson() is JsonObject c) raw["components"] = c;
        if (item.IsCut) raw["cut"] = true;
        else raw["snbt"] = Clean(item).ToString();
        o["raw"] = raw;
        return o;
    }

    /// <summary>The same item without the number of the slot it was in.</summary>
    static Nbt Clean(Nbt item)
    {
        var n = Nbt.Map();
        foreach (var (k, v) in item.Entries) if (k != "Slot") n.Set(k, v);
        return n;
    }

    /// <summary>A number from the panel or from here: a node made in code only gives back the exact type it was made with.</summary>
    internal static double? Number(JsonNode? n) =>
        n is not JsonValue v ? null : v.TryGetValue(out double d) ? d : v.TryGetValue(out int i) ? i : v.TryGetValue(out long l) ? l : null;

    /// <summary>An item from the panel (what View put under "raw", maybe with another count, or just an id and count).</summary>
    public static Nbt FromRaw(JsonObject raw, string mc)
    {
        var id = (string?)raw["id"];
        if (!IsId(id)) throw new InvalidOperationException("That isn't an item.");
        if (raw["cut"] != null) throw new InvalidOperationException("This item holds more than the server's console can show, so it can only be moved, not copied.");
        var count = (int?)GameItem.Number(raw["count"]) ?? 1;
        if (count is < 1 or > 99) throw new InvalidOperationException("The count goes from 1 to 99.");
        Nbt item;
        if ((string?)raw["snbt"] is { } text) item = Nbt.Parse(text) is { Type: Nbt.Kind.Map } n ? Clean(n) : throw new InvalidOperationException("That saved item is damaged.");
        else
        {
            item = Nbt.Map(("id", Nbt.Str(id!)));
            if (Components(mc) && Nbt.FromJson(raw["components"]) is { Entries.Count: > 0 } c) item.Set("components", c);
        }
        if (Components(mc))
        {
            if (item["tag"] is { Entries.Count: > 0 }) throw new InvalidOperationException("This item was saved with an older Minecraft version, in a form this one can't read.");
            item.Remove("Count"); item.Remove("tag");
            item.Set("count", Nbt.Int(count));
        }
        else
        {
            if (item["components"] is { Entries.Count: > 0 }) throw new InvalidOperationException("This item was saved with a newer Minecraft version, in a form this one can't read.");
            item.Remove("count"); item.Remove("components");
            item.Set("Count", Nbt.Num(Nbt.Kind.Byte, (long)count));
        }
        return item;
    }

    /// <summary>How /give and /item write it: minecraft:stone[minecraft:damage=5] or, before 1.20.5, minecraft:stone{Damage:5}.</summary>
    public static (string item, int count) ForCommand(Nbt item)
    {
        var id = item["id"]!.Text;
        var count = (item["count"] ?? item["Count"])?.AsInt ?? 1;
        if (item["components"] is { Entries.Count: > 0 } c)
            return ($"{id}[{string.Join(',', c.Entries.Select(e => e.Key.StartsWith('!') ? e.Key : $"{e.Key}={e.Value}"))}]", count);
        return (item["tag"] is { Entries.Count: > 0 } tag ? id + tag : id, count);
    }

    // ---------- names ----------

    static readonly string[] Roman = ["", "I", "II", "III", "IV", "V", "VI", "VII", "VIII", "IX", "X"];
    static readonly HashSet<string> OneLevel =
        ["mending", "silk_touch", "infinity", "channeling", "multishot", "aqua_affinity", "flame", "binding_curse", "vanishing_curse"];

    static IEnumerable<string> Enchants(Nbt? map) =>
        ((map?["levels"] is { Type: Nbt.Kind.Map } levels ? levels : map)?.Entries ?? [])
        .Where(e => e.Value.IsNumber && e.Key != "show_in_tooltip").Select(e => EnchantName(e.Key, e.Value.AsInt ?? 1));

    static IEnumerable<string> OldEnchants(Nbt? list) =>
        (list?.Items ?? []).Where(e => e["id"]?.AsText != null).Select(e => EnchantName(e["id"]!.Text, e["lvl"]?.AsInt ?? 1));

    internal static string EnchantName(string id, int level)
    {
        var key = id[(id.IndexOf(':') + 1)..];
        var name = key.EndsWith("_curse") ? "Curse of " + Nice(key[..^6]) : key == "sweeping" ? "Sweeping Edge" : Nice(key);
        return OneLevel.Contains(key) && level == 1 ? name : $"{name} {(level > 0 && level < Roman.Length ? Roman[level] : level)}";
    }

    /// <summary>minecraft:potion_of_the_deep → Potion of the Deep.</summary>
    public static string Nice(string id)
    {
        var words = id[(id.IndexOf(':') + 1)..].Replace('/', ' ').Split('_', StringSplitOptions.RemoveEmptyEntries);
        return string.Join(' ', words.Select((w, i) => i > 0 && w is "of" or "the" or "on" or "a" or "and" or "with" && i > 0 ? w : char.ToUpperInvariant(w[0]) + w[1..]));
    }

    /// <summary>The words of a name, which is JSON inside a text up to 1.21.4 and plain data after.</summary>
    static string? PlainText(Nbt? name)
    {
        if (name == null) return null;
        var node = name.ToJson();
        if (name.AsText is { } text && text.TrimStart() is ['{' or '[' or '"', ..]) node = Json.ParseOrNull(text) ?? node;
        var words = Words(node, 0);
        return words.Length == 0 ? null : words.Length > 200 ? words[..200] : words;
    }

    static string Words(JsonNode? n, int depth) => depth > 32 ? "" : n switch
    {
        JsonObject o => ((o["text"] ?? o[""]) is JsonValue t ? t.ToString() : o["fallback"] is JsonValue f ? f.ToString() : o["translate"] is JsonValue k ? Nice(k.ToString()[(k.ToString().LastIndexOf('.') + 1)..]) : "")
                        + Words(o["extra"], depth + 1),
        JsonArray a => string.Concat(a.Select(x => Words(x, depth + 1))),
        JsonValue v => v.ToString(),
        _ => "",
    };

    // ---------- durability ----------

    static readonly Dictionary<string, int> Single = new()
    {
        ["bow"] = 384, ["crossbow"] = 465, ["trident"] = 250, ["shield"] = 336, ["elytra"] = 432, ["fishing_rod"] = 64,
        ["flint_and_steel"] = 64, ["shears"] = 238, ["carrot_on_a_stick"] = 25, ["warped_fungus_on_a_stick"] = 100, ["brush"] = 64, ["mace"] = 500,
        ["wolf_armor"] = 64,
    };
    static readonly Dictionary<string, int> Tool = new()
        { ["wooden"] = 59, ["stone"] = 131, ["copper"] = 190, ["iron"] = 250, ["golden"] = 32, ["diamond"] = 1561, ["netherite"] = 2031 };
    static readonly Dictionary<string, int> Armor = new()
        { ["leather"] = 5, ["copper"] = 11, ["chainmail"] = 15, ["iron"] = 15, ["golden"] = 7, ["diamond"] = 33, ["netherite"] = 37, ["turtle"] = 25 };

    /// <summary>How much use a Minecraft tool or piece of armour takes. The console doesn't say; other mods' items just show none.</summary>
    internal static int? Durability(string id)
    {
        if (!id.StartsWith("minecraft:")) return null;
        var name = id["minecraft:".Length..];
        if (Single.TryGetValue(name, out var n)) return n;
        if (name.IndexOf('_') is not (> 0 and var cut)) return null;
        var (of, what) = (name[..cut], name[(cut + 1)..]);
        var part = what switch { "helmet" => 11, "chestplate" => 16, "leggings" => 15, "boots" => 13, _ => 0 };
        if (part > 0) return Armor.TryGetValue(of, out var a) ? a * part : null;
        return what is "sword" or "pickaxe" or "axe" or "shovel" or "hoe" or "spear" && Tool.TryGetValue(of, out var t) ? t : null;
    }
}
