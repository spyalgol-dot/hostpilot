using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace HostPilot.Core;

/// <summary>
/// Sends a server's world straight to a friend's HostPilot, with nothing in between: no account, no upload, no size limit.
/// The two PCs need one network they're both on (the same Wi-Fi, Tailscale, ZeroTier, Radmin). It takes three things:
/// <list type="bullet">
/// <item>the code, which says where this PC is and holds a one-time secret. It also names this PC's certificate, so the
/// friend knows it's really this PC and nobody on the way can read or change anything;</item>
/// <item>the host's yes to that friend, after seeing who asks;</item>
/// <item>the window staying open. Nothing listens before or after, and never on an address the internet can reach.</item>
/// </list>
/// On the wire, after TLS: the friend's hello, one line of JSON per answer, then the world's list, the hashes the friend
/// still needs, and those files one after another. A dropped connection goes on with the files that are still missing.
/// The world can also go over as a turn (<see cref="WorldTurn"/>): then this server doesn't start until it comes back, and
/// a world that comes back goes into the server it left, with only the changed files sent. After "done" the sender first
/// notes that the turn is gone, then says "yours", and the friend answers "got".
/// </summary>
public sealed class WorldSend : IDisposable
{
    internal sealed record Hello(string Secret, string Id, string Name);
    internal sealed record Answer(string State);
    /// <param name="A">Where this PC is, as ip:port. K: the secret. F: the certificate's SHA-256. The rest is only for showing.</param>
    internal sealed record CodeText(List<string> A, string K, string F, string N, string By, string M, string T, bool C, long S, int Mods)
    {
        /// <summary>Taking turns: which world this is, and the round the friend's turn will be.</summary>
        public string? W { get; init; }
        public int R { get; init; }
    }

    /// <summary>What the panel shows: "waiting", "asking", "sending", "dropped" or "sent".</summary>
    public sealed record View(string Code, string State, string? Who, string? From, long Done, long Total, bool Turns = false);

    // A turn has its own start: a HostPilot from before turns would take it for a copy to keep, and says it can't read it instead.
    const string CodeStart = "HPSEND1-", TurnStart = "HPSEND2-";
    static readonly TimeSpan Answering = TimeSpan.FromMinutes(10), Forget = TimeSpan.FromHours(2);
    internal static TimeSpan Quiet = TimeSpan.FromSeconds(45), Beat = TimeSpan.FromSeconds(5);
    /// <summary>Tests only: both ends are this PC.</summary>
    internal static bool AllowThisPc;

    readonly ServerInstance _s;
    readonly IDisposable _hold;
    readonly SharedWorld.Version _world;
    readonly byte[] _list;
    readonly Dictionary<string, (string file, long size)> _files;
    readonly byte[] _secret = RandomNumberGenerator.GetBytes(16);
    readonly X509Certificate2 _cert;
    readonly List<TcpListener> _listeners = [];
    readonly CancellationTokenSource _stop = new();
    readonly SemaphoreSlim _room = new(8);
    readonly object _gate = new();
    string? _friend;      // the hello Id of whoever asks or was let in
    bool _allowed;
    int _turn;            // which connection may say how it's going: the friend's newest
    TaskCompletionSource<bool>? _ask;
    DateTime _last = DateTime.UtcNow, _shown;
    readonly WorldTurn? _gives;  // the friend's turn, when that's what goes over
    string? _gave;               // who has it by now

    public View Now { get; private set; }

    WorldSend(ServerInstance s, IDisposable hold, SharedWorld.Version world, Dictionary<string, FileInfo> files, List<IPAddress> on, WorldTurn? gives)
    {
        (_s, _hold, _world, _cert, _gives) = (s, hold, world, NewCertificate(), gives);
        _list = JsonSerializer.SerializeToUtf8Bytes(world, new JsonSerializerOptions(JsonSerializerDefaults.Web));
        _files = world.Files.GroupBy(f => f.Value.Hash).ToDictionary(g => g.Key, g => (files[g.First().Key].FullName, g.First().Value.Size));
        foreach (var ip in on)
            try
            {
                var l = new TcpListener(ip, 0);
                l.Start(8);
                _listeners.Add(l);
            }
            catch (SocketException) { /* that network just went away: the others may do */ }
        if (_listeners.Count == 0) throw new InvalidOperationException("Windows didn't let HostPilot open a connection for your friend. Check that Tailscale (or the network you share) is on, then try again.");
        var code = new CodeText(_listeners.Select(l => l.LocalEndpoint.ToString()!).ToList(), Convert.ToBase64String(_secret), Convert.ToBase64String(SHA256.HashData(_cert.RawData)),
            s.Config.Name, world.By, world.Mc, world.Type, world.Cracked, world.Size, world.Mods.Count) { W = gives?.World, R = gives?.Round ?? 0 };
        Now = new View((gives != null ? TurnStart : CodeStart) + Url(JsonSerializer.SerializeToUtf8Bytes(code)), "waiting", null, null, 0, 0, gives != null);
    }

