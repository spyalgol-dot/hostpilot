using System.Diagnostics;
using System.Formats.Tar;
using System.IO.Compression;
using HostPilot.Core;

namespace HostPilot.Tests;

/// <summary>What HostPilot does differently on a Linux computer or with its panel open elsewhere. Most of it can be checked on any PC.</summary>
public sealed class LinuxTests : IDisposable
{
    readonly string _dir = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "hp-linux-" + Guid.NewGuid().ToString("n")[..8])).FullName;
    public void Dispose() => Directory.Delete(_dir, true);

    string Put(string file, string text, DateTime? at = null)
    {
        var full = Path.Combine(_dir, file);
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        File.WriteAllText(full, text);
        if (at is { } t) File.SetLastWriteTimeUtc(full, t);
        return full;
    }

    // ---------- the service ----------

    [Fact]
    public void TheServiceKeepsServersRunningWhenHostPilotRestarts()
    {
        var unit = LinuxInstall.Unit("/home/ann/.local/lib/hostpilot", null);
        Assert.Contains("ExecStart=\"/home/ann/.local/lib/hostpilot/hostpilot\" run\n", unit.ReplaceLineEndings("\n"));
        Assert.Contains("KillMode=process\n", unit.ReplaceLineEndings("\n"));
        Assert.DoesNotContain("Environment=", unit);
    }

    [Theory]
    [InlineData("/data/my \"games\"", "HOSTPILOT_HOME=/data/my \\\"games\\\"")]
    [InlineData("/data/100%", "HOSTPILOT_HOME=/data/100%%")]
    [InlineData("/data/a$b", "HOSTPILOT_HOME=/data/a$$b")]
    public void AnOddFolderNameReachesTheServiceAsItIs(string folder, string written) =>
        Assert.Contains($"\nEnvironment=\"{written}\"\nRestart=always\n", LinuxInstall.Unit("/p", folder).ReplaceLineEndings("\n"));

    // ---------- updating ----------

    string Package(string root, string text)
    {
        var from = Path.Combine(_dir, "pack-" + Guid.NewGuid().ToString("n")[..6]);
        Directory.CreateDirectory(Path.Combine(from, root, "wwwroot"));
        File.WriteAllText(Path.Combine(from, root, "hostpilot"), text);
        File.WriteAllText(Path.Combine(from, root, "wwwroot", "index.html"), text);
        if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(Path.Combine(from, root, "hostpilot"), (UnixFileMode)0b111_101_101);
        var file = from + ".tar.gz";
        using var gz = new GZipStream(File.Create(file), CompressionLevel.Fastest);
        TarFile.CreateFromDirectory(from, gz, false);
        return file;
    }

    [Fact]
    public async Task AnUpdateSwapsTheProgramAndKeepsTheOldOneUntilTheNewOneStarts()
    {
        var program = Path.Combine(_dir, "lib", "hostpilot");
        Put("lib/hostpilot/hostpilot", "1");
        Put("lib/hostpilot/gone-in-2.dll", "1");
        await LinuxInstall.ReplaceAsync(Package("hostpilot", "2"), program + Path.DirectorySeparatorChar);
        Assert.Equal("2", File.ReadAllText(Path.Combine(program, "hostpilot")));
        Assert.Equal("2", File.ReadAllText(Path.Combine(program, "wwwroot", "index.html")));
        Assert.False(File.Exists(Path.Combine(program, "gone-in-2.dll")));
        Assert.Equal("1", File.ReadAllText(Path.Combine(program + ".old", "hostpilot")));
        Assert.False(Directory.Exists(program + ".new"));
        if (!OperatingSystem.IsWindows()) Assert.True(File.GetUnixFileMode(Path.Combine(program, "hostpilot")).HasFlag(UnixFileMode.UserExecute));

        await LinuxInstall.ReplaceAsync(Package("hostpilot", "3"), program); // straight after, with the old one still there
        Assert.Equal("2", File.ReadAllText(Path.Combine(program + ".old", "hostpilot")));
        LinuxInstall.ClearOld(program + Path.DirectorySeparatorChar);
        Assert.False(Directory.Exists(program + ".old"));
        Assert.Equal("3", File.ReadAllText(Path.Combine(program, "hostpilot")));
    }

    [Fact]
    public async Task SomethingElseNeverReplacesTheProgram()
    {
        var program = Path.Combine(_dir, "lib", "hostpilot");
        Put("lib/hostpilot/hostpilot", "1");
        await Assert.ThrowsAsync<InvalidDataException>(() => LinuxInstall.ReplaceAsync(Package("other", "2"), program));
        await Assert.ThrowsAnyAsync<Exception>(() => LinuxInstall.ReplaceAsync(Put("broken.tar.gz", "not a package"), program));
        Assert.Equal("1", File.ReadAllText(Path.Combine(program, "hostpilot")));
    }

    [Fact]
    public void OnlyTheInstalledServiceUpdatesItself() => Assert.False(LinuxInstall.CanReplaceItself(_dir));

    // ---------- what this computer can run, and keeping things safe on it ----------

    [Fact]
    public void LinuxOffersTheGamesItCanRun()
    {
        Assert.Contains(Games.Here, g => g.Id == Games.Minecraft);
        Assert.Contains(Games.Here, g => g.Id == Games.Lobby);
        Games.CheckHere(null); // Minecraft
        if (OperatingSystem.IsWindows()) Assert.Equal(Games.All.Count, Games.Here.Count());
        else
        {
            Assert.Equal(2, Games.Here.Count());
            Assert.Contains("Windows PC", Assert.Throws<InvalidOperationException>(() => Games.CheckHere("valheim")).Message);
        }
    }

    [Fact]
    public void AKeyComesBackAsItWasAndNobodyElseCanReadIt()
    {
        var file = Path.Combine(_dir, "keys", "a.key");
        PcSecret.Write(file, [1, 2, 3]);
        PcSecret.Write(file, [4, 5, 6, 7]);
        Assert.Equal([4, 5, 6, 7], PcSecret.Read(file));
#if LINUX
        Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(file));
        Assert.Single(Directory.GetFiles(Path.GetDirectoryName(file)!));
