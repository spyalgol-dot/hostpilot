using HostPilot.Core;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using static HostPilot.WebHost;

namespace HostPilot;

/// <summary>The Community page: who broke it, land claims, ranks and leaderboards.</summary>
public static class CommunityApi
{
    sealed record UndoRequest(string Who, int Hours, bool Restore, bool Backup);
    sealed record RanksRequest(List<Rank>? Ranks);
    sealed record BoardRequest(string? Board, bool Weekly);
    sealed record LobbyRequest(List<string>? Servers);

    public static void Map(RouteGroupBuilder one, ServerManager mgr)
    {
        one.MapGet("/community", (string id) => Try(() =>
        {
            var s = mgr.Get(id);
            return Task.FromResult(Results.Ok(new
            {
                addons = Community.StatusOf(s), newEnough = Community.NewEnough(s),
                s.Config.Ranks, Ranks.Colors, powers = Ranks.Powers.Select(p => new { p.Id, p.Name }), s.Config.Board, s.Config.BoardWeekly,
                players = s.IsMinecraft ? PlayerDirectory.List(s).Select(p => p.Name).Where(n => n != "?").ToList() : [],
            }));
        }));
        one.MapPost("/community/addons/{addon}", (string id, string addon) => Try(() =>
        {
            var s = mgr.Get(id);
            var a = Community.Get(addon);
            if (s.IsRunning) throw new InvalidOperationException("Stop the server first.");
            return Task.FromResult(Results.Ok(mgr.RunJob($"{a.Name} on {s.Config.Name}", async log =>
            {
                using (s.Exclusive("adding something")) await Community.AddAsync(s, a.Id, log);
                return s.Id;
            })));
        }));
        one.MapDelete("/community/addons/{addon}", (string id, string addon) => Try(() =>
        {
            var s = mgr.Get(id);
            var a = Community.Get(addon);
            if (s.IsRunning) throw new InvalidOperationException("Stop the server first.");
            return Task.FromResult(Results.Ok(mgr.RunJob($"Take {a.Name.ToLowerInvariant()} off {s.Config.Name}", log =>
            {
                using (s.Exclusive("taking something off")) Community.Remove(s, a.Id, log);
                return Task.FromResult<string?>(s.Id);
            })));
        }));

        one.MapGet("/changes", (string id, int? hours, string? who) => Try(() =>
        {
            var s = mgr.Get(id);
            var page = BlockHistory.Read(s, hours ?? 24, string.IsNullOrWhiteSpace(who) ? null : who);
            return Task.FromResult(Results.Ok(new { kept = BlockHistory.Find(s) != null, page.People, page.Changes, page.More, BlockHistory.Hours }));
        }));
        one.MapPost("/changes/undo", (string id, UndoRequest r) => Try(() =>
        {
            var s = mgr.Get(id);
            if (string.IsNullOrWhiteSpace(r.Who)) throw new InvalidOperationException("Pick whose changes.");
            if (s.State != ServerState.Running) throw new InvalidOperationException("Start the server first. The add-on does this while the server runs.");
            return Task.FromResult(Results.Ok(mgr.RunJob(r.Restore ? $"Bring back what {r.Who} did" : $"Undo what {r.Who} did",
                async log => await BlockHistory.UndoAsync(s, r.Who, r.Hours, r.Restore, r.Backup, log))));
        }));

        one.MapGet("/leaderboards", (string id) => Try(() => Task.FromResult(Results.Ok(Leaderboards.Read(mgr.Get(id))))));
        // Which board stands at the side of everyone's screen. Null: none.
        one.MapPut("/leaderboards/show", (string id, BoardRequest r) => Try(async () =>
        {
            var s = mgr.Get(id);
            var board = r.Board == null ? null : Leaderboards.Get(r.Board).Id;
            s.UpdateConfig(c => (c.Board, c.BoardWeekly) = (board, r.Weekly));
            if (s.State == ServerState.Running) await Leaderboards.ShowAsync(s);
            return Results.Ok();
        }));

        // A lobby: which servers are behind it, in order, and turning everything on or off together.
        static ServerInstance TheLobby(ServerInstance s) => s.Game.Id == Games.Lobby ? s : throw new InvalidOperationException("This server isn't a lobby.");
        one.MapGet("/lobby", (string id) => Try(() => Task.FromResult(Results.Ok(Lobby.StatusOf(TheLobby(mgr.Get(id)), mgr.All)))));
        one.MapPut("/lobby", (string id, LobbyRequest r) => Try(() =>
        {
            var s = TheLobby(mgr.Get(id));
            return Task.FromResult(Results.Ok(mgr.RunJob($"Servers in {s.Config.Name}", async log =>
            {
                await Lobby.SetAsync(s, r.Servers ?? [], log);
                return s.Id;
            })));
        }));
        one.MapPost("/lobby/{all}", (string id, string all) => Try(() =>
        {
            var s = TheLobby(mgr.Get(id));
            if (all is not ("start" or "stop")) throw new InvalidOperationException("Start or stop.");
            return Task.FromResult(Results.Ok(mgr.RunJob(all == "start" ? $"Start {s.Config.Name} and its servers" : $"Stop {s.Config.Name} and its servers", async log =>
            {
                await (all == "start" ? Lobby.StartAllAsync(s, log) : Lobby.StopAllAsync(s, log));
                return s.Id;
            })));
        }));

        one.MapPut("/ranks", (string id, RanksRequest r) => Try(async () =>
        {
            var s = mgr.Get(id);
            if (!Community.NewEnough(s)) throw new InvalidOperationException("Ranks need Minecraft 1.13 or newer.");
            var ranks = Ranks.Check(r.Ranks);
            s.UpdateConfig(c => c.Ranks = ranks);
            await Ranks.ApplyAsync(s);
            return Results.Ok(ranks);
        }));
    }
}
