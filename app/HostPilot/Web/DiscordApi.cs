using HostPilot.Core;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using static HostPilot.WebHost;

namespace HostPilot;

/// <summary>The host's own Discord bot. Its token goes in and never comes back out.</summary>
public static class DiscordApi
{
    sealed record BotRequest(string? Token, bool? AnyoneStarts);
    sealed record LinkRequest(string? Guild, string? Channel, bool? Chat, bool? Joins, bool? Address);

    static object Now(ServerManager mgr) => new
    {
        hasToken = DiscordBot.Settings.Token is { Length: > 0 }, DiscordBot.Settings.AnyoneStarts, DiscordBot.State, DiscordBot.Name, DiscordBot.Note, DiscordBot.AddLink,
        guilds = DiscordBot.Where(),
        linked = mgr.All.Where(s => s.Config.Discord != null).Select(s => new { s.Id, s.Config.Name, s.Config.Discord!.Channel }),
    };

    public static void Map(RouteGroupBuilder api, RouteGroupBuilder one, ServerManager mgr)
    {
        api.MapGet("/discord", () => Try(() => Task.FromResult(Results.Ok(Now(mgr)))));
        api.MapPut("/discord", (BotRequest r) => Try(async () =>
        {
            if (r.Token is { Length: > 0 }) await DiscordBot.ConnectAsync(mgr, r.Token);
            if (r.AnyoneStarts is { } anyone) await DiscordBot.SetAsync(anyone);
            return Results.Ok(Now(mgr));
        }));
        api.MapPost("/discord/again", () => Try(() => { DiscordBot.Start(mgr); return Task.FromResult(Results.Ok(Now(mgr))); }));
        api.MapDelete("/discord", () => Try(() => { DiscordBot.Disconnect(); return Task.FromResult(Results.Ok(Now(mgr))); }));
        one.MapPut("/discord-link", (string id, LinkRequest r) => Try(() =>
        {
            var s = mgr.Get(id);
            var was = s.Config.Discord;
            DiscordBot.Set(s, r.Channel is { Length: > 0 }
                ? new() { Guild = r.Guild ?? "", Channel = r.Channel, Chat = r.Chat ?? was?.Chat ?? true, Joins = r.Joins ?? was?.Joins ?? true, Address = r.Address ?? was?.Address ?? false }
                : null);
            return Task.FromResult(Results.Ok(new { discord = s.Config.Discord }));
        }));
        one.MapPost("/discord-link/test", (string id) => Try(async () => { await DiscordBot.TestAsync(mgr.Get(id)); return Results.Ok(); }));
    }
}
