using System.Globalization;
using System.IO.Compression;
using System.Numerics;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace HostPilot.Core;

/// <summary>What one stack says about its own look: another model, a number or text a resource pack picks by, a dye.</summary>
public sealed record ItemLook(string? Model = null, float? Number = null, string? Text = null, bool Flag = false, uint? Dye = null);

/// <summary>
/// Every item of one server: its names and its pictures, from the game, the mods that are switched on and the server's
/// resource pack, the later ones on top like in the game. Follows an item to its model, the model to its parents and those
/// to their textures, across mods, in the old (models/item) and the new (items) way of writing it.
/// Only read by one request at a time: a zip can't be read by two at once.
/// </summary>
public sealed class ItemArt : IDisposable
{
    /// <summary>A mod as the panel shows it: its name and whether it brought a picture of its own.</summary>
    public sealed record Mod(string Name, string? Icon);
    public sealed record Item(string Id, string Name, bool Block);

    readonly List<ZipArchive> _zips = [];
    readonly Dictionary<string, ZipArchiveEntry> _files = new(StringComparer.Ordinal);
    readonly Dictionary<string, (ZipArchive zip, string file)> _icons = [];
    readonly Dictionary<string, Bitmap4?> _textures = [];
    readonly Dictionary<string, string> _names = new(StringComparer.Ordinal);
    readonly HashSet<string> _own = new(StringComparer.Ordinal);
    readonly bool _older;
    readonly object _lock = new();
    bool _closed;

    public string Key { get; }
    public string? Note { get; init; }
    public Dictionary<string, Mod> Mods { get; } = [];
    public IReadOnlyList<Item> Items { get; }

    /// <param name="kept">Files from ItemPacks: the game first (null when it couldn't be had), then mods, then resource packs.</param>
    public ItemArt(string key, string mc, string? game, IEnumerable<string> mods, IEnumerable<string> packs, string lang = "en_us", string? gameNames = null)
    {
        Key = key;
        // Since 1.21.4 every item has a file of its own that says what it looks like.
        _older = ServerTypes.Compare(mc, "1.21.4") < 0;
        try
        {
            var format = 0f;
            var words = new List<(ZipArchiveEntry file, bool local)>();
            void Names(string prefix, ZipArchiveEntry e, string name)
            {
                if (name.EndsWith("/lang/en_us.json")) words.Add((e, false));
                else if (lang != "en_us" && name.EndsWith($"/lang/{lang}.json")) words.Add((e, true));
            }
            if (game != null)
            {
                var zip = Open(game);
                Mods["minecraft"] = new("Minecraft", null);
                foreach (var e in zip.Entries)
                    if (Add(e.FullName, e, true)) Names("", e, e.FullName);
                if (zip.GetEntry("version.json") is { } v && Parse(v)?["pack_version"] is { } p) format = Number(p is JsonObject o ? o["resource"] ?? o["resource_major"] : p) ?? 0;
            }
            foreach (var file in mods)
            {
                var zip = Open(file);
                foreach (var e in zip.Entries)
                    // A mod may change the game's own files, but an item belongs to whoever's name it carries.
                    if (Add(e.FullName, e, !e.FullName.StartsWith("assets/minecraft/"))) Names("", e, e.FullName);
                foreach (var mod in (zip.GetEntry(ItemPacks.AboutFile) is { } about ? Parse(about)?["mods"] as JsonArray : null) ?? [])
                    foreach (var space in mod?["spaces"] as JsonArray ?? [])
                    {
                        var ns = (string)space!;
                        // The mod named like the folder wins over one that only adds a file to it.
                        if (Mods.ContainsKey(ns) && ns != (string?)mod!["id"]) continue;
                        Mods[ns] = new((string?)mod!["name"] ?? GameItem.Nice(ns), (string?)mod["icon"]);
                        if ((string?)mod["icon"] is { } icon) _icons[ns] = (zip, icon);
                    }
            }
            foreach (var file in packs)
            {
                var zip = Open(file);
                var over = Overlays(zip.GetEntry("pack.mcmeta") is { } meta ? Parse(meta) : null, format);
                foreach (var folder in over.Prepend(""))
                    foreach (var e in zip.Entries)
                        if (e.FullName.StartsWith(folder) && e.FullName[folder.Length..] is var name && name.StartsWith("assets/") && Add(name, e, false)) Names(folder, e, name);
            }
            foreach (var (file, _) in words.Where(w => !w.local)) Words(file.Open());
            // After the English ones, so whatever a language leaves out still has a name.
            if (gameNames != null) Words(File.OpenRead(gameNames));
            foreach (var (file, _) in words.Where(w => w.local)) Words(file.Open());
            Items = List();
        }
        catch { Dispose(); throw; }
    }

