using HostPilot.Core;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using static HostPilot.WebHost;

namespace HostPilot;

/// <summary>The games and extras on the Community page.</summary>
public static class FunApi
{
    sealed record Switched(string? Id, bool On);

    public static void Map(RouteGroupBuilder one, ServerManager mgr)
    {
        static IResult Now(ServerInstance s) => Results.Ok(new { games = Fun.List(s), trophies = Fun.Trophies(s) });
        one.MapGet("/fun", (string id) => Try(() => Task.FromResult(Now(mgr.Get(id)))));
        one.MapPost("/fun/start", (string id, IdRequest req) => Try(async () => { var s = mgr.Get(id); await Fun.StartAsync(s, req.Id ?? ""); return Now(s); }));
        one.MapPost("/fun/stop", (string id, IdRequest req) => Try(async () => { var s = mgr.Get(id); await Fun.StopAsync(s, req.Id ?? ""); return Now(s); }));
        one.MapPost("/fun/switch", (string id, Switched req) => Try(() => { var s = mgr.Get(id); Fun.Switch(s, req.Id ?? "", req.On); return Task.FromResult(Now(s)); }));
    }
}
