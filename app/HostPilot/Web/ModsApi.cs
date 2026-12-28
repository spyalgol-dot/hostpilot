using System.Diagnostics;
using System.Text.Json.Nodes;
using HostPilot.Core;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Routing;
using static HostPilot.WebHost;

namespace HostPilot;

/// <summary>Mods page, Modrinth search, modpack installs and the friends' pack.</summary>
public static class ModsApi
{
    public static void Map(WebApplication app, RouteGroupBuilder one, ServerManager mgr)
    {
        one.MapGet("/mods", (string id) => Try(async () =>
        {
            var s = mgr.Get(id);
            var mods = Mods.List(s);
            JsonObject info;
            try { info = await Mods.LookupAsync(s, mods); }
            catch (HttpRequestException) { info = []; } // offline: still list what's installed
            return Results.Ok(new { mods, info, s.IsRunning, last = ServerTypes.AddonDir(s.Config) != null ? ModUpdates.Last(s) : null });
        }));
        one.MapPost("/mods/install", (string id, ProjectRequest req) => Try(() =>
        {
            var s = mgr.Get(id);
            return Task.FromResult(Results.Ok(mgr.RunJob($"Install {req.Project}", async log =>
            {
                await Mods.InstallAsync(s, req.Project, log);
                return s.Id;
            })));
        }));
        one.MapPost("/mods/update-all", (string id) => Try(() => Checked(mgr, id, "Update everything on", (s, log, ct) => ModUpdates.UpdateAllAsync(s, log, ct, mgr))));
        one.MapPost("/mods/undo-update", (string id) => Try(() => Checked(mgr, id, "Undo the update of", ModUpdates.UndoAsync)));
        one.MapGet("/version", (string id, CancellationToken ct) => Try(async () => Results.Ok(await VersionChange.LookAsync(mgr.Get(id), ct))));
        one.MapGet("/version/{mc}", (string id, string mc, CancellationToken ct) => Try(async () => Results.Ok(await VersionChange.AddonsAsync(mgr.Get(id), mc, ct))));
        one.MapPost("/version", (string id, VersionRequest r) => Try(() => Checked(mgr, id, $"Minecraft {r.Version} on", (s, log, ct) => VersionChange.RunAsync(s, r.Version ?? "", r.Off, log, ct))));
        one.MapPost("/copy", (string id, CopyRequest r) => Try(() =>
        {
            var s = mgr.Get(id);
            if (s.IsRunning) throw new InvalidOperationException("Stop the server first: a world that's in use doesn't copy in one piece.");
            return Task.FromResult(Results.Ok(mgr.RunJob($"Copy {s.Config.Name}", async log => await ServerCopy.RunAsync(mgr, s, r.Name, log))));
        }));
        // This server's setup, to share: first what would be in it, then the file and the code with the scripts the host ticked.
        one.MapGet("/setup", (string id, CancellationToken ct) => Try(async () =>
        {
            var m = await SetupFile.OfAsync(mgr.Get(id), null, ct);
            return Results.Ok(new { typeName = ServerTypes.Get(m.Setup.Type).Name, m.Setup.Minecraft, m.Setup.Settings, m.Addons, m.Left, m.Scripts });
        }));
        one.MapPost("/setup", (string id, SetupScripts r, CancellationToken ct) => Try(async () =>
        {
            var m = await SetupFile.OfAsync(mgr.Get(id), r.Scripts ?? [], ct);
            return Results.Ok(new { m.Setup.Name, text = SetupFile.ToText(m.Setup), code = SetupFile.ToCode(m.Setup) });
        }));
        // One suggestion from the crash box: switch the mod off, or get what it asks for, and start again.
        one.MapPost("/crash/fix", (string id, CrashFixRequest r) => Try(() =>
        {
            var s = mgr.Get(id);
            var fix = CrashReport.Read(s)?.Fixes.FirstOrDefault(f => f.File == r.File && f.Install == r.Install)
                      ?? throw new InvalidOperationException("The crash report changed meanwhile. Open the server again.");
            if (s.IsRunning) throw new InvalidOperationException("The server is running again.");
            return Repair(mgr, s, async log =>
            {
                if (fix.Install is not { } project) Mods.SetEnabled(s, fix.File, false);
                else await Mods.InstallAsync(s, project, log);
            });
        }));
        // "Which mod is it?": by halves, on a copy that's thrown away.
        one.MapGet("/mod-hunt", (string id) => Try(() => Task.FromResult(Results.Ok(new { on = ModHunt.Running(mgr.Get(id)), last = ModHunt.Last(mgr.Get(id)) }))));
        one.MapPost("/mod-hunt", (string id) => Try(() =>
        {
            var s = Minecraft(mgr, id);
            return Task.FromResult(Results.Ok(mgr.RunJob($"Find what crashes {s.Config.Name}", async log => { await ModHunt.RunAsync(mgr, s, log); return s.Id; })));
        }));
        one.MapPost("/mod-hunt/stop", (string id) => Try(() => { ModHunt.Stop(mgr.Get(id)); return Task.FromResult(Results.Ok()); }));
        one.MapPost("/mod-hunt/off", (string id, FilesRequest r) => Try(() =>
        {
            var s = mgr.Get(id);
            if (s.IsRunning) throw new InvalidOperationException("The server is running again.");
            return Repair(mgr, s, _ => { ModHunt.SwitchOff(s, r.Files); return Task.CompletedTask; });
        }));
        one.MapPost("/mods/{file}/update", (string id, string file) => Try(async () =>
        {
            var s = Stopped(mgr, id);
            await Mods.UpdateAsync(s, file);
            return Results.Ok();
        }));
        one.MapPost("/mods/{file}/enabled", (string id, string file, EnabledRequest req) => Try(() =>
        {
            Mods.SetEnabled(Stopped(mgr, id), file, req.Enabled);
            return Task.FromResult(Results.Ok());
        }));
        one.MapDelete("/mods/{file}", (string id, string file) => Try(() =>
        {
            Mods.Retire(Stopped(mgr, id), file);
            return Task.FromResult(Results.Ok());
        }));
        // Settings files of mods and plugins as forms.
        one.MapGet("/mod-settings", (string id) => Try(() => Task.FromResult(Results.Ok(new { files = ModSettings.List(mgr.Get(id)), mgr.Get(id).IsRunning }))));
        one.MapGet("/mod-settings/file", (string id, string path) => Try(() => Task.FromResult(Results.Ok(ModSettings.Open(mgr.Get(id), path)))));
        one.MapPost("/mod-settings/file", (string id, ModSettingsRequest r) => Try(() =>
        {
            var s = Stopped(mgr, id);
            using (s.Exclusive("saving settings")) ModSettings.Save(s, r.Path, r.Stamp, r.Changes);
            return Task.FromResult(Results.Ok(ModSettings.Open(s, r.Path)));
        }));
        one.MapPost("/mod-settings/undo", (string id, RevealRequest r) => Try(() =>
        {
            var s = Stopped(mgr, id);
            using (s.Exclusive("saving settings")) ModSettings.Undo(s, r.Path);
            return Task.FromResult(Results.Ok(ModSettings.Open(s, r.Path)));
        }));
        // Friends' mods that keep themselves current.
        one.MapGet("/mod-sync", (string id) => Try(async () => Results.Ok(await ModSync.StatusAsync(mgr.Get(id)))));
        one.MapPost("/mod-sync", (string id) => Try(() =>
        {
            var s = Stopped(mgr, id);
            return Task.FromResult(Results.Ok(mgr.RunJob($"Keep friends' mods current on {s.Config.Name}", async log =>
            {
                using (s.Exclusive("adding something")) await ModSync.AddAsync(s, log);
                return s.Id;
            })));
        }));
        one.MapDelete("/mod-sync", (string id) => Try(() =>
        {
            ModSync.Remove(Stopped(mgr, id));
            return Task.FromResult(Results.Ok());
        }));
        one.MapPost("/friend-pack", (string id) => Try(() =>
        {
            var s = mgr.Get(id);
            return Task.FromResult(Results.Ok(mgr.RunJob($"Friends' pack for {s.Config.Name}", log => Mods.FriendPackAsync(s, log)!)));
        }));

        // Data packs live in the world and Minecraft reads them as it starts; the resource pack is a setting.
        one.MapGet("/packs", (string id) => Try(() =>
        {
            var s = Minecraft(mgr, id);
            return Task.FromResult(Results.Ok(new { packs = Packs.List(s), look = Packs.Resource(s), s.IsRunning }));
        }));
        one.MapPost("/packs/install", (string id, ProjectRequest req) => Try(() =>
        {
            var s = Minecraft(mgr, id);
            return Task.FromResult(Results.Ok(mgr.RunJob($"Add {req.Project}", async log =>
            {
                await Packs.InstallAsync(s, req.Project, log);
                return s.Id;
            })));
        }));
        one.MapPost("/packs/upload", (HttpContext ctx, string id, string name) => Try(async () =>
        {
            var s = Minecraft(mgr, id);
            if (Path.GetFileName(name) != name || !name.EndsWith(".zip", StringComparison.OrdinalIgnoreCase)) throw new InvalidOperationException("Pick the data pack's .zip file.");
            ctx.Features.Get<IHttpMaxRequestBodySizeFeature>()!.MaxRequestBodySize = 256L << 20;
            var dir = Path.Combine(Paths.Cache, "packs", Guid.NewGuid().ToString("n"));
            Directory.CreateDirectory(dir);
            try
            {
                var file = Path.Combine(dir, name);
                await using (var f = File.Create(file)) await ctx.Request.Body.CopyToAsync(f);
                Packs.Add(s, file, new Progress<string>());
                return Results.Ok();
            }
            finally { Files.TryDeleteFolder(dir); }
        }));
        one.MapPost("/packs/{file}/enabled", (string id, string file, EnabledRequest req) => Try(() =>
        {
            Packs.SetEnabled(StoppedForPacks(mgr, id), file, req.Enabled);
            return Task.FromResult(Results.Ok());
        }));
        one.MapDelete("/packs/{file}", (string id, string file) => Try(() =>
        {
            Packs.Remove(StoppedForPacks(mgr, id), file);
            return Task.FromResult(Results.Ok());
        }));
        one.MapPost("/resource-pack", (string id, ResourcePackRequest r) => Try(() =>
        {
            var s = Minecraft(mgr, id);
            return Task.FromResult(Results.Ok(mgr.RunJob($"Resource pack for {s.Config.Name}", async log =>
            {
                log.Report(await Packs.SetResourceAsync(s, r.Project, r.Url, r.Required, r.Prompt, log));
                return s.Id;
            })));
        }));
        one.MapDelete("/resource-pack", (string id) => Try(() =>
        {
            Packs.ClearResource(Minecraft(mgr, id));
            return Task.FromResult(Results.Ok());
        }));

        app.MapGet("/api/modrinth/search", (string? q, string? mc, string type, string? loader) => Try(async () =>
        {
            if (type is not ("mod" or "modpack" or "datapack" or "resourcepack")) throw new InvalidOperationException("Bad type.");
            return Results.Ok(await Mods.SearchAsync(q ?? "", mc ?? "", type, loader ?? "fabric"));
        }));
        app.MapGet("/api/hangar/search", (string? q, string? mc, CancellationToken ct) => Try(async () => Results.Ok(await Hangar.SearchAsync(q ?? "", mc ?? "", ct))));
        app.MapPost("/api/modpacks/install", (PackRequest req) => Try(() =>
        {
            if (!req.AcceptEula) throw new InvalidOperationException("Tick the box to accept the Minecraft EULA first.");
            return Task.FromResult(Results.Ok(mgr.RunJob($"Install modpack {req.Name}", async log =>
            {
                log.Report("Downloading the modpack…");
                var pack = await Mods.DownloadPackAsync(req.Project, req.McVersion);
                var dir = await Mods.InstallPackAsync(pack, req.Name, req.RamMb, req.Port, req.AllowCracked, log);
                return mgr.Add(dir).Id;
            })));
        }));
        // The .mrpack arrives as the raw request body (no form parsing needed); settings in the query.
        app.MapPost("/api/modpacks/upload", (HttpContext ctx, string name, int ramMb, int port, bool allowCracked, bool acceptEula) => Try(async () =>
        {
            if (!acceptEula) throw new InvalidOperationException("Tick the box to accept the Minecraft EULA first.");
            ctx.Features.Get<IHttpMaxRequestBodySizeFeature>()!.MaxRequestBodySize = 512L << 20;
            var file = Path.Combine(Paths.Cache, "packs", $"upload-{Guid.NewGuid():n}.mrpack");
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            try { await using var f = File.Create(file); await ctx.Request.Body.CopyToAsync(f); }
            catch { File.Delete(file); throw; }
            return Results.Ok(mgr.RunJob($"Install modpack {name}", async log =>
            {
                try { return mgr.Add(await Mods.InstallPackAsync(file, name, ramMb, port, allowCracked, log)).Id; }
                finally { File.Delete(file); }
            }));
        }));
        // The same for a panel that's open on another computer: what a job made, as a download.
        app.MapGet("/api/take", (HttpContext ctx, string path) => Try(() =>
        {
            var it = TakeAway.Find(path);
            if (it.Temporary) ctx.Response.OnCompleted(() => { File.Delete(it.File); return Task.CompletedTask; });
            return Task.FromResult(Results.File(it.File, "application/octet-stream", it.Name));
        }));
        // Desktop convenience: show a HostPilot folder (friends' pack, backups) in Explorer.
        app.MapPost("/api/reveal", (RevealRequest req) => Try(() =>
        {
            var full = Path.GetFullPath(req.Path);
            if (!Backups.Inside(full, Paths.Root) || !Directory.Exists(full))
                throw new InvalidOperationException("Can only open HostPilot's own folders.");
            if (!OperatingSystem.IsWindows()) throw new InvalidOperationException("Only HostPilot on a Windows PC can open its folders.");
            Process.Start(new ProcessStartInfo("explorer.exe", $"\"{full}\"") { UseShellExecute = true });
            return Task.FromResult(Results.Ok());
        }));
    }

