using System.Net;
using System.Text.RegularExpressions;
using HostPilot.Core;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;

namespace HostPilot;

/// <summary>
/// The small panel for phones and helpers. It's a server of its own, apart from the host's panel (WebHost): files,
/// scripts, Java settings and everything else that reaches into this PC don't exist here, so no mistake in a role
/// can open them. It listens only while someone is on the list (People), and only on addresses the internet can't
/// reach: the host's VPNs, and the home network when the host says so.
/// </summary>
public sealed partial class PhonePanel(ServerManager mgr, People people, string webRoot) : IAsyncDisposable
{
    const string Cookie = "hostpilot-phone";
    /// <summary>For the tests: listen on this PC's own address too.</summary>
    internal static bool AllowThisPc;

    /// <summary>The only files a phone can ask for.</summary>
    internal static readonly Dictionary<string, (string File, string Type)> Pages = new()
    {
        ["/"] = ("phone.html", "text/html; charset=utf-8"),
        ["/phone.js"] = ("phone.js", "text/javascript; charset=utf-8"),
        ["/words.js"] = ("words.js", "text/javascript; charset=utf-8"),
        ["/phone.css"] = ("phone.css", "text/css; charset=utf-8"),
        ["/style.css"] = ("style.css", "text/css; charset=utf-8"),
        ["/vendor/preact-htm.js"] = ("vendor/preact-htm.js", "text/javascript; charset=utf-8"),
        // The page of a friend who only plays.
        ["/friend.js"] = ("friend.js", "text/javascript; charset=utf-8"),
        ["/night.js"] = ("night.js", "text/javascript; charset=utf-8"),
        ["/tale.js"] = ("tale.js", "text/javascript; charset=utf-8"),
        ["/chapters.js"] = ("chapters.js", "text/javascript; charset=utf-8"),
        ["/islands.js"] = ("islands.js", "text/javascript; charset=utf-8"),
        ["/icons.js"] = ("icons.js", "text/javascript; charset=utf-8"),
        ["/icon.png"] = ("icon.png", "image/png"),
        ["/lang/de.json"] = ("lang/de.json", "application/json; charset=utf-8"),
        ["/lang/es.json"] = ("lang/es.json", "application/json; charset=utf-8"),
        ["/lang/fr.json"] = ("lang/fr.json", "application/json; charset=utf-8"),
        ["/lang/pt.json"] = ("lang/pt.json", "application/json; charset=utf-8"),
    };

    readonly SemaphoreSlim _gate = new(1, 1);
    readonly CancellationTokenSource _stop = new();
    WebApplication? _app;
    List<Connections.Network> _on = [];
    int _port;

    /// <summary>Why it can't listen, in plain words, or null.</summary>
    public string? Problem { get; private set; }
    /// <summary>The addresses to open on the other device right now, the VPNs first.</summary>
    public List<Address> Addresses => _on.Select(n => new Address(n.Name, $"http://{n.Ip}:{_port}/", n.Vpn)).ToList();
    public sealed record Address(string Network, string Url, bool Vpn);

    /// <summary>Listens when someone is on the list, and keeps up with VPNs that come and go.</summary>
    public void Start()
    {
        people.Changed += () => _ = ApplyAsync();
        _ = Task.Run(async () =>
        {
            try
            {
                while (true)
                {
                    // Whatever goes wrong once (a network that's just changing) is tried again: this round is all that opens the page.
                    try { await ApplyAsync(); }
                    catch (Exception e) when (!_stop.IsCancellationRequested) { Problem = e.Message; }
                    await Task.Delay(TimeSpan.FromSeconds(30), _stop.Token);
                }
            }
            catch (OperationCanceledException) { }
        });
    }

    internal static List<Connections.Network> Networks(bool homeWifi) =>
        [.. Connections.FriendNetworks().Where(n => n.Vpn || homeWifi), .. AllowThisPc ? [new Connections.Network("This PC", IPAddress.Loopback, true)] : (Connections.Network[])[]];

    public async Task ApplyAsync()
    {
        await _gate.WaitAsync();
        try
        {
            var want = people.Any && !_stop.IsCancellationRequested ? Networks(people.HomeWifi) : [];
            if (want.SequenceEqual(_on) && (_app != null || want.Count == 0) && (_port == people.Port || _app == null)) return;
            await StopAsync();
            Problem = null;
            if (want.Count == 0) return;
            var app = Build(want, people.Port);
            try { await app.StartAsync(); }
            catch (Exception e) when (e is IOException or System.Net.Sockets.SocketException)
            {
                await app.DisposeAsync();
                Problem = $"Couldn't open port {people.Port} for phones: {e.Message} HostPilot tries again every 30 seconds.";
                return;
            }
            (_app, _on, _port) = (app, want, people.Port);
        }
        finally { _gate.Release(); }
    }

