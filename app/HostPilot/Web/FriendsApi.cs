using HostPilot.Core;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using static HostPilot.WebHost;

namespace HostPilot;

/// <summary>Who can join and what they find: "ask me first", and phones, voice chat and the live map.</summary>
public static class FriendsApi
{
    sealed record AddRequest(bool Agreed);
    sealed record AddressRequest(string? Address);
    sealed record NameRequest(string? Name);
    sealed record RuleRequest(bool AskFirst);

    public static void Map(RouteGroupBuilder one, ServerManager mgr)
    {
        one.MapGet("/extras", (string id) => Try(async () => Results.Ok(await Extras.StatusAsync(mgr.Get(id)))));
        one.MapPost("/extras/{extra}", (string id, string extra, AddRequest r) => Try(() =>
        {
            var s = mgr.Get(id);
            var e = Extras.Get(extra);
            // The host's own statement: HostPilot never makes it for them.
            if (e.Needs != null && !r.Agreed) throw new InvalidOperationException("Read and tick the line above the button first.");
            if (s.IsRunning) throw new InvalidOperationException("Stop the server first.");
            return Task.FromResult(Results.Ok(mgr.RunJob($"{e.Name} on {s.Config.Name}", async log =>
            {
                using (s.Exclusive("adding something")) await Extras.AddAsync(s, e.Id, mgr.TakenPorts(), log);
                return s.Id;
            })));
        }));
        one.MapDelete("/extras/{extra}", (string id, string extra) => Try(() =>
        {
            var s = mgr.Get(id);
            var e = Extras.Get(extra);
            if (s.IsRunning) throw new InvalidOperationException("Stop the server first.");
            return Task.FromResult(Results.Ok(mgr.RunJob($"Take {e.Name.ToLowerInvariant()} off {s.Config.Name}", async log =>
            {
                using (s.Exclusive("taking something off")) await Extras.RemoveAsync(s, e.Id, log);
                return s.Id;
            })));
        }));
        // The address of a tunnel that carries only voice. "" clears it.
        one.MapPut("/extras/voice/address", (string id, AddressRequest r) => Try(() =>
        {
            var s = mgr.Get(id);
            var address = Connections.CleanAddress(r.Address)
                ?? throw new InvalidOperationException("Paste just the address playit.gg shows, like name.ply.gg:12345.");
            s.UpdateConfig(c =>
            {
                c.ExtraAddresses = new(c.ExtraAddresses);
                if (address.Length == 0) c.ExtraAddresses.Remove(Extras.Voice); else c.ExtraAddresses[Extras.Voice] = address;
            });
            s.Push();
            return Task.FromResult(Results.Ok());
        }));

        one.MapPost("/asks/let-in", (string id, NameRequest r) => Try(async () => Results.Ok(new { output = await mgr.Get(id).Asks.LetInAsync(r.Name) })));
        one.MapPost("/asks/no", (string id, NameRequest r) => Try(() =>
        {
            mgr.Get(id).Asks.SayNo(r.Name);
            return Task.FromResult(Results.Ok());
        }));
        one.MapPut("/join-rule", (string id, RuleRequest r) => Try(async () => Results.Ok(new { output = await JoinAsks.SetAsync(mgr.Get(id), r.AskFirst) })));
    }
}
