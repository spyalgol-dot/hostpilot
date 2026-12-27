using System.Text.Json.Nodes;
using HostPilot.Core;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using static HostPilot.WebHost;

namespace HostPilot;

/// <summary>Players: the Link mod's socket, the players panel's routes, and item names and pictures.</summary>
public static class PlayerApi
{
    /// <summary>Edits the panel may ask the mod for; anything else is refused.</summary>
    static readonly HashSet<string> LinkOps =
        ["setSlot", "move", "give", "tp", "tpTo", "heal", "feed", "xp", "gamemode", "clearEffects", "kick"];

    public static void MapLink(WebApplication app, ServerManager mgr) => app.Map("/link/{id}", async (HttpContext ctx, string id) =>
    {
        ServerInstance s;
        try { s = mgr.Get(id); }
        catch (KeyNotFoundException) { ctx.Response.StatusCode = 404; return; }
        if (!ctx.WebSockets.IsWebSocketRequest || string.IsNullOrEmpty(s.Config.LinkToken) ||
            ctx.Request.Query["token"] != s.Config.LinkToken)
        {
            ctx.Response.StatusCode = 403;
            return;
        }
        using var ws = await ctx.WebSockets.AcceptWebSocketAsync();
        var session = new LinkSession(ws, s, mgr.Hub);
        s.Link = session;
        s.Push();
        try { await session.RunAsync(ctx.RequestAborted); }
        finally
        {
            if (s.Link == session) s.Link = null;
            s.Push();
        }
    });

