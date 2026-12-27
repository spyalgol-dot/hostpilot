using System.Numerics;
using System.Text.Json.Nodes;

namespace HostPilot.Core;

/// <summary>
/// Turns a model into the sides to draw: the boxes it's made of (or its flat layers), or for the things Minecraft builds
/// in code instead (chests, beds, shields, heads, banners…) the same boxes the game uses. Then turns and scales it the way
/// the model says it lies in the inventory.
/// </summary>
sealed class ItemShape(ItemArt art, string? olderItem, ItemLook look, List<Side> to)
{
    const int MaxSides = 6000;
    static float? Num(JsonNode? n) => GameItem.Number(n) is { } d ? (float)d : null;
    static Vector3 V(JsonNode? n, float otherwise) => n is JsonArray { Count: 3 } a ? new(Num(a[0]) ?? otherwise, Num(a[1]) ?? otherwise, Num(a[2]) ?? otherwise) : new(otherwise);

    /// <summary>A model with everything its parents add to it.</summary>
    sealed class Whole
    {
        public readonly Dictionary<string, string> Textures = [];
        public JsonArray? Elements;
        public JsonObject? Lying;
        public string? Light;
        public bool Flat, Coded;
    }

    public void Add(ItemArt.Part part)
    {
        var node = part.Model != null ? new JsonObject { ["parent"] = part.Model } : null;
        if (part.Special == null) { if (node != null) Model(node, part.Tints, new(), 0); return; }
        var whole = Follow(node, new());
        Special(((string?)part.Special["type"] ?? "").Replace("minecraft:", ""), part.Special, whole, null);
    }

    Whole Follow(JsonNode? json, Dictionary<string, string> outer)
    {
        var w = new Whole();
        foreach (var (k, v) in outer) w.Textures[k] = v;
        for (var depth = 0; depth < 32 && json is JsonObject o; depth++)
        {
            foreach (var (k, v) in o["textures"] as JsonObject ?? [])
                if ((v is JsonObject sprite ? sprite["sprite"] : v) is JsonValue t && t.TryGetValue(out string? name)) w.Textures.TryAdd(k, name);
            w.Elements ??= o["elements"] as JsonArray;
            w.Lying ??= o["display"]?["gui"] as JsonObject;
            w.Light ??= (string?)o["gui_light"];
            if ((string?)o["parent"] is not { } parent) break;
            switch (parent.Replace("minecraft:", ""))
            {
                case "builtin/generated" or "item/generated" or "builtin/missing": w.Flat = true; break;
                case "builtin/entity": w.Coded = true; break;
            }
            json = art.Model(parent);
        }
        return w;
    }

    void Model(JsonNode json, JsonArray? tints, Dictionary<string, string> outer, int depth)
    {
        if (depth > 6 || to.Count > MaxSides) return;
        // Forge and NeoForge let a model be made of others, or be another one in the inventory.
        var top = Loader(json);
        if (top?["loader"] is JsonValue)
        {
            var kind = (string)top["loader"]!;
            var own = Follow(json, outer).Textures;
            if (kind.EndsWith(":separate_transforms") && (top["perspectives"]?["gui"] ?? top["base"]) is { } one) { Model(one, tints, own, depth + 1); return; }
            if (kind.EndsWith(":obj") && (string?)top["model"] is { } shape)
            {
                var (all, from) = (Follow(json, outer), to.Count);
                ItemObj.Add(art, shape, (string?)top["mtl_override"], top["flip_v"] is JsonValue f && f.TryGetValue(out bool yes) && yes, n => Resolve(all, n), to, MaxSides);
                Lay(from, all.Lying);
                if (to.Count > from) return;
            }
            // A mod's bucket fills itself with its liquid in code: shown as the empty one.
            if (kind.EndsWith("fluid_container") || kind.EndsWith(":bucket") || kind.EndsWith("_bucket")) outer = new(outer) { ["base"] = own.GetValueOrDefault("base") ?? "minecraft:item/bucket" };
            if (kind.EndsWith(":composite") && (top["children"] ?? top["parts"]) is JsonObject children)
            {
                foreach (var (_, child) in children) if (child != null) Model(child, tints, own, depth + 1);
                return;
            }
            // Another mod's own way of building one: what it's built around stands in for it (a flower on its island).
            if (!kind.EndsWith(":obj") && top["elements"] == null && top.AsObject().FirstOrDefault(p => p.Value is JsonObject o && (o["parent"] ?? o["elements"]) != null).Value is { } core)
            {
                var from = to.Count;
                Model(core, tints, own, depth + 1);
                if (to.Count > from) return;
            }
        }
        var w = Follow(json, outer);
        if (w.Elements is { Count: > 0 } boxes)
        {
            var from = to.Count;
            foreach (var b in boxes) if (b != null && to.Count < MaxSides) Box(b, w, tints);
            Lay(from, w.Lying);
        }
        else if (w.Coded && olderItem != null) Special(Older(olderItem), null, w, olderItem);
        else Layers(w, tints);
    }

