using System.Net;
using HostPilot.Core;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;

namespace HostPilot;

/// <summary>The panel's backend: REST for actions, one WebSocket for everything live.</summary>
public static class WebHost
{
    public static WebApplication Build(ServerManager mgr, int port, string webRoot)
    {
        var builder = WebApplication.CreateSlimBuilder(new WebApplicationOptions
        {
            WebRootPath = webRoot,
            ContentRootPath = AppContext.BaseDirectory,
        });
        builder.WebHost.UseKestrel(o => o.Listen(IPAddress.Loopback, port));
        builder.Logging.ClearProviders();

        var app = builder.Build();
        app.Use(Guard(port));
        app.UseWebSockets();
        app.UseDefaultFiles();
        app.UseStaticFiles(new StaticFileOptions
        {
            OnPrepareResponse = c => c.Context.Response.Headers.CacheControl = "no-cache",
        });

        app.Map("/ws", async ctx =>
        {
            if (!ctx.WebSockets.IsWebSocketRequest)
            {
                ctx.Response.StatusCode = 400;
                return;
            }
            using var ws = await ctx.WebSockets.AcceptWebSocketAsync();
            await mgr.Hub.ServeAsync(ws, Hello(mgr), ctx.RequestAborted);
        });
        PlayerApi.MapLink(app, mgr);
        PlayerApi.MapIcons(app);

        var api = app.MapGroup("/api");
        api.MapGet("/state", () => Hello(mgr));
        api.MapGet("/system", () =>
        {
            var (total, free, commit) = SystemInfo.Memory();
            return new { totalMb = total, freeMb = free, freeCommitMb = commit, cores = Environment.ProcessorCount, version = AppVersion };
        });
        api.MapGet("/versions", () => Try(async () => Results.Ok(await Versions.FabricReleasesAsync())));
        api.MapGet("/free-port", () => Net.FreePort(25565, mgr.All.Select(s => s.Props().GetInt("server-port", 25565)).ToHashSet()));

        api.MapPost("/servers", (CreateRequest req) => Results.Ok(mgr.RunJob($"Create {req.Name}", async log =>
        {
            var dir = await Creator.CreateFabricAsync(req, log);
            return mgr.Add(dir).Id;
        })));
        api.MapGet("/import/automcs", () => AutoMcsImport.Scan());
        api.MapPost("/import/automcs", (ImportRequest req) => Try(() =>
        {
            var found = AutoMcsImport.Scan().FirstOrDefault(s => s.Folder == req.Folder)
                        ?? throw new InvalidOperationException("That Auto-MCS server was not found.");
            return Task.FromResult(Results.Ok(mgr.RunJob($"Import {found.Name}", async log =>
            {
                var dir = await AutoMcsImport.ImportAsync(found, log);
                return mgr.Add(dir).Id;
            })));
        }));

        var one = api.MapGroup("/servers/{id}");
        one.MapPost("/start", (string id) => Try(async () => { await mgr.Get(id).StartAsync(); return Results.Ok(); }));
        one.MapPost("/stop", (string id) => Try(async () => { await mgr.Get(id).StopAsync(); return Results.Ok(); }));
        one.MapPost("/restart", (string id) => Try(async () => { await mgr.Get(id).RestartAsync(); return Results.Ok(); }));
        one.MapPost("/command", (string id, CommandRequest req) => Try(async () =>
        {
            var s = mgr.Get(id);
            s.AppendLog([$"> {req.Command}"]);
            var output = await s.SendAsync(req.Command.TrimStart('/'));
            if (output.Length > 0) s.AppendLog(output.Split('\n').ToList());
            return Results.Ok(new { output });
        }));
        one.MapGet("/log", (string id) => Try(() => Task.FromResult(Results.Ok(mgr.Get(id).Log()))));
        one.MapGet("/properties", (string id) => Try(() => Task.FromResult(Results.Ok(mgr.Get(id).Props().All()))));
        one.MapPut("/properties", (string id, Dictionary<string, string> changes) => Try(() =>
        {
            var s = mgr.Get(id);
            var props = s.Props();
            foreach (var (k, v) in changes)
            {
                if (k.StartsWith("rcon.") || k == "enable-rcon")
                    throw new InvalidOperationException("RCON settings are managed by HostPilot.");
                props.Set(k, v);
            }
            props.Save(Path.Combine(s.Dir, "server.properties"));
            s.Push();
            return Task.FromResult(Results.Ok());
        }));
        one.MapGet("/config", (string id) => Try(() => Task.FromResult(Results.Ok(mgr.Get(id).Config))));
        one.MapPut("/config", (string id, ConfigUpdate u) => Try(() =>
        {
            if (u.RamMb is < 512) throw new InvalidOperationException("RAM must be at least 512 MB.");
            mgr.Get(id).UpdateConfig(c =>
            {
                if (u.Name is { Length: > 0 }) c.Name = u.Name.Trim();
                if (u.RamMb is { } ram) c.RamMb = ram;
                if (u.AutoRestart is { } ar) c.AutoRestart = ar;
                if (u.ExtraJvmArgs != null) c.ExtraJvmArgs = u.ExtraJvmArgs;
                if (u.JavaPath != null) c.JavaPath = u.JavaPath.Length == 0 ? null : u.JavaPath;
            });
            return Task.FromResult(Results.Ok());
        }));
        one.MapDelete("", (string id) => Try(() => { mgr.Delete(id); return Task.FromResult(Results.Ok()); }));
        PlayerApi.MapPlayers(one, mgr);

        return app;
    }

