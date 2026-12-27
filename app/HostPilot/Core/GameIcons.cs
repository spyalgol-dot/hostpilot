using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace HostPilot.Core;

/// <summary>
/// Each game's own icon, fetched from where the game itself keeps it (Mojang's file server or Steam) and kept in the cache.
/// HostPilot carries none of these pictures: they belong to the games' makers.
/// </summary>
public static partial class GameIcons
{
    /// <summary>No icon is anywhere near this big; Steam's largest is under 400 KB.</summary>
    const int MaxBytes = 1 << 20;

    static string Mojang(string sha1) => $"https://resources.download.minecraft.net/{sha1[..2]}/{sha1}";
    static string Steam(int app, string file) => $"https://shared.fastly.steamstatic.com/community_assets/images/apps/{app}/{file}";

    /// <summary>Where each game's icon is and its checksum, so what arrives is that picture and nothing else.</summary>
    static readonly Dictionary<string, (string url, string sha1)> Known = new()
    {
        ["minecraft"] = (Mojang("b62ca8ec10d07e6bf5ac8dae0c8c1d2e6a1e3356"), "b62ca8ec10d07e6bf5ac8dae0c8c1d2e6a1e3356"),
        ["valheim"] = (Steam(892970, "e63a5c06f103cef62c44a492c48af7d0118c9421.ico"), "e63a5c06f103cef62c44a492c48af7d0118c9421"),
        ["palworld"] = (Steam(1623730, "22a20bdaa6d782f60caa45eb7b02fc2411dcd988.ico"), "22a20bdaa6d782f60caa45eb7b02fc2411dcd988"),
        ["satisfactory"] = (Steam(526870, "b830a7fe1880ee85614322be91d9903078708945.ico"), "b830a7fe1880ee85614322be91d9903078708945"),
        ["enshrouded"] = (Steam(1203620, "b51ff4aa19722a1f3587b35f37f590a998f36a9a.ico"), "f5f29f68d088e3cf07a654467e0a87650b13d8ea"),
        ["7dtd"] = (Steam(251570, "01840052e8bc61931392423adcd4912262b2ce54.ico"), "01840052e8bc61931392423adcd4912262b2ce54"),
        ["terraria"] = (Steam(105600, "a4ce7b163832f35ffcbf560ca40974bccd5d4cd5.ico"), "a4ce7b163832f35ffcbf560ca40974bccd5d4cd5"),
        ["zomboid"] = (Steam(108600, "b8036444b2a8889663bc232c142ac888e8353415.ico"), "b8036444b2a8889663bc232c142ac888e8353415"),
        ["rust"] = (Steam(252490, "acf87ad23570b3c81f8c9cfc19544a07edd8b632.ico"), "acf87ad23570b3c81f8c9cfc19544a07edd8b632"),
    };

    public static IEnumerable<string> Games => Known.Keys;

    static string Folder => Directory.CreateDirectory(Path.Combine(Paths.Cache, "game-icons")).FullName;

    static readonly SemaphoreSlim Gate = new(1, 1);
    /// <summary>What couldn't be had, and when to ask again: a page full of servers shouldn't ask a site that's down for each.</summary>
    static readonly ConcurrentDictionary<string, DateTime> Later = new();

    /// <summary>The icon of one of HostPilot's own games, or null when it can't be had (no internet, or not a game it knows).</summary>
    public static Task<byte[]?> OfAsync(string game, CancellationToken ct = default) =>
        game == "lobby" ? OfAsync("minecraft", ct) // a lobby is where Minecraft players land
        : Known.TryGetValue(game, out var at)
            ? KeptAsync(game, file => Http.DownloadAsync(at.url, file, at.sha1, null, ct, null, MaxBytes), ct)
            : Task.FromResult<byte[]?>(null);

    /// <summary>The icon of a server someone set up themselves: the Steam game with exactly that name, if there is one.</summary>
    public static Task<byte[]?> NamedAsync(string title, CancellationToken ct = default)
    {
        var name = GameName(title);
        return name.Length < 2 ? Task.FromResult<byte[]?>(null) : KeptAsync("steam-" + Regex.Replace(name, "[^a-z0-9]+", "-"), async file =>
        {
            var found = await Http.GetJsonAsync<JsonNode>("https://store.steampowered.com/api/storesearch/?l=english&cc=US&term=" + Uri.EscapeDataString(name), ct);
            var app = (found?["items"] as JsonArray)?.FirstOrDefault(i => GameName((string?)i?["name"] ?? "") == name)?["id"]?.GetValue<int>()
                ?? throw new InvalidOperationException("Steam has no game by that name.");
            var ask = new JsonObject
            {
                ["ids"] = new JsonArray(new JsonObject { ["appid"] = app }),
                ["context"] = new JsonObject { ["language"] = "english", ["country_code"] = "US" },
                ["data_request"] = new JsonObject { ["include_assets"] = true },
            }.ToJsonString();
            var item = await Http.GetJsonAsync<JsonNode>("https://api.steampowered.com/IStoreBrowseService/GetItems/v1?input_json=" + Uri.EscapeDataString(ask), ct);
            var icon = (string?)item?["response"]?["store_items"]?[0]?["assets"]?["community_icon"];
            if (icon == null || !Hash().IsMatch(icon)) throw new InvalidOperationException("Steam has no icon for that game.");
            await Http.DownloadAsync(Steam(app, icon + ".jpg"), file, null, null, ct, null, MaxBytes);
        }, ct);
    }

