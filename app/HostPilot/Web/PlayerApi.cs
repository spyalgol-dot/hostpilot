using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using HostPilot.Core;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using static HostPilot.WebHost;

namespace HostPilot;

/// <summary>Players: the Link mod's socket, the players panel's routes, and item pictures.</summary>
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
                    LockedTo = lockedTo == null ? null : Tailscale.Cached?.ByIp.Values.FirstOrDefault(p => p.UserId == lockedTo)?.User
                                                         ?? (lockedTo == Tailscale.Cached?.SelfUserId ? Tailscale.Cached?.SelfUser : "a Tailscale account"),
                };
            })));
        }));

        one.MapGet("/players/{uuid}", (string id, string uuid) => Try(async () =>
        {
            var s = mgr.Get(id);
            var live = s.Link?.Players.GetValueOrDefault(uuid);
            JsonNode? inv = live?.Inv, ender = live?.Ender;
            string? note = null;
            if (live == null)
            {
                if (s.Link != null)
                {
                    var data = await s.Link.RequestAsync(new JsonObject { ["op"] = "inventory", ["uuid"] = uuid });
                    inv = data?["inv"];
                    ender = data?["ender"];
                }
                else note = s.State == ServerState.Running
                    ? "Item editing needs the HostPilot Link mod (Fabric 26.3 servers get it automatically)."
                    : "Start the server to see and edit this player's items.";
            }
            return Results.Ok(new
            {
                online = live != null,
                info = live?.Info,
                inv, ender, note,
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
                s.UpdateConfig(c => c.NameLocks.Remove((name ?? "").ToLowerInvariant()));
                if (s.Link != null) await s.Link.PushSettingsAsync();
                return Results.Ok(new { output = $"{name} can now join from any Tailscale account (it locks again on their next join)." });
            }
            if (command != null)
            {
                if (name is null or "?" || !Regex.IsMatch(name, "^[A-Za-z0-9_]{1,16}$"))
                    throw new InvalidOperationException("Unknown player name.");
                return Results.Ok(new { output = await s.SendAsync(command) });
            }
            if (!LinkOps.Contains(op)) throw new InvalidOperationException($"Unknown action '{op}'.");
            var link = s.Link ?? throw new InvalidOperationException("The server isn't connected to HostPilot (start it, and use Fabric 26.3).");
            req["uuid"] = uuid;
            return Results.Ok(await link.RequestAsync(req));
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
            var link = s.Link ?? throw new InvalidOperationException("Start the server to restore items.");
            var snap = s.Snapshots.Load(uuid, req.File);
            // Keep what they have right now, so a restore can itself be undone.
            var now = s.Link.Players.GetValueOrDefault(uuid);
            JsonObject curInv, curEnder;
            if (now != null) { curInv = now.Inv; curEnder = now.Ender; }
            else
            {
                var data = await link.RequestAsync(new JsonObject { ["op"] = "inventory", ["uuid"] = uuid });
                curInv = data?["inv"]?.AsObject() ?? [];
                curEnder = data?["ender"]?.AsObject() ?? [];
            }
            s.Snapshots.Take(uuid, (string?)snap["name"] ?? "", "before-restore", curInv, curEnder, null);
            await link.RequestAsync(new JsonObject
            {
                ["op"] = "setAll", ["uuid"] = uuid,
                ["inv"] = RawOnly(snap["inv"]!.AsObject()),
                ["ender"] = RawOnly(snap["ender"]!.AsObject()),
            });
            return Results.Ok();
        }));

        one.MapGet("/items", (string id) => Try(async () =>
        {
            var link = mgr.Get(id).Link ?? throw new InvalidOperationException("Start the server to pick items.");
            return Results.Ok(await link.RequestAsync(new JsonObject { ["op"] = "items" }));
        }));

        one.MapPut("/owners", (string id, List<string> owners) => Try(async () =>
        {
            if (owners.Any(o => !Regex.IsMatch(o, "^[A-Za-z0-9_]{1,16}$"))) throw new InvalidOperationException("Owner names are Minecraft names.");
            var s = mgr.Get(id);
            s.UpdateConfig(c => c.Owners = owners.Distinct(StringComparer.OrdinalIgnoreCase).ToList());
            if (s.Link != null) await s.Link.PushSettingsAsync();
            return Results.Ok();
        }));
    }

    static JsonObject RawOnly(JsonObject slots)
    {
        var o = new JsonObject();
        foreach (var (k, v) in slots)
            if (v?["raw"] is { } raw) o[k] = raw.DeepClone();
        return o;
    }

    static readonly Regex SafePath = new("^[a-z0-9_./-]+$");

    public static void MapIcons(WebApplication app)
    {
        app.MapGet("/api/icons/{mc}", (string mc) => Try(async () =>
        {
            if (!SafePath.IsMatch(mc) || mc.Contains("..")) throw new InvalidOperationException("Bad version.");
            return Results.Text((await Icons.MapAsync(mc)).ToJsonString(), "application/json");
        }));
        app.MapGet("/tex/{mc}/{**path}", (string mc, string path) =>
        {
            if (!SafePath.IsMatch(mc) || !SafePath.IsMatch(path) || mc.Contains("..") || path.Contains(".."))
                return Results.NotFound();
            var file = Path.Combine(Icons.Dir(mc), "assets", "minecraft", "textures", path.Replace('/', Path.DirectorySeparatorChar) + ".png");
            return File.Exists(file) ? Results.File(file, "image/png") : Results.NotFound();
        });
    }
}

public sealed record RestoreRequest(string File);
