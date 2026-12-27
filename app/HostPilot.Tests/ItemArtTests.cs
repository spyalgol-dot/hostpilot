using System.IO.Compression;
using System.Text;
using System.Text.Json.Nodes;
using HostPilot.Core;
using Xunit;

namespace HostPilot.Tests;

/// <summary>Item names and pictures, on made-up jars: nothing here comes from the game.</summary>
public class ItemArtTests : IDisposable
{
    const uint Red = 0xFF0000FF, Green = 0x00FF00FF, Blue = 0x0000FFFF, White = 0xFFFFFFFF;
    readonly string _dir = Directory.CreateTempSubdirectory("hp-art").FullName;
    readonly List<ItemArt> _open = [];
    int _n;

    public void Dispose()
    {
        foreach (var a in _open) a.Dispose();
        Directory.Delete(_dir, true);
    }

    // ---------- making jars ----------

    static byte[] Paint(int w, int h, Func<int, int, uint> at)
    {
        var rgba = new byte[w * h * 4];
        for (var i = 0; i < w * h; i++)
        {
            var c = at(i % w, i / w);
            for (var b = 0; b < 4; b++) rgba[i * 4 + b] = (byte)(c >> (24 - b * 8));
        }
        return Png.Write(new(w, h, rgba));
    }
    static byte[] Plain(uint c, int w = 16, int h = 16) => Paint(w, h, (_, _) => c);

    static byte[] Jar(params (string name, object content)[] files)
    {
        using var to = new MemoryStream();
        using (var zip = new ZipArchive(to, ZipArchiveMode.Create, true))
            foreach (var (name, content) in files)
            {
                using var s = zip.CreateEntry(name).Open();
                s.Write(content as byte[] ?? Encoding.UTF8.GetBytes((string)content));
            }
        return to.ToArray();
    }

    /// <summary>A jar the way HostPilot keeps it.</summary>
    string Kept(byte[] jar, bool pack = false)
    {
        var file = Path.Combine(_dir, $"{_n++}.jar");
        File.WriteAllBytes(file, jar);
        return ItemPacks.Of(file, $"test{Guid.NewGuid():N}", pack);
    }

    ItemArt Art(string mc, byte[]? game, byte[][] mods, params byte[][] packs)
    {
        var art = new ItemArt("k", mc, game == null ? null : Kept(game), mods.Select(m => Kept(m)).ToList(), packs.Select(p => Kept(p, true)).ToList());
        _open.Add(art);
        return art;
    }

    static Bitmap4 See(ItemArt art, string id, ItemLook? look = null)
    {
        var png = art.Picture(id, look);
        Assert.NotNull(png);
        return Png.Read(png!)!;
    }
    static uint At(Bitmap4 p, int x, int y)
    {
        var i = (y * p.Width + x) * 4;
        return (uint)(p.Rgba[i] << 24 | p.Rgba[i + 1] << 16 | p.Rgba[i + 2] << 8 | p.Rgba[i + 3]);
    }
    static uint Middle(Bitmap4 p) => At(p, 32, 32);

    const string Flat = """{ "parent": "minecraft:item/generated", "textures": { "layer0": "TEX" } }""";
    static string Item(string texture) => Flat.Replace("TEX", texture);
    static string New(string model) => $$"""{ "model": { "type": "minecraft:model", "model": "{{model}}" } }""";
    const string Lying = """{ "gui": { "rotation": [30, 225, 0], "translation": [0, 0, 0], "scale": [0.625, 0.625, 0.625] } }""";