    async Task StopAsync()
    {
        if (_app == null) return;
        var app = _app;
        (_app, _on) = (null, []);
        using var soon = new CancellationTokenSource(TimeSpan.FromSeconds(2));
        try { await app.StopAsync(soon.Token); }
        catch (OperationCanceledException) { } // a phone that kept its line open: the next one ends it
        finally { await app.DisposeAsync(); }
    }

    public async ValueTask DisposeAsync()
    {
        await _stop.CancelAsync();
        await _gate.WaitAsync();
        try { await StopAsync(); }
        finally { _gate.Release(); }
    }

    WebApplication Build(List<Connections.Network> on, int port)
    {
        var builder = WebApplication.CreateSlimBuilder(new WebApplicationOptions { ContentRootPath = AppContext.BaseDirectory });
        builder.WebHost.UseKestrel(o =>
        {
            foreach (var n in on) o.Listen(n.Ip, port);
            o.AddServerHeader = false;
            o.Limits.MaxRequestBodySize = 8 * 1024;
            o.Limits.MaxConcurrentConnections = 200;
        });
        builder.Logging.ClearProviders();
        WebHost.AddSmallFiles(builder);
        var app = builder.Build();
        var hosts = on.Select(n => $"{n.Ip}:{port}").ToHashSet();

        app.Use(async (ctx, next) =>
        {
            var h = ctx.Response.Headers;
            h.ContentSecurityPolicy = "default-src 'none'; script-src 'self'; style-src 'self' 'unsafe-inline'; img-src 'self'; connect-src 'self'; base-uri 'none'; form-action 'none'; frame-ancestors 'none'";
            h.XContentTypeOptions = "nosniff";
            h["Referrer-Policy"] = "no-referrer";
            h.CacheControl = "no-store";
            var host = ctx.Request.Host.Value ?? "";
            var origin = ctx.Request.Headers.Origin.ToString();
            var from = ctx.Connection.RemoteIpAddress is { } ip ? (ip.IsIPv4MappedToIPv6 ? ip.MapToIPv4() : ip) : null;
            var write = !HttpMethods.IsGet(ctx.Request.Method);
            // The same guards as the host's panel (WebHost.Guard), plus: nobody from the internet, even if a router forwards the port here.
            if (!hosts.Contains(host) || (origin.Length > 0 && origin != $"http://{host}") || (write && ctx.Request.Headers["X-HostPilot"] != "1")
                || from == null || !(Connections.IsFriendAddress(from) || on.Any(n => n.Ip.Equals(from)) || (AllowThisPc && IPAddress.IsLoopback(from))))
            {
                ctx.Response.StatusCode = 403;
                return;
            }
            await next(ctx);
        });
        WebHost.UseSmallFiles(app);
        mgr.People = people;
        foreach (var (path, page) in Pages)
            app.MapGet(path, () => Results.File(Path.Combine(webRoot, page.File), page.Type));

        app.MapPost("/api/in", (HttpContext ctx, CodeRequest r) =>
        {
            if (people.SignIn(r.Code, DeviceName(ctx.Request.Headers.UserAgent.ToString()), From(ctx)) is not { } key)
                return Results.Json(new { error = "This link has been used, or it's too old. Ask for a new one." }, statusCode: 401);
            ctx.Response.Cookies.Append(Cookie, key, new CookieOptions
            {
                HttpOnly = true, SameSite = SameSiteMode.Strict, Path = "/", MaxAge = TimeSpan.FromDays(365), IsEssential = true,
            });
            return Results.Ok();
        });

        var api = app.MapGroup("/api").AddEndpointFilter(async (c, next) =>
        {
            var ctx = c.HttpContext;
            if (people.Who(ctx.Request.Cookies[Cookie], From(ctx)) is not { } who)
                return Results.Json(new { error = "You're signed out. Ask for a new link." }, statusCode: 401);
            ctx.Items["who"] = who;
            return await next(c);
        });
        api.MapPost("/out", (HttpContext ctx) =>
        {
            people.SignOutDevice(ctx.Request.Cookies[Cookie]);
            ctx.Response.Cookies.Delete(Cookie);
            return Results.Ok();
        });
        // A friend who only plays gets the servers' names and who's on, and nothing about this PC.
        api.MapGet("/state", (HttpContext ctx) => new
        {
            me = new { Me(ctx).Name, Me(ctx).Role },
            pc = Me(ctx).Can(People.Watch) ? Environment.MachineName : null,
            servers = mgr.All.Where(s => Me(ctx).Sees(s.Id)).Select(s => Me(ctx).Can(People.Watch) ? Card(s) : FriendPage.Card(s)),
            night = mgr.Night.View(Me(ctx)),
        });
        api.MapGet("/friend/{id}", (HttpContext ctx, string id) => Act(ctx, id, People.Friend, async s => await FriendPage.ReadAsync(s, Me(ctx))));
        api.MapGet("/friend/{id}/chapters/{day}", (HttpContext ctx, string id, string day) => Act(ctx, id, People.Friend, async s => (object?)await FriendPage.ChapterAsync(s, day)));
        api.MapPost("/night", (HttpContext ctx, NightRequest r) => WebHost.Try(() => { mgr.Night.Answer(Me(ctx), r.Coming); return Task.FromResult(Results.Ok()); }));
        api.MapGet("/servers/{id}", (HttpContext ctx, string id) => Act(ctx, id, People.Watch, s => Task.FromResult<object?>(new
        {
            server = Card(s),
            chat = s.IsMinecraft
                // Whispers stay between the two who whispered, and the host.
                ? s.Chat().Where(l => l.To == null && l.Kind != "whisper").TakeLast(40).Select(l => new { l.Time, l.Kind, l.Name, l.Text }) : [],
            // The console shows players' addresses, so it's only for managers.
            log = Me(ctx).Can(People.Manager) ? s.Log().TakeLast(80) : null,
        })));

        Do("start", People.Helper, "started the server", (s, _) =>
            s.Work is { } work ? throw new InvalidOperationException($"HostPilot is still {work}. Try again when that's done.") : Soon(s.StartAsync()));
        Do("stop", People.Helper, "stopped the server", (s, _) => Soon(s.StopAsync()));
        Do("restart", People.Helper, "restarted the server", (s, _) => Soon(s.RestartAsync()));
        Do("backup", People.Helper, "started a backup", (s, _) =>
        {
            mgr.RunJob($"Back up {s.Config.Name}", log => Backups.CreateAsync(s, "manual", log)!);
            return Task.CompletedTask;
        });
        Do("say", People.Helper, null, async (s, r) =>
        {
            Minecraft(s);
            await s.SendChatAsync($"{r.Who}: {Line(r.Text)}", null);
        });
        Do("kick", People.Helper, "kicked {0}", async (s, r) => await s.SendAsync($"kick {Player(s, r.Text)}"));
        Do("allow", People.Helper, "put {0} on the whitelist", async (s, r) => await s.SendAsync($"whitelist add {Player(s, r.Text)}"));
        Do("let-in", People.Helper, "let {0} join", async (s, r) => await s.Asks.LetInAsync(Player(s, r.Text)));
        Do("say-no", People.Helper, "said no to {0}", (s, r) => { s.Asks.SayNo(Player(s, r.Text)); return Task.CompletedTask; });
        Do("ban", People.Manager, "banned {0}", async (s, r) => await s.SendAsync($"ban {Player(s, r.Text)}"));
        Do("unban", People.Manager, "unbanned {0}", async (s, r) => await s.SendAsync($"pardon {Player(s, r.Text)}"));
        Do("command", People.Manager, "ran /{0}", async (s, r) =>
        {
            var command = Line(r.Text).TrimStart('/');
            if (command.Length == 0) throw new InvalidOperationException("Type a command first.");
            s.AppendLog([$"> {command}"]);
            var output = await s.SendAsync(command);
            if (output.Length > 0) s.AppendLog(output.Split('\n').ToList());
        });
        return app;

        void Do(string name, string role, string? note, Func<ServerInstance, Request, Task> f) =>
            api.MapPost($"/servers/{{id}}/{name}", (HttpContext ctx, string id, TextRequest? r) => Act(ctx, id, role, async s =>
            {
                var who = Me(ctx);
                await f(s, new(who.Name, r?.Text));
                if (note == null) return null;
                var what = string.Format(note, Line(r?.Text).TrimStart('/'));
                people.Note(who, what, s.Config.Name);
                s.AppendLog([$"[HostPilot] {who.Name} {what} from another device."]);
                return null;
            }));
    }

