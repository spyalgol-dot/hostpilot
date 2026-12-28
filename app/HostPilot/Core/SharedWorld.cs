using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace HostPilot.Core;

/// <summary>A start that waits for the host's own word. Allow says which one: "stale", "late", "offline" or "mods".</summary>
public sealed class AskHostException(string allow, string message) : InvalidOperationException(message)
{
    public string Allow => allow;
}

/// <summary>
/// One world, several PCs: whoever wants to play hosts it, and it's kept in a place the whole group can reach
/// (<see cref="ISharedStorage"/>). In that place:
/// <list type="bullet">
/// <item>files/ holds every file once, named by its SHA-256, so only what changed is sent, and half a file never counts.</item>
/// <item>versions/ holds one small list per saved state, written last. A version is never changed: a bad one can always be undone.</item>
/// <item>hosting/ holds a note from whoever is hosting, renewed every two minutes, so two PCs don't host at once.</item>
/// </list>
/// Nothing of the group's is ever overwritten: when two PCs did play on at the same time, both states are kept and the host picks.
/// </summary>
public sealed partial class SharedWorld
{
    public sealed record ModFile(string File, string Name, string Sha1);

    /// <summary>
    /// One saved state of the world. Replaces names everything it was built on, not just the one before: so cleaning up,
    /// or a sync app that delivers versions out of order, can't make an old version look like the newest again.
    /// </summary>
    public sealed record Version(int Format, string Id, List<string> Replaces, string By, string ById, DateTime At, string Mc, string Type, bool Cracked,
        Dictionary<string, string> Settings, List<ModFile> Mods, Dictionary<string, WorldFiles.Entry> Files)
    {
        public long Size => Files.Values.Sum(f => f.Size);
    }

    public sealed record Kept(Version Version, TimeSpan Age);
    /// <param name="Last">Null while hosting; afterwards the last version that PC saved.</param>
    public sealed record Host(string Id, string Name, DateTime Since, string? Address, TimeSpan Age, string? Last);
    sealed record Claim(string Id, string Name, DateTime Since, string? Address, string? Last = null);
    sealed record About(int Format, string Name);

    /// <summary>What this PC remembers (.hostpilot/shared.json). A bucket's key isn't here: see <see cref="SharedKeys"/>.</summary>
    internal sealed class Note
    {
        public string Name { get; set; } = "";
        /// <summary>This PC and its host, as the group sees them.</summary>
        public string MemberId { get; set; } = "";
        public string MyName { get; set; } = "";
        /// <summary>The shared world's own folder; null when it's in a bucket.</summary>
        public string? Folder { get; set; }
        public bool Synced { get; set; }
        /// <summary>The version this PC's world came from or was last saved as.</summary>
        public string? Base { get; set; }
        /// <summary>True from the moment this PC takes the world until it's safely back, also when the PC was switched off in between.</summary>
        public bool Hosting { get; set; }
        /// <summary>Both this PC and the group went on from the same point: the host has to pick.</summary>
        public bool Conflict { get; set; }
        public DateTime? Saved { get; set; }
        /// <summary>Files no version uses any more, and when this PC first saw that.</summary>
        public Dictionary<string, DateTime> Unused { get; set; } = [];
        public Dictionary<string, WorldFiles.Seen> Seen { get; set; } = [];
    }

    internal const int Format = 1, KeepVersions = 10, MaxReplaces = 200, MaxList = 80 << 20;
    /// <summary>A hosting note this old means that PC is off or lost its internet.</summary>
    internal static readonly TimeSpan Stale = TimeSpan.FromMinutes(15);
    static readonly TimeSpan SaveEvery = TimeSpan.FromMinutes(30), KeepUnused = TimeSpan.FromDays(3);
    /// <summary>How long to wait after leaving a hosting note before looking whether someone else left one too.</summary>
    internal static TimeSpan SettleSynced = TimeSpan.FromSeconds(8), SettleDirect = TimeSpan.FromSeconds(1);

    readonly ServerInstance _s;
    readonly Note _note;
    readonly ISharedStorage _store;
    readonly SemaphoreSlim _gate = new(1, 1);
    readonly HashSet<string> _allowed = [];
    CancellationTokenSource? _sending;
    DateTime _lastBeat, _lastSave = DateTime.UtcNow, _retryAt;
    bool _played;
    int _stoppedTicks, _ticking;

    public string Name => _note.Name;
    public string Where => _store.Where;
    /// <summary>What's happening right now ("Sending 12 changed files"), or null.</summary>
    public string? Busy { get; private set; }
    public string? Problem { get; private set; }
    /// <summary>The last start waits for the host's word on this ("stale", "offline", "mods").</summary>
    public string? Ask { get; private set; }
    public bool Conflict => _note.Conflict;
    public bool Hosting => _note.Hosting;

    static string NotePath(string serverDir) => Path.Combine(serverDir, ".hostpilot", "shared.json");
    string CacheDir => Path.Combine(_s.Dir, ".hostpilot", "shared-versions");
    string FetchDir => Path.Combine(_s.Dir, ".hostpilot", "shared-files");

    SharedWorld(ServerInstance s, Note note, ISharedStorage store) => (_s, _note, _store) = (s, note, store);

    /// <summary>The server's shared world, or null when it isn't shared.</summary>
    public static SharedWorld? Load(ServerInstance s)
    {
        if (Json.ReadOrSetAside<Note>(NotePath(s.Dir)) is not { } note || !MemberId().IsMatch(note.MemberId ?? "")) return null;
        try { return new SharedWorld(s, note, note.Folder != null ? new FolderStorage(note.Folder, note.Synced) : new BucketStorage(SharedKeys.Load(s.Id))); }
        catch (InvalidOperationException e)
        {
            s.AppendLog([$"[HostPilot] This server's shared world can't be opened: {e.Message}"]);
            return null;
        }
    }

    void Save() => Json.Write(NotePath(_s.Dir), _note);
    void Say(string line) => _s.AppendLog([$"[HostPilot] Shared world: {line}"]);

    void Note_(string? busy)
    {
        Busy = busy;
        _s.Push();
    }

    // ---------- who hosts ----------

    sealed record Me(string Name);
    static string MyNameFile => Path.Combine(Paths.Root, "shared", "me.json");

    /// <summary>The name this PC's host typed last time, so it doesn't have to be typed for every world.</summary>
    public static string? MyName => Json.ReadOrSetAside<Me>(MyNameFile)?.Name;

    internal static string Remember(string? myName)
    {
        myName = Clean(myName, 30) is { Length: > 0 } n ? n : "Someone";
        Json.Write(MyNameFile, new Me(myName));
        return myName;
    }

    static Note NewNote(string world, string? myName)
    {
        myName = Remember(myName);
        return new Note { Name = world, MyName = myName, MemberId = Convert.ToHexString(RandomNumberGenerator.GetBytes(8)).ToLowerInvariant() };
    }

    [GeneratedRegex("^[0-9a-f]{16}$")] private static partial Regex MemberId();
    [GeneratedRegex(@"^\d{17}-[0-9a-f]{6}$")] private static partial Regex VersionId();
    [GeneratedRegex(@"^[A-Za-z0-9.:\-]{1,253}$")] private static partial Regex AddressText();

