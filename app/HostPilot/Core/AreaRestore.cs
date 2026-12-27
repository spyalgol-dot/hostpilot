using System.Buffers.Binary;

namespace HostPilot.Core;

/// <summary>
/// Brings one part of the map back from a backup and leaves the rest of the world alone: someone blew up a house, and
/// nobody wants to lose a week everywhere else. Works on whole chunks (16 by 16 blocks, top to bottom), with the
/// animals, chests and villager jobs in them.
/// </summary>
public static class AreaRestore
{
    public const int MaxRadius = 1024;
    /// <summary>A chunk lives in up to three files: its blocks, its creatures, and its points of interest.</summary>
    static readonly string[] Kinds = ["region", "entities", "poi"];

    /// <summary>Every place a dimension's files can be, seen from the server's folder: new layout, old layout, Paper's.</summary>
    static string[] Homes(string world, string dimension) => dimension switch
    {
        "overworld" => [$"{world}/dimensions/minecraft/overworld", world],
        "nether" => [$"{world}/dimensions/minecraft/the_nether", $"{world}_nether/DIM-1", $"{world}/DIM-1"],
        "end" => [$"{world}/dimensions/minecraft/the_end", $"{world}_the_end/DIM1", $"{world}/DIM1"],
        _ => throw new InvalidOperationException("Pick the Overworld, the Nether or the End."),
    };

    public static async Task RunAsync(ServerInstance s, string file, string dimension, int x, int z, int radius, IProgress<string> log, CancellationToken ct = default)
    {
        if (!s.IsMinecraft) throw new InvalidOperationException("Only a Minecraft world can be brought back in parts.");
        if (radius is < 1 or > MaxRadius) throw new InvalidOperationException($"Pick a distance from 1 to {MaxRadius} blocks.");
        if (Math.Abs((long)x) > 30_000_000 || Math.Abs((long)z) > 30_000_000) throw new InvalidOperationException("That's outside the Minecraft world.");
        using var _ = s.Exclusive("bringing back an area");
        var (fromX, toX, fromZ, toZ) = ((x - radius) >> 4, (x + radius) >> 4, (z - radius) >> 4, (z + radius) >> 4);
        var homes = Homes(Path.GetFileName(s.WorldDir), dimension);
        var names = new HashSet<string>();
        for (var rx = fromX >> 5; rx <= toX >> 5; rx++)
            for (var rz = fromZ >> 5; rz <= toZ >> 5; rz++)
                names.Add($"r.{rx}.{rz}.mca");

        var path = Backups.Find(s, file);
        var work = Path.Combine(s.Dir, ".hostpilot", "area");
        if (!Files.TryDeleteFolder(work)) throw new InvalidOperationException("Files of the last try are still open somewhere. Close any program that has the server's folder open, then try again.");
        try
        {
            log.Report("Looking for the area in the backup…");
            bool Want(string p) => homes.Any(h => Kinds.Any(k => p.StartsWith($"{h}/{k}/", StringComparison.Ordinal)
                && p.LastIndexOf('/') == h.Length + k.Length + 1
                && (names.Contains(p[(p.LastIndexOf('/') + 1)..]) || Outside(p[(p.LastIndexOf('/') + 1)..]) is { } c && c.x >= fromX && c.x <= toX && c.z >= fromZ && c.z <= toZ)));
            await Backups.ReadAsync(s, () => Backups.Unpack(path, Backups.KeyFor(s, path), work, Want, ct), ct);
            var from = homes.FirstOrDefault(h => Directory.Exists(Local(work, h) + $"{Path.DirectorySeparatorChar}region"))
                ?? throw new InvalidOperationException("That backup has nothing there: nobody had been to that part of the map yet.");
            var to = homes.FirstOrDefault(h => Directory.Exists(Local(s.Dir, h) + $"{Path.DirectorySeparatorChar}region")) ?? from;

            log.Report("Making a backup first…");
            await Backups.CreateAsync(s, "before-area", null, ct);

            log.Report("Putting the area back…");
            var count = await Task.Run(() => Patch(Local(work, from), Local(s.Dir, to), Local(work, "new"), names, fromX, toX, fromZ, toZ), CancellationToken.None);
            if (count == 0) throw new InvalidOperationException("That backup has nothing there: nobody had been to that part of the map yet.");
            log.Report($"{count} chunk{(count == 1 ? "" : "s")} around {x}, {z} are back to how they were. Everything else stayed as it was.");
        }
        finally
        {
            Files.TryDeleteFolder(work); // or the next time
        }
    }

    static string Local(string dir, string path) => Path.Combine(dir, path.Replace('/', Path.DirectorySeparatorChar));

    /// <summary>A chunk too big for its region file has one of its own: c.X.Z.mcc.</summary>
    static (int x, int z)? Outside(string name) =>
        name.Split('.') is ["c", var a, var b, "mcc"] && int.TryParse(a, out var x) && int.TryParse(b, out var z) ? (x, z) : null;