    /// <summary>After a crash: a backup, the change, and a start to see if it helped.</summary>
    static Task<IResult> Repair(ServerManager mgr, ServerInstance s, Func<IProgress<string>, Task> change) =>
        Task.FromResult(Results.Ok(mgr.RunJob($"Fix {s.Config.Name}", async log =>
        {
            await s.StopAsync(); // calls off a restart that's about to happen
            log.Report("Making a backup first…");
            using (s.Exclusive("fixing the crash"))
            {
                await Backups.CreateAsync(s, "before-fix");
                await change(log);
            }
            log.Report("Starting the server…");
            if (await SafeChange.TryStart(s, default) == SafeChange.Outcome.Crashed)
                throw new InvalidOperationException("It still crashes, but perhaps for another reason now: see the message on the server's page.");
            log.Report("The server is on.");
            return s.Id;
        })));

    static Task<IResult> Checked(ServerManager mgr, string id, string title, Func<ServerInstance, IProgress<string>, CancellationToken, Task<string>> work)
    {
        var s = mgr.Get(id);
        return Task.FromResult(Results.Ok(mgr.RunJob($"{title} {s.Config.Name}", async log =>
        {
            log.Report(await work(s, log, default));
            return s.Id;
        })));
    }

    static ServerInstance Minecraft(ServerManager mgr, string id) =>
        mgr.Get(id) is { IsMinecraft: true } s ? s : throw new InvalidOperationException("Only Minecraft servers have these.");