    /// <summary>Text from someone else's PC, made fit to show: one short line without control characters.</summary>
    internal static string Clean(string? text, int max)
    {
        var t = new string((text ?? "").Where(c => !char.IsControl(c) && c != '§' && char.GetUnicodeCategory(c) != System.Globalization.UnicodeCategory.Format).ToArray()).Trim();
        return t.Length <= max ? t : t[..max];
    }

    internal static async Task<List<Host>> HostsAsync(ISharedStorage store, CancellationToken ct = default)
    {
        var hosts = new List<Host>();
        foreach (var i in (await store.ListAsync("hosting/", ct)).Take(200))
        {
            var id = Path.GetFileNameWithoutExtension(i.Key);
            if (!MemberId().IsMatch(id) || i.Key != $"hosting/{id}.json" || await store.ReadAsync(i.Key, 4096, ct) is not { } data) continue;
            Claim? c;
            try { c = JsonSerializer.Deserialize<Claim>(data, Json.Opts); }
            catch (JsonException) { c = null; } // half arrived: someone's there all the same
            hosts.Add(new Host(id, Clean(c?.Name, 30) is { Length: > 0 } n ? n : "Someone", c?.Since ?? DateTime.UtcNow,
                c?.Address != null && AddressText().IsMatch(c.Address) ? c.Address : null, i.Age, c?.Last != null && VersionId().IsMatch(c.Last) ? c.Last : null));
        }
        return hosts;
    }

    async Task<List<Host>> OthersAsync(CancellationToken ct) => (await HostsAsync(_store, ct)).Where(h => h.Id != _note.MemberId && h.Last == null).ToList();

    string MyKey => $"hosting/{_note.MemberId}.json";
    DateTime _since = DateTime.UtcNow;
    bool _claimed, _addressTold;

    async Task WriteClaimAsync(CancellationToken ct)
    {
        string? address = null;
        try { if (_s.IsRunning) address = await Connections.AddressAsync(_s); }
        catch (Exception e) when (e is not OperationCanceledException) { /* only a nicety for friends */ }
        _claimed = true;
        await _store.WriteAsync(MyKey, JsonSerializer.SerializeToUtf8Bytes(new Claim(_note.MemberId, _note.MyName, _since, address), Json.Opts), ct);
        _addressTold = address != null;
        _lastBeat = DateTime.UtcNow;
    }

    static string Ago(TimeSpan t) => t.TotalMinutes < 90 ? $"{Math.Max(1, (int)t.TotalMinutes)} minutes ago" : t.TotalHours < 48 ? $"{(int)t.TotalHours} hours ago" : $"{(int)t.TotalDays} days ago";

    static InvalidOperationException Taken(Host h) => new(
        $"{h.Name} is hosting this world right now{(h.Address != null ? $". Join at {h.Address}" : ", so join there")}, or start it here once {h.Name} has stopped.");

    /// <summary>
    /// Leaves this PC's hosting note, then looks for another. Two PCs that try at the same moment both see each other's
    /// note and both step back; each waits a different while and tries again.
    /// </summary>
    async Task TakeAsync(CancellationToken ct, bool alone = false)
    {
        if (_note.Hosting) // restarted, or this PC was switched off while it was hosting: did someone else take over since?
        {
            if ((await OthersAsync(ct)).FirstOrDefault(o => o.Age < Stale) is { } now) throw Taken(now);
            await WriteClaimAsync(ct);
            return;
        }
        for (var attempt = 1; ; attempt++)
        {
            var others = await OthersAsync(ct);
            if (others.FirstOrDefault(o => o.Age < Stale) is { } h && (attempt > 3 || attempt == 1))
                throw Taken(h);
            if (others.Count == 0 || others.All(o => o.Age >= Stale))
            {
                if (others.Count > 0 && !_allowed.Contains("stale"))
                    throw new AskHostException("stale", $"{others[0].Name}'s PC last answered {Ago(others.Min(o => o.Age))} and hadn't saved the world back. If {others[0].Name} is still playing, wait. " +
                                                        $"If you host now, whatever happened there since the last save stays on {others[0].Name}'s PC.");
                _since = DateTime.UtcNow;
                await WriteClaimAsync(ct);
                if (!alone) await Task.Delay(_store.Synced ? SettleSynced : SettleDirect, ct);
                if (!(await OthersAsync(ct)).Any(o => o.Age < Stale))
                {
                    foreach (var o in others) await _store.DeleteAsync($"hosting/{o.Id}.json", ct); // answered for: don't ask the next one
                    _note.Hosting = true;
                    Save();
                    return;
                }
                await _store.DeleteAsync(MyKey, ct);
            }
            await Task.Delay(RandomNumberGenerator.GetInt32(500, 4000), ct);
        }
    }

    async Task ReleaseAsync(CancellationToken ct)
    {
        if (!_note.Hosting && !_claimed) return;
        // Leaves behind which version it saved last: another PC can then tell when that hasn't reached it yet.
        if (_note.Base == null) await _store.DeleteAsync(MyKey, ct);
        else await _store.WriteAsync(MyKey, JsonSerializer.SerializeToUtf8Bytes(new Claim(_note.MemberId, _note.MyName, _since, null, _note.Base), Json.Opts), ct);
        _claimed = _note.Hosting = false;
        Save();
    }

    // ---------- versions ----------

    /// <summary>Reads a version list from the group's storage. It was written by another PC, so everything in it is checked.</summary>
    internal static Version ParseVersion(byte[] data, string id)
    {
        Version? v;
        try { v = JsonSerializer.Deserialize<Version>(data, Json.Opts); }
        catch (JsonException) { throw new IOException("A saved version of the shared world hasn't completely arrived yet. Try again in a few minutes."); }
        if (v is { Format: > Format }) throw new InvalidOperationException("Someone in the group uses a newer HostPilot. Update this one first.");
        if (v == null || v.Id != id || v.Files == null || v.Files.Values.Any(f => f == null) || v.Replaces == null || v.Replaces.Any(p => p == null || !VersionId().IsMatch(p))
            || string.IsNullOrEmpty(v.Mc) || !Regex.IsMatch(v.Mc, @"^[0-9a-zA-Z.\-]{1,30}$") || ServerTypes.Find(v.Type ?? "") == null)
            throw new InvalidOperationException("A saved version of the shared world is damaged. Nothing was changed.");
        WorldFiles.Check(v.Files);
        return v with
        {
            By = Clean(v.By, 30) is { Length: > 0 } by ? by : "Someone",
            Mods = (v.Mods ?? []).Where(m => m?.Sha1 != null && Regex.IsMatch(m.Sha1, "^[0-9a-f]{40}$")).Take(1000)
                .Select(m => new ModFile(Clean(m.File, 120), Clean(m.Name, 80), m.Sha1)).ToList(),
            Settings = GameSettings(v.Settings),
        };
    }

