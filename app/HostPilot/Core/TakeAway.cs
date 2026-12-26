using System.IO.Compression;

namespace HostPilot.Core;

/// <summary>
/// What HostPilot made to keep or send (a world as .zip, a friend's pack), as one file to download. For a panel that's
/// open on another computer, where showing the folder on this one helps nobody.
/// </summary>
public static class TakeAway
{
    /// <param name="Temporary">Made for this download only: delete it afterwards.</param>
    public sealed record Item(string File, string Name, bool Temporary);

    /// <summary>The newest export, or a friend's pack as one .zip. Nothing else in HostPilot's folder can be asked for.</summary>
    public static Item Find(string folder)
    {
        var full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder));
        var packs = Path.Combine(Path.GetFullPath(Paths.Root), "friend-packs");
        if (Same(full, Path.Combine(Path.GetFullPath(Paths.Root), "exports")) && Directory.Exists(full))
        {
            var newest = new DirectoryInfo(full).EnumerateFiles("*.zip").MaxBy(f => f.LastWriteTimeUtc) ?? throw new InvalidOperationException("That file isn't there any more. Make it again.");
            return new(newest.FullName, newest.Name, false);
        }
        if (!Same(Path.GetDirectoryName(full) ?? "", packs) || !Directory.Exists(full)) throw new InvalidOperationException("HostPilot can only hand out what it made to share.");
        var files = Directory.GetFiles(full);
        if (files.Length == 0) throw new InvalidOperationException("That file isn't there any more. Make it again.");
        if (files.Length == 1) return new(files[0], Path.GetFileName(files[0]), false);
        var zip = Path.Combine(Paths.Cache, $"take-{Guid.NewGuid():n}.zip");
        using (var z = ZipFile.Open(zip, ZipArchiveMode.Create))
            foreach (var f in files) z.CreateEntryFromFile(f, Path.GetFileName(f), CompressionLevel.Fastest);
        return new(zip, $"{Path.GetFileName(full)} for friends.zip", true);
    }

    static bool Same(string a, string b) =>
        string.Equals(a, b, OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);
}
