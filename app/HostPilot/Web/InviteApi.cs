using HostPilot.Core;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using static HostPilot.WebHost;

namespace HostPilot;

/// <summary>"Invite a friend": the steps for one friend, as a message and as a page to send.</summary>
public static class InviteApi
{
    sealed record KeyRequest(string? Key);

    public static void Map(RouteGroupBuilder one, ServerManager mgr)
    {
        one.MapGet("/invite", (string id, CancellationToken ct) => Try(async () =>
        {
            var f = await Invite.FactsAsync(mgr.Get(id), ct);
            return Results.Ok(new { f.Connection, f.Key, NeedsMods = f.NeedsMods && f.SyncAddress == null, HasPassword = f.Password is { Length: > 0 }, Missing = Invite.Missing(f), Steps = Invite.Steps(f), Phone = Invite.OnPhone(f), Message = Invite.Message(f) });
        }));
        one.MapGet("/invite/link", (string id, CancellationToken ct) => Try(async () =>
        {
            var s = mgr.Get(id);
            var f = await Invite.FactsAsync(s, ct);
            if (Invite.Missing(f) != null || !await Invite.SiteUpAsync(ct)) return Results.Ok(new { link = (string?)null, file = false });
            f = await Invite.WithFileAsync(s, f, ct);
            return Results.Ok(new { link = Invite.Link(f), file = f.File != null });
        }));
        one.MapPut("/invite", (string id, KeyRequest r) => Try(() =>
        {
            var s = Invite.Door(mgr.Get(id));
            var way = s.Config.Connection;
            var key = Invite.CleanKey(way, r.Key);
            s.UpdateConfig(c => 
            {
                c.InviteKeys = new(c.InviteKeys);
                if (key.Length == 0) c.InviteKeys.Remove(way); else c.InviteKeys[way] = key;
            });
            return Task.FromResult(Results.Ok());
        }));
        one.MapPost("/invite", (string id) => Try(() =>
        {
            var s = mgr.Get(id);
            return Task.FromResult(Results.Ok(mgr.RunJob($"Invite for {s.Config.Name}", log => Invite.SaveAsync(s, log)!)));
        }));
    }
}