    internal static async Task<List<Kept>> VersionsAsync(ISharedStorage store, string? cache, CancellationToken ct = default)
    {
        var list = new List<Kept>();
        foreach (var i in await store.ListAsync("versions/", ct))
        {
            var id = Path.GetFileNameWithoutExtension(i.Key);
            if (!VersionId().IsMatch(id) || i.Key != $"versions/{id}.json") continue; // a sync app's "conflicted copy", or something else's file
            var mine = cache == null ? null : Path.Combine(cache, $"{id}.json");
            if (mine != null && File.Exists(mine))
                try
                {
                    list.Add(new Kept(ParseVersion(await File.ReadAllBytesAsync(mine, ct), id), i.Age));
                    continue;
                }
                catch (Exception e) when (e is IOException or InvalidOperationException) { File.Delete(mine); }
            if (await store.ReadAsync(i.Key, MaxList, ct) is not { } data) continue; // cleaned up since the list was made
            list.Add(new Kept(ParseVersion(data, id), i.Age));
            if (mine == null) continue;
            Directory.CreateDirectory(cache!);
            await File.WriteAllBytesAsync(mine + ".part", data, ct);
            Files.MoveOver(mine + ".part", mine);
        }
        return list.OrderBy(k => k.Age).ToList();
    }

    /// <summary>The versions nothing replaced yet: one, unless two PCs went on at the same time.</summary>
    internal static List<Kept> Newest(List<Kept> all)
    {
        var replaced = all.SelectMany(k => k.Version.Replaces).ToHashSet();
        return all.Where(k => !replaced.Contains(k.Version.Id)).ToList();
    }

    Version? Base()
    {
        var file = _note.Base == null ? null : Path.Combine(CacheDir, $"{_note.Base}.json");
        if (file == null || !File.Exists(file)) return null;
        try { return ParseVersion(File.ReadAllBytes(file), _note.Base!); }
        catch (Exception e) when (e is IOException or InvalidOperationException) { return null; }
    }

    static bool Same(IReadOnlyDictionary<string, WorldFiles.Seen> here, Version v) =>
        here.Count == v.Files.Count && here.All(f => v.Files.TryGetValue(f.Key, out var e) && e.Hash == f.Value.Hash);

    /// <summary>The world here as it is now. Files that look untouched since the last look aren't read again.</summary>
    Dictionary<string, WorldFiles.Seen> ReadHere(CancellationToken ct)
    {
        _note.Seen = WorldFiles.Read(WorldFiles.Scan(_s), _note.Seen, ct);
        Save();
        return _note.Seen;
    }

    // ---------- what travels besides the world ----------

    static readonly Dictionary<string, string> Allowed = new()
    {
        ["difficulty"] = "peaceful|easy|normal|hard", ["gamemode"] = "survival|creative|adventure|spectator", ["hardcore"] = "true|false", ["pvp"] = "true|false",
        ["allow-nether"] = "true|false", ["spawn-monsters"] = "true|false", ["force-gamemode"] = "true|false",
    };

    /// <summary>The few server settings that are part of how the world plays. Nothing about who may join, ops or ports travels.</summary>
    internal static Dictionary<string, string> GameSettings(IReadOnlyDictionary<string, string>? from) =>
        Allowed.Where(a => from != null && from.TryGetValue(a.Key, out var v) && v != null && a.Value.Split('|').Contains(v)).ToDictionary(a => a.Key, a => from![a.Key]);

    static bool Cracked(ServerInstance s) => s.Cracked;

    static List<ModFile> ModsHere(ServerInstance s) => Mods.List(s).Where(m => m.Enabled && !m.File.StartsWith("hostpilot-link-"))
        .Select(m => new ModFile(m.File, m.Name, m.Sha1)).ToList();

    /// <summary>Why this server can't take that version, or null.</summary>
    string? Unfit(Version v)
    {
        if (v.Mc != _s.Config.McVersion || v.Type != _s.Config.Loader)
            return $"The group plays this world on {ServerTypes.Get(v.Type).Name} {v.Mc}, and this server is {ServerTypes.Find(_s.Config.Loader)?.Name ?? _s.Config.Loader} {_s.Config.McVersion}. " +
                   "Get it again as a new server (Get a friend's world, on the left).";
        if (v.Cracked != Cracked(_s))
            return v.Cracked ? "The group's server lets TLauncher players in and this one doesn't, so everyone would lose their items here. Switch on \"Let TLauncher players in\" on the Friends page first."
                : "The group's server only lets in Minecraft accounts and this one also takes TLauncher players, so everyone would lose their items here. Switch off \"Let TLauncher players in\" on the Friends page first.";
        return null;
    }

    List<ModFile> Missing(Version v)
    {
        if (v.Mods.Count == 0) return [];
        var here = Mods.List(_s).Where(m => m.Enabled).Select(m => m.Sha1).ToHashSet();
        return v.Mods.Where(m => !here.Contains(m.Sha1)).ToList();
    }

    /// <summary>A server's world as it is now, with what another PC needs to host it the same way.</summary>
    internal static Version Describe(ServerInstance s, IReadOnlyDictionary<string, WorldFiles.Seen> world, string by, string byId)
    {
        var files = world.ToDictionary(f => f.Key, f => new WorldFiles.Entry(f.Value.Hash, f.Value.Size));
        WorldFiles.Check(files); // what the other PC would refuse, don't send
        return new Version(Format, $"{DateTime.UtcNow:yyyyMMddHHmmssfff}-{Convert.ToHexString(RandomNumberGenerator.GetBytes(3)).ToLowerInvariant()}", [], by, byId,
            DateTime.UtcNow, s.Config.McVersion, s.Config.Loader, Cracked(s), GameSettings(s.Props().All()), ModsHere(s), files);
    }

    internal static void UseSettings(ServerInstance s, Version v)
    {
        if (v.Settings.Count == 0) return;
        var props = s.Props();
        foreach (var (k, value) in v.Settings) props.Set(k, value);
        props.Save(Path.Combine(s.Dir, "server.properties"));
    }

    // ---------- getting and sending ----------

    async Task FetchAsync(Version v, IReadOnlyDictionary<string, WorldFiles.Seen> have, bool backUp, IProgress<string> log, CancellationToken ct)
    {
        var need = v.Files.Where(f => have.GetValueOrDefault(f.Key)?.Hash != f.Value.Hash).Select(f => f.Value).DistinctBy(e => e.Hash).ToList();
        Directory.CreateDirectory(FetchDir);
        var get = need.Where(e => !File.Exists(Path.Combine(FetchDir, e.Hash))).ToList(); // the rest arrived last time, before the internet dropped
        var bytes = get.Sum(e => e.Size);
        var free = new DriveInfo(Path.GetFullPath(_s.Dir)).AvailableFreeSpace;
        if (free < bytes + need.Sum(e => e.Size) + (512L << 20))
            throw new InvalidOperationException($"This PC's drive has {free >> 30} GB free, and getting this world needs about {(bytes + need.Sum(e => e.Size) >> 30) + 1} GB.");
        if (backUp)
        {
            log.Report("Backing up the world that's here first…");
            await Backups.CreateAsync(_s, "before-shared", null, ct);
        }
        await EachAsync(get, bytes, "Getting", async e =>
        {
            if (!await _store.DownloadAsync($"files/{e.Hash[..2]}/{e.Hash}", Path.Combine(FetchDir, e.Hash), e.Hash, e.Size, ct))
                throw new IOException($"Part of the world isn't in {_store.Where} yet{(_store.Synced ? ". Wait until your sync app has finished, then try again" : "")}. Nothing on this PC was changed.");
        }, log, ct);
        log.Report("Putting the world in place…");
        await Task.Run(() => WorldFiles.Swap(_s, v.Files, have, FetchDir), CancellationToken.None);
        _note.Base = v.Id; // first of all: from here on this PC has that version, whatever happens below
        _note.Conflict = false;
        Save();
        Files.TryDeleteFolder(FetchDir);
        UseSettings(_s, v);
        ReadHere(CancellationToken.None);
    }