    /// <summary>The nearest file in the chain that names a loader.</summary>
    JsonNode? Loader(JsonNode? json)
    {
        for (var i = 0; i < 32 && json is JsonObject o; i++)
        {
            if (o["loader"] != null) return o;
            json = (string?)o["parent"] is { } p ? art.Model(p) : null;
        }
        return null;
    }

    static string? Resolve(Whole w, string? name)
    {
        for (var i = 0; i < 16 && name != null; i++)
        {
            // Before 1.13 the # could be left out.
            if (!name.StartsWith('#')) return w.Textures.TryGetValue(name, out var same) && same != name ? same.StartsWith('#') ? Resolve(w, same) : same : name;
            if (!w.Textures.TryGetValue(name[1..], out name)) return null;
        }
        return null;
    }

    // ---------- flat pictures ----------

    void Layers(Whole w, JsonArray? tints)
    {
        var from = to.Count;
        var keys = Enumerable.Range(0, 16).Select(i => $"layer{i}").Where(w.Textures.ContainsKey).ToList();
        // A bucket or canister of a mod's own (fluid_container) names its parts instead.
        if (keys.Count == 0) keys = new[] { "base", "cover" }.Where(w.Textures.ContainsKey).ToList();
        // Only a mod's own code knows the shape: the texture it goes by is still better than a letter.
        if (keys.Count == 0)
            keys = new[] { "particle", "all", "side", "texture", "front", "0" }
                .Where(k => w.Textures.ContainsKey(k) && Resolve(w, w.Textures[k]) is { } n && (n.Contains("block/") || n.Contains("item/")) && art.Texture(n) != null).Take(1).ToList();
        for (var i = 0; i < keys.Count; i++)
            if (Resolve(w, w.Textures[keys[i]]) is { } name && art.Texture(name) is { } t)
                to.Add(new(new(0, 16, 8 + i * .02f), new(16, 16, 8 + i * .02f), new(0, 0, 8 + i * .02f), new(0, 0), new(1, 0), new(0, 1), t, Tint(tints, i, name), 1, true));
        Lay(from, w.Lying);
    }

    // ---------- boxes ----------