    sealed record CodeRequest(string? Code);
    sealed record TextRequest(string? Text);
    sealed record Request(string Who, string? Text);

    static People.Person Me(HttpContext ctx) => (People.Person)ctx.Items["who"]!;
    static string From(HttpContext ctx) => ctx.Connection.RemoteIpAddress?.MapToIPv4().ToString() ?? "";

    /// <summary>Every request about one server goes through here: may this person see it, and may they do this?</summary>
    Task<IResult> Act(HttpContext ctx, string id, string role, Func<ServerInstance, Task<object?>> f) => WebHost.Try(async () =>
    {
        // Someone who isn't allowed on a server doesn't learn that it exists.
        if (!Me(ctx).Sees(id) || mgr.All.FirstOrDefault(s => s.Id == id) is not { } server) throw new KeyNotFoundException("That server isn't here any more.");
        if (!Me(ctx).Can(role)) return Results.Json(new { error = "Ask the host to let you do that." }, statusCode: 403);
        return Results.Ok(await f(server));
    });

    /// <summary>What a phone sees of a server: nothing about this PC's folders, settings or keys.</summary>
    static object Card(ServerInstance s)
    {
        var minecraft = s.IsMinecraft;
        return new
        {
            s.Id, s.Config.Name, Kind = minecraft ? $"Minecraft {s.Config.McVersion}" : s.Game.Name, minecraft,
            State = s.Asleep ? "sleeping" : s.State.ToString().ToLowerInvariant(), s.Error, s.Work,
            s.Players, MaxPlayers = minecraft ? s.Props().GetInt("max-players", 20) : s.Config.MaxPlayers,
            Cpu = Math.Round(s.Cpu, 1), s.RamMb, s.TakesCommands, Asks = s.Asks.Now.Select(a => a.Name), CanBackup = minecraft || s.Game.SaveDir != null,
        };
    }