    ZipArchive Open(string file)
    {
        var zip = ZipFile.OpenRead(file);
        _zips.Add(zip);
        return zip;
    }

    bool Add(string name, ZipArchiveEntry e, bool own)
    {
        if (!name.StartsWith("assets/")) return false;
        _files[name] = e;
        if (own) _own.Add(name);
        return true;
    }

    /// <summary>A resource pack's folders for this Minecraft version, the topmost last.</summary>
    static List<string> Overlays(JsonNode? meta, float format)
    {
        var folders = new List<string>();
        if (format <= 0) return folders;
        foreach (var o in meta?["overlays"]?["entries"] as JsonArray ?? [])
        {
            if ((string?)o?["directory"] is not { Length: > 0 } dir) continue;
            var f = o["formats"];
            var (min, max) = f switch
            {
                JsonArray { Count: > 1 } a => (Number(a[0]), Number(a[1])),
                JsonObject r => (Number(r["min_inclusive"]), Number(r["max_inclusive"])),
                JsonValue one => (Number(one), Number(one)),
                _ => (Number(o["min_format"]), Number(o["max_format"])),
            };
            if (format >= (min ?? 0) && MathF.Floor(format) <= (max ?? float.MaxValue)) folders.Add(dir + "/");
        }
        return folders;
    }

    /// <summary>A number as JSON has it; a version written as [major, minor] counts by its first.</summary>
    static float? Number(JsonNode? n) => n is JsonArray { Count: > 0 } a ? Number(a[0]) : GameItem.Number(n) is { } d ? (float)d : null;

    static readonly JsonDocumentOptions Lenient = new() { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true };

    static JsonNode? Parse(ZipArchiveEntry e)
    {
        if (ItemPacks.Bytes(e, 4 << 20) is not { } data) return null;
        try { return JsonNode.Parse(data, documentOptions: Lenient); }
        catch (JsonException) { return null; }
    }

    void Words(Stream from)
    {
        using (from)
            try
            {
                using var doc = JsonDocument.Parse(from, Lenient);
                if (doc.RootElement.ValueKind != JsonValueKind.Object) return;
                foreach (var w in doc.RootElement.EnumerateObject())
                    if (w.Value.ValueKind == JsonValueKind.String && (w.Name.StartsWith("item.") || w.Name.StartsWith("block.") || w.Name.StartsWith("enchantment.")) && w.Value.GetString() is { Length: > 0 and < 200 } text)
                        _names[w.Name] = text;
            }
            catch (Exception e) when (e is JsonException or InvalidDataException) { /* one mod's broken file */ }
    }

    // ---------- which items there are ----------

    static (string ns, string path) Split(string id) => id.IndexOf(':') is >= 0 and var i ? (id[..i], id[(i + 1)..]) : ("minecraft", id);

    public string Name(string id)
    {
        var (ns, path) = Split(id);
        path = path.Replace('/', '.');
        return Plain(_names.GetValueOrDefault($"item.{ns}.{path}") ?? _names.GetValueOrDefault($"block.{ns}.{path}")) ?? GameItem.Nice(id);
    }

    /// <summary>Without the colour codes some mods put in front.</summary>
    static string? Plain(string? name)
    {
        if (name == null || !name.Contains('§')) return name;
        name = System.Text.RegularExpressions.Regex.Replace(name, "§.?", "").Trim();
        return name.Length == 0 ? null : name;
    }

    /// <summary>The game's and the mods' enchantments with their names: "enchantment.&lt;mod&gt;.&lt;id&gt;" in the words for players.</summary>
    public IEnumerable<(string id, string name)> Enchantments() => _names
        .Select(n => (parts: n.Key.Split('.'), n.Value))
        .Where(n => n.parts is ["enchantment", not "level", _] && GameItem.IsId($"{n.parts[1]}:{n.parts[2]}"))
        .Select(n => ($"{n.parts[1]}:{n.parts[2]}", Plain(n.Value) ?? GameItem.Nice(n.parts[2])))
        .Where(n => n.Item1 != "minecraft:sweeping" || !_names.ContainsKey("enchantment.minecraft.sweeping_edge"));