    void Box(JsonNode box, Whole w, JsonArray? tints)
    {
        Vector3 a = V(box["from"], 0), b = V(box["to"], 16);
        var turn = Turn(box["rotation"]);
        foreach (var (dir, face) in box["faces"] as JsonObject ?? [])
        {
            if (face is not JsonObject f || Resolve(w, (string?)f["texture"]) is not { } name || art.Texture(name) is not { } t) continue;
            // Corners as seen from outside that side: top left, top right, bottom left. And the part of the texture a side gets when it doesn't say.
            var (p, q, r, uv) = dir switch
            {
                "north" => (new Vector3(b.X, b.Y, a.Z), new Vector3(a.X, b.Y, a.Z), new Vector3(b.X, a.Y, a.Z), new Vector4(16 - b.X, 16 - b.Y, 16 - a.X, 16 - a.Y)),
                "south" => (new(a.X, b.Y, b.Z), new(b.X, b.Y, b.Z), new(a.X, a.Y, b.Z), new(a.X, 16 - b.Y, b.X, 16 - a.Y)),
                "west" => (new(a.X, b.Y, a.Z), new(a.X, b.Y, b.Z), new(a.X, a.Y, a.Z), new(a.Z, 16 - b.Y, b.Z, 16 - a.Y)),
                "east" => (new(b.X, b.Y, b.Z), new(b.X, b.Y, a.Z), new(b.X, a.Y, b.Z), new(16 - b.Z, 16 - b.Y, 16 - a.Z, 16 - a.Y)),
                "up" => (new(a.X, b.Y, a.Z), new(b.X, b.Y, a.Z), new(a.X, b.Y, b.Z), new(a.X, a.Z, b.X, b.Z)),
                "down" => (new(a.X, a.Y, b.Z), new(b.X, a.Y, b.Z), new(a.X, a.Y, a.Z), new(a.X, 16 - b.Z, b.X, 16 - a.Z)),
                _ => default,
            };
            if (uv == default) continue;
            if (f["uv"] is JsonArray { Count: 4 } u) uv = new(Num(u[0]) ?? 0, Num(u[1]) ?? 0, Num(u[2]) ?? 16, Num(u[3]) ?? 16);
            // The texture's corners in the same order round, moved on by how far it's turned.
            Vector2[] round = [new(uv.X, uv.Y), new(uv.Z, uv.Y), new(uv.Z, uv.W), new(uv.X, uv.W)];
            var by = (int)(Num(f["rotation"]) ?? 0) / 90 % 4;
            Vector2 Corner(int i) => round[((i - by) % 4 + 4) % 4] / 16;
            var tint = (int?)Num(f["tintindex"]) is { } n and >= 0 ? Tint(tints, n, name) : 0xFFFFFF;
            to.Add(new(turn(p), turn(q), turn(r), Corner(0), Corner(1), Corner(3), t, tint, w.Light == "front" ? 1 : Lit, false));
        }
    }

    static Func<Vector3, Vector3> Turn(JsonNode? r)
    {
        if (r is not JsonObject o) return p => p;
        var origin = V(o["origin"], 8);
        Matrix4x4 m;
        var grow = Vector3.One;
        if ((string?)o["axis"] is { } axis)
        {
            var angle = Rad(Num(o["angle"]) ?? 0);
            m = axis switch { "x" => Matrix4x4.CreateRotationX(angle), "y" => Matrix4x4.CreateRotationY(angle), _ => Matrix4x4.CreateRotationZ(angle) };
            if (o["rescale"] is JsonValue v && v.TryGetValue(out bool yes) && yes)
            {
                var by = 1 / MathF.Max(.1f, MathF.Cos(angle));
                grow = axis switch { "x" => new(1, by, by), "y" => new(by, 1, by), _ => new(by, by, 1) };
            }
        }
        else m = Turned(new(Num(o["x"]) ?? 0, Num(o["y"]) ?? 0, Num(o["z"]) ?? 0));
        return p => Vector3.Transform(p - origin, m) * grow + origin;
    }

    static float Rad(float degrees) => degrees * MathF.PI / 180;
    /// <summary>Turned the way the game does it: around z first, then y, then x.</summary>
    static Matrix4x4 Turned(Vector3 d) => Matrix4x4.CreateRotationZ(Rad(d.Z)) * Matrix4x4.CreateRotationY(Rad(d.Y)) * Matrix4x4.CreateRotationX(Rad(d.X));

    /// <summary>Puts the sides added since <paramref name="from"/> the way they lie in the inventory, the middle of the slot at 0.</summary>
    void Lay(int from, JsonObject? lying)
    {
        var turn = Turned(V(lying?["rotation"], 0));
        var move = Vector3.Clamp(V(lying?["translation"], 0), new(-80), new(80));
        var scale = Vector3.Clamp(V(lying?["scale"], 1), new(-4), new(4));
        Vector3 P(Vector3 p) => Vector3.Transform((p - new Vector3(8)) * scale, turn) + move;
        for (var i = from; i < to.Count; i++)
        {
            var side = to[i] with { A = P(to[i].A), B = P(to[i].B), C = P(to[i].C) };
            to[i] = side.Light == Lit ? side with { Light = Shade(Vector3.Cross(side.C - side.A, side.B - side.A)) } : side;
        }
    }