    static string Url(byte[] b) => Convert.ToBase64String(b).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    static X509Certificate2 NewCertificate()
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        using var made = new CertificateRequest("CN=HostPilot", key, HashAlgorithmName.SHA256).CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(2));
        return new X509Certificate2(made.Export(X509ContentType.Pfx), (string?)null, X509KeyStorageFlags.Exportable); // Windows can't serve a key that was never stored
    }

    // ---------- the sending side ----------

    /// <summary>Reads the world, then waits for a friend with the code. The server can't start until this is stopped.</summary>
    /// <param name="turns">The friend gets the turn to host with it, and this server waits until the world comes back.</param>
    public static async Task StartAsync(ServerInstance s, string? myName, IProgress<string> log, bool turns = false)
    {
        if (turns && s.Shared != null) throw new InvalidOperationException("This world is shared already, and everyone in the group takes turns with it. To pass it on without the storage, stop sharing it first.");
        if (turns && s.Turn is { Mine: false } theirs) throw new InvalidOperationException($"It's {theirs.Friend}'s turn with this world. Get it back first, or give away a copy.");
        if (!s.IsMinecraft) throw new InvalidOperationException("Only Minecraft worlds can be sent for now.");
        if (!File.Exists(Path.Combine(s.WorldDir, "level.dat"))) throw new InvalidOperationException("This server has no world yet. Start it once, then send it.");
        var on = AllowThisPc ? [IPAddress.Loopback] : Connections.FriendAddresses();
        if (on.Count == 0) throw new InvalidOperationException("This PC isn't on a network with your friend yet. Turn on Tailscale, ZeroTier or Radmin VPN (Setup & extras), or join the same Wi-Fi.");
        var hold = s.Exclusive("sending this world to a friend");
        try
        {
            log.Report("Reading the world…");
            var files = await Task.Run(() => WorldFiles.Scan(s));
            var read = await Task.Run(() => WorldFiles.Read(files, null));
            var send = new WorldSend(s, hold, SharedWorld.Describe(s, read, SharedWorld.Remember(myName), ""), files, on,
                !turns ? null : new WorldTurn(s.Turn?.World ?? Convert.ToHexString(RandomNumberGenerator.GetBytes(16)).ToLowerInvariant(), false, "", DateTime.UtcNow, (s.Turn?.Round ?? 0) + 1));
            s.Sending = send;
            foreach (var l in send._listeners) _ = send.AcceptAsync(l);
            _ = send.ForgetAsync();
            s.Push();
        }
        catch
        {
            hold.Dispose();
            throw;
        }
        log.Report("Ready. Send your friend the code from the World page.");
    }

    /// <summary>A forgotten window doesn't keep the server from starting forever.</summary>
    async Task ForgetAsync()
    {
        try { while (DateTime.UtcNow - _last < Forget) await Task.Delay(TimeSpan.FromMinutes(1), _stop.Token); }
        catch (OperationCanceledException) { return; }
        Dispose();
    }

    void Show(string state, string? who = null, string? from = null, long done = 0, long total = 0)
    {
        lock (_gate)
        {
            _last = DateTime.UtcNow;
            Now = new View(Now.Code, state, who, from, done, total, _gives != null);
        }
        _s.Push();
    }

    async Task AcceptAsync(TcpListener l)
    {
        while (!_stop.IsCancellationRequested)
            try
            {
                var c = await l.AcceptTcpClientAsync(_stop.Token);
                if (!await _room.WaitAsync(0)) { c.Dispose(); continue; }
                _ = Task.Run(async () =>
                {
                    try { using (c) await ServeAsync(c); }
                    catch (Exception e) when (Dropped(e) || e is AuthenticationException or JsonException or InvalidOperationException) { }
                    finally { _room.Release(); }
                });
            }
            catch (Exception e) when (e is OperationCanceledException or ObjectDisposedException) { return; }
            catch (SocketException) { if (!_stop.IsCancellationRequested) await Task.Delay(500); }
    }

    /// <summary>The host's answer to whoever is asking.</summary>
    public void Decide(bool yes)
    {
        lock (_gate)
        {
            if (_ask == null) throw new InvalidOperationException("Nobody is asking any more.");
            _ask.TrySetResult(yes);
        }
    }

    async Task ServeAsync(TcpClient c)
    {
        c.NoDelay = true;
        await using var tls = new SslStream(c.GetStream());
        using (var t = Limit(TimeSpan.FromSeconds(15), _stop.Token))
            await tls.AuthenticateAsServerAsync(new SslServerAuthenticationOptions { ServerCertificate = _cert }, t.Token);
        var hello = JsonSerializer.Deserialize<Hello>(await ReadBlockAsync(tls, 4096, _stop.Token));
        if (hello?.Secret == null || hello.Id == null || !Regex.IsMatch(hello.Id, "^[0-9a-f]{32}$")
            || !CryptographicOperations.FixedTimeEquals(System.Text.Encoding.ASCII.GetBytes(hello.Secret), System.Text.Encoding.ASCII.GetBytes(Convert.ToBase64String(_secret)))) return;
        var from = (c.Client.RemoteEndPoint as IPEndPoint)?.Address.ToString();
        var who = SharedWorld.Clean(hello.Name, 30) is { Length: > 0 } clean ? clean : "Someone";

        TaskCompletionSource<bool>? ask = null;
        lock (_gate)
        {
            if (_friend != hello.Id && Now.State == "dropped" && DateTime.UtcNow - _last > Answering) _friend = null; // isn't coming back
            if (_friend != hello.Id)
            {
                if (_gave != null && _gave != who) { } // the turn is gone: only that friend can come back for the last word
                else if (_friend == null || _gave == who)
                {
                    _friend = hello.Id;
                    _allowed = false;
                    ask = _ask = new(TaskCreationOptions.RunContinuationsAsynchronously);
                }
            }
            else if (!_allowed) ask = _ask ??= new(TaskCreationOptions.RunContinuationsAsynchronously); // came back while the host was still thinking
        }
        if (_friend != hello.Id)
        {
            await SayAsync(tls, "busy");
            return;
        }
        if (ask != null)
        {
            Show("asking", who, from);
            var until = DateTime.UtcNow + Answering;
            try
            {
                while (!ask.Task.IsCompleted && DateTime.UtcNow < until)
                {
                    await SayAsync(tls, "asking"); // also notices when the friend gave up
                    await Task.WhenAny(ask.Task, Task.Delay(Beat, _stop.Token));
                    _stop.Token.ThrowIfCancellationRequested();
                }
            }
            catch (Exception e) when (Dropped(e))
            {
                LetGo(hello.Id);
                throw;
            }
            if (!ask.Task.IsCompleted || !await ask.Task)
            {
                LetGo(hello.Id);
                await SayAsync(tls, "no");
                return;
            }
            lock (_gate) (_allowed, _ask) = (true, null);
        }

        await SayAsync(tls, "yes");
        var turn = Interlocked.Increment(ref _turn);
        long done = 0, total = 0;
        try
        {
            await WriteBlockAsync(tls, _list, _stop.Token);
            var want = JsonSerializer.Deserialize<List<string>>(await ReadBlockAsync(tls, SharedWorld.MaxList, _stop.Token, Answering)) ?? [];
            if (want.Any(h => h == null || !_files.ContainsKey(h))) throw new InvalidOperationException("asked for something that isn't in the world");
            total = want.Sum(h => _files[h].size);
            Show("sending", who, from, 0, total);
            var buffer = new byte[1 << 17];
            foreach (var h in want)
            {
                var (file, size) = _files[h];
                await using var f = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, 1, FileOptions.Asynchronous | FileOptions.SequentialScan);
                for (var left = size; left > 0;)
                {
                    var n = await f.ReadAsync(buffer.AsMemory(0, (int)Math.Min(buffer.Length, left)), _stop.Token);
                    if (n == 0) throw new IOException("the file got shorter");
                    using (var t = Limit(Quiet, _stop.Token)) await tls.WriteAsync(buffer.AsMemory(0, n), t.Token);
                    left -= n;
                    done += n;
                    if (DateTime.UtcNow - _shown < TimeSpan.FromSeconds(1)) continue;
                    _shown = DateTime.UtcNow;
                    Show("sending", who, from, done, total);
                }
            }
            using (var t = Limit(Quiet, _stop.Token)) await tls.FlushAsync(t.Token);
            if (JsonSerializer.Deserialize<Answer>(await ReadBlockAsync(tls, 4096, _stop.Token, Answering))?.State != "done") throw new IOException("the friend didn't get everything");
            if (_gives != null)
            {
                if (_gave == null) _s.SetTurn(_gives with { Friend = who, Since = DateTime.UtcNow });
                lock (_gate) _gave = who;
                await SayAsync(tls, "yours");
                if (JsonSerializer.Deserialize<Answer>(await ReadBlockAsync(tls, 4096, _stop.Token))?.State != "got") throw new IOException("the friend may not know it's their turn");
            }
        }
        catch (Exception e) when (!_stop.IsCancellationRequested && (Dropped(e) || e is JsonException or InvalidOperationException))
        {
            if (turn == _turn) Show("dropped", who, from, done, total); // the same friend may come back without asking again
            throw;
        }
        if (_gives != null)
        {
            Dispose(); // one turn, so one friend: the code is used up
            return;
        }
        LetGo(hello.Id, tell: false);
        Show("sent", who, from, total, total); // the code stays good for the next friend, who asks again
    }

    void LetGo(string id, bool tell = true)
    {
        lock (_gate)
        {
            if (_friend != id) return;
            (_friend, _allowed, _ask) = (null, false, null);
        }
        if (tell && !_stop.IsCancellationRequested) Show("waiting");
    }

    /// <summary>The host is done, or changed their mind: the code stops working and the server can start again.</summary>
    public void Dispose()
    {
        lock (_gate)
        {
            if (_stop.IsCancellationRequested) return;
            _stop.Cancel();
        }
        foreach (var l in _listeners) l.Stop();
        if (_s.Sending == this) _s.Sending = null;
        _hold.Dispose();
        _s.Push();
    }

    // ---------- taking turns ----------

    /// <summary>The way out when the friend's PC is gone: this PC goes on from the world as it was when it left.</summary>
    public static void TakeBack(ServerInstance s)
    {
        if (s.Turn is not { Mine: false }) throw new InvalidOperationException("It's this PC's turn already.");
        s.Sending?.Dispose();
        using (s.Exclusive("taking the world back")) s.SetTurn(s.Turn with { Mine = true, Taken = true, Since = DateTime.UtcNow });
    }

    /// <summary>From now on it's this PC's own world, like any other.</summary>
    public static void StopTurns(ServerInstance s)
    {
        if (s.Turn is { Mine: false } t) throw new InvalidOperationException($"It's {t.Friend}'s turn. Take the world back first.");
        s.Sending?.Dispose();
        s.SetTurn(null);
    }

    // ---------- the wire ----------

    internal static bool Dropped(Exception e) => e is IOException or SocketException or OperationCanceledException or ObjectDisposedException;

    static CancellationTokenSource Limit(TimeSpan t, CancellationToken ct)
    {
        var c = CancellationTokenSource.CreateLinkedTokenSource(ct);
        c.CancelAfter(t);
        return c;
    }

    static Task SayAsync(Stream s, string state) => WriteBlockAsync(s, JsonSerializer.SerializeToUtf8Bytes(new Answer(state)), default);

    /// <summary>Four bytes of length, then that many bytes.</summary>
    static async Task WriteBlockAsync(Stream s, byte[] data, CancellationToken ct)
    {
        using var t = Limit(Quiet + TimeSpan.FromMinutes(data.Length >> 20), ct);
        await s.WriteAsync(BitConverter.GetBytes(IPAddress.HostToNetworkOrder(data.Length)), t.Token);
        await s.WriteAsync(data, t.Token);
        await s.FlushAsync(t.Token);
    }

    static async Task<byte[]> ReadBlockAsync(Stream s, int max, CancellationToken ct, TimeSpan? wait = null)
    {
        var head = new byte[4];
        using (var t = Limit(wait ?? Quiet, ct)) await s.ReadExactlyAsync(head, t.Token);
        var length = IPAddress.NetworkToHostOrder(BitConverter.ToInt32(head));
        if (length < 0 || length > max) throw new IOException("Something else answered.");
        var all = new MemoryStream(); // grows with what really arrives, not with what the other side claims
        var buffer = new byte[Math.Min(length, 1 << 17)];
        while (all.Length < length)
        {
            using var t = Limit(Quiet, ct);
            var n = await s.ReadAsync(buffer.AsMemory(0, (int)Math.Min(buffer.Length, length - all.Length)), t.Token);
            if (n == 0) throw new EndOfStreamException();
            all.Write(buffer, 0, n);
        }
        return all.ToArray();
    }

    // ---------- the receiving side ----------

    public static bool IsCode(string? code) => code?.Trim() is { } c && (c.StartsWith(CodeStart, StringComparison.Ordinal) || c.StartsWith(TurnStart, StringComparison.Ordinal));

    internal static CodeText ReadCode(string code)
    {
        var bad = new InvalidOperationException("That isn't a complete code. Copy all of it, from HPSEND to the end.");
        var t = Regex.Replace(code, @"\s", "");
        if (!IsCode(t) || t.Length > 4000) throw bad;
        var turns = t.StartsWith(TurnStart, StringComparison.Ordinal);
        t = t[CodeStart.Length..].Replace('-', '+').Replace('_', '/');
        try
        {
            var c = JsonSerializer.Deserialize<CodeText>(Convert.FromBase64String(t.PadRight((t.Length + 3) / 4 * 4, '=')));
            return c is { A.Count: > 0 and <= 16, K: not null, F: not null, M: not null, T: not null } && Convert.FromBase64String(c.F).Length == 32 && ServerTypes.Find(c.T) != null
                && (turns ? WorldTurn.IsWorld(c.W) && c.R is > 0 and < 1_000_000 : c.W == null) ? c : throw bad;
        }
        catch (Exception e) when (e is FormatException or JsonException) { throw bad; }
    }

    /// <summary>What a code says about the world, before anything is asked or downloaded.</summary>
    public static SharedWorld.Found Look(string code, ServerManager? mgr = null)
    {
        var c = ReadCode(code);
        var here = Home(mgr, c);
        return new(null, code.Trim(), Named(c.N), SharedWorld.Clean(c.By, 30) is { Length: > 0 } by ? by : "Someone", DateTime.UtcNow, SharedWorld.Clean(c.M, 30), c.T, c.C, Math.Max(0, c.S), Math.Max(0, c.Mods), Copy: true)
            { Turns = c.W != null, Here = here?.Config.Name, Both = here != null && Both(here, c) };
    }

    /// <summary>The server on this PC a turn comes back to.</summary>
    static ServerInstance? Home(ServerManager? mgr, CodeText c) => c.W == null ? null : mgr?.All.FirstOrDefault(s => s.Turn?.World == c.W);
    /// <summary>What's here isn't simply the older one: this PC took the world back, or got it from someone else since.</summary>
    static bool Both(ServerInstance s, CodeText c) => s.Turn is { } t && (t.Mine || c.R <= t.Round);

    static string Named(string? n) => SharedWorld.Clean(n, 60) is { Length: > 0 } clean ? clean : "A friend's world";
    static string Receiving => Path.Combine(Paths.Root, "receiving");
    internal static string Into(CodeText c) => Path.Combine(Receiving, Convert.ToHexString(Convert.FromBase64String(c.F))[..24].ToLowerInvariant());
    static string Receipt(string dir) => Path.Combine(dir, "arrived.json");

    /// <summary>
    /// Gets the world a friend sends into a new server of the same kind. A copy is this PC's own from then on. A turn that
    /// comes back goes into the server it left.
    /// </summary>
    public static async Task<string> ReceiveAsync(ServerManager mgr, SharedWorld.JoinRequest r, IProgress<string> log)
    {
        var code = ReadCode(r.Code!);
        if (Home(mgr, code) is { } here) return await BackAsync(here, code, r, log);
        if (code.C && !r.AllowCracked) throw new InvalidOperationException("This world's server lets TLauncher players in without a Minecraft account. Tick the box to say that's fine.");
        if (!r.AcceptEula) throw new InvalidOperationException("Accept the Minecraft EULA first.");
        var dir = Into(code);
        var world = await DownloadAsync(code, SharedWorld.Remember(r.MyName), dir, log);

        var made = await Creator.CreateMinecraftAsync(new CreateRequest(Named(code.N), world.Mc, r.RamMb, r.Port, world.Cracked, true, Optimize: false, world.Type), log);
        var s = mgr.Add(made);
        // Not to be started before the world is in it. If that fails, the same code finds this server and goes on.
        if (code.W != null) s.SetTurn(new WorldTurn(code.W, false, world.By, DateTime.UtcNow, code.R - 1));
        log.Report("Putting the world in place…");
        await Task.Run(() => Place(s, world, dir));
        if (code.W != null) s.SetTurn(s.Turn! with { Mine = true, Round = code.R });
        var gone = await Mods.InstallExactAsync(s, world.Mods.Select(m => m.Sha1).ToList(), log);
        if (gone.Count > 0) log.Report($"Not on Modrinth, so ask your friend for the file and add it on the Mods page before you start: {string.Join(", ", world.Mods.Where(m => gone.Contains(m.Sha1)).Select(m => m.Name))}.");
        s.Push();
        log.Report(code.W != null ? $"Ready, and it's your turn. When you're done, send it back from the World page, so {world.By} can go on."
            : "Ready. This copy is yours: what you build here stays on this PC.");
        return s.Id;
    }

    internal static void Place(ServerInstance s, SharedWorld.Version world, string dir)
    {
        using (s.Exclusive("getting the world"))
        {
            WorldFiles.Swap(s, world.Files, WorldFiles.Read(WorldFiles.Scan(s), null), dir);
            SharedWorld.UseSettings(s, world);
        }
        Files.TryDeleteFolder(dir);
    }

    /// <summary>The world comes back: the server it left gets the friend's version, after a backup, and it's this PC's turn again.</summary>
    internal static async Task<string> BackAsync(ServerInstance s, CodeText code, SharedWorld.JoinRequest r, IProgress<string> log)
    {
        var from = SharedWorld.Clean(code.By, 30) is { Length: > 0 } n ? n : "Your friend";
        if (Both(s, code) && !r.Replace) throw new InvalidOperationException($"{s.Config.Name} was played on from this PC too, so there are two versions of this world. Say that {from}'s should take the place of the one here first.");
        if (code.M != s.Config.McVersion || code.T != s.Config.Loader)
            throw new InvalidOperationException($"{from} plays this world on {ServerTypes.Get(code.T).Name} {SharedWorld.Clean(code.M, 30)}, and {s.Config.Name} is {ServerTypes.Find(s.Config.Loader)?.Name ?? s.Config.Loader} {s.Config.McVersion}. Change its version in Settings first, then get the world again.");
        if (code.C != s.Cracked)
            throw new InvalidOperationException($"Only one of the two servers lets TLauncher players in, so everyone would lose their items here. Set {s.Config.Name} the same as {from}'s on the Friends page first.");
        var dir = Into(code);
        SharedWorld.Version world;
        using (s.Exclusive("getting this world back"))
        {
            log.Report("Reading the world that's here…");
            var have = await Task.Run(() => WorldFiles.Read(WorldFiles.Scan(s), null));
            // Backed up while the friend still has the turn: if there's no room for it, nothing has changed for anyone.
            world = await DownloadAsync(code, SharedWorld.Remember(string.IsNullOrWhiteSpace(r.MyName) ? SharedWorld.MyName : r.MyName), dir, log, have: have, before: async () =>
            {
                if (have.Count == 0) return;
                log.Report("Backing up the world that's here first…");
                await Backups.CreateAsync(s, "before-shared", null, default);
            });
            log.Report("Putting the world in place…");
            await Task.Run(() => WorldFiles.Swap(s, world.Files, have, dir));
            SharedWorld.UseSettings(s, world);
            s.SetTurn(new WorldTurn(code.W!, true, world.By, DateTime.UtcNow, Math.Max(code.R, s.Turn?.Round ?? 0)));
        }
        Files.TryDeleteFolder(dir);
        var mods = Mods.List(s).Where(m => m.Enabled).Select(m => m.Sha1).ToHashSet();
        var missing = world.Mods.Where(m => !mods.Contains(m.Sha1)).ToList();
        var gone = missing.Count == 0 ? [] : await Mods.InstallExactAsync(s, missing.Select(m => m.Sha1).ToList(), log);
        if (gone.Count > 0) log.Report($"Not on Modrinth, so ask your friend for the file and add it on the Mods page before you start: {string.Join(", ", missing.Where(m => gone.Contains(m.Sha1)).Select(m => m.Name))}.");
        s.Push();
        log.Report($"{s.Config.Name} has what {world.By} built, and it's your turn again.");
        return s.Id;
    }

    /// <summary>
    /// Asks, waits for the friend's yes and downloads into dir until every file is there and matches its checksum. What
    /// arrived stays, so after a drop (or a new try with the same code) only the rest is sent.
    /// </summary>
    internal static async Task<SharedWorld.Version> DownloadAsync(CodeText code, string myName, string dir, IProgress<string> log, TimeSpan? retryFor = null,
        IReadOnlyDictionary<string, WorldFiles.Seen>? have = null, Func<Task>? before = null)
    {
        if (Directory.Exists(Receiving)) // half a world nobody came back for. One that came with the turn is the newest there is, so it stays longer
            foreach (var old in Directory.GetDirectories(Receiving).Where(d => d != dir && Directory.GetLastWriteTimeUtc(d) < DateTime.UtcNow.AddDays(File.Exists(Receipt(d)) ? -60 : -3))) Files.TryDeleteFolder(old);
        if (File.Exists(Receipt(dir))) // it all came last time, and putting it in place went wrong
        {
            if (before != null) await before();
            return Parse(await File.ReadAllBytesAsync(Receipt(dir)));
        }
        Directory.CreateDirectory(dir);
        var id = Convert.ToHexString(RandomNumberGenerator.GetBytes(16)).ToLowerInvariant();
        var (moved, tries) = (DateTime.UtcNow, 0);
        async Task Ready()
        {
            if (before != null) await before();
            (before, moved) = (null, DateTime.UtcNow); // once is enough, also after a drop
        }
        while (true)
            try { return await OnceAsync(code, new Hello(code.K, id, myName), dir, log, () => (moved, tries) = (DateTime.UtcNow, 1), have, Ready); }
            catch (Exception e) when (Dropped(e) || e is AuthenticationException)
            {
                if (tries == 0 || DateTime.UtcNow - moved > (retryFor ?? TimeSpan.FromMinutes(10))) // never got through, or not any more
                    throw new InvalidOperationException(tries == 0
                        ? $"Can't reach {Whose(code)}. You both need to be on the same network: Tailscale (with that PC shared to you), ZeroTier, Radmin VPN or the same Wi-Fi. Ask them to keep the World page's sending window open, and to press Allow if Windows asks about HostPilot."
                        : $"The connection to {Whose(code)} dropped and didn't come back. Press Get it with the same code to go on where it stopped.");
                if (tries++ == 1) log.Report("The connection dropped. Trying again…");
                await Task.Delay(TimeSpan.FromSeconds(Math.Min(10, tries)));
            }
    }

    static string Whose(CodeText c) => SharedWorld.Clean(c.By, 30) is { Length: > 0 } n ? $"{n}'s PC" : "your friend's PC";

    static async Task<SslStream> ConnectAsync(CodeText code)
    {
        // Only ever a PC on a network of friends: a code can't make HostPilot call an address on the internet.
        var to = code.A.Select(a => IPEndPoint.TryParse(a ?? "", out var p) && (AllowThisPc || Connections.IsFriendAddress(p.Address)) ? p : null).OfType<IPEndPoint>().ToList();
        if (to.Count == 0) throw new InvalidOperationException("That code doesn't lead to a PC on a network you share.");
        using var give = new CancellationTokenSource(TimeSpan.FromSeconds(12));
        var tries = to.Select(async p =>
        {
            var c = new TcpClient(AddressFamily.InterNetwork) { NoDelay = true };
            SslStream? tls = null;
            try
            {
                await c.ConnectAsync(p, give.Token);
                tls = new SslStream(c.GetStream(), false, (_, cert, _, _) => cert != null && CryptographicOperations.FixedTimeEquals(SHA256.HashData(cert.GetRawCertData()), Convert.FromBase64String(code.F)));
                await tls.AuthenticateAsClientAsync(new SslClientAuthenticationOptions { TargetHost = "HostPilot" }, give.Token);
                return tls;
            }
            catch
            {
                if (tls != null) await tls.DisposeAsync();
                c.Dispose();
                throw;
            }
        }).ToList();
        SslStream? first = null;
        Exception? why = null;
        while (tries.Count > 0)
        {
            var t = await Task.WhenAny(tries);
            tries.Remove(t);
            if (t.IsCompletedSuccessfully)
            {
                if (first == null)
                {
                    first = t.Result;
                    give.Cancel();
                }
                else await t.Result.DisposeAsync();
            }
            else why = t.Exception?.InnerException;
        }
        return first ?? throw new IOException("No answer.", why);
    }

    static SharedWorld.Version Parse(byte[] list) => SharedWorld.ParseVersion(list, JsonDocument.Parse(list).RootElement.GetProperty("id").GetString() ?? "");

    static async Task<SharedWorld.Version> OnceAsync(CodeText code, Hello hello, string dir, IProgress<string> log, Action moved, IReadOnlyDictionary<string, WorldFiles.Seen>? have, Func<Task> ready)
    {
        await using var tls = await ConnectAsync(code);
        await WriteBlockAsync(tls, JsonSerializer.SerializeToUtf8Bytes(hello), default);
        for (var told = false; ;)
        {
            var state = JsonSerializer.Deserialize<Answer>(await ReadBlockAsync(tls, 4096, default))?.State;
            moved();
            if (state == "yes") break;
            if (state == "busy") throw new InvalidOperationException($"{Whose(code)} is busy with someone else. Try again when that's done.");
            if (state != "asking") throw new InvalidOperationException("Your friend said no, or didn't answer.");
            if (!told) log.Report($"Connected. Waiting for a yes on {Whose(code)}…");
            told = true;
        }
        SharedWorld.Version world;
        var list = await ReadBlockAsync(tls, SharedWorld.MaxList, default);
        try { world = Parse(list); }
        catch (Exception e) when (e is JsonException or KeyNotFoundException) { throw new InvalidOperationException("That PC sent a list HostPilot can't read. Nothing was changed."); }
        if (world.Mc != code.M || world.Type != code.T) throw new InvalidOperationException("That PC sent another world than the code names. Nothing was changed.");
        if (world.Cracked && !code.C) throw new InvalidOperationException("This world's server lets TLauncher players in without a Minecraft account, and the code didn't say so. Nothing was changed.");

        var changed = world.Files.Where(f => have?.GetValueOrDefault(f.Key)?.Hash != f.Value.Hash).Select(f => f.Value).ToList(); // the rest is here already
        var want = changed.DistinctBy(f => f.Hash).Where(f => !File.Exists(Path.Combine(dir, f.Hash))).ToList();
        var total = want.Sum(f => f.Size);
        var room = new DriveInfo(Path.GetFullPath(dir)).AvailableFreeSpace;
        var grown = changed.Sum(f => f.Size);
        if (room < total + grown + (1L << 30)) // the files, then the world made of them, then Minecraft
            throw new InvalidOperationException($"This PC's drive has {room >> 30} GB free, and getting this world needs about {(total + grown >> 30) + 2} GB.");
        await WriteBlockAsync(tls, JsonSerializer.SerializeToUtf8Bytes(want.Select(f => f.Hash)), default);
        long done = 0;
        var said = DateTime.UtcNow;
        log.Report($"Getting {want.Count} files, {Math.Max(1, total >> 20)} MB…");
        var buffer = new byte[1 << 17];
        foreach (var f in want)
        {
            var part = Path.Combine(dir, f.Hash + ".part");
            using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            await using (var file = new FileStream(part, FileMode.Create, FileAccess.Write, FileShare.None, 1, FileOptions.Asynchronous))
                for (var left = f.Size; left > 0;)
                {
                    int n;
                    using (var t = Limit(Quiet, default)) n = await tls.ReadAsync(buffer.AsMemory(0, (int)Math.Min(buffer.Length, left)), t.Token);
                    if (n == 0) throw new EndOfStreamException();
                    sha.AppendData(buffer, 0, n);
                    await file.WriteAsync(buffer.AsMemory(0, n));
                    left -= n;
                    done += n;
                    moved();
                    if (DateTime.UtcNow - said < TimeSpan.FromSeconds(5)) continue;
                    said = DateTime.UtcNow;
                    log.Report($"{done >> 20} of {Math.Max(1, total >> 20)} MB");
                }
            if (Convert.ToHexString(sha.GetHashAndReset()).ToLowerInvariant() != f.Hash)
            {
                File.Delete(part);
                throw new InvalidOperationException("A file arrived different from what your friend's PC listed, so nothing was changed. Ask them to stop sending, start again and give you the new code.");
            }
            Files.MoveOver(part, Path.Combine(dir, f.Hash));
        }
        await ready();
        await SayAsync(tls, "done");
        if (code.W == null) return world;

        if (JsonSerializer.Deserialize<Answer>(await ReadBlockAsync(tls, 4096, default))?.State != "yours") throw new IOException("the friend's PC didn't give the turn");
        await File.WriteAllBytesAsync(Receipt(dir) + ".part", list); // from here on the turn is this PC's, whatever happens next
        Files.MoveOver(Receipt(dir) + ".part", Receipt(dir));
        try { await SayAsync(tls, "got"); }
        catch (Exception e) when (Dropped(e)) { } // the friend's PC gave it away already, and says so there
        return world;
    }
}