    /// <summary>A few files at a time, telling the host how far it is.</summary>
    async Task EachAsync(List<WorldFiles.Entry> files, long bytes, string doing, Func<WorldFiles.Entry, Task> one, IProgress<string> log, CancellationToken ct)
    {
        if (files.Count == 0) return;
        long done = 0;
        var said = DateTime.UtcNow;
        string Text() => $"{doing} {files.Count} changed file{(files.Count == 1 ? "" : "s")}: {Interlocked.Read(ref done) >> 20} of {Math.Max(1, bytes >> 20)} MB";
        Note_(Text());
        log.Report(Text());
        await Parallel.ForEachAsync(files, new ParallelOptions { MaxDegreeOfParallelism = 4, CancellationToken = ct }, async (e, _) =>
        {
            await one(e);
            Interlocked.Add(ref done, e.Size);
            lock (_allowed)
            {
                if (DateTime.UtcNow - said < TimeSpan.FromSeconds(10)) return;
                said = DateTime.UtcNow;
            }
            Note_(Text());
            log.Report(Text());
        });
    }

    async Task<Dictionary<string, long>> StoredAsync(CancellationToken ct) =>
        (await _store.ListAsync("files/", ct)).GroupBy(i => Path.GetFileName(i.Key)).ToDictionary(g => g.Key, g => g.First().Size);

    /// <summary>Sends the files the group doesn't have, checks they're all there, and only then writes the version that uses them.</summary>
    async Task CommitAsync(Dictionary<string, WorldFiles.Seen> world, Func<string, string> file, List<Version> on, IProgress<string> log, CancellationToken ct)
    {
        var files = world.ToDictionary(f => f.Key, f => new WorldFiles.Entry(f.Value.Hash, f.Value.Size));
        WorldFiles.Check(files); // what the others would refuse, don't send
        var source = world.GroupBy(f => f.Value.Hash).ToDictionary(g => g.Key, g => g.First().Key);
        for (var round = 1; ; round++)
        {
            var there = await StoredAsync(ct);
            var send = files.Values.DistinctBy(e => e.Hash).Where(e => there.GetValueOrDefault(e.Hash, -1) != e.Size).ToList();
            if (send.Count == 0) break;
            if (round > 3) throw new IOException($"{_store.Where} didn't keep every file. Check that it isn't full.");
            await EachAsync(send, send.Sum(e => e.Size), "Sending", e => _store.UploadAsync($"files/{e.Hash[..2]}/{e.Hash}", file(source[e.Hash]), e.Hash, ct), log, ct);
        }
        var v = Describe(_s, world, _note.MyName, _note.MemberId) with
            { Replaces = on.Select(o => o.Id).Concat(on.SelectMany(o => o.Replaces)).Distinct().OrderDescending().Take(MaxReplaces).ToList() };
        var data = JsonSerializer.SerializeToUtf8Bytes(v, new JsonSerializerOptions(JsonSerializerDefaults.Web));
        Directory.CreateDirectory(CacheDir);
        await File.WriteAllBytesAsync(Path.Combine(CacheDir, $"{v.Id}.json"), data, ct);
        await _store.WriteAsync($"versions/{v.Id}.json", data, ct);
        _note.Base = v.Id;
        _note.Conflict = false;
        _note.Saved = DateTime.UtcNow;
        Save();
        _lastSave = DateTime.UtcNow;
        _played = false;
        log.Report($"Saved to {_store.Where}{(_store.Synced ? ". Keep this PC on until your sync app has finished uploading" : "")}.");
        try { await TidyAsync(ct); }
        catch (Exception e) when (e is IOException or HttpRequestException or InvalidOperationException) { /* only cleaning: the next save tries again */ }
    }

    /// <summary>Keeps the last ten versions and drops files none of them needs, but only after this PC has seen them unused for days.</summary>
    async Task TidyAsync(CancellationToken ct)
    {
        var all = await VersionsAsync(_store, CacheDir, ct);
        var newest = Newest(all).Select(k => k.Version.Id).ToHashSet();
        var drop = all.Skip(KeepVersions).Where(k => !newest.Contains(k.Version.Id)).Select(k => k.Version.Id).ToHashSet();
        foreach (var id in drop) await _store.DeleteAsync($"versions/{id}.json", ct);
        var used = all.Where(k => !drop.Contains(k.Version.Id)).SelectMany(k => k.Version.Files.Values.Select(f => f.Hash)).ToHashSet();
        var unused = (await _store.ListAsync("files/", ct)).Where(i => i.Age > KeepUnused && WorldFiles.IsHash(Path.GetFileName(i.Key)) && !used.Contains(Path.GetFileName(i.Key)))
            .ToDictionary(i => Path.GetFileName(i.Key));
        foreach (var h in _note.Unused.Keys.Where(h => !unused.ContainsKey(h)).ToList()) _note.Unused.Remove(h);
        foreach (var (hash, i) in unused)
            if (!_note.Unused.TryAdd(hash, DateTime.UtcNow) && DateTime.UtcNow - _note.Unused[hash] > KeepUnused)
            {
                await _store.DeleteAsync(i.Key, ct);
                _note.Unused.Remove(hash);
            }
        Save();
        foreach (var f in Directory.GetFiles(CacheDir, "*.json").Where(f => all.All(k => k.Version.Id != Path.GetFileNameWithoutExtension(f)) && Path.GetFileNameWithoutExtension(f) != _note.Base))
            File.Delete(f);
    }

    /// <summary>Saves what changed here as a new version. Never on top of something newer the group has: then the host picks.</summary>
    async Task SendStoppedAsync(IProgress<string> log, CancellationToken ct)
    {
        var here = await Task.Run(() => ReadHere(ct), ct);
        if (here.Count == 0 || (Base() is { } b && Same(here, b))) return;
        var newest = Newest(await VersionsAsync(_store, CacheDir, ct)).Select(k => k.Version).ToList();
        if (newest.Any(v => v.Id != _note.Base))
        {
            _note.Conflict = true;
            Save();
            Say("someone else played on in the meantime, so this PC's copy wasn't sent. Pick which one to go on with on the World page.");
            return;
        }
        var scan = WorldFiles.Scan(_s);
        await CommitAsync(here, path => scan[path].FullName, newest, log, ct);
    }