    /// <summary>Stands for "as the inventory's two lamps shine on it", worked out once it lies the way it should.</summary>
    internal const float Lit = -1;
    static readonly Vector3 LampA = new(-.9334f, .2627f, -.2443f), LampB = new(-.1036f, .9766f, .1884f);

    static float Shade(Vector3 out_)
    {
        if (out_.LengthSquared() < 1e-9f) return 1;
        var n = Vector3.Normalize(out_.Z < 0 ? -out_ : out_);
        return MathF.Min(1, .4f + .6f * (MathF.Max(0, Vector3.Dot(n, LampA)) + MathF.Max(0, Vector3.Dot(n, LampB))));
    }

    // ---------- colours the game adds ----------

    const uint Grass = 0x7CBD6B, Leaves = 0x48B518, Water = 0x3F76E4, Potion = 0x385DC6, Leather = 0xA06540;

    uint Tint(JsonArray? tints, int index, string texture)
    {
        if (tints != null)
        {
            if (index >= tints.Count || tints[index] is not JsonObject t) return 0xFFFFFF;
            var otherwise = Colour(t["default"]);
            return ((string?)t["type"] ?? "").Replace("minecraft:", "") switch
            {
                "constant" => Colour(t["value"]) ?? 0xFFFFFF,
                "dye" => look.Dye ?? otherwise ?? Leather,
                "grass" => Grass,
                "potion" => otherwise ?? Potion,
                _ => otherwise ?? 0xFFFFFF,
            };
        }
        // Before 1.21.4 these were in the game's code.
        var name = texture[(texture.IndexOf(':') + 1)..];
        name = name[(name.LastIndexOf('/') + 1)..];
        if (name is "spawn_egg" or "spawn_egg_overlay")
            return olderItem != null && Eggs.TryGetValue(olderItem.Replace("minecraft:", "").Replace("_spawn_egg", ""), out var egg) ? name == "spawn_egg" ? egg.shell : egg.spots : 0xFFFFFF;
        if (name.StartsWith("leather_") && index == 0) return look.Dye ?? Leather;
        if (name is "potion_overlay" or "tipped_arrow_head") return Potion;
        if (name.Contains("spruce_leaves")) return 0x619961;
        if (name.Contains("birch_leaves")) return 0x80A755;
        if (name.Contains("leaves") || name == "vine") return Leaves;
        if (name == "lily_pad") return 0x208030;
        if (name.StartsWith("water_")) return Water;
        return name.Contains("grass") || name.Contains("fern") ? Grass : 0xFFFFFF;
    }