    /// <summary>Starting can take minutes. Errors in the first seconds are shown; after that the page shows how it goes.</summary>
    static async Task Soon(Task work)
    {
        if (await Task.WhenAny(work, Task.Delay(TimeSpan.FromSeconds(5))) == work) await work;
        else _ = work.ContinueWith(t => _ = t.Exception, TaskContinuationOptions.OnlyOnFaulted);
    }

    static void Minecraft(ServerInstance s)
    {
        if (!s.IsMinecraft) throw new InvalidOperationException("Only Minecraft servers can do that.");
    }

    static string Player(ServerInstance s, string? name)
    {
        Minecraft(s);
        return PlayerName().IsMatch(name ?? "") ? name! : throw new InvalidOperationException("That isn't a player name.");
    }

    /// <summary>One line: a line break would be a second command.</summary>
    static string Line(string? text)
    {
        text = new string((text ?? "").Select(c => char.IsControl(c) ? ' ' : c).ToArray()).Trim();
        return text.Length <= 200 ? text : throw new InvalidOperationException("Keep it under 200 characters.");
    }

    internal static string DeviceName(string agent) =>
        agent.Contains("iPhone") ? "iPhone" : agent.Contains("iPad") ? "iPad" : agent.Contains("Android") ? "Android" :
        agent.Contains("Windows") ? "Windows PC" : agent.Contains("Mac OS") ? "Mac" : agent.Contains("Linux") ? "Linux PC" : "Device";

    [GeneratedRegex(@"\A\.?[A-Za-z0-9_]{1,16}\z")]
    private static partial Regex PlayerName();

    /// <summary>The host's side, on the host's own panel only: who's on the list and what they may do.</summary>
    public void MapHost(WebApplication app)
    {
        mgr.People = people;
        var api = app.MapGroup("/api/people");
        api.MapGet("", () => new { list = people.View(), addresses = Addresses, problem = Problem, networks = Connections.FriendNetworks().Select(n => new { n.Name, n.Vpn }) });
        api.MapPost("", (PersonRequest r) => WebHost.Try(async () =>
        {
            var code = people.Add(r.Name, r.Role, r.Servers, r.Player);
            await ApplyAsync(); // so the link that's about to show already works
            return Results.Ok(new { code });
        }));
        api.MapPut("/{id}", (string id, PersonRequest r) => Now(() => people.Update(id, r.Name, r.Role, r.Servers, r.Player)));
        api.MapPost("/{id}/link", (string id) => WebHost.Try(() => Task.FromResult(Results.Ok(new { code = people.Link(id) }))));
        api.MapPost("/{id}/sign-out", (string id) => Now(() => people.SignOut(id)));
        api.MapDelete("/{id}", (string id) => Now(() => people.Remove(id)));
        api.MapPut("/home-wifi", (WifiRequest r) => WebHost.Try(async () => { people.AllowHomeWifi(r.On); await ApplyAsync(); return Results.Ok(); }));

        static Task<IResult> Now(Action f) => WebHost.Try(() => { f(); return Task.FromResult(Results.Ok()); });
    }

    sealed record PersonRequest(string? Name, string? Role, List<string>? Servers, string? Player);
    sealed record NightRequest(bool Coming);
    sealed record WifiRequest(bool On);
}