    /// <summary>A save while people play: the world stands still only while it's read, not while it's sent.</summary>
    async Task SendRunningAsync(IProgress<string> log, CancellationToken ct)
    {
        var temp = Path.Combine(_s.Dir, ".hostpilot", "shared-sending");
        var there = await StoredAsync(ct);
        Dictionary<string, WorldFiles.Seen> world;
        await _s.BackupGate.WaitAsync(ct);
        try
        {
            if (_s.State != ServerState.Running) return;
            try
            {
                await _s.SendAsync("save-off");
                await _s.SendAsync("save-all flush");
                world = await Task.Run(() =>
                {
                    if (Directory.Exists(temp)) Directory.Delete(temp, true);
                    Directory.CreateDirectory(temp);
                    var scan = WorldFiles.Scan(_s);
                    // While Minecraft has files open, Windows doesn't always update their times: read everything.
                    var now = WorldFiles.Read(scan, null, ct);
                    foreach (var (path, seen) in now.Where(f => !there.ContainsKey(f.Value.Hash)).DistinctBy(f => f.Value.Hash))
                        CopyShared(scan[path].FullName, Path.Combine(temp, seen.Hash));
                    return now;
                }, ct);
            }
            finally { await Backups.SaveOnAsync(_s); }
        }
        finally { _s.BackupGate.Release(); }
        try
        {
            var newest = Newest(await VersionsAsync(_store, CacheDir, ct)).Select(k => k.Version).ToList();
            if (newest.Any(v => v.Id != _note.Base))
            {
                _note.Conflict = true;
                Save();
                Problem = "Someone else saved this world while you're hosting it. Stop here soon, then pick which copy to go on with.";
                return;
            }
            // Copied above, or in storage already (then it's never opened).
            await CommitAsync(world, path => Path.Combine(temp, world[path].Hash), newest, log, ct);
        }
        finally { Files.TryDeleteFolder(temp); }
    }