    /// <summary>The shell and the spots of the game's own spawn eggs, which had one shared picture until 1.21.5.</summary>
    static readonly Dictionary<string, (uint shell, uint spots)> Eggs = new()
    {
        ["allay"] = (0x00DAFF, 0x00ADFF), ["armadillo"] = (0xAD716D, 0x824848), ["axolotl"] = (0xFBC1E3, 0xA62D74), ["bat"] = (0x4C3E30, 0x0F0F0F), ["bee"] = (0xEDC343, 0x43241B),
        ["blaze"] = (0xF6B201, 0xFFF87E), ["bogged"] = (0x8A9C72, 0x314D1B), ["breeze"] = (0xAF94DF, 0x9166DF), ["camel"] = (0xFCC369, 0xCB9337), ["cat"] = (0xEFC88E, 0x957256),
        ["cave_spider"] = (0x0C424E, 0xA80E0E), ["chicken"] = (0xA1A1A1, 0xFF0000), ["cod"] = (0xC1A76A, 0xE5C48B), ["cow"] = (0x443626, 0xA1A1A1), ["creaking"] = (0x5F5F5F, 0xFC7812),
        ["creeper"] = (0x0DA70B, 0x000000), ["dolphin"] = (0x223B4D, 0xF9F9F9), ["donkey"] = (0x534539, 0x867566), ["drowned"] = (0x8FF1D7, 0x799C65), ["elder_guardian"] = (0xCECCBA, 0x747693),
        ["ender_dragon"] = (0x1C1C1C, 0xE079FA), ["enderman"] = (0x161616, 0x000000), ["endermite"] = (0x161616, 0x6E6E6E), ["evoker"] = (0x959B9B, 0x1E1C1A), ["fox"] = (0xD5B69F, 0xCC6920),
        ["frog"] = (0xD07444, 0xFFC77C), ["ghast"] = (0xF9F9F9, 0xBCBCBC), ["glow_squid"] = (0x095656, 0x85F1BC), ["goat"] = (0xA5947C, 0x55493E), ["guardian"] = (0x5A8272, 0xF17D30),
        ["hoglin"] = (0xC66E55, 0x5F6464), ["horse"] = (0xC09E7D, 0xEEE500), ["husk"] = (0x797061, 0xE6CC94), ["iron_golem"] = (0xDBCDC2, 0x74A332), ["llama"] = (0xC09E7D, 0x995F40),
        ["magma_cube"] = (0x340000, 0xFCFC00), ["mooshroom"] = (0xA00F10, 0xB7B7B7), ["mule"] = (0x1B0200, 0x51331D), ["ocelot"] = (0xEFDE7D, 0x564434), ["panda"] = (0xE7E7E7, 0x1B1B22),
        ["parrot"] = (0x0DA70B, 0xFF0000), ["phantom"] = (0x43518A, 0x88FF00), ["pig"] = (0xF0A5A2, 0xDB635F), ["piglin"] = (0x995F40, 0xF9F3A4), ["piglin_brute"] = (0x592A10, 0xF9F3A4),
        ["pillager"] = (0x532F36, 0x959B9B), ["polar_bear"] = (0xEEEEDE, 0xD5D6CD), ["pufferfish"] = (0xF6B201, 0x37C3F2), ["rabbit"] = (0x995F40, 0x734831), ["ravager"] = (0x757470, 0x5B5049),
        ["salmon"] = (0xA00F10, 0x0E8474), ["sheep"] = (0xE7E7E7, 0xFFB5B5), ["shulker"] = (0x946794, 0x4D3852), ["silverfish"] = (0x6E6E6E, 0x303030), ["skeleton"] = (0xC1C1C1, 0x494949),
        ["skeleton_horse"] = (0x68684F, 0xE5E5D8), ["slime"] = (0x51A03E, 0x7EBF6E), ["sniffer"] = (0x871E09, 0x25AB70), ["snow_golem"] = (0xD9F2F2, 0x81A4A4), ["spider"] = (0x342D27, 0xA80E0E),
        ["squid"] = (0x223B4D, 0x708899), ["stray"] = (0x617677, 0xDDEAEA), ["strider"] = (0x9C3436, 0x4D494D), ["tadpole"] = (0x6D533D, 0x160A00), ["trader_llama"] = (0xEAA430, 0x456296),
        ["tropical_fish"] = (0xEF6915, 0xFFF9EF), ["turtle"] = (0xE7E7E7, 0x00AFAF), ["vex"] = (0x7A90A4, 0xE8EDF1), ["villager"] = (0x563C33, 0xBD8B72), ["vindicator"] = (0x959B9B, 0x275E61),
        ["wandering_trader"] = (0x456296, 0xEAA430), ["warden"] = (0x0F4649, 0x39D6E0), ["witch"] = (0x340000, 0x51A03E), ["wither"] = (0x141414, 0x4D72A0), ["wither_skeleton"] = (0x141414, 0x474D4D),
        ["wolf"] = (0xD7D3D3, 0xCEAF96), ["zoglin"] = (0xC66E55, 0xE6E6E6), ["zombie"] = (0x00AFAF, 0x799C65), ["zombie_horse"] = (0x315234, 0x97C284), ["zombie_villager"] = (0x563C33, 0x799C65),
        ["zombified_piglin"] = (0xEA9393, 0x4C7129), ["zombie_pigman"] = (0xEA9393, 0x4C7129),
    };

    /// <summary>A colour as one number, or as red, green and blue from 0 to 1.</summary>
    static uint? Colour(JsonNode? n) => n is JsonArray { Count: >= 3 } a
        ? (uint)(Math.Clamp(Num(a[0]) ?? 1, 0, 1) * 255) << 16 | (uint)(Math.Clamp(Num(a[1]) ?? 1, 0, 1) * 255) << 8 | (uint)(Math.Clamp(Num(a[2]) ?? 1, 0, 1) * 255)
        : GameItem.Number(n) is { } d ? unchecked((uint)(long)d) & 0xFFFFFF : null;

