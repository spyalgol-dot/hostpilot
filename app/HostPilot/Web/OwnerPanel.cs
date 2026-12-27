using System.Net;
using HostPilot.Core;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;

namespace HostPilot;

/// <summary>
/// The whole panel, opened from the owner's other computers: for a HostPilot that runs on a spare PC, or on a Linux one
/// without a screen. It listens only once the owner has made a link on the machine itself (Owners), only on addresses the
/// internet can't reach, and nobody gets further than the sign-in page without a key.
/// </summary>
public sealed class OwnerPanel(ServerManager mgr, Owners owners, PhonePanel phones, string webRoot, int port) : IAsyncDisposable
{
    public const string Cookie = "hostpilot-owner";

    readonly SemaphoreSlim _gate = new(1, 1);
    readonly CancellationTokenSource _stop = new();
    WebApplication? _app;
    List<Connections.Network> _on = [];
    DateTime _looked;

    /// <summary>Why it can't listen, in plain words, or null.</summary>
    public string? Problem { get; private set; }
    public List<PhonePanel.Address> Addresses => _on.Select(n => new PhonePanel.Address(n.Name, $"http://{n.Ip}:{port}/", n.Vpn)).ToList();

    public void Start()
    {
        owners.Changed += () => _ = ApplyAsync();
        _ = Task.Run(async () =>
        {
            try
            {
                while (true)
                {
                    // A link made on the command line has to work within seconds; networks change less often, and are slower to list.
                    if (owners.Any != (_app != null) || owners.Home && _on.All(n => n.Vpn) || DateTime.UtcNow - _looked > TimeSpan.FromSeconds(30))
                        try { await ApplyAsync(); }
                        catch (Exception e) when (!_stop.IsCancellationRequested) { Problem = e.Message; }
                    await Task.Delay(TimeSpan.FromSeconds(3), _stop.Token);
                }
            }
            catch (OperationCanceledException) { }
        });
    }

    public async Task ApplyAsync()
    {
        await _gate.WaitAsync();
        try
        {
            _looked = DateTime.UtcNow;
            var want = owners.Any && !_stop.IsCancellationRequested ? PhonePanel.Networks(owners.Home) : [];
            if (want.SequenceEqual(_on) && (_app != null || want.Count == 0)) return;
            await StopAsync();
            Problem = null;
            if (want.Count == 0) return;
            var app = WebHost.Build(mgr, port, webRoot, owners, want.Select(n => n.Ip).ToList());
            MapHost(app);
            phones.MapHost(app);
            try { await app.StartAsync(); }
            catch (Exception e) when (e is IOException or System.Net.Sockets.SocketException)
            {
                await app.DisposeAsync();
                Problem = $"Couldn't open port {port} for your other computer: {e.Message} HostPilot tries again every 30 seconds.";
                return;
            }
            (_app, _on) = (app, want);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Problem = e.Message; }
        finally { _gate.Release(); }
    }

    async Task StopAsync()
    {
        if (_app == null) return;
        try
        {
            using var soon = new CancellationTokenSource(TimeSpan.FromSeconds(2));
            try { await _app.StopAsync(soon.Token); }
            catch (OperationCanceledException) { } // a panel that's still open: the next line ends it
            finally { await _app.DisposeAsync(); }
        }
        finally { (_app, _on) = (null, []); } // only now: whoever reads Addresses is told what's really open
    }

    public async ValueTask DisposeAsync()
    {
        await _stop.CancelAsync();
        await _gate.WaitAsync();
        try { await StopAsync(); }
        finally { _gate.Release(); }
    }

