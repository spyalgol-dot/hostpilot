using System.Text.Json.Nodes;
using HostPilot.Core;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using static HostPilot.WebHost;

namespace HostPilot;

/// <summary>Scripts (HostPilot's amscript), chat and console autocomplete.</summary>
public static class ScriptsApi
{
    public static void Map(RouteGroupBuilder api, RouteGroupBuilder one, ServerManager mgr)
    {
        api.MapGet("/script-templates", () => ScriptTemplates.All);

        one.MapGet("/scripts", (string id) => Try(() => Task.FromResult(Results.Ok(mgr.Get(id).Scripts.List()))));
        one.MapGet("/scripts/{file}", (string id, string file) => Try(async () =>
        {
            var path = Path.Combine(mgr.Get(id).Scripts.Dir, ScriptHost.CheckName(file));
            if (!File.Exists(path)) throw new InvalidOperationException("That script doesn't exist.");
            return Results.Ok(new { text = await File.ReadAllTextAsync(path) });
        }));
        // Saving reloads the script at once and answers with how it loaded (errors included).
        one.MapPut("/scripts/{file}", (string id, string file, ScriptText body) => Try(() =>
        {
            var s = mgr.Get(id);
            ScriptHost.CheckName(file);
            if (body.Text.Length > 200_000) throw new InvalidOperationException("That script is too big (200 KB at most).");
            Directory.CreateDirectory(s.Scripts.Dir);
            Files.WriteAtomic(Path.Combine(s.Scripts.Dir, file), body.Text);
            s.Scripts.Reload(file);
            return Task.FromResult(Results.Ok(s.Scripts.Describe(file)));
        }));
        one.MapPost("/scripts/{file}/enabled", (string id, string file, EnabledRequest req) => Try(() =>
        {
            var s = mgr.Get(id);
            ScriptHost.CheckName(file);
            s.UpdateConfig(c =>
            {
                var others = c.DisabledScripts.Where(f => !string.Equals(f, file, StringComparison.OrdinalIgnoreCase));
                c.DisabledScripts = req.Enabled ? [.. others] : [.. others, file]; // a new list: a script may be reading the old one
            });
            s.Scripts.Reload(file);
            return Task.FromResult(Results.Ok(s.Scripts.Describe(file)));
        }));
        one.MapDelete("/scripts/{file}", (string id, string file) => Try(() =>
        {
            var s = mgr.Get(id);
            File.Delete(Path.Combine(s.Scripts.Dir, ScriptHost.CheckName(file)));
            s.Scripts.Reload(file);
            return Task.FromResult(Results.Ok());
        }));
        // Test a script without anyone online: fires the event as if it happened.
        one.MapPost("/scripts/simulate", (string id, Simulation sim) => Try(() =>
        {
            var s = mgr.Get(id);
            var name = string.IsNullOrWhiteSpace(sim.Player) ? "Steve" : sim.Player.Trim();
            if (!System.Text.RegularExpressions.Regex.IsMatch(name, "^[A-Za-z0-9_]{1,16}$")) throw new InvalidOperationException("Use a Minecraft name (letters, numbers, _).");
            var text = sim.Text ?? "";
            switch (sim.Event)
            {
                case "join" or "leave": s.Scripts.FirePlayer(sim.Event, name); break;
                case "chat": s.Scripts.FirePlayer("chat", name, text); break;
                case "death": s.Scripts.Fire("death", r => [r.Wrap(s.Scripts.Player(name)), JsValueNull(), r.Wrap(text.Length > 0 ? text : $"{name} fell from a high place"), JsValueNull()]); break;
                case "advancement": s.Scripts.FirePlayer("advancement", name, text.Length > 0 ? text : "Stone Age"); break;
                case "command": s.Scripts.Alias(name, text.StartsWith('!') ? text : "!" + text); break;
                case "start" or "ready" or "stop": s.Scripts.Fire(sim.Event, _ => []); break;
                default: throw new InvalidOperationException("Pick an event to simulate.");
            }
            s.AppendLog([$"[HostPilot] Simulated {sim.Event} for {name}{(text.Length > 0 ? $": {text}" : "")}"]);
            return Task.FromResult(Results.Ok());
        }));

        one.MapGet("/chat", (string id) => Try(() => Task.FromResult(Results.Ok(mgr.Get(id).Chat()))));
        one.MapGet("/player-commands", (string id) => Try(() => Task.FromResult(Results.Ok(mgr.Get(id).Commands()))));
        one.MapPost("/chat", (string id, ChatRequest req) => Try(async () =>
        {
            await mgr.Get(id).SendChatAsync(req.Text, string.IsNullOrWhiteSpace(req.To) ? null : req.To);
            return Results.Ok();
        }));

        // Console autocomplete straight from the server's own command tree (needs the Link mod).
        one.MapGet("/complete", (string id, string text) => Try(async () =>
        {
            var link = mgr.Get(id).Link;
            if (link == null || text.Length > 500) return Results.Ok(Array.Empty<object>());
            var r = await link.RequestAsync(new JsonObject { ["op"] = "complete", ["text"] = text.TrimStart('/') });
            return Results.Ok(r ?? new JsonArray());
        }));
    }

    static Jint.Native.JsValue JsValueNull() => Jint.Native.JsValue.Null;
}

public sealed record ScriptText(string Text);
public sealed record Simulation(string Event, string? Player, string? Text);
public sealed record ChatRequest(string Text, string? To);