    // ---------- what the game builds in code ----------

    static readonly string[] Dyes = ["white", "orange", "magenta", "light_blue", "yellow", "lime", "pink", "gray", "light_gray", "cyan", "purple", "blue", "brown", "green", "red", "black"];
    static readonly uint[] DyeColours = [0xF9FFFE, 0xF9801D, 0xC74EBD, 0x3AB3DA, 0xFED83D, 0x80C71F, 0xF38BAA, 0x474F52, 0x9D9D97, 0x169C9C, 0x8932B8, 0x3C44AA, 0x835432, 0x5E7C16, 0xB02E26, 0x1D1D21];

    /// <summary>What an item of before 1.21.4 is, by its id.</summary>
    static string Older(string id) => !id.StartsWith("minecraft:") ? "" : id[10..] switch
    {
        var i when i.EndsWith("chest") => "chest",
        var i when i.EndsWith("_bed") => "bed",
        var i when i.EndsWith("shulker_box") => "shulker_box",
        var i when i.EndsWith("_banner") => "banner",
        var i when i.EndsWith("_skull") || i.EndsWith("_head") => "head",
        var i => i, // shield, conduit, decorated_pot, trident
    };

    static string DyeOf(string id) => Dyes.OrderByDescending(d => d.Length).FirstOrDefault(d => id.StartsWith(d + "_")) ?? "";