#endif
    }

    [Fact]
    public void ARemovedServerIsKeptForAMonth()
    {
        var name = "gone-" + Guid.NewGuid().ToString("n")[..6];
        Put($"{name}/world/level.dat", "w");
        ServerManager.PutAside(Path.Combine(_dir, name));
        var removed = Path.Combine(Paths.Root, "removed");
        var kept = Assert.Single(Directory.GetDirectories(removed, "*" + name));
        var notOurs = Directory.CreateDirectory(Path.Combine(removed, "20200101-notes-" + name)).FullName;
        Assert.False(Directory.Exists(Path.Combine(_dir, name)));
        ServerManager.ClearRemoved(DateTime.UtcNow.AddDays(29));
        Assert.Equal("w", File.ReadAllText(Path.Combine(kept, "world", "level.dat")));
        ServerManager.ClearRemoved(DateTime.UtcNow.AddDays(31));
        Assert.False(Directory.Exists(kept));
        Assert.True(Directory.Exists(notOurs));
        Directory.Delete(notOurs);
    }

    // ---------- a panel that's open on another computer ----------

    [Fact]
    public void AnotherComputerGetsTheNewestExport()
    {
        var exports = Directory.CreateDirectory(Path.Combine(Paths.Root, "exports")).FullName;
        var (old, fresh) = (Path.Combine(exports, "old.zip"), Path.Combine(exports, "fresh.zip"));
        File.WriteAllText(old, "o");
        File.WriteAllText(fresh, "f");
        File.SetLastWriteTimeUtc(old, DateTime.UtcNow.AddYears(1));
        File.SetLastWriteTimeUtc(fresh, DateTime.UtcNow.AddYears(2));
        try { Assert.Equal(new TakeAway.Item(fresh, "fresh.zip", false), TakeAway.Find(exports + Path.DirectorySeparatorChar)); }
        finally { File.Delete(old); File.Delete(fresh); }
    }

    [Fact]
    public void AFriendsPackIsOneFile()
    {
        var id = "p" + Guid.NewGuid().ToString("n")[..6];
        var pack = Directory.CreateDirectory(Path.Combine(Paths.Root, "friend-packs", id)).FullName;
        File.WriteAllText(Path.Combine(pack, "Mine.mrpack"), "m");
        Assert.Equal(new TakeAway.Item(Path.Combine(pack, "Mine.mrpack"), "Mine.mrpack", false), TakeAway.Find(pack));
        File.WriteAllText(Path.Combine(pack, "How to join.txt"), "h");
        var both = TakeAway.Find(pack);
        Assert.True(both.Temporary);
        using (var zip = ZipFile.OpenRead(both.File)) Assert.Equal(["How to join.txt", "Mine.mrpack"], zip.Entries.Select(e => e.Name).Order(StringComparer.Ordinal));
        File.Delete(both.File);
        Directory.Delete(pack, true);
    }

    [Fact]
    public void NothingElseCanBeTaken()
    {
        foreach (var no in new[] { Paths.Root, Paths.Servers, Path.Combine(Paths.Root, "friend-packs"), Path.Combine(Paths.Root, "friend-packs", "..", "servers"),
            Path.Combine(Paths.Root, "exports", "..", "keys"), Path.Combine(Paths.Root, "settings.json"), _dir, "/", "" })
            Assert.ThrowsAny<Exception>(() => TakeAway.Find(no));
    }

    [Fact]
    public void AnIconIsExactlyWhatMinecraftWants()
    {
        var png = new byte[80];
        ((byte[])[0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0, 0, 0, 13, (byte)'I', (byte)'H', (byte)'D', (byte)'R', 0, 0, 0, 64, 0, 0, 0, 64]).CopyTo(png, 0);
        Assert.True(FilesApi.IsIcon(png));
        Assert.False(FilesApi.IsIcon(png[..40]));
        Assert.False(FilesApi.IsIcon([]));
        png[19] = 65;
        Assert.False(FilesApi.IsIcon(png));
    }
}