    public static void MapPlayers(RouteGroupBuilder one, ServerManager mgr)
    {
        one.MapGet("/players", (string id) => Try(() =>
        {
            var s = mgr.Get(id);
            return Task.FromResult(Results.Ok(PlayerDirectory.List(s).Select(k =>
            {
                var info = s.Link?.Players.GetValueOrDefault(k.Uuid)?.Info;
                var ip = (string?)info?["ip"];
                var (_, user) = Tailscale.Who(ip);
                var peer = ip != null && Tailscale.Cached?.ByIp.TryGetValue(ip, out var pr) == true ? pr : null;
                var lockedTo = s.Config.NameLocks.GetValueOrDefault(k.Name.ToLowerInvariant());
                return new
                {
                    k.Uuid, k.Name, k.Online, k.Op, k.Whitelisted, k.Banned,
                    Owner = s.Config.Owners.Contains(k.Name, StringComparer.OrdinalIgnoreCase),
                    Info = info,
                    Tailscale = user,
                    Relayed = peer != null && !peer.Direct ? peer.Relay ?? "relay" : null,
                    // "" = locked, but nobody here knows that account's name
                    LockedTo = lockedTo == null ? null : Tailscale.Cached?.ByIp.Values.FirstOrDefault(p => p.UserId == lockedTo)?.User
                                                         ?? (lockedTo == Tailscale.Cached?.SelfUserId ? Tailscale.Cached?.SelfUser : null) ?? "",
                };
            })));
        }));

        one.MapGet("/players/{uuid}", (string id, string uuid) => Try(async () =>
        {
            var s = mgr.Get(id);
            var live = s.Link?.Players.GetValueOrDefault(uuid);
            JsonNode? inv = live?.Inv, ender = live?.Ender;
            string? note = null, looking = null;
            if (live == null)
            {
                try
                {
                    var data = await AwayAsync(s, new JsonObject { ["op"] = "inventory", ["uuid"] = uuid });
                    inv = data?["inv"];
                    ender = data?["ender"];
                    if (inv == null) note = "They haven't joined this world yet, so there is nothing to show.";
                    // Seen but not to be changed right now: this says why.
                    else looking = CantChange(s);
                }
                catch (InvalidOperationException e) { note = e.Message; }
            }
            return Results.Ok(new
            {
                online = live != null,
                info = live?.Info,
                inv, ender, note, looking,
                stats = live?.Stats ?? PlayerDirectory.SavedStats(s, uuid),
                snapshots = s.Snapshots.List(uuid),
            });
        }));

        one.MapPost("/players/{uuid}/do", (string id, string uuid, JsonObject req) => Try(async () =>
        {
            var s = mgr.Get(id);
            var op = (string?)req["op"] ?? "";
            var name = PlayerDirectory.List(s).FirstOrDefault(k => k.Uuid == uuid)?.Name;
            // Lists live in the server's own json files; vanilla commands keep them right.
            string? command = op switch
            {
                "op" => $"op {name}", "deop" => $"deop {name}",
                "ban" => $"ban {name}", "pardon" => $"pardon {name}",
                "whitelist" => $"whitelist add {name}", "unwhitelist" => $"whitelist remove {name}",
                _ => null,
            };
            if (op == "unlock")
            {
                s.UpdateConfig(c => c.NameLocks = c.NameLocks.Where(l => l.Key != (name ?? "").ToLowerInvariant()).ToDictionary());
                if (s.Link != null) await s.Link.PushSettingsAsync();
                return Results.Ok(new { output = $"{name} can now join from any Tailscale account (it locks again on their next join)." });
            }
            if (command != null)
            {
                if (!PlayerLines.IsName(name))
                    throw new InvalidOperationException("Unknown player name.");
                return Results.Ok(new { output = await s.SendAsync(command) });
            }
            if (!LinkOps.Contains(op)) throw new InvalidOperationException($"Unknown action '{op}'.");
            req["uuid"] = uuid;
            return Results.Ok(await AwayAsync(s, req));
        }));

        one.MapGet("/players/{uuid}/net", (string id, string uuid) => Try(async () =>
        {
            var info = mgr.Get(id).Link?.Players.GetValueOrDefault(uuid)?.Info;
            var ip = (string?)info?["ip"] ?? throw new InvalidOperationException("They're not online.");
            var (_, user) = Tailscale.Who(ip);
            var local = user != null && user == Tailscale.Cached?.SelfUser && !Tailscale.Cached!.ByIp.ContainsKey(ip);
            if (local) return Results.Ok(new { user, local = true });
            var ping = await Tailscale.PingAsync(ip);
            return Results.Ok(new { user, local = false, direct = ping?.direct, ms = ping?.ms, via = ping?.via, viaTailscale = user != null });
        }));

        one.MapGet("/players/{uuid}/snapshots/{file}", (string id, string uuid, string file) =>
            Try(() => Task.FromResult(Results.Ok(mgr.Get(id).Snapshots.Load(uuid, file)))));

        one.MapPost("/players/{uuid}/restore", (string id, string uuid, RestoreRequest req) => Try(async () =>
        {
            var s = mgr.Get(id);
            if (CantChange(s) is { } why && s.Link?.Players.ContainsKey(uuid) != true) throw new InvalidOperationException(why);
            var snap = s.Snapshots.Load(uuid, req.File);
            // Keep what they have right now, so a restore can itself be undone.
            var now = s.Link?.Players.GetValueOrDefault(uuid);
            JsonObject curInv, curEnder;
            if (now != null) { curInv = now.Inv; curEnder = now.Ender; }
            else
            {
                var data = await AwayAsync(s, new JsonObject { ["op"] = "inventory", ["uuid"] = uuid });
                curInv = data?["inv"]?.AsObject() ?? [];
                curEnder = data?["ender"]?.AsObject() ?? [];
            }
            s.Snapshots.Take(uuid, (string?)snap["name"] ?? "", "before-restore", curInv, curEnder, null);
            await AwayAsync(s, new JsonObject
            {
                ["op"] = "setAll", ["uuid"] = uuid,
                ["inv"] = RawOnly(snap["inv"]!.AsObject()),
                ["ender"] = RawOnly(snap["ender"]!.AsObject()),
            });
            return Results.Ok();
        }));

        // What can be given, with real names. A running Fabric server knows its own items; otherwise the game's and the mods' files tell.
        one.MapGet("/items", (string id, string? lang) => Try(async () =>
        {
            var s = mgr.Get(id);
            var art = await ItemArt.ForAsync(s, Lang(lang));
            IEnumerable<ItemArt.Item> items = art.Items;
            if (s.Link is LinkSession and not ConsoleLink && await s.Link.RequestAsync(new JsonObject { ["op"] = "items" }) is JsonArray live)
            {
                var known = art.Items.ToDictionary(i => i.Id);
                items = live.Select(i => (string)i!).Where(i => i != "minecraft:air").Select(i => known.GetValueOrDefault(i) ?? new(i, art.Name(i), false));
                await LearnAsync(s);
            }
            var sizes = ItemFacts.Learned(s.Dir);
            return Results.Ok(new
            {
                art.Key, art.Note,
                Mods = art.Mods.ToDictionary(m => m.Key, m => new { m.Value.Name, Icon = m.Value.Icon != null }),
                Items = items.Select(i => new object[] { i.Id, i.Name, (int)ItemFacts.Of(i.Id, i.Block), ItemFacts.Stack(i.Id, sizes), ItemFacts.Uses(i.Id, sizes) }),
                Enchants = ServerTypes.Compare(s.Config.McVersion, "1.13") < 0 ? [] : art.Enchantments().OrderBy(e => e.name, StringComparer.CurrentCultureIgnoreCase).Select(e => new object[] { e.id, e.name, ItemFacts.MaxLevel(e.id) }),
            });
        }));

        // Several items for several players at once: what became of each.
        one.MapPost("/give", (string id, GiftRequest r) => Try(async () =>
        {
            var s = mgr.Get(id);
            var sizes = ItemFacts.Learned(s.Dir);
            return Results.Ok(await Gifts.GiveAsync(s, r, i => ItemFacts.Stack(i, sizes), GameItem.Nice, req => AwayAsync(s, req)));
        }));

        // One item's picture. v is the items' key: the address changes with the mods, so the browser may keep what it has.
        one.MapGet("/item-picture", (string id, string item, string? model, float? n, string? t, bool? f, uint? dye, string? lang, HttpContext ctx) => Try(async () =>
        {
            if (!GameItem.IsId(item) || model != null && !GameItem.IsId(model)) throw new InvalidOperationException("That isn't an item.");
            var art = await ItemArt.ForAsync(mgr.Get(id), Lang(lang), ctx.RequestAborted);
            var look = model == null && n == null && t == null && f != true && dye == null ? null : new ItemLook(model, n, t, f == true, dye);
            return Picture(ctx, await Task.Run(() => art.Picture(item, look)));
        }));
        one.MapGet("/mod-picture", (string id, string mod, string? lang, HttpContext ctx) => Try(async () =>
            Picture(ctx, (await ItemArt.ForAsync(mgr.Get(id), Lang(lang), ctx.RequestAborted)).Icon(mod))));

        one.MapPut("/owners", (string id, List<string> owners) => Try(async () =>
        {
            if (owners.Any(o => !PlayerLines.IsName(o))) throw new InvalidOperationException("Owner names are Minecraft names.");
            var s = mgr.Get(id);
            s.UpdateConfig(c => c.Owners = owners.Distinct(StringComparer.OrdinalIgnoreCase).ToList());
            if (s.Link != null) await s.Link.PushSettingsAsync();
            return Results.Ok();
        }));
    }