    static byte[] Game(params (string, object)[] more) => Jar([
        ("assets/minecraft/models/item/generated.json", """{ "parent": "builtin/generated", "gui_light": "front" }"""),
        ("assets/minecraft/models/block/block.json", """{ "gui_light": "side", "display": LYING }""".Replace("LYING", Lying)),
        ("assets/minecraft/models/block/cube.json", """
            { "parent": "block/block", "elements": [ { "from": [0,0,0], "to": [16,16,16], "faces": {
              "down": { "texture": "#down" }, "up": { "texture": "#up" }, "north": { "texture": "#north" },
              "south": { "texture": "#south" }, "west": { "texture": "#west" }, "east": { "texture": "#east" } } } ] }
            """),
        ("assets/minecraft/models/block/cube_all.json", """{ "parent": "block/cube", "textures": { "up": "#all", "down": "#all", "north": "#all", "south": "#all", "west": "#all", "east": "#all" } }"""),
        ("assets/minecraft/textures/item/apple.png", Plain(Red)),
        ("assets/minecraft/items/apple.json", New("minecraft:item/apple")),
        ("assets/minecraft/models/item/apple.json", Item("minecraft:item/apple")),
        ("assets/minecraft/models/item/apple_00.json", Item("minecraft:item/apple")),
        ("assets/minecraft/lang/en_us.json", """{ "item.minecraft.apple": "Apple", "block.minecraft.chest": "Chest", "block.minecraft.red_bed": "Red Bed" }"""),
        .. more]);

    // ---------- which items, and their names ----------

    [Theory, InlineData("1.21.8"), InlineData("1.20.1")]
    public void Items_of_the_game_and_of_mods_are_listed_with_their_real_names(string mc)
    {
        var mod = Jar(("fabric.mod.json", """{ "id": "gems", "name": "Many Gems", "icon": "assets/gems/icon.png" }"""), ("assets/gems/icon.png", Plain(Blue)),
            ("assets/gems/items/ruby.json", New("gems:item/ruby")), ("assets/gems/models/item/ruby.json", Item("gems:item/ruby")),
            ("assets/gems/textures/item/ruby.png", Plain(Green)), ("assets/gems/lang/en_us.json", """{ "item.gems.ruby": "§6Fine Ruby" }"""));
        var art = Art(mc, Game(), [mod]);
        Assert.Equal(["gems:ruby", "minecraft:apple"], art.Items.Select(i => i.Id));
        Assert.Equal("Fine Ruby", art.Items[0].Name);
        Assert.Equal("Many Gems", art.Mods["gems"].Name);
        Assert.Equal(Blue, At(Png.Read(art.Icon("gems")!)!, 0, 0));
        Assert.Equal(Green, Middle(See(art, "gems:ruby")));
        Assert.Equal(Red, Middle(See(art, "minecraft:apple")));
        Assert.Equal("Fancy Thing", art.Name("other:fancy_thing"));
        Assert.Null(art.Picture("other:fancy_thing"));
        Assert.Null(art.Icon("other"));
    }

    [Theory, InlineData("META-INF/jars/"), InlineData("META-INF/jarjar/")]
    public void Mods_inside_a_mod_count_too(string folder)
    {
        var inner = Jar(("META-INF/neoforge.mods.toml", "[[mods]]\nmodId=\"core\"\ndisplayName=\"The Core\"\n"), ("assets/core/items/cog.json", New("core:item/cog")),
            ("assets/core/models/item/cog.json", Item("core:item/cog")), ("assets/core/textures/item/cog.png", Plain(Blue)), ("assets/core/lang/en_us.json", """{ "item.core.cog": "Cog" }"""));
        var art = Art("1.21.8", null, [Jar((folder + "middle.jar", Jar((folder + "core.jar", inner))))]);
        Assert.Equal("Cog", Assert.Single(art.Items).Name);
        Assert.Equal("The Core", art.Mods["core"].Name);
        Assert.Equal(Blue, Middle(See(art, "core:cog")));
    }

