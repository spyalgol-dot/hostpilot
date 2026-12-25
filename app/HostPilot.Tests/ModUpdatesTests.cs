using System.IO.Compression;
using HostPilot.Core;

namespace HostPilot.Tests;

/// <summary>Updating every mod at once, going back when the server no longer starts, and undoing it later.</summary>
[Collection("SafeChange.TryStart")] // the classes that stand in for Java take turns
public sealed class ModUpdatesTests : IDisposable
{
    readonly string _root = Directory.CreateTempSubdirectory("hp-updates-").FullName;
    readonly ServerInstance _s;
    readonly Func<ServerInstance, CancellationToken, Task<SafeChange.Outcome>> _tryStart = SafeChange.TryStart;
    readonly List<string> _lines = [];

    sealed class Lines(List<string> to) : IProgress<string> { public void Report(string value) => to.Add(value); }

    public ModUpdatesTests()
    {
        var dir = Path.Combine(_root, $"srv-{Guid.NewGuid():n}");
        Directory.CreateDirectory(Path.Combine(dir, "world"));
        File.WriteAllText(Path.Combine(dir, "server.properties"), "level-name=world\n");
        File.WriteAllText(Path.Combine(dir, "world", "level.dat"), "built before");
        new ServerConfig { Name = "Test", McVersion = "1.21.4", Loader = "fabric" }.Save(dir);
        _s = new ServerInstance(dir, new Hub());
        Jar("mods/sodium-1.jar", "sodium", "1");
        Jar("mods/extra-1.jar.disabled", "extra", "1");
        Jar(".hostpilot/mod-updates/sodium-2.jar", "sodium", "2");
        Jar(".hostpilot/mod-updates/extra-2.jar.disabled", "extra", "2");
        Jar(".hostpilot/mod-updates/library-1.jar", "library", "1");
    }

    public void Dispose()
    {
        SafeChange.TryStart = _tryStart;
        if (Directory.Exists(Backups.Dir(_s))) Directory.Delete(Backups.Dir(_s), true);
        Directory.Delete(_root, true);
    }

    void Jar(string file, string id, string version)
    {
        var path = Path.Combine(_s.Dir, file);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        using var zip = ZipFile.Open(path, ZipArchiveMode.Create);
        using var w = new StreamWriter(zip.CreateEntry("fabric.mod.json").Open());
        w.Write($$"""{"id":"{{id}}","name":"{{id}}","version":"{{version}}"}""");
    }

    static readonly List<ModUpdates.Swap> Swaps =
    [
        new("sodium", "sodium-1.jar", "sodium-2.jar", "1", "2"),
        new("extra", "extra-1.jar.disabled", "extra-2.jar.disabled", "1", "2"),
        new("library", null, "library-1.jar", null, "1"),
    ];

    string Files() => string.Join(" ", Directory.GetFiles(Path.Combine(_s.Dir, "mods")).Select(Path.GetFileName).Order(StringComparer.Ordinal));
    const string Old = "extra-1.jar.disabled sodium-1.jar", New = "extra-2.jar.disabled library-1.jar sodium-2.jar";

    Task<string> Round() => SafeChange.RunAsync(_s, "updating the mods", "before-update", () => ModUpdates.Apply(_s, Swaps), null, new Lines(_lines));

    [Fact]
    public async Task UpdatesAndCanBeUndoneWithoutTouchingTheWorld()
    {
        SafeChange.TryStart = (_, _) => Task.FromResult(SafeChange.Outcome.Works);
        Assert.Contains("off again", await Round());
        Assert.Equal(New, Files());
        Assert.Equal(3, ModUpdates.Last(_s)!.Swaps.Count);

        File.WriteAllText(Path.Combine(_s.Dir, "world", "level.dat"), "built after");
        await ModUpdates.UndoAsync(_s, new Lines(_lines));
        Assert.Equal(Old, Files());
        Assert.Equal("built after", File.ReadAllText(Path.Combine(_s.Dir, "world", "level.dat")));
        Assert.Null(ModUpdates.Last(_s)); // only once
    }

    [Fact]
    public async Task GoesBackByItselfWhenTheServerCrashes()
    {
        SafeChange.TryStart = (s, _) =>
        {
            Assert.Equal(New, Files()); // it was tried with the new files
            File.WriteAllText(Path.Combine(s.Dir, "world", "level.dat"), "half converted");
            Directory.CreateDirectory(Path.Combine(s.Dir, "logs"));
            File.WriteAllText(Path.Combine(s.Dir, "logs", "latest.log"), "\t - Mod 'sodium' (sodium) 2 requires any version of fabric-api, which is missing!\n");
            return Task.FromResult(SafeChange.Outcome.Crashed);
        };
        var e = await Assert.ThrowsAsync<InvalidOperationException>(Round);
        Assert.Contains("back to how it was", e.Message);
        Assert.Contains("sodium requires any version of fabric-api", e.Message);
        Assert.Equal(Old, Files());
        Assert.Equal("built before", File.ReadAllText(Path.Combine(_s.Dir, "world", "level.dat")));
    }

    [Fact]
    public async Task AChangeThatFailsHalfwayLeavesNothingBehind()
    {
        File.Delete(Path.Combine(_s.Dir, ".hostpilot", "mod-updates", "library-1.jar")); // an antivirus took it
        await Assert.ThrowsAsync<FileNotFoundException>(Round);
        Assert.Equal(Old, Files());
    }

    [Fact]
    public async Task KeepsTheUpdateWhenTheStartFailedForAnotherReason()
    {
        SafeChange.TryStart = (_, _) => Task.FromResult(SafeChange.Outcome.NotStarted);
        Assert.Contains("not checked", await Round());
        Assert.Equal(New, Files());
    }
}