    void Special(string kind, JsonNode? how, Whole w, string? id)
    {
        var from = to.Count;
        id = id?[(id.IndexOf(':') + 1)..];
        var light = w.Light == "front" ? 1 : Lit;
        // "minecraft:red" → minecraft:entity/bed/red
        string Named(string folder, string otherwise) => (string?)how?["texture"] is not { } t ? $"entity/{folder}/{otherwise}"
            : t.IndexOf(':') is >= 0 and var i ? $"{t[..i]}:entity/{folder}/{t[(i + 1)..]}" : $"entity/{folder}/{t}";
        Bitmap4? First(params string[] names) => names.Select(art.Texture).FirstOrDefault(t => t != null);
        switch (kind)
        {
            case "chest":
            {
                if (First(Named("chest", id switch { "trapped_chest" => "trapped", "ender_chest" => "ender", _ => "normal" })) is not { } t) break;
                var c = new Coded(to, t, 64, 64, light, p => p);
                c.Box(0, 19, new(1, 0, 1), new(14, 10, 14));
                c.Box(0, 0, new(1, 9, 1), new(14, 5, 14));
                c.Box(0, 0, new(7, 7, 15), new(2, 4, 1));
                break;
            }
            case "bed":
            {
                if (First(Named("bed", DyeOf(id ?? ""))) is not { } t) break;
                foreach (var (v, back, legs) in new[] { (0, 0f, new[] { 0, 6 }), (22, -16f, new[] { 12, 18 }) })
                {
                    // Built standing up and turned over: half a turn around its middle, then laid flat at bed height.
                    var c = new Coded(to, t, 64, 64, light, p => new(16 - p.X, 9 - p.Z, 16 - p.Y + back));
                    c.Box(0, v, new(0, 0, 0), new(16, 16, 6));
                    var leg = new Coded(to, t, 64, 64, light, p => p);
                    var z = back == 0 ? 13 : -16;
                    leg.Box(50, legs[0], new(0, 0, z), new(3, 3, 3));
                    leg.Box(50, legs[1], new(13, 0, z), new(3, 3, 3));
                }
                break;
            }
            case "shield":
            {
                if (First("entity/shield_base_nopattern", "entity/shield/shield_base_nopattern") is not { } t) break;
                var c = new Coded(to, t, 64, 64, light, p => new(p.X, -p.Y, -p.Z));
                c.Box(0, 0, new(-6, -11, -2), new(12, 22, 1));
                c.Box(26, 0, new(-1, -3, -1), new(2, 6, 6));
                break;
            }
            case "head" or "player_head" or "skull":
            {
                var who = (string?)how?["kind"] ?? id?.Replace("_skull", "").Replace("_head", "") ?? "player";
                if (kind == "player_head") who = "player";
                if (First((string?)how?["texture"] is { } own ? [own, "entity/" + own.Replace("minecraft:", "")] : who.Replace("minecraft:", "") switch
                    {
                        "skeleton" => ["entity/skeleton/skeleton"], "wither_skeleton" => ["entity/skeleton/wither_skeleton"],
                        "zombie" => ["entity/zombie/zombie"], "creeper" => ["entity/creeper/creeper"], "piglin" => ["entity/piglin/piglin"],
                        "dragon" => ["entity/enderdragon/dragon"], "player" => ["entity/player/wide/steve", "entity/steve"], _ => [],
                    }) is not { } t) break;
                if (who.EndsWith("dragon"))
                {
                    var d = new Coded(to, t, 256, 256, light, p => new Vector3(8, 6, 8) + new Vector3(p.X, -p.Y, -p.Z) * .75f);
                    d.Box(176, 44, new(-6, -1, -24), new(12, 5, 16));
                    d.Box(112, 30, new(-8, -8, -10), new(16, 16, 16));
                    d.Box(176, 65, new(-6, 4, -24), new(12, 4, 16));
                    break;
                }
                // 32 high for the ones without a second layer.
                var c = new Coded(to, t, 64, t.Height * 2 == t.Width ? 32 : 64, light, p => new(8 + p.X, -p.Y, 8 - p.Z));
                if (who.EndsWith("piglin"))
                {
                    c.Box(0, 0, new(-5, -8, -4), new(10, 8, 8));
                    c.Box(31, 1, new(-2, -4, -5), new(4, 4, 1));
                    break;
                }
                c.Box(0, 0, new(-4, -8, -4), new(8, 8, 8));
                if (who.EndsWith("player") || who.EndsWith("zombie")) c.Box(32, 0, new(-4, -8, -4), new(8, 8, 8), .25f);
                break;
            }
            case "banner":
            {
                if (First("entity/banner_base", "entity/banner/banner_base") is not { } t) break;
                var dye = Array.IndexOf(Dyes, (string?)how?["color"] ?? DyeOf(id ?? ""));
                Func<Vector3, Vector3> at = p => new(8 + p.X * 2 / 3, 8 - p.Y * 2 / 3, 8 - p.Z * 2 / 3);
                var pole = new Coded(to, t, 64, 64, light, at);
                pole.Box(44, 0, new(-1, -30, -1), new(2, 42, 2));
                pole.Box(0, 42, new(-10, -32, -1), new(20, 2, 2));
                new Coded(to, First("entity/banner/base") ?? t, 64, 64, light, at, dye < 0 ? 0xFFFFFF : DyeColours[dye]).Box(0, 0, new(-10, -32, -2), new(20, 40, 1));
                break;
            }
            case "shulker_box":
            {
                var dye = DyeOf(id ?? "");
                if (First(Named("shulker", dye.Length > 0 ? "shulker_" + dye : "shulker")) is not { } t) break;
                var c = new Coded(to, t, 64, 64, light, p => new(8 + p.X, 8 - (p.Y - 16), 8 - p.Z));
                c.Box(0, 0, new(-8, 8, -8), new(16, 12, 16));
                c.Box(0, 28, new(-8, 16, -8), new(16, 8, 16));
                break;
            }
            case "copper_golem_statue":
            {
                var skin = ((string?)how?["texture"] ?? "").Replace("textures/", "").Replace(".png", "");
                if (First(skin, "entity/copper_golem/copper_golem") is not { } t) break;
                Coded At(float x, float y) => new(to, t, 64, 64, light, p => new(8 + p.X + x, -p.Y - y, 8 - p.Z));
                var (body, head, right, left, legs) = (At(0, -5), At(0, -11), At(-4, -11), At(4, -11), At(0, -5));
                body.Box(0, 15, new(-4, -6, -3), new(8, 6, 6));
                head.Box(0, 0, new(-4, -5, -5), new(8, 5, 10));
                head.Box(56, 0, new(-1, -2, -6), new(2, 3, 2));
                head.Box(37, 8, new(-1, -9, -1), new(2, 4, 2));
                head.Box(37, 0, new(-2, -13, -2), new(4, 4, 4));
                right.Box(36, 16, new(-3, -1, -2), new(3, 10, 4));
                left.Box(50, 16, new(0, -1, -2), new(3, 10, 4));
                legs.Box(0, 27, new(-4, 0, -2), new(4, 5, 4));
                legs.Box(16, 27, new(0, 0, -2), new(4, 5, 4));
                break;
            }
            case "conduit":
                if (First("entity/conduit/base") is { } shell) new Coded(to, shell, 32, 16, light, p => p).Box(0, 0, new(5, 5, 5), new(6, 6, 6));
                break;
            case "decorated_pot":
            {
                if (First("entity/decorated_pot/decorated_pot_base") is not { } t) break;
                var c = new Coded(to, t, 32, 32, light, p => p);
                c.Box(0, 0, new(4, 17, 4), new(8, 3, 8), -.1f);
                c.Box(0, 5, new(5, 20, 5), new(6, 1, 6), .2f);
                c.Face(new(1, 16, 1), new(15, 16, 1), new(1, 16, 15), 0, 13, 14, 27);
                if (First("entity/decorated_pot/decorated_pot_side") is not { } side) break;
                var s = new Coded(to, side, 16, 16, light, p => p);
                s.Face(new(15, 16, 1), new(1, 16, 1), new(15, 0, 1), 1, 0, 15, 16);
                s.Face(new(1, 16, 15), new(15, 16, 15), new(1, 0, 15), 1, 0, 15, 16);
                s.Face(new(1, 16, 1), new(1, 16, 15), new(1, 0, 1), 1, 0, 15, 16);
                s.Face(new(15, 16, 15), new(15, 16, 1), new(15, 0, 15), 1, 0, 15, 16);
                break;
            }
        }
        if (to.Count > from) { Lay(from, w.Lying); return; }
        // Something only the mod's own code can draw: its flat picture if it names one.
        Layers(w, null);
    }