    [Fact]
    public void A_mod_can_build_on_another_ones_models_and_textures()
    {
        var one = Jar(("assets/base/models/block/shiny.json", """{ "parent": "minecraft:block/cube_all" }"""));
        var two = Jar(("assets/more/items/block.json", New("more:block/block")), ("assets/more/models/block/block.json", """{ "parent": "base:block/shiny", "textures": { "all": "minecraft:item/apple" } }"""));
        var p = See(Art("1.21.8", Game(), [one, two]), "more:block");
        // A cube seen from a corner: the top bright, the sides darker, nothing in the picture's corners.
        Assert.Equal(Red, At(p, 32, 14));
        Assert.True(At(p, 20, 40) >> 24 is > 100 and < 230 && At(p, 44, 40) >> 24 is > 100 and < 230);
        Assert.NotEqual(At(p, 20, 40), At(p, 44, 40));
        Assert.Equal(0u, At(p, 1, 1) & 255);
    }

    // ---------- resource packs ----------

    [Fact]
    public void A_resource_pack_goes_on_top_with_the_folder_for_this_version()
    {
        var game = Game(("version.json", """{ "pack_version": { "resource": 64 } }"""));
        var pack = Jar(("pack.mcmeta", """{ "pack": { "pack_format": 46 }, "overlays": { "entries": [ { "formats": [60, 70], "directory": "newer" }, { "formats": { "min_inclusive": 80, "max_inclusive": 90 }, "directory": "future" } ] } }"""),
            ("assets/minecraft/textures/item/apple.png", Plain(Green)), ("newer/assets/minecraft/textures/item/apple.png", Plain(Blue)), ("future/assets/minecraft/textures/item/apple.png", Plain(White)));
        Assert.Equal(Blue, Middle(See(Art("1.21.8", game, [], pack), "minecraft:apple")));
        // A pack changes how things look; it doesn't add items to give.
        Assert.Equal(["minecraft:apple"], Art("1.21.8", game, [], Jar(("assets/minecraft/items/sword_of_doom.json", New("x")))).Items.Select(i => i.Id));
    }

    [Fact]
    public void Custom_items_of_plugins_show_their_own_picture()
    {
        (string, object)[] looks = [("assets/x/models/item/a.json", Item("x:item/a")), ("assets/x/models/item/b.json", Item("x:item/b")),
            ("assets/x/textures/item/a.png", Plain(Green)), ("assets/x/textures/item/b.png", Plain(Blue))];
        var old = Art("1.20.1", Game(), [], Jar([("assets/minecraft/models/item/apple.json", """
            { "parent": "item/generated", "textures": { "layer0": "item/apple" }, "overrides": [
              { "predicate": { "custom_model_data": 5 }, "model": "x:item/a" }, { "predicate": { "custom_model_data": 9 }, "model": "x:item/b" }, { "predicate": { "pulling": 1 }, "model": "x:item/b" } ] }
            """), .. looks]));
        Assert.Equal(Red, Middle(See(old, "minecraft:apple")));
        Assert.Equal(Green, Middle(See(old, "minecraft:apple", new(Number: 7))));
        Assert.Equal(Blue, Middle(See(old, "minecraft:apple", new(Number: 9))));

        var now = Art("1.21.8", Game(), [], Jar([("assets/x/items/wand.json", New("x:item/b")), ("assets/minecraft/items/apple.json", """
            { "model": { "type": "range_dispatch", "property": "custom_model_data", "entries": [ { "threshold": 5, "model": { "type": "model", "model": "x:item/a" } } ],
              "fallback": { "type": "select", "property": "minecraft:custom_model_data", "cases": [ { "when": ["wand", "stick"], "model": { "type": "model", "model": "x:item/b" } } ],
                "fallback": { "type": "condition", "property": "custom_model_data", "on_true": { "type": "model", "model": "x:item/a" }, "on_false": { "type": "model", "model": "item/apple" } } } } }
            """), .. looks]));
        Assert.Equal(Red, Middle(See(now, "minecraft:apple")));
        Assert.Equal(Green, Middle(See(now, "minecraft:apple", new(Number: 5))));
        Assert.Equal(Blue, Middle(See(now, "minecraft:apple", new(Text: "stick"))));
        Assert.Equal(Green, Middle(See(now, "minecraft:apple", new(Flag: true))));
        Assert.Equal(Blue, Middle(See(now, "minecraft:apple", new(Model: "x:wand"))));
        // A model the pack doesn't have: what the item is, rather than nothing.
        Assert.Equal(Red, Middle(See(now, "minecraft:apple", new(Model: "x:gone"))));
    }

