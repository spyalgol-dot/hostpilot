using HostPilot.Core;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using static HostPilot.WebHost;

namespace HostPilot;

/// <summary>The Setup page (free AI, the Bot, Java, SteamCMD, Tailscale), the assistant, and custom servers.</summary>
public static class SetupApi
{
    public sealed record ThisPcRequest(bool? ComeBack, string? KeepAwake, bool? Notify, string? AlertHook = null);

    static object ChaosNow() => new
    {
        Done = Chaos.Done.Select(d => new { d.Id, d.At, d.On, d.Text, CanUndo = d.Undo != null && !d.Undone, d.Undone }),
        Chaos.Harmless, Chaos.Always,
    };

    static object ThisPcNow() => new { AppSettings.Now.ComeBack, AppSettings.Now.KeepAwake, AppSettings.Now.Notify, alerts = AppSettings.Now.AlertHook is { Length: > 0 }, blocked = AppSettings.Now.ComeBack && ThisPc.BlockedByWindows(), windows = OperatingSystem.IsWindows() };

    public static void Map(RouteGroupBuilder api, RouteGroupBuilder one, ServerManager mgr)
    {
        api.MapGet("/setup", () => Try(async () => Results.Ok(await Setup.OverviewAsync())));
        api.MapGet("/this-pc", () => Try(() => Task.FromResult(Results.Ok(ThisPcNow()))));
        api.MapPut("/this-pc", (ThisPcRequest r) => Try(() =>
        {
            if (r.KeepAwake is not (null or "players" or "on" or "off")) throw new InvalidOperationException("Pick when the PC stays awake.");
            if (r.ComeBack is { } back)
            {
                ThisPc.OpenWithWindows(back);
                AppSettings.Change(s => s.ComeBack = back);
            }
            if (r.KeepAwake is { } awake) AppSettings.Change(s => s.KeepAwake = awake);
            if (r.Notify is { } notify) AppSettings.Change(s => s.Notify = notify);
            if (r.AlertHook?.Trim() is { } hook)
            {
                if (hook.Length > 0 && !Upkeep.ValidWebhook(hook)) throw new InvalidOperationException("That isn't a Discord webhook URL (Server Settings → Integrations → Webhooks → Copy URL).");
                AppSettings.Change(s => s.AlertHook = hook.Length == 0 ? null : hook);
                if (hook.Length > 0) _ = Notices.Send(hook, "✅ Warnings from HostPilot arrive here now.");
            }
            return Task.FromResult(Results.Ok(ThisPcNow()));
        }));
        api.MapPost("/setup/ai/install", () => Results.Ok(mgr.RunJob("Set up the free AI", async log =>
        {
            await LocalAi.InstallAsync(log);
            if (!LocalAi.Has(await LocalAi.StatusAsync(), Assistant.Model)) await LocalAi.PullAsync(Assistant.Model, log);
            return null;
        })));
        api.MapPost("/setup/ai/start", () => Try(async () => { await LocalAi.StartAsync(); return Results.Ok(); }));
        api.MapPost("/setup/ai/pull", (ModelRequest req) => Try(() =>
        {
            if (!LocalAi.ValidModel(req.Model?.Trim())) throw new InvalidOperationException("That isn't a model name Ollama knows (like qwen2.5:1.5b).");
            return Task.FromResult(Results.Ok(mgr.RunJob($"Download {req.Model.Trim()}", async log =>
            {
                await LocalAi.PullAsync(req.Model.Trim(), log);
                return null;
            })));
        }));
        api.MapPut("/assistant/settings", (ModelRequest req) => Try(() =>
        {
            Assistant.Model = req.Model;
            return Task.FromResult(Results.Ok());
        }));
        api.MapPost("/assistant", (AskRequest req, CancellationToken ct) => Try(async () =>
        {
            var s = string.IsNullOrEmpty(req.Server) ? null : mgr.Get(req.Server);
            return Results.Ok(await Chaos.AskAsync(mgr, req.Messages ?? [], s, req.About == "crash", req.Theme, ct)); // reply, and maybe an offer or a plan
        }));
        // The host said yes to an offer: it's checked again and done.
        api.MapPost("/assistant/do", (DoRequest req, CancellationToken ct) => Try(async () =>
            Results.Ok(await Chaos.DoAsync(mgr, string.IsNullOrEmpty(req.Server) ? null : mgr.Get(req.Server), new(req.Do, req.Name, req.Value), ct))));
        api.MapPost("/assistant/plan", (PlanRequest req, CancellationToken ct) => Try(async () =>
            Results.Ok(await Chaos.RunPlanAsync(mgr, mgr.Get(req.Server), req.Steps ?? [], ct))));
        // What it did, what can be put back, and what may go without asking.
        api.MapGet("/assistant/done", () => Try(() => Task.FromResult(Results.Ok(ChaosNow()))));
        api.MapDelete("/assistant/done", () => Try(() => { Chaos.Forget(); return Task.FromResult(Results.Ok(ChaosNow())); }));
        api.MapPost("/assistant/undo", (UndoRequest req, CancellationToken ct) => Try(async () => Results.Ok(await Chaos.UndoAsync(mgr, req.Id, ct))));
        api.MapPut("/assistant/always", (AlwaysRequest req) => Try(() => { Chaos.Allow(req.Do, req.On); return Task.FromResult(Results.Ok(ChaosNow())); }));
        api.MapPost("/setup/bot-folder", (PathRequest req) => Try(() =>
        {
            var dir = Setup.UseBotFolder(req.Path);
            foreach (var s in mgr.All) s.Push();
            return Task.FromResult(Results.Ok(new { folder = dir }));
        }));

        api.MapPost("/custom/servers", (CustomCreateRequest req) => Try(() =>
        {
            Games.CheckHere(Games.Custom);
            return Task.FromResult(Results.Ok(mgr.RunJob($"Create {req.Name}", async log =>
            {
                var dir = await Creator.CreateCustomAsync(req, log);
                return mgr.Add(dir).Id;
            })));
        }));
        one.MapGet("/programs", (string id) => Try(() => Task.FromResult(Results.Ok(CustomServers.Programs(mgr.Get(id).Dir)))));
        one.MapPut("/custom", (string id, CustomServer req) => Try(async () =>
        {
            var s = mgr.Get(id);
            if (s.Config.Custom == null) throw new InvalidOperationException("This isn't a custom server.");
            if (s.IsRunning) throw new InvalidOperationException("Stop the server before changing how it starts.");
            var tidy = CustomServers.Validate(req, s.Dir, needExe: false);
            tidy.SteamAppId = s.Config.Custom.SteamAppId; // where it came from doesn't change
            var oldPorts = s.Ports.Select(p => (p.port, p.proto)).ToList();
            s.UpdateConfig(c => c.Custom = tidy);
            // The router forwards the old ports: close them, and the host opens the new ones from How friends join.
            if (s.Config.RouterPortsOpen && s.Ports.Select(p => (p.port, p.proto)).Except(oldPorts).Any())
            {
                try { await Connections.CloseRouterAsync(s, oldPorts); }
                catch (InvalidOperationException) { }
                s.UpdateConfig(c => c.RouterPortsOpen = false);
            }
            s.Push();
            return Results.Ok(tidy);
        }));
    }
}

public sealed record ModelRequest(string Model);
public sealed record DoRequest(string? Server, string Do, string? Name, string? Value);
public sealed record AskRequest(List<Assistant.Message>? Messages, string? Server, string? About, string? Theme = null);
public sealed record PlanRequest(string Server, List<AssistantActions.Act>? Steps);
public sealed record UndoRequest(string? Id);
public sealed record AlwaysRequest(string? Do, bool On);