    /// <summary>
    /// Builds the changed region files beside the world first, and swaps them in only when all are ready. If a swap
    /// fails, the ones already in go back. Returns how many chunks came back.
    /// </summary>
    internal static int Patch(string from, string to, string stage, HashSet<string> names, int fromX, int toX, int fromZ, int toZ)
    {
        var (count, swaps) = (0, new List<(string made, string at, string old)>());
        foreach (var kind in Kinds)
        {
            var target = Path.Combine(to, kind);
            foreach (var name in names)
            {
                var (then, now) = (Path.Combine(from, kind, name), Path.Combine(target, name));
                if (!File.Exists(then) && !File.Exists(now)) continue;
                // Nothing of blocks back then: the chunk wasn't there yet. Leave what's there now instead of wiping it.
                if (kind == "region" && !File.Exists(then)) continue;
                var parts = name.Split('.');
                var (rx, rz) = (int.Parse(parts[1]), int.Parse(parts[2]));
                var a = Region.Load(then);
                var b = Region.Load(now);
                var blocks = kind == "region" ? a : Region.Load(Path.Combine(from, "region", name));
                for (var i = 0; i < 1024; i++)
                {
                    var (cx, cz) = ((rx << 5) + (i & 31), (rz << 5) + (i >> 5));
                    if (cx < fromX || cx > toX || cz < fromZ || cz > toZ || blocks.Chunks[i] == null) continue;
                    (b.Chunks[i], b.Times[i]) = (a.Chunks[i], a.Times[i]);
                    var mcc = $"c.{cx}.{cz}.mcc";
                    if (a.Chunks[i] is { } c && (c[4] & 0x80) != 0)
                    {
                        if (!File.Exists(Path.Combine(from, kind, mcc))) throw new InvalidOperationException("Part of that area is missing from the backup. Nothing was changed.");
                        Stage(File.ReadAllBytes(Path.Combine(from, kind, mcc)), kind, mcc);
                    }
                    if (kind == "region") count++;
                }
                if (b.Chunks.Any(c => c != null)) Stage(b.Save(), kind, name);
            }
        }

        void Stage(byte[] data, string kind, string name)
        {
            var made = Path.Combine(stage, kind, name);
            Directory.CreateDirectory(Path.GetDirectoryName(made)!);
            File.WriteAllBytes(made, data);
            swaps.Add((made, Path.Combine(to, kind, name), Path.Combine(stage, "old", kind, name)));
        }

        if (count == 0) return 0;
        var done = new List<(string made, string at, string old)>();
        try
        {
            foreach (var w in swaps)
            {
                Directory.CreateDirectory(Path.GetDirectoryName(w.old)!);
                Directory.CreateDirectory(Path.GetDirectoryName(w.at)!);
                if (File.Exists(w.at)) Files.Move(w.at, w.old);
                done.Add(w);
                Files.Move(w.made, w.at);
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            foreach (var w in done)
            {
                if (File.Exists(w.old)) Files.MoveOver(w.old, w.at);
                else if (!File.Exists(w.made)) File.Delete(w.at);
            }
            throw new InvalidOperationException($"Couldn't change the world: {e.Message} Everything is back to how it was. Close any program that has the world open, then try again.");
        }
        return count;
    }
}

/// <summary>
/// A region file (.mca): 32 by 32 chunks. Two pages of 4 KB say where each chunk is and when it was saved; each chunk is
/// its length, one byte for how it's packed, and the packed data, in whole pages. The data itself is never opened.
/// </summary>
internal sealed class Region
{
    const int Page = 4096;
    /// <summary>Each chunk as it's in the file (length, packing, data), or null.</summary>
    public readonly byte[]?[] Chunks = new byte[]?[1024];
    public readonly uint[] Times = new uint[1024];

    public static Region Load(string file)
    {
        var r = new Region();
        var all = File.Exists(file) ? File.ReadAllBytes(file) : [];
        if (all.Length < 2 * Page) return r;
        for (var i = 0; i < 1024; i++)
        {
            var place = BinaryPrimitives.ReadUInt32BigEndian(all.AsSpan(i * 4));
            r.Times[i] = BinaryPrimitives.ReadUInt32BigEndian(all.AsSpan(Page + i * 4));
            var (at, pages) = ((place >> 8) * Page, place & 0xFF);
            if (at < 2 * Page || pages == 0 || at + 5L > all.Length) continue;
            var length = BinaryPrimitives.ReadUInt32BigEndian(all.AsSpan((int)at));
            if (length < 1 || at + 4L + length > all.Length || 4L + length > pages * (long)Page) continue; // a broken chunk: Minecraft makes a new one there
            r.Chunks[i] = all.AsSpan((int)at, 4 + (int)length).ToArray();
        }
        return r;
    }

    public byte[] Save()
    {
        using var f = new MemoryStream();
        f.SetLength(2 * Page);
        f.Position = 2 * Page;
        var head = new byte[2 * Page];
        for (var i = 0; i < 1024; i++)
        {
            if (Chunks[i] is not { } c) continue;
            var pages = (c.Length + Page - 1) / Page;
            if (pages > 255) throw new InvalidOperationException("A chunk in that area is too big for HostPilot to move. Nothing was changed.");
            BinaryPrimitives.WriteUInt32BigEndian(head.AsSpan(i * 4), (uint)(f.Position / Page) << 8 | (uint)pages);
            BinaryPrimitives.WriteUInt32BigEndian(head.AsSpan(Page + i * 4), Times[i]);
            f.Write(c);
            f.Write(new byte[pages * Page - c.Length]);
        }
        f.Position = 0;
        f.Write(head);
        return f.ToArray();
    }

    /// <summary>Whether every chunk the file promises is really in it.</summary>
    public static bool Complete(Stream from, long size)
    {
        var all = new byte[size];
        if (from.ReadAtLeast(all, all.Length, false) != size || size < 2 * Page) return false;
        for (var i = 0; i < 1024; i++)
        {
            var place = BinaryPrimitives.ReadUInt32BigEndian(all.AsSpan(i * 4));
            if (place == 0) continue;
            var at = (place >> 8) * (long)Page;
            if (at < 2 * Page || at + 5 > size) return false;
            var length = BinaryPrimitives.ReadUInt32BigEndian(all.AsSpan((int)at));
            if (length < 1 || at + 4 + length > size) return false;
        }
        return true;
    }
}