    // ---------- shapes ----------

    [Fact]
    public void An_animated_texture_shows_its_first_picture()
    {
        var strip = Paint(16, 48, (_, y) => y < 16 ? Red : y < 32 ? Green : Blue);
        ItemArt With(string meta) => Art("1.21.8", Game(("assets/minecraft/items/strip.json", New("item/strip")), ("assets/minecraft/models/item/strip.json", Item("item/strip")),
            ("assets/minecraft/textures/item/strip.png", strip), ("assets/minecraft/textures/item/strip.png.mcmeta", meta)), []);
        Assert.Equal(Red, Middle(See(With("""{ "animation": {} }"""), "minecraft:strip")));
        Assert.Equal(Blue, Middle(See(With("""{ "animation": { "frames": [ { "index": 2, "time": 5 }, 0 ] } }"""), "minecraft:strip")));
        Assert.Equal(Red, Middle(See(With("""{ "animation": { "frames": [99999] } }"""), "minecraft:strip")));
    }

    [Fact]
    public void Layers_are_tinted_and_see_through_ones_let_the_one_below_show()
    {
        var game = Game(("assets/minecraft/items/dyed.json", """{ "model": { "type": "model", "model": "item/dyed", "tints": [ { "type": "dye", "default": -65281 }, { "type": "constant", "value": [0, 1, 0] } ] } }"""),
            ("assets/minecraft/models/item/dyed.json", """{ "parent": "item/generated", "textures": { "layer0": "item/white", "layer1": "item/half" } }"""),
            ("assets/minecraft/textures/item/white.png", Plain(White)), ("assets/minecraft/textures/item/half.png", Paint(16, 16, (x, _) => x < 8 ? White : 0)));
        var art = Art("1.21.8", game, []);
        var p = See(art, "minecraft:dyed");
        Assert.Equal(Green, At(p, 10, 32));
        Assert.Equal(0xFF00FFFFu, At(p, 50, 32));
        Assert.Equal(0x123456FFu, At(See(art, "minecraft:dyed", new(Dye: 0x123456)), 50, 32));
    }

    [Fact]
    public void Half_a_block_is_drawn_as_half_a_block()
    {
        var slab = """{ "parent": "block/block", "textures": { "t": "item/apple" }, "elements": [ { "from": [0,0,0], "to": [16,8,16], "faces": { "up": { "texture": "#t" }, "north": { "texture": "#t" }, "south": { "texture": "#t" }, "west": { "texture": "#t" }, "east": { "texture": "#t" } } } ] }""";
        var p = See(Art("1.21.8", Game(("assets/minecraft/items/slab.json", New("block/slab")), ("assets/minecraft/models/block/slab.json", slab)), []), "minecraft:slab");
        Assert.Equal(0u, At(p, 32, 8) & 255);
        Assert.Equal(255u, At(p, 32, 40) & 255);
    }

    static string Special(string kind, string more) => $$"""{ "model": { "type": "minecraft:special", "base": "minecraft:item/held", "model": { "type": "minecraft:{{kind}}"{{more}} } } }""";