    public static string AppVersion => typeof(WebHost).Assembly.GetName().Version?.ToString(3) ?? "0";

    static object Hello(ServerManager mgr) => new
    {
        t = "hello",
        servers = mgr.All.Select(s => s.Summary()),
        jobs = mgr.Jobs,
    };

    /// <summary>Errors the user can act on become a 400 with a readable message.</summary>
    internal static async Task<IResult> Try(Func<Task<IResult>> f)
    {
        try { return await f(); }
        catch (Exception e) when (e is InvalidOperationException or KeyNotFoundException or IOException)
        {
            return Results.BadRequest(new { error = e.Message });
        }
        catch (HttpRequestException e)
        {
            return Results.BadRequest(new { error = $"Couldn't reach the internet: {e.Message}" });
        }
    }

    /// <summary>
    /// Blocks DNS rebinding (unknown Host header), cross-site form posts (custom header required on
    /// writes, which browsers can't add cross-origin without a preflight we never allow) and
    /// cross-site WebSockets (Origin must match).
    /// </summary>
    static Func<HttpContext, RequestDelegate, Task> Guard(int port) => async (ctx, next) =>
    {
        var host = ctx.Request.Host.Value ?? "";
        string[] allowed = [$"127.0.0.1:{port}", $"localhost:{port}"];
        if (!allowed.Contains(host, StringComparer.OrdinalIgnoreCase))
        {
            ctx.Response.StatusCode = 403;
            return;
        }
        var origin = ctx.Request.Headers.Origin.ToString();
        if (origin.Length > 0 && !string.Equals(origin, $"http://{host}", StringComparison.OrdinalIgnoreCase))
        {
            ctx.Response.StatusCode = 403;
            return;
        }
        var write = !HttpMethods.IsGet(ctx.Request.Method) && !HttpMethods.IsHead(ctx.Request.Method);
        if (write && ctx.Request.Headers["X-HostPilot"] != "1")
        {
            ctx.Response.StatusCode = 403;
            return;
        }
        await next(ctx);
    };
}

public sealed record ImportRequest(string Folder);
public sealed record CommandRequest(string Command);
public sealed record ConfigUpdate(string? Name, int? RamMb, bool? AutoRestart, string? ExtraJvmArgs, string? JavaPath);
