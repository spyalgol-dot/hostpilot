using HostPilot.Core;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using static HostPilot.WebHost;

namespace HostPilot;

/// <summary>Shared worlds: one world that several friends host in turn, each on their own PC.</summary>
public static class SharedApi
{
    sealed record ShareRequest(string? MyName, string? Folder, string? Endpoint, string? Bucket, string? KeyId, string? Secret, bool Turns = false);
    sealed record WhichRequest(string Which);
    sealed record AnswerRequest(bool Yes);
    sealed record AllowRequest(string Allow);
    sealed record CodeRequest(string? KeyId, string? Secret);
    sealed record LookRequest(string? Folder, string? Code);

    static SharedWorld Of(ServerManager mgr, string id) => mgr.Get(id).Shared ?? throw new InvalidOperationException("This server's world isn't shared.");
    static Task<IResult> Ok(object? value) => Task.FromResult(Results.Ok(value));

    public static void Map(WebApplication app, RouteGroupBuilder one, ServerManager mgr)
    {
        one.MapGet("/shared", (string id, CancellationToken ct) => Try(async () => Results.Ok(new
        {
            World = mgr.Get(id).Shared is { } w ? await w.StatusAsync(ct) : null,
            MyName = SharedWorld.MyName ?? "",
        })));
        one.MapPost("/shared", (string id, ShareRequest r) => Try(() =>
        {
            var s = mgr.Get(id);
            var keys = r.Folder != null ? null : new BucketStorage.Keys(r.Endpoint ?? "", r.Bucket ?? "", r.KeyId?.Trim() ?? "", r.Secret?.Trim() ?? "", "");
            return Ok(mgr.RunJob($"Share {s.Config.Name}'s world", async log =>
            {
                await SharedWorld.ShareAsync(s, r.Folder, keys, r.MyName, log);
                return s.Id;
            }));
        }));
        one.MapDelete("/shared", (string id) => Try(async () =>
        {
            await Of(mgr, id).LeaveAsync();
            return Results.Ok();
        }));
        one.MapPost("/shared/use", (string id, WhichRequest r) => Try(() =>
        {
            var w = Of(mgr, id);
            return Ok(mgr.RunJob($"Shared world {w.Name}", async log =>
            {
                await w.UseAsync(r.Which, log);
                return id;
            }));
        }));
        one.MapPost("/shared/send", (string id) => Try(() =>
        {
            var w = Of(mgr, id);
            return Ok(mgr.RunJob($"Send {w.Name}", async log =>
            {
                await w.SendNowAsync(log);
                return id;
            }));
        }));
        one.MapPost("/shared/mods", (string id) => Try(() =>
        {
            var w = Of(mgr, id);
            return Ok(mgr.RunJob($"Mods for {w.Name}", async log =>
            {
                await w.GetModsAsync(log);
                return id;
            }));
        }));
        one.MapPost("/shared/start", (string id, AllowRequest r) => Try(() =>
        {
            Of(mgr, id).Allow(r.Allow);
            _ = mgr.Get(id).StartAsync();
            return Ok(null);
        }));
        one.MapPost("/shared/code", (string id, CodeRequest r) => Try(() => Ok(new { Code = Of(mgr, id).InviteCode(r.KeyId, r.Secret) })));

        // Straight to a friend's PC, without storage in between.
        one.MapPost("/send", (string id, ShareRequest r) => Try(() =>
        {
            var s = mgr.Get(id);
            return Ok(mgr.RunJob($"Send {s.Config.Name}'s world to a friend", async log =>
            {
                await WorldSend.StartAsync(s, r.MyName, log, r.Turns);
                return s.Id;
            }));
        }));
        one.MapPost("/send/answer", (string id, AnswerRequest r) => Try(() =>
        {
            (mgr.Get(id).Sending ?? throw new InvalidOperationException("This world isn't being sent any more.")).Decide(r.Yes);
            return Ok(null);
        }));
        one.MapDelete("/send", (string id) => Try(() =>
        {
            mgr.Get(id).Sending?.Dispose();
            return Ok(null);
        }));
        one.MapPost("/turn/take", (string id) => Try(() =>
        {
            WorldSend.TakeBack(mgr.Get(id));
            return Ok(null);
        }));
        one.MapDelete("/turn", (string id) => Try(() =>
        {
            WorldSend.StopTurns(mgr.Get(id));
            return Ok(null);
        }));

        // Names and places to fill the forms with.
        app.MapGet("/api/shared", () => Try(async () => Results.Ok(new
        {
            MyName = SharedWorld.MyName ?? "",
            Places = (await OtherPlaces.FindAsync()).Where(p => p.Kind == "cloud"),
        })));
        app.MapPost("/api/shared/look", (LookRequest r, CancellationToken ct) => Try(async () => Results.Ok(WorldSend.IsCode(r.Code) ? [WorldSend.Look(r.Code!, mgr)] : await SharedWorld.LookAsync(r.Folder, r.Code, ct))));
        app.MapPost("/api/shared/join", (SharedWorld.JoinRequest r) => Try(() =>
            Ok(mgr.RunJob("Get a shared world", log => SharedWorld.JoinAsync(mgr, r, log)!))));
    }
}