    [Theory]
    [InlineData("chest", """, "texture": "minecraft:normal" """, "entity/chest/normal", 64, 64)]
    [InlineData("bed", """, "texture": "minecraft:red" """, "entity/bed/red", 64, 64)]
    [InlineData("shield", "", "entity/shield_base_nopattern", 64, 64)]
    [InlineData("head", """, "kind": "creeper" """, "entity/creeper/creeper", 64, 32)]
    [InlineData("head", """, "kind": "dragon" """, "entity/enderdragon/dragon", 256, 256)]
    [InlineData("head", """, "kind": "piglin" """, "entity/piglin/piglin", 64, 64)]
    [InlineData("player_head", "", "entity/player/wide/steve", 64, 64)]
    [InlineData("banner", """, "color": "red" """, "entity/banner_base", 64, 64)]
    [InlineData("shulker_box", """, "texture": "minecraft:shulker_red" """, "entity/shulker/shulker_red", 64, 64)]
    [InlineData("conduit", "", "entity/conduit/base", 32, 16)]
    [InlineData("copper_golem_statue", """, "pose": "standing", "texture": "minecraft:textures/entity/copper_golem/oxidized_copper_golem.png" """, "entity/copper_golem/oxidized_copper_golem", 64, 64)]
    [InlineData("decorated_pot", "", "entity/decorated_pot/decorated_pot_base", 32, 32)]
    public void What_the_game_draws_in_code_is_drawn_here_too(string kind, string more, string texture, int w, int h)
    {
        var game = Game(("assets/minecraft/items/thing.json", Special(kind, more)), ("assets/minecraft/models/item/held.json", """{ "parent": "block/block" }"""), ($"assets/minecraft/textures/{texture}.png", Plain(White, w, h)));
        var p = See(Art("1.21.8", game, []), "minecraft:thing");
        Assert.True(Enumerable.Range(0, 64 * 64).Count(i => p.Rgba[i * 4 + 3] > 0) > 200);
    }

    [Theory, InlineData("chest", "entity/chest/normal"), InlineData("red_bed", "entity/bed/red")]
    public void And_the_way_older_versions_name_it(string id, string texture)
    {
        var game = Game(($"assets/minecraft/models/item/{id}.json", """{ "parent": "builtin/entity" }"""), ($"assets/minecraft/textures/{texture}.png", Plain(White, 64, 64)));
        Assert.True((Middle(See(Art("1.20.1", game, []), "minecraft:" + id)) & 255) == 255);
    }

    [Fact]
    public void Spawn_eggs_of_older_versions_get_their_own_two_colours()
    {
        const string look = """{ "parent": "item/generated", "textures": { "layer0": "item/spawn_egg", "layer1": "item/spawn_egg_overlay" } }""";
        var art = Art("1.20.1", Game(("assets/minecraft/models/item/template_spawn_egg.json", look), ("assets/minecraft/models/item/creeper_spawn_egg.json", """{ "parent": "item/template_spawn_egg" }"""),
            ("assets/minecraft/textures/item/spawn_egg.png", Plain(White)), ("assets/minecraft/textures/item/spawn_egg_overlay.png", Paint(16, 16, (x, _) => x < 8 ? White : 0))), []);
        var p = See(art, "minecraft:creeper_spawn_egg");
        Assert.Equal(0x000000FFu, At(p, 10, 32));
        Assert.Equal(0x0DA70BFFu, At(p, 50, 32));
    }

    // ---------- what mods do their own way ----------