    bool IsBlock(string id)
    {
        var (ns, path) = Split(id);
        path = path.Replace('/', '.');
        return _names.ContainsKey($"block.{ns}.{path}") && !_names.ContainsKey($"item.{ns}.{path}");
    }

    List<Item> List()
    {
        var folder = _older ? "/models/item/" : "/items/";
        var named = _names.Keys.Select(k => k.Split('.', 3)).Where(k => k.Length == 3).Select(k => k[1]).ToHashSet();
        var ids = new List<string>();
        foreach (var name in _own)
        {
            var cut = name.IndexOf('/', 7);
            if (cut < 0 || !name.AsSpan(cut).StartsWith(folder)) continue;
            var (ns, path) = (name[7..cut], name[(cut + folder.Length)..^5]);
            var key = path.Replace('/', '.');
            // models/item also holds pieces (a half-drawn bow, the shape tools are drawn from): a real item has a name.
            var known = _names.ContainsKey($"item.{ns}.{key}") || _names.ContainsKey($"block.{ns}.{key}");
            if (path == "air" || (_older ? !known : !known && named.Contains(ns) && ns != "minecraft")) continue;
            ids.Add($"{ns}:{path}");
        }
        return ids.Order(StringComparer.Ordinal).Select(id => new Item(id, Name(id), IsBlock(id))).ToList();
    }

    // ---------- pictures ----------

    /// <summary>The mod's own picture, for the tile of an item that can't be drawn.</summary>
    public byte[]? Icon(string ns)
    {
        lock (_lock) return !_closed && _icons.TryGetValue(ns, out var i) && i.zip.GetEntry(i.file) is { } e ? ItemPacks.Bytes(e, 1 << 20) : null;
    }

    /// <summary>The item as a PNG, or null when nothing here says what it looks like.</summary>
    public byte[]? Picture(string id, ItemLook? look = null)
    {
        lock (_lock)
        {
            if (_closed) return null;
            var picture = Draw(id, look ?? new());
            // A pack that names a model it doesn't have shouldn't hide what the item is.
            if (picture == null && look != null) picture = Draw(id, new());
            return picture is { } p ? Png.Write(p) : null;
        }
    }

    Bitmap4? Draw(string id, ItemLook look)
    {
        try
        {
            var sides = new List<Side>();
            var parts = new List<Part>();
            Parts(id, look, parts);
            foreach (var part in parts) new ItemShape(this, _older ? id : null, look, sides).Add(part);
            return sides.Count == 0 ? null : ItemDraw.Draw(sides);
        }
        // Other people's files: a number where a name should be, the same key twice, a loop.
        catch (Exception e) when (e is InvalidOperationException or ArgumentException or FormatException or InvalidDataException or OverflowException) { return null; }
    }

    /// <summary>One model to draw: a file or one written on the spot, or something the game draws with code (Special, with Base for how it's held).</summary>
    internal sealed record Part(string? Model, JsonNode? Special = null, JsonArray? Tints = null);

    void Parts(string id, ItemLook look, List<Part> to)
    {
        var (ns, path) = Split(look.Model ?? id);
        if (!_older && Read($"assets/{ns}/items/{path}.json")?["model"] is { } top) { Choose(top, look, to, 0); return; }
        var model = $"{ns}:item/{path}";
        // The old way: the last rule that fits names another model.
        if (Model(model) is { } json)
            foreach (var rule in json["overrides"] as JsonArray ?? [])
                if (rule?["predicate"] is JsonObject when && (string?)rule["model"] is { } other
                    && when.All(w => (w.Key is "custom_model_data" or "minecraft:custom_model_data" ? look.Number ?? 0 : 0) >= (Number(w.Value) ?? 0)))
                    model = other;
        to.Add(new(model));
    }

    static string Bare(JsonNode? type) => (string?)type is { } t ? t.StartsWith("minecraft:") ? t[10..] : t : "";