    /// <summary>Boxes the way the game's code lays them on a texture: unfolded from one corner, y down.</summary>
    sealed class Coded(List<Side> to, Bitmap4 texture, float wide, float high, float light, Func<Vector3, Vector3> at, uint tint = 0xFFFFFF)
    {
        public void Box(float u, float v, Vector3 min, Vector3 size, float grow = 0)
        {
            var (w, h, d) = (size.X, size.Y, size.Z);
            Vector3 a = min - new Vector3(grow), b = min + size + new Vector3(grow);
            // Each side: where its left, right and lower corners on the texture are on the box.
            Face(new(b.X, a.Y, b.Z), new(a.X, a.Y, b.Z), new(b.X, a.Y, a.Z), u + d + w, v, u + d, v + d);
            Face(new(b.X, b.Y, a.Z), new(a.X, b.Y, a.Z), new(b.X, b.Y, b.Z), u + d + w + w, v + d, u + d + w, v);
            Face(new(a.X, a.Y, a.Z), new(a.X, a.Y, b.Z), new(a.X, b.Y, a.Z), u + d, v + d, u, v + d + h);
            Face(new(b.X, a.Y, a.Z), new(a.X, a.Y, a.Z), new(b.X, b.Y, a.Z), u + d + w, v + d, u + d, v + d + h);
            Face(new(b.X, a.Y, b.Z), new(b.X, a.Y, a.Z), new(b.X, b.Y, b.Z), u + d + w + d, v + d, u + d + w, v + d + h);
            Face(new(a.X, a.Y, b.Z), new(b.X, a.Y, b.Z), new(a.X, b.Y, b.Z), u + d + w + d + w, v + d, u + d + w + d, v + d + h);
        }

        public void Face(Vector3 a, Vector3 b, Vector3 c, float u1, float v1, float u2, float v2)
        {
            to.Add(new(at(a), at(b), at(c), new(u1 / wide, v1 / high), new(u2 / wide, v1 / high), new(u1 / wide, v2 / high), texture, tint, light, true));
        }
    }
}