    /// <summary>"ARK: Survival Evolved Dedicated Server" and "ark survival evolved" are the same game.</summary>
    internal static string GameName(string title)
    {
        var words = Regex.Replace(title.ToLowerInvariant().Replace("'", "").Replace("’", ""), @"[^\p{L}\p{N}]+", " ").Trim();
        return Regex.Replace(words, @"( dedicated)?( server)?$", "").Trim();
    }

    static async Task<byte[]?> KeptAsync(string key, Func<string, Task> fetch, CancellationToken ct)
    {
        var file = Path.Combine(Folder, key);
        if (Read(file) is { } kept) return kept;
        if (Later.TryGetValue(key, out var when) && DateTime.UtcNow < when) return null;
        await Gate.WaitAsync(ct);
        try
        {
            if (Read(file) is { } now) return now;
            if (Later.TryGetValue(key, out when) && DateTime.UtcNow < when) return null;
            var part = file + ".new";
            await fetch(part);
            var pic = Biggest(await File.ReadAllBytesAsync(part, ct));
            File.Delete(part);
            if (pic == null) throw new InvalidDataException("That isn't a picture.");
            await File.WriteAllBytesAsync(file, pic, ct);
            return pic;
        }
        catch (Exception e) when (e is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            Later[key] = DateTime.UtcNow.AddMinutes(10);
            return null;
        }
        finally { Gate.Release(); }
    }

    static byte[]? Read(string file)
    {
        try { return File.Exists(file) && File.ReadAllBytes(file) is { } b && TypeOf(b) != null ? b : null; }
        catch (IOException) { return null; }
    }

    /// <summary>What kind of picture these bytes are, or null when they aren't one a browser is given.</summary>
    public static string? TypeOf(ReadOnlySpan<byte> b) =>
        b.StartsWith((ReadOnlySpan<byte>)[0x89, 0x50, 0x4E, 0x47]) ? "image/png"
        : b.StartsWith((ReadOnlySpan<byte>)[0xFF, 0xD8, 0xFF]) ? "image/jpeg"
        : b.StartsWith((ReadOnlySpan<byte>)[0, 0, 1, 0]) ? "image/x-icon" : null;

    /// <summary>A Windows icon holds the same picture in several sizes. This keeps the largest alone; PNG and JPG come back as they are.</summary>
    internal static byte[]? Biggest(byte[] b)
    {
        if (TypeOf(b) is not { } type) return null;
        if (type != "image/x-icon") return b;
        if (b.Length < 6) return null;
        (int size, int bits, int at, int length)? best = null;
        for (int i = 0, n = BinaryPrimitives.ReadUInt16LittleEndian(b.AsSpan(4)); i < n && 22 + i * 16 <= b.Length; i++)
        {
            var e = b.AsSpan(6 + i * 16, 16);
            int size = e[0] == 0 ? 256 : e[0], bits = BinaryPrimitives.ReadUInt16LittleEndian(e[6..]);
            uint length = BinaryPrimitives.ReadUInt32LittleEndian(e[8..]), at = BinaryPrimitives.ReadUInt32LittleEndian(e[12..]);
            if (length < 40 || (ulong)at + length > (ulong)b.Length) continue;
            if (best is not { } o || (size, bits).CompareTo((o.size, o.bits)) > 0) best = (size, bits, (int)at, (int)length);
        }
        if (best is not { } big) return null;
        var pic = b.AsSpan(big.at, big.length);
        if (TypeOf(pic) == "image/png") return pic.ToArray();
        // Bitmaps only make sense inside an icon file, so it becomes one with a single size.
        var one = new byte[22 + big.length];
        one[2] = 1; one[4] = 1;
        one[6] = one[7] = (byte)big.size; // 256 is written as 0
        one[10] = 1;
        BinaryPrimitives.WriteUInt16LittleEndian(one.AsSpan(12), (ushort)big.bits);
        BinaryPrimitives.WriteInt32LittleEndian(one.AsSpan(14), big.length);
        one[18] = 22;
        pic.CopyTo(one.AsSpan(22));
        return one;
    }

    [GeneratedRegex(@"\A[0-9a-f]{40}\z")] private static partial Regex Hash();
}
