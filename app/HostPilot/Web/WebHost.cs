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
    /// <summary>Set by the desktop app: how to quit after handing over to the update installer.</summary>
    public static Action? Quit { get; set; }

    /// <summary>Set by the desktop app: bring the window up (asked by a second launch, see App.ShowRunningCopyAsync).</summary>
    public static Action? Show { get; set; }

    internal static void AddSmallFiles(WebApplicationBuilder builder) => builder.Services.AddResponseCompression(o =>
        o.MimeTypes = ["text/html", "text/css", "text/javascript", "application/javascript", "application/json", "image/svg+xml"]);

    /// <summary>
    /// Sends the panel's own files packed small, to browsers that ask for it. Nothing that's about a server or a person goes
    /// this way: how small an answer packs can give away what's in it.
    /// </summary>
    internal static void UseSmallFiles(WebApplication app) => app.UseWhen(
        c => HttpMethods.IsGet(c.Request.Method) && c.Request.Path.Value is { } path
            && (path == "/" || !path.StartsWith("/api/", StringComparison.OrdinalIgnoreCase) && Path.GetExtension(path) is ".js" or ".css" or ".html" or ".json" or ".svg"),
        a => a.UseResponseCompression());

    /// <summary>
    /// The whole panel. On its own it's for this PC only. With <paramref name="owners"/> it asks who's there first, which is
    /// what lets it listen <paramref name="on"/> addresses that other computers can reach (OwnerPanel).
    /// </summary>
    public static WebApplication Build(ServerManager mgr, int port, string webRoot, Owners? owners = null, List<IPAddress>? on = null)
    {
        if (on != null && owners == null) throw new ArgumentException("The panel never listens for other computers without a sign-in.");
        var builder = WebApplication.CreateSlimBuilder(new WebApplicationOptions
        {
            WebRootPath = webRoot,
            ContentRootPath = AppContext.BaseDirectory,
        });
        builder.WebHost.UseKestrel(o =>
        {
            foreach (var ip in on ?? [IPAddress.Loopback]) o.Listen(ip, port);
            if (on != null) o.Limits.MaxConcurrentConnections = 200;
        });
        builder.Logging.ClearProviders();
        AddSmallFiles(builder);

        var app = builder.Build();
        app.Use(Guard(port, on));
        if (owners != null)
        {
            app.Use(OwnerPanel.Gate(owners, fromAway: on != null));
            OwnerPanel.MapSignIn(app, owners);
        }
        app.UseWebSockets();
        UseSmallFiles(app);
        app.UseDefaultFiles();
        app.UseStaticFiles(new StaticFileOptions
        {
            OnPrepareResponse = c => c.Context.Response.Headers.CacheControl = "no-cache",
        });

        // The Bot's game asks its AI through here, so the model only loads when this PC has room (BotPlayer.AskAiAsync).
        app.MapPost("/bot-ai/api/chat", async (HttpContext ctx) =>
        {
            var body = await new StreamReader(ctx.Request.Body).ReadToEndAsync();
            var (status, text) = await BotPlayer.AskAiAsync(body);
            return Results.Content(text, "application/json", System.Text.Encoding.UTF8, status);
        });

        app.Map("/ws", async ctx =>
        {
            if (!ctx.WebSockets.IsWebSocketRequest)
            {
                ctx.Response.StatusCode = 400;
                return;
            }
            using var ws = await ctx.WebSockets.AcceptWebSocketAsync();
            using var end = CancellationTokenSource.CreateLinkedTokenSource(ctx.RequestAborted);
            var watch = owners == null ? Task.CompletedTask : OwnerPanel.WatchAsync(owners, ctx, end);
            await mgr.Hub.ServeAsync(ws, Hello(mgr), end.Token);
            await end.CancelAsync();
            await watch;
        });
        // SkinRestorer on the servers asks here for TLauncher skins by player name (see Skins.cs).
        app.MapGet("/skins/tlauncher/{name}", async (string name, CancellationToken ct) =>
        {
            try { return await Skins.TLauncherAsync(name, ct) is { } png ? Results.File(png, "image/png") : Results.NotFound(); }
            catch (Exception e) when (e is HttpRequestException or TaskCanceledException or System.Text.Json.JsonException) { return Results.NotFound(); }
        });
        PlayerApi.MapLink(app, mgr);

        var api = app.MapGroup("/api");
        api.MapGet("/state", () => Hello(mgr));
        api.MapGet("/system", () =>
        {
            var (total, free, commit) = SystemInfo.Memory();
            return new { totalMb = total, freeMb = free, freeCommitMb = commit, cores = Environment.ProcessorCount, version = AppVersion, windows = OperatingSystem.IsWindows(), botInstalled = BotPlayer.Installed };
        });
        api.MapPost("/show", () => { Show?.Invoke(); return Show == null ? Results.NotFound() : Results.Ok(); });
        api.MapGet("/update", async (bool? force) => new { current = Updater.Current.ToString(3), available = await Updater.CheckAsync(force == true) });
        api.MapPost("/update/install", () => Try(async () =>
        {
            var r = await Updater.CheckAsync() ?? throw new InvalidOperationException("HostPilot is up to date.");
            return Results.Ok(mgr.RunJob($"Update to {r.Version}", async log =>
            {
                await Updater.InstallAsync(r, log);
                await Task.Delay(1500); // let the panel show the message
                Quit?.Invoke();
                return null;
            }));
        }));
        // Only writes the text. The user reads it, and copies it or opens GitHub's form themselves.
        api.MapPost("/report", (ReportRequest r) => Try(() => Task.FromResult(Results.Ok(new
        {
            text = ProblemReport.Write(r.What is { Length: > 4000 } w ? w[..4000] : r.What ?? "", AppVersion, mgr.All.FirstOrDefault(s => s.Id == r.Server)),
            link = ProblemReport.Link(r.What ?? ""),
        }))));
        api.MapGet("/server-types", () => ServerTypes.All.Select(t => new { id = t.Id, name = t.Name, about = t.About, addons = t.AddonDir }));
        api.MapGet("/versions", (string? type) => Try(async () => Results.Ok(await ServerTypes.VersionsAsync(type ?? "fabric"))));
        api.MapGet("/tailscale", async () =>
        {
            var ts = Tailscale.Installed ? await Tailscale.StatusAsync() : null;
            return new { installed = Tailscale.Installed, running = ts?.Running == true, dnsName = ts?.DnsName, ips = ts?.SelfIps ?? [] };
        });
        api.MapGet("/tailscale/check", async (bool? fresh) => Tailscale.Installed ? await Tailscale.CheckAsync(fresh == true) : null);
        api.MapPost("/tailscale/open", () => { Tailscale.OpenApp(); return Results.Ok(); });
        // Friends' devices that are online right now, and whether each reaches this PC directly.
        api.MapGet("/tailscale/peers", async () =>
            ((await Tailscale.StatusAsync(fresh: true))?.ByIp ?? new Dictionary<string, Tailscale.Peer>())
                .Where(p => p.Value.Online && p.Key.Contains('.'))
                .Select(p => new { ip = p.Key, user = p.Value.User, direct = p.Value.Direct, relay = p.Value.Relay })
                .OrderBy(p => p.direct).ThenBy(p => p.user).ToList());
        api.MapPost("/tailscale/direct", async (PathRequest req) =>
        {
            var (direct, via) = await Tailscale.ForceDirectAsync(req.Path);
            return new { direct, via };
        });
        api.MapGet("/free-port", (string? game) => mgr.FreePort(game));
        api.MapGet("/games", () => Games.Here.Select(g => new
        {
            id = g.Id, name = g.Name, defaultPort = g.DefaultPort, needsPassword = g.NeedsPassword, noPassword = g.NoPassword, takesRam = g.TakesRam, fromSite = g.Download != null, notes = g.Notes,
            playitTunnel = g.PlayitTunnel, ports = g.PortsFor(g.DefaultPort).Select(p => new { offset = p.port - g.DefaultPort, proto = p.proto, what = p.what }),
        }));
        // The game's own icon, from Mojang or Steam. Without one the panel draws an island instead.
        api.MapGet("/games/{game}/icon", async (HttpContext ctx, string game) => Icon(ctx, await GameIcons.OfAsync(game, ctx.RequestAborted)));
        api.MapGet("/servers/{id}/game-icon", async (HttpContext ctx, string id) => Icon(ctx, mgr.Get(id).Game is { Id: Games.Custom, SteamAppId: > 0 } g
            ? await GameIcons.NamedAsync(g.Name, ctx.RequestAborted) : null));
        api.MapPost("/games/servers", (GameCreateRequest req) => Try(() =>
        {
            Games.CheckHere(req.Game);
            return Task.FromResult(Results.Ok(mgr.RunJob($"Create {req.Name}", async log =>
            {
                var dir = await Creator.CreateGameAsync(req, log);
                return mgr.Add(dir).Id;
            })));
        }));

        api.MapPost("/servers", (CreateRequest req) => Results.Ok(mgr.RunJob($"Create {req.Name}", async log =>
        {
            var setup = req.Setup == null ? null : SetupFile.Read(req.Setup);
            var dir = await Creator.CreateMinecraftAsync(setup == null ? req with { LoaderVersion = null } : SetupFile.Request(req, setup), log);
            if (setup != null) await SetupFile.FillAsync(new ServerInstance(dir, mgr.Hub), setup, log, req.Planned);
            else if (req.Template is { } template) await Templates.FillAsync(new ServerInstance(dir, mgr.Hub), Templates.Get(template), log);
            return mgr.Add(dir).Id;
        })));
        // Someone else's setup, checked and looked up on Modrinth: this is what the host sees before anything is made.
        api.MapPost("/setups/read", (SetupText req, CancellationToken ct) => Try(async () =>
        {
            var s = SetupFile.Read(req.Text);
            var (addons, missing) = await SetupFile.AddonsAsync(s, ct);
            return Results.Ok(new { s.Name, s.Type, typeName = ServerTypes.Get(s.Type).Name, s.Minecraft, s.RamMb, s.Settings, s.Scripts, addons, missing });
        }));
        // The host's own words, as a plan. It's only a plan: POST /servers makes it, once they've seen it.
        api.MapPost("/setups/plan", (SetupText req, CancellationToken ct) => Try(async () =>
        {
            var (s, notFound, notYet) = await SayIt.PlanAsync(req.Text, ct);
            var (addons, missing) = await SetupFile.AddonsAsync(s, ct);
            return Results.Ok(new { text = SetupFile.ToText(s), s.Name, s.Type, typeName = ServerTypes.Get(s.Type).Name, s.Minecraft, s.RamMb, s.Settings, s.Scripts, addons, missing, notFound, notYet, planned = true });
        }));
        api.MapGet("/templates", () => Templates.All.Select(t => new
        {
            t.Id, t.Name, t.About, t.Icon, t.Loader, t.Pack, t.Note, t.RamMb,
            parts = t.Parts.Select(p => new { p.Name, p.Why }).Concat(t.Scripts.Select(x => ScriptTemplates.All.First(y => y.Id == x)).Select(x => new { Name = x.Title, Why = x.Description })),
        }));
        api.MapGet("/templates/{template}/versions", (string template, CancellationToken ct) => Try(async () => Results.Ok(await Templates.FitAsync(template, ct))));
        api.MapGet("/import/automcs", () => AutoMcsImport.Scan());
        api.MapPost("/import/automcs", (ImportRequest req) => Try(() =>
        {
            // Auto-MCS's own servers, or any server folder with an auto-mcs.ini (e.g. one built by hand for a modpack).
            var found = AutoMcsImport.Scan().FirstOrDefault(s => s.Folder == req.Folder)
                        ?? (File.Exists(Path.Combine(req.Folder, "auto-mcs.ini")) && Path.GetDirectoryName(req.Folder) is { } parent
                            ? AutoMcsImport.Scan(parent).FirstOrDefault(s => string.Equals(s.Folder, req.Folder, StringComparison.OrdinalIgnoreCase)) : null)
                        ?? throw new InvalidOperationException("That server was not found.");
            return Task.FromResult(Results.Ok(mgr.RunJob($"Import {found.Name}", async log =>
            {
                var dir = await AutoMcsImport.ImportAsync(found, log);
                return mgr.Add(dir).Id;
            })));
        }));

        // Moving in from another host: the download arrives as the raw request body, or the panel names a folder on this PC.
        api.MapPost("/move-in/upload", (HttpContext ctx, CancellationToken ct) => Try(async () => // with only a context, ASP.NET would drop the answer
        {
            ctx.Features.Get<Microsoft.AspNetCore.Http.Features.IHttpMaxRequestBodySizeFeature>()!.MaxRequestBodySize = MoveIn.MaxUpload;
            var file = MoveIn.NewUpload();
            try
            {
                await using (var f = File.Create(file)) await ctx.Request.Body.CopyToAsync(f, ct);
                return Results.Ok(await MoveIn.LookAsync(file, ct));
            }
            finally { File.Delete(file); }
        }));
        api.MapPost("/move-in/folder", (HttpContext ctx, PathRequest req) => Try(async () => Results.Ok(await MoveIn.LookAsync(MoveIn.CheckFolder(req.Path), ctx.RequestAborted))));
        api.MapPost("/move-in/forget", (IdRequest req) => { MoveIn.Forget(req.Id ?? ""); return Results.Ok(); });
        api.MapPost("/move-in/create", (MoveIn.Request req) => Try(() =>
        {
            MoveIn.Check(req);
            return Task.FromResult(Results.Ok(mgr.RunJob($"Move {req.Name} in", async log => await MoveIn.CreateAsync(mgr, req, log))));
        }));

        var one = api.MapGroup("/servers/{id}");
        one.MapPost("/start", (string id) => Try(async () =>
        {
            var s = mgr.Get(id);
            if (s.Work is { } work) throw new InvalidOperationException($"HostPilot is still {work}. Start the server when that's done.");
            await s.StartAsync();
            return Results.Ok();
        }));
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
        // The AI Bot player: one per PC, switched on for one server at a time.
        one.MapGet("/bot", (string id) => Try(async () =>
        {
            var s = mgr.Get(id);
            if (!BotPlayer.Installed) return Results.Ok(new { installed = false });
            var models = new List<string>();
            try
            {
                var tags = await Http.GetJsonAsync<System.Text.Json.Nodes.JsonObject>($"{ScriptAi.BaseUrl}/api/tags");
                models = tags?["models"]?.AsArray().Select(m => (string?)m?["name"]).OfType<string>().ToList() ?? [];
            }
            catch (Exception) { /* Ollama is off: the model name is typed instead */ }
            var here = BotPlayer.ServerId;
            // Another "@bot" (like the AI chat bot script) would answer everything a second time.
            var conflict = Directory.Exists(s.Scripts.Dir) && Directory.GetFiles(s.Scripts.Dir, "*.js")
                .Any(f => !s.Config.DisabledScripts.Contains(Path.GetFileName(f)) && File.ReadAllText(f).Contains("@bot"));
            return Results.Ok(new
            {
                installed = true, name = BotPlayer.Name(), on = s.Config.Bot, playing = here == s.Id,
                elsewhere = here == null || here == s.Id ? null : mgr.All.FirstOrDefault(o => o.Id == here)?.Config.Name,
                canJoin = BotPlayer.CanJoin(s), conflict, settings = BotPlayer.ReadSettings(), models,
            });
        }));
        one.MapPost("/bot", (string id, BotSwitch req) => Try(async () =>
        {
            var s = mgr.Get(id);
            if (!req.On)
            {
                s.UpdateConfig(c => c.Bot = false);
                if (BotPlayer.ServerId == s.Id) BotPlayer.Stop();
                return Results.Ok();
            }
            if (!BotPlayer.Installed) throw new InvalidOperationException("The Bot isn't set up on this PC.");
            if (!BotPlayer.CanJoin(s)) throw new InvalidOperationException("This server checks Minecraft accounts and the Bot doesn't have one. Switch on \"Let TLauncher players in\" on the Friends page first.");
            foreach (var other in mgr.All.Where(o => o != s && o.Config.Bot)) other.UpdateConfig(c => c.Bot = false);
            s.UpdateConfig(c => c.Bot = true);
            BotPlayer.Welcome();
            // Its game only runs while someone plays (BotPlayer.TendAsync): join now if someone already is.
            var name = BotPlayer.Name();
            if (s.State == ServerState.Running && BotPlayer.ServerId != s.Id && s.Players.Any(p => !string.Equals(p, name, StringComparison.OrdinalIgnoreCase)))
                await BotPlayer.StartAsync(s);
            return Results.Ok();
        }));
        // Where a player is, so the Bot can "come to me" / hunt from anywhere. Only for the server the Bot plays on,
        // only on this PC (Guard), and never logged: the Bot is told never to share coordinates.
        api.MapGet("/bot/where", (string player) => Try(async () =>
        {
            if (!PlayerLines.IsName(player)) throw new InvalidOperationException("That isn't a player name.");
            if (BotPlayer.ServerId is not { } id || mgr.All.FirstOrDefault(o => o.Id == id) is not { } s) return Results.NotFound();
            if (s.Link is not ConsoleLink && BotPlayer.Locate(s, player) is { } at) return Results.Ok(at);
            if (s.Link is not (null or ConsoleLink) || !s.Players.Contains(player, StringComparer.OrdinalIgnoreCase)) return Results.NotFound();
            return await BotPlayer.LocateByConsoleAsync(s, player) is { } found ? Results.Ok(found) : Results.NotFound();
        }));
        api.MapPut("/bot/settings", (BotPlayer.Settings u) => Try(async () =>
        {
            BotPlayer.SaveSettings(u);
            // The Bot reads its settings when its game starts, so a playing Bot rejoins with them.
            if (BotPlayer.ServerId is { } playing)
            {
                BotPlayer.Stop();
                await BotPlayer.StartAsync(mgr.Get(playing));
            }
            return Results.Ok(BotPlayer.ReadSettings());
        }));
        one.MapGet("/checkup", (string id) => Try(() => Task.FromResult(Results.Ok(Checkup.Run(mgr.Get(id))))));
        one.MapPost("/checkup/{fix}", (string id, string fix) => Try(() => Task.FromResult(Results.Ok(new { done = Checkup.Fix(mgr.Get(id), fix) }))));
        // "Why is it laggy?": whose side it's on, in words, with the fixes HostPilot can make itself.
        one.MapGet("/lag", (string id) => Try(async () => Results.Ok(await LagReport.RunAsync(mgr.Get(id)))));
        one.MapPost("/lag/settings", (string id) => Try(() =>
        {
            var s = mgr.Get(id);
            return Task.FromResult(Results.Ok(Checkup.Run(s).Where(f => f.Id is "view" or "sim" or "sync").Select(f => Checkup.Fix(s, f.Id)).ToList()));
        }));
        one.MapPost("/lag/mods", (string id) => Try(() =>
        {
            var s = mgr.Get(id);
            return Task.FromResult(Results.Ok(mgr.RunJob($"Speed-up mods for {s.Config.Name}", log => Optimizer.AddMissingAsync(s, log)!)));
        }));
        // Apply changed settings without surprising anyone: a countdown in chat, then a restart.
        one.MapPost("/restart-warned", (string id) => Try(() =>
        {
            var s = mgr.Get(id);
            if (s.State != ServerState.Running) throw new InvalidOperationException("The server isn't running.");
            _ = Task.Run(async () =>
            {
                foreach (var (left, wait) in new[] { (30, 20), (10, 10) })
                {
                    try { await s.SendAsync(ScriptHost.Tellraw("@a", $"The server restarts in {left} seconds (applying new settings).", "yellow")); }
                    catch (Exception e) when (e is InvalidOperationException or IOException or OperationCanceledException or System.Net.Sockets.SocketException) { return; }
                    await Task.Delay(TimeSpan.FromSeconds(wait));
                }
                if (s.State == ServerState.Running) await s.RestartAsync();
            });
            return Task.FromResult(Results.Ok());
        }));
        one.MapPost("/relay-tune", (string id) => Try(async () => Results.Ok(await Optimizer.RelayTuneAsync(mgr.Get(id)))));
        one.MapGet("/history", (string id) => Try(() =>
        {
            var h = mgr.Get(id).History;
            lock (h) return Task.FromResult(Results.Ok(h.ToArray()));
        }));
        // What was written down for the server's story: how much, since when, and forgetting it.
        one.MapGet("/story-notes", (string id) => Try(() =>
        {
            var notes = mgr.Get(id).Story.Read();
            return Task.FromResult(Results.Ok(new { count = notes.Count, since = notes.Count == 0 ? (DateTime?)null : notes[0].T }));
        }));
        one.MapDelete("/story-notes", (string id) => Try(() => { mgr.Get(id).Story.Delete(); return Task.FromResult(Results.Ok()); }));
        // The book made from them: chapters as facts (the panel has the sentences), and what the AI storyteller made of some.
        one.MapGet("/story", (string id) => Try(() =>
        {
            var s = mgr.Get(id);
            var book = Storyteller.Book(s);
            return Task.FromResult(Results.Ok(new
            {
                on = s.Config.StoryNotes, chapters = book, told = Storyteller.Read(s, book).ToDictionary(t => t.Key, t => new { t.Value.Style, t.Value.Text }),
                styles = Storyteller.Styles.Keys, teller = s.Config.StoryTeller, leftOut = s.Config.StoryLeftOut,
                people = book.SelectMany(c => c.Players).Select(p => p.Name).Concat(s.Config.StoryLeftOut).Distinct(StringComparer.OrdinalIgnoreCase),
            }));
        }));
        one.MapPost("/story/tell", (string id, TellRequest r) => Try(async () => Results.Ok(new { text = (await Storyteller.TellAsync(mgr.Get(id), r.Day ?? "", r.Style ?? "")).Text })));
        one.MapGet("/performance", (string id, int? hours) => Try(() =>
        {
            var (minutes, points, summary) = mgr.Get(id).Performance.Read(hours ?? 24, DateTimeOffset.UtcNow);
            return Task.FromResult(Results.Ok(new { hours = Math.Clamp(hours ?? 24, 1, PerfHistory.KeepDays * 24), now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(), minutes, points, summary }));
        }));
        one.MapGet("/log", (string id) => Try(() => Task.FromResult(Results.Ok(mgr.Get(id).Log()))));
        one.MapGet("/properties", (string id) => Try(() => Task.FromResult(Results.Ok(mgr.Get(id).Props().All()))));
        one.MapPut("/properties", (string id, Dictionary<string, string> changes) => Try(async () =>
        {
            var s = mgr.Get(id);
            var props = s.Props();
            if (s.Config.Lobby != null && changes.Any(c => c.Key is "online-mode" or "server-ip" && props.Get(c.Key) != c.Value))
                throw new InvalidOperationException("This server is in a lobby, which checks everyone's Minecraft account. Take it out of the lobby first.");
            // Same rule as picking the connection: no account checks on a public address.
            if (changes.TryGetValue("online-mode", out var mode) && ServerInstance.Unchecked(mode) && !s.Cracked) CheckPrivate(s);
            var oldPorts = s.Ports.Select(p => (p.port, p.proto)).ToList();
            foreach (var (k, v) in changes)
            {
                if (k.StartsWith("rcon.") || k == "enable-rcon")
                    throw new InvalidOperationException("RCON settings are managed by HostPilot.");
                if (k == "server-port" && !(int.TryParse(v, out var port) && port is >= 1024 and <= 65535))
                    throw new InvalidOperationException("Pick a port between 1024 and 65535.");
                props.Set(k, v);
            }
            props.Save(Path.Combine(s.Dir, "server.properties"));
            // The router forwards the old port: close it, and the host opens the new one from How friends join.
            if (s.Config.RouterPortsOpen && s.Ports.Select(p => (p.port, p.proto)).Except(oldPorts).Any())
            {
                try { await Connections.CloseRouterAsync(s, oldPorts); }
                catch (InvalidOperationException) { s.UpdateConfig(c => c.RouterPortsOpen = false); }
            }
            s.Push();
            return Results.Ok();
        }));
        one.MapGet("/config", (string id) => Try(() => Task.FromResult(Results.Ok(mgr.Get(id).Config))));
        // Downloads the game's latest version with SteamCMD (games other than Minecraft).
        one.MapPost("/game-update", (string id) => Try(() =>
        {
            var s = mgr.Get(id);
            if (s.IsMinecraft) throw new InvalidOperationException("Minecraft servers update from the Mods page.");
            if (s.IsRunning) throw new InvalidOperationException("Stop the server before updating it.");
            return Task.FromResult(Results.Ok(mgr.RunJob($"Update {s.Config.Name}", async log =>
            {
                await Creator.UpdateGameAsync(s, log);
                return s.Id;
            })));
        }));
        // How friends can connect: what's on this PC, and the address to give them for the way picked.
        one.MapGet("/connection", (string id) => Try(async () =>
        {
            var s = mgr.Get(id);
            return Results.Ok(new
            {
                connection = s.Config.Connection, address = await Connections.AddressAsync(s), port = s.Port,
                ports = s.Ports.Select(p => new { p.port, p.proto, p.what }), playitTunnel = s.Game.PlayitTunnel,
                options = await Connections.DetectAsync(s),
            });
        }));
        one.MapPost("/router/open", (string id) => Try(async () => Results.Ok(new { address = await Connections.OpenRouterAsync(mgr.Get(id)) })));
        one.MapPost("/router/close", (string id) => Try(async () => { await Connections.CloseRouterAsync(mgr.Get(id)); return Results.Ok(); }));
        one.MapPut("/config", (string id, ConfigUpdate u) => Try(async () =>
        {
            var server = mgr.Get(id);
            if (u.RamMb is < 512) throw new InvalidOperationException("RAM must be at least 512 MB.");
            if (u.DiscordWebhook is { Length: > 0 } hook && !Upkeep.ValidWebhook(hook))
                throw new InvalidOperationException("That isn't a Discord webhook URL (Server Settings → Integrations → Webhooks → Copy URL).");
            if (u.Schedule?.Any(t => !TimeSpan.TryParse(t.Time, System.Globalization.CultureInfo.InvariantCulture, out var at) || at < TimeSpan.Zero || at >= TimeSpan.FromDays(1) || t.Action is not ("restart" or "backup" or "command")) == true)
                throw new InvalidOperationException("Each scheduled job needs a time like 05:00 and an action.");
            if (u.Name != null && u.Name.Trim().Length is 0 or > 64) throw new InvalidOperationException("Give the server a name of up to 64 characters.");
            if (u.Connection != null)
            {
                if (!Connections.Known(u.Connection)) throw new InvalidOperationException("Pick one of the ways to connect.");
                if (Connections.Blocked(server, u.Connection) is { } why) throw new InvalidOperationException(why);
            }
            var publicAddress = u.PublicAddress == null ? null
                : Connections.CleanAddress(u.PublicAddress) ?? throw new InvalidOperationException("Paste just the address playit.gg shows, like name.joinmc.link or 147.185.221.1:12345.");
            if (!server.IsMinecraft)
            {
                if (u.GamePort is < 1024 or > 65000) throw new InvalidOperationException("Pick a port between 1024 and 65000.");
                var most = server.Game.Id switch { Games.Lobby => 500, "custom" => 256, _ => 64 }; // the same as when it was made
                if (u.MaxPlayers is { } many && (many < 1 || many > most)) throw new InvalidOperationException($"Players must be between 1 and {most}.");
                if (!Games.SafeText(u.GamePassword) || !Games.SafeText(u.Name)) throw new InvalidOperationException("Names and passwords can't contain quotes and must be 64 characters or fewer.");
                var next = new GameSetup(server.Dir, u.Name?.Trim() ?? server.Config.Name, u.GamePort ?? server.Config.GamePort,
                    u.GamePassword ?? server.Config.GamePassword, u.MaxPlayers ?? server.Config.MaxPlayers, server.Config.ConsolePort) { Secret = server.Config.ConsoleSecret, RamMb = u.RamMb ?? server.Config.RamMb };
                if (server.Game.NeedsPassword && string.IsNullOrEmpty(next.Password)) throw new InvalidOperationException($"{server.Game.Name} needs a password.");
                if (server.Game.Check(next) is { } bad) throw new InvalidOperationException(bad);
            }
            // Ports the router forwards follow the server: close them when they'd point at the wrong port or way.
            var oldPorts = server.Ports.Select(p => (p.port, p.proto)).ToList();
            var leavingRouter = (u.Connection is { } nc && nc != Connections.Router) || (u.GamePort is { } gp && gp != server.Config.GamePort);
            if (server.Config.RouterPortsOpen && leavingRouter)
            {
                try { await Connections.CloseRouterAsync(server, oldPorts); }
                catch (InvalidOperationException) { server.UpdateConfig(c => c.RouterPortsOpen = false); }
            }
            mgr.Get(id).UpdateConfig(c =>
            {
                if (u.Name is { Length: > 0 }) c.Name = u.Name.Trim();
                if (u.RamMb is { } ram) c.RamMb = ram;
                if (u.AutoRestart is { } ar) c.AutoRestart = ar;
                if (u.ExtraJvmArgs != null) c.ExtraJvmArgs = u.ExtraJvmArgs;
                if (u.JavaPath != null) c.JavaPath = u.JavaPath.Length == 0 ? null : u.JavaPath;
                if (u.TailscaleOnly is { } t) c.TailscaleOnly = t;
                if (u.LockNames is { } l) c.LockNames = l;
                if (u.SleepAfterMinutes is { } sl) c.SleepAfterMinutes = Math.Clamp(sl, 0, 24 * 60);
                if (u.BackupEveryHours is { } bh) c.BackupEveryHours = Math.Clamp(bh, 0, 24 * 7);
                if (u.SmallBackups is { } sb) c.SmallBackups = sb;
                if (u.BackupKeep is { } bk) c.BackupKeep = Math.Clamp(bk, 1, 200);
                if (u.Schedule != null) c.Schedule = u.Schedule;
                if (u.DiscordJoins is { } dj) c.DiscordJoins = dj;
                if (u.Skins is { } sk) c.Skins = sk;
                if (u.SkinsFirst is "tlauncher" or "official") c.SkinsFirst = u.SkinsFirst;
                if (u.MineskinKey != null) c.MineskinKey = u.MineskinKey.Trim();
                if (u.HideOwnerCommands is { } ho) c.HideOwnerCommands = ho;
                if (u.StoryNotes is { } st) c.StoryNotes = st;
                if (u.StoryLeftOut != null) c.StoryLeftOut = [.. u.StoryLeftOut.Where(PlayerLines.IsName).Distinct(StringComparer.OrdinalIgnoreCase).Take(200)];
                if (u.StoryTeller != null) c.StoryTeller = Storyteller.Styles.ContainsKey(u.StoryTeller) ? u.StoryTeller : null; // "" switches it off
                if (u.AllowFastMovement is { } fm) c.AllowFastMovement = fm;
                if (u.ResetMapOnStart is { } rm) c.ResetMapOnStart = rm;
                if (u.Connection != null) c.Connection = u.Connection;
                if (publicAddress != null) c.PublicAddress = publicAddress.Length == 0 ? null : publicAddress;
                if (u.GamePort is { } port) c.GamePort = port;
                if (u.GamePassword != null) c.GamePassword = u.GamePassword;
                if (u.MaxPlayers is { } mp) c.MaxPlayers = mp;
                if (u.DiscordWebhook != null) c.DiscordWebhook = u.DiscordWebhook;
            });
            _ = mgr.Get(id).Link?.PushSettingsAsync();
            if (u.AllowFastMovement != null) _ = mgr.Get(id).ApplyMovementRulesAsync();
            server.Push();
            return Results.Ok();
        }));
        one.MapDelete("", (string id) => Try(async () =>
        {
            var s = mgr.Get(id);
            if (s.Config.RouterPortsOpen && !s.IsRunning)
                try { await Connections.CloseRouterAsync(s); } catch (InvalidOperationException) { /* router gone: nothing left to close */ }
            mgr.Delete(id);
            return Results.Ok();
        }));
        // Game rules (keep_inventory, pvp, ...) live in the world, not server.properties: read and set them live.
        one.MapGet("/gamerules", (string id) => Try(async () =>
        {
            var s = mgr.Get(id);
            var names = System.Text.RegularExpressions.Regex.Matches(await s.SendAsync("help gamerule"), @"/gamerule ([a-z0-9_]+) \[")
                .Select(m => m.Groups[1].Value).Distinct().Order().ToList();
            var rules = new List<object>();
            foreach (var n in names)
            {
                var m = System.Text.RegularExpressions.Regex.Match(await s.SendAsync($"gamerule {n}"), @"set to (\S+)");
                if (m.Success) rules.Add(new { name = n, value = m.Groups[1].Value });
            }
            return Results.Ok(rules);
        }));
        one.MapPut("/gamerules", (string id, GameRule rule) => Try(async () =>
        {
            if (!System.Text.RegularExpressions.Regex.IsMatch(rule.Name, "^[a-z0-9_]+$") || !System.Text.RegularExpressions.Regex.IsMatch(rule.Value, "^[A-Za-z0-9_.-]+$"))
                throw new InvalidOperationException("Bad game rule.");
            return Results.Ok(new { output = await mgr.Get(id).SendAsync($"gamerule {rule.Name} {rule.Value}") });
        }));
        one.MapGet("/backups", (string id) => Try(async () => Results.Ok(await Backups.ListAsync(mgr.Get(id)))));
        // The second place backups are copied to: a cloud folder, another drive, another PC's shared folder.
        one.MapGet("/backup-copy", (string id) => Try(async () =>
        {
            var s = mgr.Get(id);
            return Results.Ok(new { folder = s.Config.BackupCopyTo, problem = s.BackupCopyProblem, places = await OtherPlaces.FindAsync() });
        }));
        one.MapPut("/backup-copy", (string id, FolderRequest req) => Try(() =>
        {
            var s = mgr.Get(id);
            Backups.SetCopyTo(s, req.Folder);
            return Task.FromResult(Results.Ok(s.Config.BackupCopyTo == null ? null
                : mgr.RunJob($"Copy backups of {s.Config.Name}", async log => { await Backups.CopyNowAsync(s, log); return s.Id; })));
        }));
        one.MapPost("/backups", (string id) => Try(() =>
        {
            var s = mgr.Get(id);
            return Task.FromResult(Results.Ok(mgr.RunJob($"Back up {s.Config.Name}", log => Backups.CreateAsync(s, "manual", log)!)));
        }));
        one.MapGet("/backup-room", (string id) => Try(async () =>
        {
            var s = mgr.Get(id);
            return Results.Ok(new { bytes = await Task.Run(() => Backups.Room(s)), locked = s.Config.BackupLocked, small = s.Config.SmallBackups });
        }));
        one.MapPut("/backup-lock", (string id, PasswordRequest req) => Try(async () =>
        {
            var s = mgr.Get(id);
            await Task.Run(() => Backups.SetLock(s, req.Password)); // stretching the password takes a moment
            return Results.Ok();
        }));
        one.MapPost("/backups/{file}/test", (string id, string file) => Try(() =>
        {
            var s = mgr.Get(id);
            return Task.FromResult(Results.Ok(mgr.RunJob($"Test a backup of {s.Config.Name}", async log =>
                await BackupTools.TestAsync(s, file, log) is { } problem ? throw new InvalidOperationException(problem) : s.Id)));
        }));
        one.MapPost("/backups/{file}/zip", (string id, string file) => Try(() =>
        {
            var s = mgr.Get(id);
            var path = Backups.Find(s, file);
            return Task.FromResult(Results.Ok(mgr.RunJob($"Save a backup of {s.Config.Name} as a .zip", async log =>
                (string?)await BackupTools.ToZipAsync(path, Backups.KeyFor(s, path), s.Id, log))));
        }));
        one.MapPost("/backups/{file}/server", (string id, string file, NameRequest req) => Try(() =>
        {
            var s = mgr.Get(id);
            var path = Backups.Find(s, file);
            return Task.FromResult(Results.Ok(mgr.RunJob($"Open a backup as {req.Name}", async log =>
                (string?)await BackupTools.ToServerAsync(mgr, path, Backups.KeyFor(s, path), req.Name ?? "", log))));
        }));
        one.MapPost("/backups/{file}/area", (string id, string file, AreaRequest req) => Try(() =>
        {
            var s = mgr.Get(id);
            if (s.IsRunning) throw new InvalidOperationException("Stop the server first.");
            return Task.FromResult(Results.Ok(mgr.RunJob($"Bring back part of {s.Config.Name}", async log =>
            {
                await AreaRestore.RunAsync(s, file, req.Dimension, req.X, req.Z, req.Radius, log);
                return s.Id;
            })));
        }));
        // Backups another PC made, or a server that isn't here any more.
        app.MapPost("/api/found-backups", (FolderRequest req) => Try(async () => Results.Ok(await BackupTools.FindAsync(req.Folder))));
        app.MapPost("/api/found-backups/use", (FoundRequest req) => Try(async () =>
        {
            var (path, key) = await Task.Run(() => BackupTools.Open(req.Dir, req.File, req.Password));
            return Results.Ok(req.Zip
                ? mgr.RunJob("Save a backup as a .zip", async log => (string?)await BackupTools.ToZipAsync(path, key, Path.GetFileName(req.Dir), log))
                : mgr.RunJob($"Bring back {req.Name}", async log => (string?)await BackupTools.ToServerAsync(mgr, path, key, req.Name ?? "", log)));
        }));
        one.MapPost("/backups/{file}/restore", (string id, string file) => Try(() =>
        {
            var s = mgr.Get(id);
            if (s.IsRunning) throw new InvalidOperationException("Stop the server first.");
            return Task.FromResult(Results.Ok(mgr.RunJob($"Restore {s.Config.Name}", async log => { await Backups.RestoreAsync(s, file, log); return s.Id; })));
        }));
        one.MapPost("/reset/{dim}", (string id, string dim) => Try(() =>
        {
            var s = mgr.Get(id);
            if (s.IsRunning) throw new InvalidOperationException("Stop the server first.");
            return Task.FromResult(Results.Ok(mgr.RunJob($"Reset the {dim}", async log => { await Backups.ResetDimensionAsync(s, dim, log); return s.Id; })));
        }));
        // Map preset for minigame servers: save the ready-to-play world, put it back after each game.
        one.MapGet("/map", (string id) => Try(() => Task.FromResult(Results.Ok(new { savedAt = MapPreset.SavedAt(mgr.Get(id)) }))));
        one.MapPost("/map/{action}", (string id, string action) => Try(() =>
        {
            var s = mgr.Get(id);
            if (s.IsRunning) throw new InvalidOperationException("Stop the server first.");
            return Task.FromResult(Results.Ok(action switch
            {
                "save" => mgr.RunJob($"Save the map preset of {s.Config.Name}", async log => { using var _ = s.Exclusive("saving the map"); await MapPreset.SaveAsync(s, log); return s.Id; }),
                "reset" => mgr.RunJob($"Fresh map for {s.Config.Name}", async log => { using var _ = s.Exclusive("putting the fresh map back"); await MapPreset.ResetAsync(s, log); return s.Id; }),
                _ => throw new InvalidOperationException("Save or reset."),
            }));
        }));
        api.MapGet("/saves", () => WorldImport.List());
        api.MapGet("/saves/icon", (string path) =>
        {
            try { return Results.File(File.ReadAllBytes(Path.Combine(WorldImport.Known(path), "icon.png")), "image/png"); }
            catch (Exception e) when (e is InvalidOperationException or IOException) { return Results.NotFound(); }
        });
        one.MapPost("/world/import", (string id, PathRequest req) => Try(() =>
        {
            var s = mgr.Get(id);
            if (s.IsRunning) throw new InvalidOperationException("Stop the server first.");
            WorldImport.Known(req.Path);
            return Task.FromResult(Results.Ok(mgr.RunJob($"Import a world into {s.Config.Name}", async log => { await WorldImport.FromFolderAsync(s, req.Path, log); return s.Id; })));
        }));
        // The .zip arrives as the raw request body, like the modpack upload.
        one.MapPost("/world/upload", (HttpContext ctx, string id) => Try(async () =>
        {
            var s = mgr.Get(id);
            if (s.IsRunning) throw new InvalidOperationException("Stop the server first.");
            ctx.Features.Get<Microsoft.AspNetCore.Http.Features.IHttpMaxRequestBodySizeFeature>()!.MaxRequestBodySize = 8L << 30;
            var file = Path.Combine(Paths.Cache, $"world-upload-{Guid.NewGuid():n}.zip");
            try { await using var f = File.Create(file); await ctx.Request.Body.CopyToAsync(f); }
            catch { File.Delete(file); throw; } // closed halfway: gigabytes nobody will ask for again
            return Results.Ok(mgr.RunJob($"Import a world into {s.Config.Name}", async log => { await WorldImport.FromZipAsync(s, file, log); return s.Id; }));
        }));
        one.MapPost("/export-world", (string id) => Try(() =>
        {
            var s = mgr.Get(id);
            return Task.FromResult(Results.Ok(mgr.RunJob($"Export {s.Config.Name}'s world", log => Backups.ExportWorldAsync(s, log)!)));
        }));
        one.MapGet("/crash", (string id) => Try(() => Task.FromResult(Results.Ok(CrashReport.Read(mgr.Get(id))))));
        one.MapPost("/discord-test", (string id) => Try(async () =>
        {
            var s = mgr.Get(id);
            if (!Upkeep.ValidWebhook(s.Config.DiscordWebhook)) throw new InvalidOperationException("Save a Discord webhook URL first.");
            await Upkeep.DiscordAsync(s, "👋 HostPilot is connected to this channel.");
            return Results.Ok();
        }));
        one.MapPost("/migrate-ids", (string id, MigrateRequest req) => Try(() =>
        {
            var s = mgr.Get(id);
            if (s.IsRunning) throw new InvalidOperationException("Stop the server first.");
            if (s.Config.Lobby != null) throw new InvalidOperationException("Take this server out of its lobby first.");
            if (req.ToOffline) CheckPrivate(s);
            return Task.FromResult(Results.Ok(mgr.RunJob($"Move player IDs on {s.Config.Name}", async log =>
            {
                using var _ = s.Exclusive("matching everyone's items to their player IDs");
                var done = await UuidMigration.RunAsync(s, req.ToOffline, log);
                // The server's own setting last: when the IDs couldn't be matched, everything stays the way it was.
                var props = s.Props();
                props.Set("online-mode", req.ToOffline ? "false" : "true");
                props.Save(Path.Combine(s.Dir, "server.properties"));
                s.Push();
                return done;
            })));
        }));
        PlayerApi.MapPlayers(one, mgr);
        ModsApi.Map(app, one, mgr);
        SharedApi.Map(app, one, mgr);
        InviteApi.Map(one, mgr);
        FriendsApi.Map(one, mgr);
        CommunityApi.Map(one, mgr);
        DiscordApi.Map(api, one, mgr);
        FilesApi.Map(one, mgr);
        SetupApi.Map(api, one, mgr);
        ScriptsApi.Map(api, one, mgr);
        FunApi.Map(one, mgr);
        PlayTogetherApi.Map(api, one, mgr);

        return app;
    }

    public static string AppVersion => typeof(WebHost).Assembly.GetName().Version?.ToString(3) ?? "0";

    /// <summary>Kept by the browser for a week: a game's icon hardly ever changes, and every page shows a few.</summary>
    static IResult Icon(HttpContext ctx, byte[]? pic)
    {
        if (pic == null) return Results.NotFound();
        ctx.Response.Headers.CacheControl = "private, max-age=604800";
        return Results.File(pic, GameIcons.TypeOf(pic) ?? "application/octet-stream");
    }

    static object Hello(ServerManager mgr) => new
    {
        t = "hello",
        servers = mgr.All.Select(s => s.Summary()),
        jobs = mgr.Jobs,
        night = mgr.Night.View(),
    };

    /// <summary>Same rule as picking the connection: no switching account checks off on a public address.</summary>
    static void CheckPrivate(ServerInstance s)
    {
        if (Connections.IsPublic(s.Config.Connection) || s.Config.RouterPortsOpen)
            throw new InvalidOperationException("Friends join this server over a public address, so without Minecraft account checks anyone could join as you. " +
                                                "Pick Tailscale, ZeroTier or Radmin VPN on the Friends page first.");
    }

    /// <summary>Errors the user can act on become a 400 with a readable message.</summary>
    internal static async Task<IResult> Try(Func<Task<IResult>> f)
    {
        try { return await f(); }
        catch (Exception e) when (e is InvalidOperationException or KeyNotFoundException or IOException or UnauthorizedAccessException
                                       or InvalidDataException or System.ComponentModel.Win32Exception or System.Net.Sockets.SocketException)
        {
            return Results.BadRequest(new { error = e.Message });
        }
        catch (OperationCanceledException)
        {
            return Results.BadRequest(new { error = "That took too long to answer. Try again in a moment." });
        }
        catch (System.Text.Json.JsonException)
        {
            return Results.BadRequest(new { error = "HostPilot got an answer it couldn't read. Try again in a moment." });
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
    static Func<HttpContext, RequestDelegate, Task> Guard(int port, List<IPAddress>? on) => async (ctx, next) =>
    {
        if (on != null)
        {
            var h = ctx.Response.Headers;
            h.XContentTypeOptions = "nosniff";
            h.XFrameOptions = "DENY";
            h["Referrer-Policy"] = "no-referrer";
            var from = ctx.Connection.RemoteIpAddress is { } ip ? (ip.IsIPv4MappedToIPv6 ? ip.MapToIPv4() : ip) : null;
            // Nobody from the internet, even if a router forwards the port here.
            if (from == null || !(Connections.IsFriendAddress(from) || on.Contains(from)))
            {
                ctx.Response.StatusCode = 403;
                return;
            }
        }
        var host = ctx.Request.Host.Value ?? "";
        string[] allowed = on != null ? [.. on.Select(a => $"{a}:{port}")] : [$"127.0.0.1:{port}", $"localhost:{port}"];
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
        // The Bot's game asking its AI (/bot-ai) is a program on this PC, not a page: it has no reason to send the header.
        if (write && ctx.Request.Headers["X-HostPilot"] != "1" && !ctx.Request.Path.StartsWithSegments("/bot-ai"))
        {
            ctx.Response.StatusCode = 403;
            return;
        }
        await next(ctx);
    };
}

public sealed record ImportRequest(string Folder);
public sealed record IdRequest(string? Id);
public sealed record CommandRequest(string Command);
public sealed record ConfigUpdate(string? Name, int? RamMb, bool? AutoRestart, string? ExtraJvmArgs, string? JavaPath,
    bool? TailscaleOnly, bool? LockNames, int? SleepAfterMinutes, int? BackupEveryHours, int? BackupKeep, bool? SmallBackups,
    List<ScheduledTask>? Schedule, string? DiscordWebhook, bool? DiscordJoins,
    bool? Skins = null, string? SkinsFirst = null, string? MineskinKey = null, bool? HideOwnerCommands = null,
    bool? AllowFastMovement = null, bool? ResetMapOnStart = null, bool? StoryNotes = null, List<string>? StoryLeftOut = null, string? StoryTeller = null,
    string? Connection = null, string? PublicAddress = null, int? GamePort = null, string? GamePassword = null, int? MaxPlayers = null);
public sealed record FolderRequest(string? Folder);
public sealed record ReportRequest(string? What, string? Server);
public sealed record PasswordRequest(string? Password);
public sealed record NameRequest(string? Name);
public sealed record AreaRequest(string Dimension, int X, int Z, int Radius);
public sealed record FoundRequest(string Dir, string File, string? Password, string? Name, bool Zip);
public sealed record TellRequest(string? Day, string? Style);
public sealed record MigrateRequest(bool ToOffline);
public sealed record BotSwitch(bool On);
public sealed record GameRule(string Name, string Value);