    /// <summary>The new way: a tree of choices. Taken as an item lying still in the inventory, with nothing special about it.</summary>
    static void Choose(JsonNode? n, ItemLook look, List<Part> to, int depth)
    {
        if (n is not JsonObject o || depth > 24 || to.Count > 64) return;
        var index = (int)(Number(o["index"]) ?? 0);
        var property = Bare(o["property"]);
        switch (Bare(o["type"]))
        {
            case "model": to.Add(new((string?)o["model"], null, o["tints"] as JsonArray)); break;
            case "special": to.Add(new((string?)o["base"], o["model"])); break;
            case "composite":
                foreach (var m in o["models"] as JsonArray ?? []) Choose(m, look, to, depth + 1);
                break;
            case "condition":
                Choose(property == "custom_model_data" && index == 0 && look.Flag ? o["on_true"] : o["on_false"], look, to, depth + 1);
                break;
            case "select":
                var want = property switch { "display_context" => "gui", "main_hand" => "right", "charge_type" => "none", "custom_model_data" when index == 0 => look.Text, _ => null };
                var cases = o["cases"] as JsonArray ?? [];
                var hit = want == null ? null : cases.FirstOrDefault(c => c?["when"] is JsonArray a ? a.Any(w => Is(w, want)) : Is(c?["when"], want));
                Choose((hit ?? (o["fallback"] == null && cases.Count > 0 ? cases[0] : null))?["model"] ?? o["fallback"], look, to, depth + 1);
                break;
            case "range_dispatch":
                var value = (property == "custom_model_data" && index == 0 ? look.Number ?? 0 : 0) * (Number(o["scale"]) ?? 1);
                var entry = (o["entries"] as JsonArray ?? []).Where(e => Number(e?["threshold"]) <= value).MaxBy(e => Number(e?["threshold"]));
                Choose(entry?["model"] ?? o["fallback"], look, to, depth + 1);
                break;
        }

        static bool Is(JsonNode? n, string want) => n is JsonValue v && v.TryGetValue(out string? s) && s == want;
    }

    internal JsonNode? Read(string file) => _files.TryGetValue(file, out var e) ? Parse(e) : null;

    /// <summary>A model by its name: assets/&lt;mod&gt;/models/&lt;path&gt;.json.</summary>
    internal JsonNode? Model(string model)
    {
        var (ns, path) = Split(model);
        return Read($"assets/{ns}/models/{path}.json");
    }

    /// <summary>A file of a mod's as text, by its whole name: mod:models/block/wheel.obj.</summary>
    internal string? Text(string name)
    {
        var (ns, path) = Split(name);
        return _files.TryGetValue($"assets/{ns}/{path}", out var e) && ItemPacks.Bytes(e, 4 << 20) is { } data ? System.Text.Encoding.UTF8.GetString(data) : null;
    }

    /// <summary>A texture by its name. Of an animated one, the first picture.</summary>
    internal Bitmap4? Texture(string name)
    {
        var (ns, path) = Split(name);
        var file = $"assets/{ns}/textures/{path}.png";
        if (_textures.TryGetValue(file, out var known)) return known;
        // Enough for a screen full of items; a modpack's thousands would be a lot of memory.
        if (_textures.Count > 400) _textures.Clear();
        var t = _files.TryGetValue(file, out var e) && ItemPacks.Bytes(e, 4 << 20) is { } data ? Png.Read(data) : null;
        if (t != null && Read(file + ".mcmeta")?["animation"] is JsonObject a) t = First(t, a);
        return _textures[file] = t;
    }

    static Bitmap4 First(Bitmap4 t, JsonObject animation)
    {
        var side = Math.Min(t.Width, t.Height);
        int w = (int)(Number(animation["width"]) ?? (animation["height"] == null ? side : t.Width)), h = (int)(Number(animation["height"]) ?? (animation["width"] == null ? side : t.Height));
        if (w < 1 || h < 1 || w > t.Width || h > t.Height) return t;
        var first = animation["frames"] is JsonArray { Count: > 0 } f ? (int)(Number(f[0] is JsonObject o ? o["index"] : f[0]) ?? 0) : 0;
        int across = t.Width / w, x = first % across * w, y = first / across * h;
        if (first < 0 || y + h > t.Height) x = y = 0;
        var rgba = new byte[w * h * 4];
        for (var row = 0; row < h; row++) Buffer.BlockCopy(t.Rgba, ((y + row) * t.Width + x) * 4, rgba, row * w * 4, w * 4);
        return new(w, h, rgba);
    }

