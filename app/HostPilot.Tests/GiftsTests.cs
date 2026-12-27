using System.Text.Json.Nodes;
using HostPilot.Core;

namespace HostPilot.Tests;

/// <summary>Giving items: the right words for each Minecraft version, full inventories, several players.</summary>
public sealed class GiftsTests : IDisposable
{
    readonly string _dir = Directory.CreateTempSubdirectory("hp-gifts-").FullName;
    public void Dispose() => Directory.Delete(_dir, true);

    ServerInstance Server(string mc = "1.21.8", string loader = "fabric")
    {
        Json.Write(Path.Combine(_dir, "hostpilot.json"), new ServerConfig { Name = "T", McVersion = mc, Loader = loader });
        return new ServerInstance(_dir, new Hub());
    }

    static readonly Gift Sword = new("diamond_sword", 1, new() { ["sharpness"] = 5, ["gems:shine"] = 2 }, "Tom's \"best\"", 60);

    [Fact]
    public void WritesAnItemTheWayEachVersionWantsIt()
    {
        string Said(string mc, Gift? g = null) => GameItem.ForCommand(GameItem.FromRaw(Gifts.Raw(g ?? Sword, mc), mc)).item;

        var now = Said("1.21.8");
        Assert.StartsWith("minecraft:diamond_sword[", now);
        Assert.Contains("minecraft:enchantments={\"minecraft:sharpness\":5,\"gems:shine\":2}", now);
        Assert.Contains("damage=60", now);

        Assert.Contains("levels", Said("1.21.4"));
        Assert.DoesNotContain("levels", now);

        var old = Said("1.20.1");
        Assert.StartsWith("minecraft:diamond_sword{", old);
        Assert.Contains("Enchantments:[{", old);
        Assert.Contains("lvl:5s", old);
        Assert.Contains("Damage:60", old);
        Assert.DoesNotContain("StoredEnchantments", old);

        Assert.Contains("StoredEnchantments", Said("1.20.1", new("enchanted_book", 1, new() { ["mending"] = 1 })));
        Assert.Contains("stored_enchantments", Said("1.21.8", new("enchanted_book", 1, new() { ["mending"] = 1 })));
        Assert.Equal("minecraft:stone", Said("1.21.8", new("stone", 1)));
        Assert.Equal("minecraft:stone", Said("1.16.5", new("stone", 1)));
    }

    [Fact]
    public void RefusesWhatIsntAnItem()
    {
        Assert.Throws<InvalidOperationException>(() => Gifts.Raw(new("stone run op me", 1), "1.21.8"));
        Assert.Throws<InvalidOperationException>(() => Gifts.Raw(new("stone", 1, new() { ["x}] op"] = 1 }), "1.21.8"));
        Assert.Throws<InvalidOperationException>(() => Gifts.Raw(new("stone", 1, new() { ["mending"] = 1 }), "1.12.2"));
        // A name can't break out of its line or grow without end.
        var name = (string)Gifts.Raw(new("stone", 1, null, "a\nop me" + new string('x', 500)), "1.21.8")["components"]!["minecraft:custom_name"]!["text"]!;
        Assert.DoesNotContain("\n", name);
        Assert.Equal(Gifts.LongestName, name.Length);
    }

    static JsonObject Stack(string id, int count, JsonObject? components = null)
    {
        var raw = new JsonObject { ["id"] = id, ["count"] = count };
        if (components != null) raw["components"] = components;
        return new() { ["id"] = id, ["count"] = count, ["raw"] = raw };
    }

    [Fact]
    public void FillsStacksFirstAndStopsWhenFull()
    {
        var inv = new JsonObject { ["0"] = Stack("minecraft:stone", 60), ["1"] = Stack("minecraft:stone", 10, new() { ["minecraft:custom_name"] = "Mine" }) };
        var places = Gifts.Places(inv, new("minecraft:stone", 70), 64, 70);
        Assert.Equal((0, 64, 4), places[0]);
        Assert.Equal((2, 64, 64), places[1]); // not into the one with a name of its own
        Assert.Equal((3, 2, 2), places[2]);

        for (var i = 0; i < 36; i++) inv[i.ToString()] = Stack("minecraft:dirt", 64);
        Assert.Empty(Gifts.Places(inv, new("minecraft:stone", 1), 64, 1));
        inv.Remove("7");
        Assert.Equal((7, 16, 16), Assert.Single(Gifts.Places(inv, new("minecraft:ender_pearl", 40), 16, 40)));
        inv["40"] = null; // the other hand and armor aren't used
        Assert.Single(Gifts.Places(inv, new("minecraft:ender_pearl", 40), 16, 40));
    }