    /// <summary>Which computers are in, and a link for another one. On the panel itself, wherever it's open.</summary>
    public void MapHost(WebApplication app)
    {
        var api = app.MapGroup("/api/owner");
        api.MapGet("", (HttpRequest r) => new
        {
            list = owners.View(r.Cookies[Cookie]), addresses = Addresses, problem = Problem, port, here = Here,
            networks = Connections.FriendNetworks().Select(n => new { n.Name, n.Vpn }),
        });
        api.MapPost("/link", () => WebHost.Try(async () =>
        {
            var code = Owners.NewLink();
            await ApplyAsync(); // so the link that's about to show already works
            return Results.Ok(new { code });
        }));
        api.MapPut("/home", (HomeRequest r) => Now(() => owners.AllowHome(r.On)));
        api.MapDelete("/{id}", (string id) => Now(() => owners.SignOut(id)));

        static Task<IResult> Now(Action f) => WebHost.Try(() => { f(); return Task.FromResult(Results.Ok()); });
    }

    static string Here => Environment.MachineName;
    sealed record HomeRequest(bool On);

    // ---------- the sign-in itself (WebHost.Build uses these) ----------

    /// <summary>All that someone who isn't signed in can see: the sign-in page and what it's drawn with.</summary>
    static readonly string[] Open = ["/owner.html", "/owner.js", "/style.css", "/phone.css", "/icon.png"];

    /// <summary>Lets the owner's computers through and nobody else.</summary>
    internal static Func<HttpContext, RequestDelegate, Task> Gate(Owners owners, bool fromAway) => async (ctx, next) =>
    {
        var path = ctx.Request.Path.Value ?? "/";
        var signIn = path == "/owner/in" && HttpMethods.IsPost(ctx.Request.Method);
        if (signIn && ctx.Features.Get<IHttpMaxRequestBodySizeFeature>() is { IsReadOnly: false } size) size.MaxRequestBodySize = 4096;
        if (owners.Knows(ctx.Request.Cookies[Cookie], From(ctx)) || Open.Contains(path) || signIn
            // The servers on this machine talk to HostPilot here, with keys of their own.
            || (!fromAway && (ctx.Request.Path.StartsWithSegments("/link") || ctx.Request.Path.StartsWithSegments("/skins") || ctx.Request.Path.StartsWithSegments("/bot-ai"))))
        {
            await next(ctx);
            return;
        }
        if (path is "/" or "/index.html" && HttpMethods.IsGet(ctx.Request.Method))
        {
            ctx.Response.Redirect("/owner.html");
            return;
        }
        ctx.Response.StatusCode = 401;
        ctx.Response.Headers["X-HostPilot-Door"] = "1"; // the panel goes back to the sign-in page
        await ctx.Response.WriteAsJsonAsync(new { error = "This computer is signed out. Make a new link on the PC that runs HostPilot." });
    };

    internal static void MapSignIn(WebApplication app, Owners owners) => app.MapPost("/owner/in", (HttpContext ctx, CodeRequest r) =>
    {
        if (owners.SignIn(r.Code, PhonePanel.DeviceName(ctx.Request.Headers.UserAgent.ToString()), From(ctx)) is not { } key)
            return Results.Json(new { error = "This link has been used, or it's more than an hour old. Make a new one." }, statusCode: 401);
        ctx.Response.Cookies.Append(Cookie, key, new CookieOptions
        {
            HttpOnly = true, SameSite = SameSiteMode.Strict, Path = "/", MaxAge = TimeSpan.FromDays(365), IsEssential = true,
        });
        return Results.Ok();
    });

    sealed record CodeRequest(string? Code);

    /// <summary>A panel that stays open is a connection that stays open: this ends it soon after its computer is signed out.</summary>
    internal static async Task WatchAsync(Owners owners, HttpContext ctx, CancellationTokenSource end)
    {
        try
        {
            while (owners.Knows(ctx.Request.Cookies[Cookie], From(ctx))) await Task.Delay(TimeSpan.FromSeconds(5), end.Token);
            await end.CancelAsync();
        }
        catch (OperationCanceledException) { }
    }

    static string From(HttpContext ctx) => ctx.Connection.RemoteIpAddress?.MapToIPv4().ToString() ?? "";
}