    /// <summary>Why someone who isn't online can't have their items changed right now, or null when they can.</summary>
    static string? CantChange(ServerInstance s) =>
        s.Link != null ? null
        : s.State is ServerState.Starting or ServerState.Stopping ? "Wait until the server has started or stopped."
        : s.IsRunning ? "HostPilot is still connecting to the server. Try again in a moment."
        : s.Shared != null ? "This world is shared, so start the server here first: then it's certain nobody else is playing on it."
        : null;

    /// <summary>Asks the running server, or works in the player's save file while it's off.</summary>
    static async Task<JsonNode?> AwayAsync(ServerInstance s, JsonObject req)
    {
        if (s.Link is { } link) return await link.RequestAsync(req);
        var (op, uuid) = ((string?)req["op"], (string?)req["uuid"] ?? "");
        if (op == "inventory") return PlayerFile.Do(s, op, uuid, req);
        if (op is not ("setSlot" or "move" or "setAll")) throw new InvalidOperationException("They're not online.");
        if (CantChange(s) is { } why) throw new InvalidOperationException(why);
        using (s.Exclusive("changing a player's items")) return PlayerFile.Do(s, op, uuid, req);
    }

    static JsonObject RawOnly(JsonObject slots)
    {
        var o = new JsonObject();
        foreach (var (k, v) in slots)
            if (v?["raw"] is { } raw) o[k] = raw.DeepClone();
        return o;
    }

    /// <summary>How many of each item go in one slot, from the Link mod. An older one doesn't know the question.</summary>
    static async Task LearnAsync(ServerInstance s)
    {
        try { ItemFacts.Learn(s.Dir, await s.Link!.RequestAsync(new JsonObject { ["op"] = "sizes" })); }
        catch (Exception e) when (e is InvalidOperationException or TaskCanceledException or IOException) { }
    }

    /// <summary>The panel's language as Minecraft names its files.</summary>
    static string Lang(string? panel) => panel switch { "de" => "de_de", "es" => "es_es", "fr" => "fr_fr", "pt" => "pt_br", _ => "en_us" };

    static IResult Picture(HttpContext ctx, byte[]? png)
    {
        if (png == null) return Results.NotFound();
        ctx.Response.Headers.CacheControl = ctx.Request.Query.ContainsKey("v") ? "private, max-age=2592000, immutable" : "no-cache";
        ctx.Response.Headers.XContentTypeOptions = "nosniff";
        return Results.File(png, "image/png");
    }
}

public sealed record RestoreRequest(string File);