    [Fact]
    public void A_shape_of_triangles_is_drawn_with_the_textures_its_colour_file_names()
    {
        // A square standing up, blue on the left and green on the right, its picture upside down as Blender writes it.
        const string obj = "mtllib wheel.mtl\nv 0 0 .5\nv .5 0 .5\nv 1 0 .5\nv 1 1 .5\nv .5 1 .5\nv 0 1 .5\nvt 0 0\nvt 1 0\nvt 1 1\nvt 0 1\nusemtl left\nf 1/1 2/2 5/3 6/4\nusemtl right\nf -5/1 -4/2 -3/3 -2/4\nf 1 2 99\nf x\n";
        const string mtl = "newmtl left\nmap_Kd #a\nnewmtl right\nKd 0 1 0\nmap_Kd m:block/white\n";
        var mod = Jar(("assets/m/items/wheel.json", New("m:item/wheel")), ("assets/m/models/item/wheel.json", """{ "loader": "neoforge:obj", "flip_v": true, "model": "m:models/block/wheel.obj", "textures": { "a": "m:block/two" } }"""),
            ("assets/m/models/block/wheel.obj", obj), ("assets/m/models/block/wheel.mtl", mtl),
            ("assets/m/textures/block/two.png", Paint(16, 16, (_, y) => y < 8 ? Blue : Red)), ("assets/m/textures/block/white.png", Plain(White)));
        var p = See(Art("1.21.8", null, [mod]), "m:wheel");
        Assert.True((At(p, 8, 8) >> 8 & 255) > 60 && At(p, 8, 8) >> 24 == 0, "the top left is blue");
        Assert.True(At(p, 8, 56) >> 24 > 60, "the bottom left is red");
        Assert.True((At(p, 50, 30) >> 16 & 255) > 60 && At(p, 50, 30) >> 24 == 0, "the right is green");
    }

    [Theory]
    [InlineData("""{ "loader": "neoforge:fluid_container", "fluid": "m:goo" }""")]
    [InlineData("""{ "loader": "m:pipe", "textures": { "particle": "minecraft:item/bucket" } }""")]
    [InlineData("""{ "loader": "m:floating", "flower": { "parent": "item/generated", "textures": { "layer0": "minecraft:item/bucket" } } }""")]
    [InlineData("""{ "parent": "builtin/entity", "textures": { "particle": "minecraft:item/bucket" } }""")]
    public void What_only_the_mod_can_draw_shows_the_texture_it_goes_by(string model)
    {
        var art = Art("1.20.1", Game(("assets/minecraft/textures/item/bucket.png", Plain(Blue))), [Jar(("assets/m/models/item/x.json", model), ("assets/m/lang/en_us.json", """{ "item.m.x": "X" }"""))]);
        Assert.Equal(Blue, Middle(See(art, "m:x")));
    }

    // ---------- other people's files ----------

    [Theory]
    [InlineData("assets/a/textures/item/b.png", true), InlineData("assets/a/items/b/c.json", true), InlineData("assets/a/lang/de_de.json", true), InlineData("assets/a/models/b/c.obj", true)]
    [InlineData("assets/a/../../b.png", false), InlineData("assets/../models/b.json", false), InlineData("../assets/a/models/b.json", false), InlineData("/assets/a/models/b.json", false)]
    [InlineData("assets\\a\\models\\b.json", false), InlineData("assets/a/models/b.class", false), InlineData("C:/assets/a/models/b.json", false), InlineData("assets/a/models/b.json\n", false)]
    public void Only_names_that_fit_are_read(string name, bool kept) => Assert.Equal(kept, ItemPacks.Keep(name));

    [Fact]
    public void Broken_and_hostile_jars_leave_a_gap_and_nothing_else()
    {
        var before = Directory.GetFiles(_dir, "*", SearchOption.AllDirectories).Length;
        var loop = Jar(("assets/m/items/loop.json", New("m:item/a")), ("assets/m/models/item/a.json", """{ "parent": "m:item/b" }"""), ("assets/m/models/item/b.json", """{ "parent": "m:item/a", "textures": { "layer0": "#layer1", "layer1": "#layer0" } }"""),
            ("assets/m/items/odd.json", """{ "model": { "type": 5, "model": [] } }"""), ("assets/m/items/bad.json", "{ nope"), ("assets/m/items/notapicture.json", New("m:item/n")), ("assets/m/models/item/n.json", Item("m:item/n")), ("assets/m/textures/item/n.png", "MZ not a picture"),
            ("assets/m/items/sizes.json", New("m:item/s")), ("assets/m/models/item/s.json", """{ "elements": [ { "from": "x", "to": [1e30, 0, "y"], "rotation": 5, "faces": { "up": { "texture": "#a", "uv": [1] }, "nowhere": {} } } ], "textures": { "a": "minecraft:item/apple" } }"""),
            ("../../evil.txt", "x"), ("assets/m/textures/item/huge.png", new byte[5 << 20]), ("assets/m/lang/en_us.json", """{ "item.m.loop": "Loop", "item.m.odd": 5 }"""));
        var art = Art("1.21.8", Game(), [loop, "not a zip"u8.ToArray(), []]);
        foreach (var i in new[] { "m:loop", "m:odd", "m:bad", "m:notapicture", "m:../../x" }) Assert.Null(art.Picture(i));
        art.Picture("m:sizes");
        Assert.Equal(Red, Middle(See(art, "minecraft:apple")));
        Assert.Equal(before + 4, Directory.GetFiles(_dir, "*", SearchOption.AllDirectories).Length);
    }

