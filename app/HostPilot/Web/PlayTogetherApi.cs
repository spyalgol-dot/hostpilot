using HostPilot.Core;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using static HostPilot.WebHost;

namespace HostPilot;

/// <summary>Playing together: the planned game night, and a server's seasons.</summary>
public static class PlayTogetherApi
{
    sealed record NightRequest(string? Server, string? At, bool Weekly);
    sealed record SeasonRequest(string? Name, string? Seed);

    public static void Map(RouteGroupBuilder api, RouteGroupBuilder one, ServerManager mgr)
    {
        api.MapPut("/night", (NightRequest r) => Try(() => { mgr.Night.Make(r.Server ?? "", r.At, r.Weekly, DateTime.Now); return Task.FromResult(Results.Ok(new { night = mgr.Night.View() })); }));
        api.MapDelete("/night", () => Try(() => { mgr.Night.Cancel(); return Task.FromResult(Results.Ok()); }));

        one.MapGet("/seasons", (string id) => Try(() => Task.FromResult(Results.Ok(new { seasons = Seasons.View(mgr.Get(id)) }))));
        one.MapPost("/seasons", (string id, SeasonRequest r) => Try(() =>
        {
            var s = mgr.Get(id);
            if (s.IsRunning) throw new InvalidOperationException("Stop the server first.");
            return Task.FromResult(Results.Ok(mgr.RunJob($"A new season on {s.Config.Name}", async log => { await Seasons.StartAsync(s, r.Name, r.Seed, log); return null; })));
        }));
        one.MapPost("/seasons/{n:int}/visit", (string id, int n) => Try(() =>
        {
            var s = mgr.Get(id);
            return Task.FromResult(Results.Ok(mgr.RunJob($"Season {n} of {s.Config.Name}", async log => await Seasons.VisitAsync(mgr, s, n, log))));
        }));
    }
}