    static void CopyShared(string from, string to)
    {
        using var f = new FileStream(from, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using var t = File.Create(to);
        f.CopyTo(t);
    }

    // ---------- around a start and a stop ----------

    sealed class Log(Action<string> to) : IProgress<string> { public void Report(string value) => to(value); }
    IProgress<string> ToConsole => new Log(Say);

    /// <summary>The host's word on what the last start asked about.</summary>
    public void Allow(string what)
    {
        if (what is "stale" or "late" or "offline" or "mods") _allowed.Add(what);
    }

    static bool Unreachable(Exception e) => e is IOException or HttpRequestException or UnauthorizedAccessException or TaskCanceledException;

    /// <summary>Before the server starts: make sure nobody else hosts, and that this PC has the group's newest world.</summary>
    public async Task BeforeStartAsync(CancellationToken ct = default)
    {
        await _gate.WaitAsync(ct);
        try
        {
            Ask = null;
            var again = _note.Hosting; // restarted, or picking up after a crash: this PC still has it
            try
            {
                if (_note.Conflict) throw new InvalidOperationException("This PC and the group each have play the other doesn't. Pick which one to go on with first, on the World page.");
                Note_("Checking who's hosting");
                await TakeAsync(ct);
                await GetNewestAsync(ToConsole, ct);
            }
            catch (AskHostException e)
            {
                Ask = e.Allow;
                if (!again) await ReleaseAsync(CancellationToken.None);
                throw;
            }
            catch (Exception e) when (Unreachable(e) && !ct.IsCancellationRequested)
            {
                // Restarting in the middle of hosting: a hiccup in the internet is no reason to stay down.
                if (!(again && DateTime.UtcNow - _lastBeat < TimeSpan.FromHours(1)) && !_allowed.Contains("offline"))
                {
                    if (!again)
                        try { await ReleaseAsync(CancellationToken.None); }
                        catch (Exception x) when (Unreachable(x)) // the note goes stale by itself
                        {
                            _claimed = _note.Hosting = false;
                            Save();
                        }
                    Ask = "offline";
                    throw new InvalidOperationException($"Couldn't reach the shared world, so HostPilot can't tell whether someone else is hosting it. {e.Message}");
                }
                Say("starting without reaching the group's storage. The world is saved there as soon as that works again.");
                _note.Hosting = true;
                Save();
            }
            catch (Exception) when (!again)
            {
                try { await ReleaseAsync(CancellationToken.None); }
                catch (Exception e) when (Unreachable(e)) { /* the note goes stale by itself */ }
                throw;
            }
            _allowed.Clear();
            Problem = null;
            _lastSave = DateTime.UtcNow;
        }
        finally
        {
            Note_(null);
            _gate.Release();
        }
    }

    async Task GetNewestAsync(IProgress<string> log, CancellationToken ct)
    {
        var all = await VersionsAsync(_store, CacheDir, ct);
        var newest = Newest(all);
        // Someone's PC says it saved a version that isn't here: the sync app is still bringing it.
        var known = all.Select(k => k.Version.Id).Concat(all.SelectMany(k => k.Version.Replaces)).ToHashSet();
        if (!_allowed.Contains("late") && (await HostsAsync(_store, ct)).FirstOrDefault(h => h.Last != null && !known.Contains(h.Last)
                && all.Any(k => string.CompareOrdinal(k.Version.Id, h.Last) < 0)) is { } ahead)
            throw new AskHostException("late", $"{ahead.Name} played on, and that hasn't arrived on this PC yet. Wait until your sync app has finished, then start again.");
        if (newest.Count > 1)
        {
            _note.Conflict = true;
            Save();
            throw new InvalidOperationException("Two people played on at the same time, so there are two newest copies. Pick which one to go on with, on the World page.");
        }
        if (newest.Count == 0 || newest[0].Version is not { } v || v.Id == _note.Base) return;
        if (Unfit(v) is { } why) throw new InvalidOperationException(why);
        var here = await Task.Run(() => ReadHere(ct), ct);
        if (here.Count > 0 && Same(here, v)) // it's here already, HostPilot was only closed before it could note that
        {
            _note.Base = v.Id;
            Save();
            UseSettings(_s, v);
            return;
        }
        if (here.Count > 0 && !(Base() is { } b && Same(here, b)))
        {
            _note.Conflict = true;
            Save();
            throw new InvalidOperationException("This PC and the group each have play the other doesn't. Pick which one to go on with first, on the World page.");
        }
        if (Missing(v) is { Count: > 0 } mods && !_allowed.Contains("mods"))
            throw new AskHostException("mods", $"The group added {mods.Count} mod{(mods.Count == 1 ? "" : "s")} this PC doesn't have: {string.Join(", ", mods.Take(5).Select(m => m.Name))}{(mods.Count > 5 ? "…" : "")}. " +
                                               "Get them first (on the World page), or blocks and items from them can disappear.");
        log.Report($"getting the newest world, saved by {v.By}.");
        try { await FetchAsync(v, here, backUp: false, log, ct); } // no backup: what's here is a version the group has
        catch (Exception e) when (Unreachable(e) && !ct.IsCancellationRequested)
        {
            throw new InvalidOperationException($"The newest world isn't completely here yet. {e.Message} Press Start to go on where it stopped.");
        }
    }

    /// <summary>After the server stopped for good: send what changed, then let the next one host.</summary>
    public async Task AfterStopAsync()
    {
        if (!_note.Hosting) return;
        IDisposable hold;
        try { hold = _s.Exclusive("sending the shared world"); }
        catch (InvalidOperationException) { return; } // started again, or a restore is busy: the minute check comes back to it
        using var stop = new CancellationTokenSource();
        await _gate.WaitAsync();
        _sending = stop;
        try
        {
            if (!_note.Hosting) return;
            await SendStoppedAsync(ToConsole, stop.Token);
            await ReleaseAsync(stop.Token);
            Problem = null;
            if (!_note.Conflict) Say("this PC is done hosting. Anyone in the group can start it now.");
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested) { Say("sending paused: the server is starting again here."); }
        catch (Exception e) when (Unreachable(e) || e is InvalidOperationException)
        {
            Problem = $"This PC's play isn't in the shared world yet, and HostPilot keeps trying. {e.Message}";
            _retryAt = DateTime.UtcNow.AddMinutes(5);
            Say(Problem);
        }
        finally
        {
            _sending = null;
            hold.Dispose();
            Note_(null);
            _gate.Release();
        }
    }

    /// <summary>The host starts the server again while its world is still being sent: that can wait, playing can't.</summary>
    public async Task PauseSendingAsync()
    {
        try { _sending?.Cancel(); }
        catch (ObjectDisposedException) { }
        for (var i = 0; i < 100 && _s.Work == "sending the shared world"; i++) await Task.Delay(100);
    }

    /// <summary>Every minute: renew the hosting note, save now and then, and finish what didn't work earlier.</summary>
    public async Task MinuteAsync()
    {
        if (!_note.Hosting || Interlocked.Exchange(ref _ticking, 1) == 1) return;
        try
        {
            var running = _s.State == ServerState.Running;
            _stoppedTicks = _s.State is ServerState.Stopped or ServerState.Crashed ? _stoppedTicks + 1 : 0;
            _played |= running && _s.Players.Count > 0;
            // Two minutes in a row: not in the few seconds between a crash and its restart.
            if (_stoppedTicks >= 2 && !_s.Changing && DateTime.UtcNow >= _retryAt) await AfterStopAsync();
            if (!_note.Hosting || DateTime.UtcNow - _lastBeat < TimeSpan.FromSeconds(110) && (_addressTold || !running)) return;
            try
            {
                var other = (await OthersAsync(default)).FirstOrDefault(o => o.Age < Stale);
                await WriteClaimAsync(default);
                if (other != null && running) Problem = $"{other.Name} started hosting this world too. Agree on one PC and stop the other; both copies are kept.";
                else if (running && DateTime.UtcNow - _lastSave > SaveEvery && _played && !_note.Conflict && await _gate.WaitAsync(0))
                    try { await SendRunningAsync(ToConsole, default); }
                    finally { Note_(null); _gate.Release(); }
                else if (running && !_note.Conflict) Problem = null;
            }
            catch (Exception e) when (Unreachable(e) || e is InvalidOperationException)
            {
                Problem = $"The shared world can't be reached right now, and HostPilot keeps trying. {e.Message}";
                _s.Push();
            }
        }
        finally { _ticking = 0; }
    }

    // ---------- the host's choices ----------

    async Task WhileStoppedAsync(string what, Func<Task> work)
    {
        using var hold = _s.Exclusive(what);
        await _gate.WaitAsync();
        var release = !_note.Hosting; // hosted before and not sent yet: if this fails too, that's still so
        Note_("Checking with the group");
        try
        {
            await work();
            Problem = null;
            Ask = null;
            release = true;
        }
        finally
        {
            try { if (release) await ReleaseAsync(default); }
            catch (Exception e) when (Unreachable(e)) { }
            Note_(null);
            _gate.Release();
        }
    }

    /// <summary>
    /// Goes on with one copy, for the whole group: "mine" is this PC's world, anything else is a version's ID (the
    /// group's newest, or an older one to undo a mistake). It becomes the newest version; the others stay in the list.
    /// </summary>
    public Task UseAsync(string which, IProgress<string> log) => WhileStoppedAsync("changing the shared world", async () =>
    {
        await TakeAsync(default);
        var all = await VersionsAsync(_store, CacheDir);
        var newest = Newest(all).Select(k => k.Version).ToList();
        if (which != "mine")
        {
            var v = all.FirstOrDefault(k => k.Version.Id == which)?.Version ?? throw new InvalidOperationException("That version has been cleaned up. Pick another.");
            if (Unfit(v) is { } why) throw new InvalidOperationException(why);
            var here = await Task.Run(() => ReadHere(default));
            await FetchAsync(v, here, backUp: here.Count > 0 && !(Base() is { } b && Same(here, b)), log, default);
            if (newest is [var only] && only.Id == which) return; // it already is the newest
        }
        else ReadHere(default);
        var scan = WorldFiles.Scan(_s);
        await CommitAsync(_note.Seen, path => scan[path].FullName, newest, log, default);
    });

    /// <summary>Sends this PC's world now, without starting it (after an import or a restore).</summary>
    /// <param name="alone">Nobody else can know this shared world yet, so there's no one to wait for.</param>
    public Task SendNowAsync(IProgress<string> log, bool alone = false) => WhileStoppedAsync("sending the shared world", async () =>
    {
        await TakeAsync(default, alone);
        await SendStoppedAsync(log, default);
        if (_note.Conflict) throw new InvalidOperationException("The group has newer play than this PC. Pick which one to go on with.");
    });

    /// <summary>Downloads the mods the group's newest version uses, from Modrinth. Returns the ones only a person can add.</summary>
    public async Task<List<string>> GetModsAsync(IProgress<string> log)
    {
        var left = new List<string>();
        await WhileStoppedAsync("getting the group's mods", async () =>
        {
            foreach (var k in Newest(await VersionsAsync(_store, CacheDir)))
            {
                if (Unfit(k.Version) is { } why) throw new InvalidOperationException(why);
                var missing = Missing(k.Version);
                var gone = await Mods.InstallExactAsync(_s, missing.Select(m => m.Sha1).ToList(), log);
                left.AddRange(missing.Where(m => gone.Contains(m.Sha1)).Select(m => m.Name));
            }
        });
        if (left.Count > 0) log.Report($"Not on Modrinth, so ask your friend for the file and add it on the Mods page: {string.Join(", ", left)}.");
        return left;
    }

    /// <summary>Everything the panel shows. Asks the storage, so it can take a moment.</summary>
    public async Task<object> StatusAsync(CancellationToken ct = default)
    {
        List<Kept> versions = [];
        List<Host> hosts = [];
        string? problem = null;
        try
        {
            versions = await VersionsAsync(_store, CacheDir, ct);
            hosts = await HostsAsync(_store, ct);
        }
        catch (Exception e) when (Unreachable(e) || e is InvalidOperationException) { problem = e.Message; }
        var newest = Newest(versions);
        var me = _note.MemberId;
        return new
        {
            Name, Where, _store.Synced, Kind = _note.Folder != null ? "folder" : "bucket", Busy, Problem = Problem ?? problem, Ask, Hosting, _note.Conflict, _note.Saved,
            Hosts = hosts.Where(h => h.Id != me && h.Last == null).Select(h => new { h.Name, h.Address, h.Since, Stale = h.Age >= Stale, Seen = Ago(h.Age) }),
            UpToDate = newest is [var one] && one.Version.Id == _note.Base,
            MissingMods = newest.Count == 1 && Unfit(newest[0].Version) == null ? Missing(newest[0].Version).Select(m => m.Name) : [],
            Versions = versions.Select(k => new
            {
                k.Version.Id, k.Version.By, Mine = k.Version.ById == me, k.Version.At, Size = k.Version.Size, k.Version.Mc,
                Newest = newest.Contains(k), Here = k.Version.Id == _note.Base,
            }),
        };
    }

    // ---------- starting, joining and leaving ----------

    const string Folder = "HostPilot shared worlds";

    static string Slug(string name) => Regex.Replace(name.ToLowerInvariant(), "[^a-z0-9]+", "-").Trim('-') is { Length: > 0 } s ? s[..Math.Min(s.Length, 40)].Trim('-') : "world";

    /// <summary>Puts a server's world in a place the group can reach. Exactly one of folder and keys is given.</summary>
    public static async Task ShareAsync(ServerInstance s, string? folder, BucketStorage.Keys? keys, string? myName, IProgress<string> log)
    {
        if (!s.IsMinecraft) throw new InvalidOperationException("Only Minecraft worlds can be shared for now.");
        if (s.Shared != null) throw new InvalidOperationException("This server's world is shared already.");
        if (!File.Exists(Path.Combine(s.WorldDir, "level.dat"))) throw new InvalidOperationException("This server has no world yet. Start it once, then share it.");
        var name = $"{Slug(s.Config.Name)}-{Convert.ToHexString(RandomNumberGenerator.GetBytes(3)).ToLowerInvariant()}";
        var note = NewNote(s.Config.Name, myName);
        if (folder != null)
        {
            folder = CleanFolder(folder);
            note.Folder = Path.Combine(folder, Folder, name);
            note.Synced = IsSynced(folder);
            await StartAsync(s, note, null, log);
        }
        else await StartAsync(s, note, (keys ?? throw new InvalidOperationException("Pick where the world is kept.")) with { Prefix = name }, log);
    }

    /// <summary>A shared drive on the network is the same for everyone at once; any other folder only reaches the group through a sync app.</summary>
    static bool IsSynced(string folder)
    {
        try { return !folder.StartsWith(@"\\") && new DriveInfo(Files.DriveOf(folder)!).DriveType != DriveType.Network; }
        catch (Exception e) when (e is IOException or ArgumentException) { return true; }
    }

    static bool Inside(string path, string parent) =>
        (Path.GetFullPath(path) + Path.DirectorySeparatorChar).StartsWith(Path.TrimEndingDirectorySeparator(Path.GetFullPath(parent)) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);

    static string CleanFolder(string folder)
    {
        folder = folder.Trim().Trim('"');
        if (!Path.IsPathFullyQualified(folder) || !Directory.Exists(folder)) throw new InvalidOperationException("That folder doesn't exist. Paste its full path, like C:\\Users\\you\\OneDrive\\Minecraft.");
        if (Inside(folder, Paths.Root)) throw new InvalidOperationException("Pick a folder outside HostPilot's own.");
        return Path.GetFullPath(folder);
    }

    static async Task StartAsync(ServerInstance s, Note note, BucketStorage.Keys? keys, IProgress<string> log)
    {
        ISharedStorage store;
        if (note.Folder != null)
        {
            Directory.CreateDirectory(note.Folder);
            store = new FolderStorage(note.Folder, note.Synced);
        }
        else store = new BucketStorage(keys!);
        log.Report("Checking that HostPilot can write there…");
        await store.WriteAsync("about.json", JsonSerializer.SerializeToUtf8Bytes(new About(Format, note.Name), Json.Opts));
        if (await store.ReadAsync("about.json", 4096) == null) throw new IOException("What was written there can't be read back.");
        if (keys != null) SharedKeys.Save(s.Id, keys);
        Json.Write(NotePath(s.Dir), note);
        s.Shared = new SharedWorld(s, note, store);
        await s.Shared.SendNowAsync(log, alone: true); // if this fails the server stays linked, and the host can press Send again
    }

    public sealed record Found(string? Folder, string? Code, string Name, string By, DateTime At, string Mc, string Type, bool Cracked, long Size, int Mods, bool Copy = false)
    {
        /// <summary>Straight from a friend's PC, and the turn to host comes with it (see <see cref="WorldTurn"/>).</summary>
        public bool Turns { get; init; }
        /// <summary>The server on this PC that has this world already, and gets it back.</summary>
        public string? Here { get; init; }
        /// <summary>This PC may have played on too, so taking the friend's world has to be asked first.</summary>
        public bool Both { get; init; }
    }

    /// <summary>The shared worlds in a folder, the one an invite code opens, or with neither every one in this PC's cloud folders.</summary>
    public static async Task<List<Found>> LookAsync(string? folder, string? code, CancellationToken ct = default)
    {
        if (WorldSend.IsCode(code)) return [WorldSend.Look(code!)];
        var found = new List<Found>();
        if (!string.IsNullOrWhiteSpace(code))
            return await PeekAsync(new BucketStorage(ReadCode(code)), null, code.Trim(), ct) is { } f ? [f] : throw new InvalidOperationException("That shared world is empty or gone. Ask your friend for a new code.");
        List<string> starts;
        if (!string.IsNullOrWhiteSpace(folder)) starts = [CleanFolder(folder)];
        else
        {
            starts = (await OtherPlaces.FindAsync()).Where(p => p.Kind == "cloud").Select(p => p.Path).ToList();
            // Google Drive keeps folders others shared (and you added to your own Drive) here, one per folder.
            starts.AddRange(starts.ToList().SelectMany(p => Subfolders(Path.Combine(Files.DriveOf(p)!, ".shortcut-targets-by-id"))));
        }
        // The folder a friend shared may be the one around it, the "HostPilot shared worlds" folder or the world's own.
        var places = starts.SelectMany(at => new[] { at }.Concat(Subfolders(at)).Concat(Subfolders(Path.Combine(at, Folder))).Concat(Subfolders(at).SelectMany(d => Subfolders(Path.Combine(d, Folder))))).Distinct();
        foreach (var dir in places.Where(d => File.Exists(Path.Combine(d, "about.json")) && Directory.Exists(Path.Combine(d, "versions"))).Take(20))
            if (await PeekAsync(new FolderStorage(dir, false), dir, null, ct) is { } w) found.Add(w);
        return found.Count > 0 ? found : throw new InvalidOperationException($"{(string.IsNullOrWhiteSpace(folder) ? "No shared world in this PC's cloud folders yet." : "No shared world in that folder yet.")} Ask your friend to share the folder called \"HostPilot shared worlds\", add it to your own drive, and wait until it has synced.");
    }

    static string[] Subfolders(string dir)
    {
        try { return Directory.Exists(dir) ? Directory.GetDirectories(dir) : []; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return []; }
    }

    static async Task<Found?> PeekAsync(ISharedStorage store, string? folder, string? code, CancellationToken ct)
    {
        if (Newest(await VersionsAsync(store, null, ct)).FirstOrDefault()?.Version is not { } v) return null;
        string? name = null;
        try { name = JsonSerializer.Deserialize<About>(await store.ReadAsync("about.json", 4096, ct) ?? [], Json.Opts)?.Name; }
        catch (JsonException) { }
        return new Found(folder, code, Clean(name, 60) is { Length: > 0 } n ? n : "Shared world", v.By, v.At, v.Mc, v.Type, v.Cracked, v.Size, v.Mods.Count);
    }

    public sealed record JoinRequest(string? Folder, string? Code, string? MyName, int RamMb, int Port, bool AllowCracked, bool AcceptEula, bool Replace = false);

    /// <summary>Makes a server on this PC for a shared world: the same type and version, the mods from Modrinth, then the world.</summary>
    public static async Task<string> JoinAsync(ServerManager mgr, JoinRequest r, IProgress<string> log)
    {
        if (WorldSend.IsCode(r.Code)) return await WorldSend.ReceiveAsync(mgr, r, log);
        var world = (await LookAsync(r.Folder, r.Code)).FirstOrDefault(f => r.Code != null || f.Folder == r.Folder) ?? throw new InvalidOperationException("That shared world isn't there any more.");
        if (world.Cracked && !r.AllowCracked) throw new InvalidOperationException("This world's server lets TLauncher players in without a Minecraft account. Tick the box to say that's fine.");
        if (mgr.All.Any(s => s.Shared is { } w && w.SameAs(r))) throw new InvalidOperationException("This PC already has a server for that shared world.");
        var dir = await Creator.CreateMinecraftAsync(new CreateRequest(world.Name, world.Mc, r.RamMb, r.Port, world.Cracked, r.AcceptEula, Optimize: false, world.Type), log);
        var s = mgr.Add(dir);
        var note = NewNote(world.Name, r.MyName);
        (note.Folder, note.Synced) = (world.Folder, world.Folder != null && IsSynced(world.Folder));
        if (world.Folder == null) SharedKeys.Save(s.Id, ReadCode(r.Code!));
        Json.Write(NotePath(dir), note);
        s.Shared = Load(s);
        s.Push();
        // From here on the server is there: anything that fails now is picked up by the next start.
        var shared = s.Shared!;
        try
        {
            await shared.GetModsAsync(log);
            shared._allowed.Add("mods"); // the ones it couldn't get are named above
            await shared.WhileStoppedAsync("getting the shared world", () => shared.GetNewestAsync(log, default));
        }
        catch (Exception e) when (Unreachable(e) || e is InvalidOperationException)
        {
            throw new InvalidOperationException($"The server is made, but its world isn't here yet. Press Start to try again. {e.Message}");
        }
        finally { shared._allowed.Clear(); }
        log.Report("Ready. Press Start to host it from this PC.");
        return s.Id;
    }

    bool SameAs(JoinRequest r) => r.Code == null ? _note.Folder != null && string.Equals(_note.Folder, r.Folder, StringComparison.OrdinalIgnoreCase)
        : _note.Folder == null && SharedKeys.Has(_s.Id) && SharedKeys.Load(_s.Id) is var k && ReadCode(r.Code) is var c && (k.Endpoint, k.Bucket, k.Prefix) == (c.Endpoint, c.Bucket, c.Prefix);

    /// <summary>Stops sharing on this PC. The world here stays, and so does the group's copy.</summary>
    public async Task LeaveAsync()
    {
        using var hold = _s.Exclusive("leaving the shared world");
        await _gate.WaitAsync();
        try
        {
            if (_note.Hosting && !_note.Conflict) throw new InvalidOperationException("This PC's last play hasn't been sent to the group yet. Press Send now first, or wait until it has.");
            try { await _store.DeleteAsync(MyKey); }
            catch (Exception e) when (Unreachable(e)) { /* the note goes stale by itself */ }
            _note.Hosting = _claimed = false; // a minute check that's waiting has nothing left to do
            foreach (var d in new[] { CacheDir, FetchDir }) Files.TryDeleteFolder(d);
            File.Delete(NotePath(_s.Dir));
            SharedKeys.Forget(_s.Id);
            _s.Shared = null;
            _s.Push();
        }
        finally { _gate.Release(); }
    }

    // ---------- invite codes (buckets) ----------

    const string CodeStart = "HPWORLD1-";
    sealed record CodeText(string E, string B, string K, string S, string P);

    /// <summary>What a friend pastes to open a bucket: it holds a key, so whoever has it can read and change the world.</summary>
    public string InviteCode(string? keyId, string? secret)
    {
        if (_note.Folder != null) throw new InvalidOperationException("Share the folder with your friend in the app that syncs it. No code is needed.");
        var k = SharedKeys.Load(_s.Id);
        if (!string.IsNullOrWhiteSpace(keyId) || !string.IsNullOrWhiteSpace(secret)) k = k with { KeyId = keyId?.Trim() ?? "", Secret = secret?.Trim() ?? "" };
        _ = new BucketStorage(k); // says what's wrong with it
        return CodeStart + Convert.ToBase64String(JsonSerializer.SerializeToUtf8Bytes(new CodeText(k.Endpoint, k.Bucket, k.KeyId, k.Secret, k.Prefix))).TrimEnd('=').Replace('+', '-').Replace('/', '_');
    }

    internal static BucketStorage.Keys ReadCode(string code)
    {
        var bad = new InvalidOperationException("That isn't a complete shared world code. Copy all of it, from HPWORLD1- to the end.");
        var t = Regex.Replace(code, @"\s", "");
        if (!t.StartsWith(CodeStart) || t.Length > 4000) throw bad;
        t = t[CodeStart.Length..].Replace('-', '+').Replace('_', '/');
        try
        {
            var c = JsonSerializer.Deserialize<CodeText>(Convert.FromBase64String(t.PadRight((t.Length + 3) / 4 * 4, '=')));
            return c is { E: not null, B: not null, K: not null, S: not null, P: not null } ? new(c.E, c.B, c.K, c.S, c.P) : throw bad;
        }
        catch (Exception e) when (e is FormatException or JsonException) { throw bad; }
    }
}

/// <summary>
/// Buckets' keys, outside the server folder (which gets backed up, zipped and shown on the Files page) and locked to this
/// Windows account.
/// </summary>
internal static class SharedKeys
{
    static string At(string serverId) => Path.Combine(Paths.Root, "shared", $"{serverId}.key");

    public static void Save(string serverId, BucketStorage.Keys keys) => PcSecret.Write(At(serverId), JsonSerializer.SerializeToUtf8Bytes(keys));

    public static bool Has(string serverId) => File.Exists(At(serverId));

    public static BucketStorage.Keys Load(string serverId)
    {
        try
        {
            return JsonSerializer.Deserialize<BucketStorage.Keys>(PcSecret.Read(At(serverId)))!;
        }
        catch (Exception e) when (e is IOException or CryptographicException or JsonException)
        {
            throw new InvalidOperationException("The key for the shared world's storage isn't on this PC any more.");
        }
    }

    /// <summary>Nothing to forget is fine: most PCs never shared a world and don't have the folder.</summary>
    public static void Forget(string serverId)
    {
        if (Has(serverId)) File.Delete(At(serverId));
    }
}