    [Fact]
    public void A_file_that_grows_when_opened_is_cut_off()
    {
        using var zip = new ZipArchive(new MemoryStream(Jar(("a", new byte[100_000]))), ZipArchiveMode.Read);
        Assert.Null(ItemPacks.Bytes(zip.Entries[0], 99_999));
        Assert.Equal(100_000, ItemPacks.Bytes(zip.Entries[0], 100_000)!.Length);
    }

    [Fact]
    public void Pictures_come_back_as_they_were_written()
    {
        var p = Png.Read(Paint(5, 3, (x, y) => (uint)(x * 50 << 24 | y * 80 << 16 | 0x4080)))!;
        Assert.Equal((5, 3), (p.Width, p.Height));
        Assert.Equal(0xC8A04080u, At(p, 4, 2));
        Assert.Null(Png.Read("hello"u8.ToArray()));
        // Says it's 60000 by 60000.
        var big = Plain(Red); big[18] = 0xEA; big[22] = 0xEA;
        Assert.Null(Png.Read(big));
    }

    [Fact]
    public void An_interlaced_picture_is_read_too()
    {
        // 5 by 3, a grey of its own for every pixel, in the order interlacing keeps them.
        (int, int, int, int)[] passes = [(0, 0, 8, 8), (4, 0, 8, 8), (0, 4, 4, 8), (2, 0, 4, 4), (0, 2, 2, 4), (1, 0, 2, 2), (0, 1, 1, 2)];
        using var rows = new MemoryStream();
        foreach (var (x0, y0, dx, dy) in passes)
            for (var y = y0; y < 3 && x0 < 5; y += dy)
            {
                rows.WriteByte(0);
                for (var x = x0; x < 5; x += dx) rows.WriteByte((byte)(y * 50 + x * 10));
            }
        using var packed = new MemoryStream();
        using (var z = new ZLibStream(packed, CompressionLevel.Fastest, true)) z.Write(rows.ToArray());
        byte[] Chunk(string name, byte[] data) => [0, 0, (byte)(data.Length >> 8), (byte)data.Length, .. Encoding.ASCII.GetBytes(name), .. data, 0, 0, 0, 0];
        var p = Png.Read([.. Plain(Red).AsSpan(0, 8), .. Chunk("IHDR", [0, 0, 0, 5, 0, 0, 0, 3, 8, 0, 0, 0, 1]), .. Chunk("IDAT", packed.ToArray()), .. Chunk("IEND", [])])!;
        for (var y = 0; y < 3; y++) for (var x = 0; x < 5; x++) Assert.Equal(y * 50 + x * 10, p.Rgba[(y * 5 + x) * 4]);
    }

    [Fact]
    public void An_older_stack_says_how_it_looks()
    {
        var v = GameItem.View(Nbt.Parse("{id:\"minecraft:leather_boots\",Count:1b,tag:{CustomModelData:12,display:{color:255}}}")!)!;
        Assert.Equal("""{"n":12,"dye":255}""", v["look"]!.ToJsonString());
        Assert.Null(GameItem.View(Nbt.Parse("{id:\"minecraft:stone\",Count:1b}")!)!["look"]);
    }
}