    static ServerInstance StoppedForPacks(ServerManager mgr, string id)
    {
        var s = Minecraft(mgr, id);
        if (s.IsRunning) throw new InvalidOperationException("Stop the server first: Minecraft reads its data packs as it starts.");
        return s;
    }

    static ServerInstance Stopped(ServerManager mgr, string id)
    {
        var s = mgr.Get(id);
        if (s.IsRunning) throw new InvalidOperationException("Stop the server first: Windows keeps a running server's mod files locked.");
        return s;
    }
}

public sealed record ProjectRequest(string Project);
public sealed record ResourcePackRequest(string? Project, string? Url, bool Required, string? Prompt);
public sealed record ModSettingsRequest(string Path, string Stamp, Dictionary<int, string> Changes);
public sealed record EnabledRequest(bool Enabled);
public sealed record FilesRequest(List<string> Files);
public sealed record CrashFixRequest(string File, string? Install);
public sealed record VersionRequest(string? Version, List<string>? Off);
public sealed record CopyRequest(string? Name);
public sealed record SetupText(string? Text);
public sealed record SetupScripts(List<string>? Scripts);
public sealed record RevealRequest(string Path);
public sealed record PackRequest(string Project, string McVersion, string Name, int RamMb, int Port, bool AllowCracked, bool AcceptEula);