    public void Dispose()
    {
        lock (_lock)
        {
            _closed = true;
            foreach (var z in _zips) z.Dispose();
            _textures.Clear();
        }
    }

    // ---------- the one in use ----------

    static readonly SemaphoreSlim Gate = new(1, 1);
    static readonly TimeSpan Rest = TimeSpan.FromMinutes(3);
    static ItemArt? _now;
    static string? _for;
    static DateTime _used, _missing;
    static Timer? _rest;

    /// <summary>
    /// A server's items. Made once and made again when its mods, their switches or its resource pack change. Only the last
    /// one asked for stays open, and only while someone's looking: it holds a list of every file of every mod.
    /// </summary>
    public static async Task<ItemArt> ForAsync(ServerInstance s, string lang = "en_us", CancellationToken ct = default)
    {
        var mc = s.Config.McVersion;
        await Gate.WaitAsync(ct);
        try
        {
            var (mods, packs) = ItemPacks.FilesOf(s);
            var offered = PropertiesFile.Load(Path.Combine(s.Dir, "server.properties"));
            var (url, sha1) = (offered.Get("resource-pack") ?? "", offered.Get("resource-pack-sha1") ?? "");
            var key = await Task.Run(() => Convert.ToHexString(System.Security.Cryptography.SHA1.HashData(System.Text.Encoding.UTF8.GetBytes(
                string.Join('\n', mods.Concat(packs).Select(f => ItemPacks.Sha1(f)).Prepend($"{mc} {lang} {url} {sha1}")))))[..16].ToLowerInvariant(), ct);
            _used = DateTime.UtcNow;
            if (_now?.Key.StartsWith(key) == true) _for = s.Dir;
            // Without the game's own files (no internet) it's tried again a minute later.
            if (_now?.Key.StartsWith(key) == true && (_now.Note == null || DateTime.UtcNow - _missing < TimeSpan.FromMinutes(1))) return _now;

            string? game = null, names = null, note = null, pack = null;
            try { game = await ItemPacks.GameAsync(mc, ct); }
            catch (Exception e) when (e is HttpRequestException or IOException or InvalidOperationException or TaskCanceledException && !ct.IsCancellationRequested)
            {
                note = "Minecraft's own pictures couldn't be downloaded. HostPilot tries again when you open this page next.";
            }
            try
            {
                if (lang != "en_us") names = await ItemPacks.GameNamesAsync(mc, lang, ct);
                if (url.Length > 0) pack = await ItemPacks.OfferedAsync(url.Replace("\\:", ":"), sha1, ct);
            }
            catch (Exception e) when (e is HttpRequestException or IOException or InvalidOperationException or TaskCanceledException && !ct.IsCancellationRequested) { /* English names, and the game's own look */ }
            var art = await Task.Run(() =>
            {
                ItemPacks.Tidy();
                // A key of its own, so the browser doesn't keep pictures made without the game's part.
                return new ItemArt(note == null ? key : $"{key}-{DateTime.UtcNow.Ticks:x}", mc, game, Kept(mods, false), Kept(packs, true).Concat(pack != null ? [pack] : []), lang, names) { Note = note };
            }, ct);
            if (note != null) _missing = DateTime.UtcNow;
            _now?.Dispose();
            _now = art;
            _for = s.Dir;
            _rest ??= new Timer(_ => Close(), null, Rest, Rest);
            return art;
        }
        finally { Gate.Release(); }
    }

    static List<string> Kept(List<string> files, bool pack)
    {
        var kept = new string[files.Count];
        Parallel.For(0, files.Count, new ParallelOptions { MaxDegreeOfParallelism = Math.Clamp(Environment.ProcessorCount / 2, 1, 4) }, i => kept[i] = ItemPacks.Of(files[i], pack: pack));
        return [.. kept];
    }

    static void Close()
    {
        if (DateTime.UtcNow - _used < Rest || !Gate.Wait(0)) return;
        try
        {
            _now?.Dispose();
            _now = null;
            _rest?.Dispose();
            _rest = null;
        }
        finally { Gate.Release(); }
    }

    /// <summary>The ids of a server's items if they're already at hand, for suggestions while typing.</summary>
    public static IEnumerable<string>? AtHand(string dir) => _for == dir ? _now?.Items.Select(i => i.Id) : null;
}