    [Fact]
    public async Task GivesSeveralItemsToSeveralPlayersAndSaysWhatDidntFit()
    {
        var s = Server();
        var full = new JsonObject();
        for (var i = 0; i < 35; i++) full[i.ToString()] = Stack("minecraft:dirt", 64);
        var asked = new List<JsonObject>();
        Task<JsonNode?> Ask(JsonObject m)
        {
            asked.Add(m.DeepClone().AsObject());
            if ((string?)m["op"] != "inventory") return Task.FromResult<JsonNode?>(null);
            return (string?)m["uuid"] switch
            {
                "a" => Task.FromResult<JsonNode?>(new JsonObject { ["inv"] = new JsonObject() }),
                "b" => Task.FromResult<JsonNode?>(new JsonObject { ["inv"] = full.DeepClone() }),
                _ => throw new InvalidOperationException("Gone."),
            };
        }
        var r = await Gifts.GiveAsync(s, new(["a", "b", "c", "a"], [new("stone", 100), new("gems:ruby", 5)]), id => ItemFacts.Stack(id), GameItem.Nice, Ask);

        Assert.Equal(6, r.Count); // the player named twice gets it once
        Assert.Equal((100, false), (r[0].Given, r[0].Full));
        Assert.Equal((5, false), (r[1].Given, r[1].Full));
        Assert.Equal((64, true), (r[2].Given, r[2].Full)); // one free slot
        Assert.Equal((0, true), (r[3].Given, r[3].Full)); // and the first item took it
        Assert.Equal("Gone.", r[4].Error);
        var toA = asked.Where(m => (string?)m["uuid"] == "a" && (string?)m["op"] == "setSlot").ToList();
        Assert.Equal("0:64,1:36,2:5", string.Join(",", toA.Select(m => $"{m["slot"]}:{m["item"]!["count"]}")));
    }

    [Fact]
    public async Task ChecksHowManyBeforeAnythingIsGiven()
    {
        var s = Server();
        Task<JsonNode?> Never(JsonObject m) => throw new Exception("asked");
        Task Give(params Gift[] g) => Gifts.GiveAsync(s, new(["a"], [.. g]), id => ItemFacts.Stack(id), GameItem.Nice, Never);
        await Assert.ThrowsAsync<InvalidOperationException>(() => Give());
        await Assert.ThrowsAsync<InvalidOperationException>(() => Give(new Gift("stone", 0)));
        await Assert.ThrowsAsync<InvalidOperationException>(() => Give(new Gift("stone", 1), new Gift("diamond_sword", 37)));
        await Assert.ThrowsAsync<InvalidOperationException>(() => Give(Enumerable.Repeat(new Gift("stone", 1), Gifts.MostItems + 1).ToArray()));
    }

    [Theory]
    [InlineData("minecraft:stone", true, ItemFacts.Kind.Blocks, 64)]
    [InlineData("minecraft:diamond_pickaxe", false, ItemFacts.Kind.Tools, 1)]
    [InlineData("minecraft:netherite_chestplate", false, ItemFacts.Kind.Combat, 1)]
    [InlineData("minecraft:cooked_beef", false, ItemFacts.Kind.Food, 64)]
    [InlineData("minecraft:redstone_ore", true, ItemFacts.Kind.Blocks, 64)]
    [InlineData("minecraft:sticky_piston", true, ItemFacts.Kind.Redstone, 64)]
    [InlineData("minecraft:splash_potion", false, ItemFacts.Kind.Magic, 1)]
    [InlineData("minecraft:zombie_spawn_egg", false, ItemFacts.Kind.Eggs, 64)]
    [InlineData("minecraft:ender_pearl", false, ItemFacts.Kind.Other, 16)]
    [InlineData("minecraft:carrot_on_a_stick", false, ItemFacts.Kind.Other, 1)]
    [InlineData("gems:ruby_sword", false, ItemFacts.Kind.Combat, 1)]
    [InlineData("gems:ruby", false, ItemFacts.Kind.Other, 64)]
    [InlineData("minecraft:oak_sign", false, ItemFacts.Kind.Other, 16)]
    public void KnowsItemsByTheirName(string id, bool block, ItemFacts.Kind kind, int stack)
    {
        Assert.Equal(kind, ItemFacts.Of(id, block));
        Assert.Equal(stack, ItemFacts.Stack(id));
    }

    [Fact]
    public void RemembersWhatTheLinkModSays()
    {
        Assert.Empty(ItemFacts.Learned(_dir));
        ItemFacts.Learn(_dir, null); // an older Link mod
        Assert.Empty(ItemFacts.Learned(_dir));
        ItemFacts.Learn(_dir, new JsonObject { ["gems:drill"] = new JsonArray(1, 900), ["gems:bad"] = new JsonArray(0, -1), ["gems:odd"] = "x" });
        var known = ItemFacts.Learned(_dir);
        Assert.Equal((1, 900), Assert.Single(known).Value);
        Assert.Equal(1, ItemFacts.Stack("gems:drill", known));
        Assert.Equal(900, ItemFacts.Uses("gems:drill", known));
        Assert.Equal(64, ItemFacts.Stack("gems:ruby", known));
        Assert.Equal(1561, ItemFacts.Uses("minecraft:diamond_sword", known));
    }
}
