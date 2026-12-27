using System.IO.Compression;
using HostPilot.Core;

namespace HostPilot.Tests;

/// <summary>Backups that go wrong: damaged files, a full keep list, a second place that's gone, a restore that can't finish.</summary>
public sealed class BackupTests : IDisposable
{
    readonly string _root = Directory.CreateTempSubdirectory("hp-backup-").FullName;
    readonly ServerInstance _s;
    readonly List<string> _lines = [];
    readonly IProgress<string> _log;

    sealed class Lines(List<string> to) : IProgress<string> { public void Report(string value) => to.Add(value); }

    public BackupTests()
    {
        _log = new Lines(_lines);
        var dir = Path.Combine(_root, $"srv-{Guid.NewGuid():n}");
        Write(dir, "server.properties", "level-name=world\nserver-port=25565\n");
        Write(dir, "world/level.dat", "first");
        Write(dir, "world/region/r.0.0.mca", new string('a', 50_000));
        new ServerConfig { Name = "Test", McVersion = "1.21.4" }.Save(dir);
        _s = new ServerInstance(dir, new Hub());
    }

    public void Dispose()
    {
        if (Directory.Exists(Backups.Dir(_s))) Directory.Delete(Backups.Dir(_s), true);
        Directory.Delete(_root, true);
    }

    static void Write(string dir, string file, string text)
    {
        var path = Path.Combine(dir, file);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text);
    }

    string Read(string file) => File.ReadAllText(Path.Combine(_s.Dir, file));
    string Folder(string name) => Directory.CreateDirectory(Path.Combine(_root, name)).FullName;

    [Fact]
    public async Task RestoresExactlyWhatWasThere()
    {
        var backup = await Backups.CreateAsync(_s, "manual");
        Write(_s.Dir, "world/level.dat", "second");
        Write(_s.Dir, "world/region/r.1.0.mca", "made later");
        _s.UpdateConfig(c => c.Name = "Renamed since");
        await Backups.RestoreAsync(_s, Path.GetFileName(backup), _log);
        Assert.Equal("first", Read("world/level.dat"));
        Assert.False(File.Exists(Path.Combine(_s.Dir, "world", "region", "r.1.0.mca"))); // nothing newer mixed in
        Assert.Equal("Renamed since", ServerConfig.Load(_s.Dir).Name); // HostPilot's own settings aren't part of a restore
        Assert.False(Directory.Exists(Path.Combine(_s.Dir, ".hostpilot", "restore")));
        Assert.Contains(await Backups.ListAsync(_s), b => b.File.Contains("before-restore"));
    }

    [Fact] // Paper's Nether sits beside the world: a Nether from later doesn't belong with the restored world
    public async Task RestoreAlsoTakesBackPapersNether()
    {
        var backup = await Backups.CreateAsync(_s, "manual");
        Write(_s.Dir, "world_nether/DIM-1/region/r.0.0.mca", "made later");
        await Backups.RestoreAsync(_s, Path.GetFileName(backup), _log);
        Assert.False(Directory.Exists(Path.Combine(_s.Dir, "world_nether")));
        await Backups.RestoreAsync(_s, (await Backups.ListAsync(_s)).First(b => b.File.Contains("before-restore")).File, _log);
        Assert.Equal("made later", Read("world_nether/DIM-1/region/r.0.0.mca"));
    }

    [Fact]
    public async Task RestoringTheOldestDoesNotCleanItUpFirst()
    {
        _s.UpdateConfig(c => c.BackupKeep = 2);
        var oldest = Path.GetFileName(await Backups.CreateAsync(_s, "manual"));
        Write(_s.Dir, "world/level.dat", "second");
        await Backups.CreateAsync(_s, "manual");
        await Backups.RestoreAsync(_s, oldest, _log);
        Assert.Equal("first", Read("world/level.dat"));
    }

    [Fact]
    public async Task ADamagedBackupChangesNothing()
    {
        _s.UpdateConfig(c => c.SmallBackups = false);
        var backup = await Backups.CreateAsync(_s, "manual");
        // Same length, one byte different in the middle of the stored data: only the checksum can tell.
        using (var zip = ZipFile.Open(backup, ZipArchiveMode.Update)) zip.Entries.ToList().ForEach(e => e.Delete());
        using (var zip = ZipFile.Open(backup, ZipArchiveMode.Update))
        using (var w = new StreamWriter(zip.CreateEntry("world/level.dat", CompressionLevel.NoCompression).Open())) w.Write("UNTOUCHED-MARKER");
        var bytes = File.ReadAllBytes(backup);
        var at = bytes.AsSpan().IndexOf("UNTOUCHED-MARKER"u8);
        bytes[at + 3] ^= 1;
        File.WriteAllBytes(backup, bytes);
        var e = await Assert.ThrowsAsync<InvalidOperationException>(() => Backups.RestoreAsync(_s, Path.GetFileName(backup), _log));
        Assert.Contains("damaged", e.Message);
        Assert.Equal("first", Read("world/level.dat"));

        File.WriteAllBytes(backup, bytes[..(bytes.Length / 2)]); // cut off
        await Assert.ThrowsAsync<InvalidOperationException>(() => Backups.RestoreAsync(_s, Path.GetFileName(backup), _log));
        Assert.Equal("first", Read("world/level.dat"));
    }

    [Fact]
    public async Task ABackupCannotWriteOutsideTheServer()
    {
        Directory.CreateDirectory(Backups.Dir(_s));
        var file = Path.Combine(Backups.Dir(_s), "20260101-000000-manual.zip");
        using (var zip = ZipFile.Open(file, ZipArchiveMode.Create))
        {
            using (var w = new StreamWriter(zip.CreateEntry("../../escaped.txt").Open())) w.Write("x");
            using (var w = new StreamWriter(zip.CreateEntry("world/level.dat").Open())) w.Write("from the zip");
        }
        await Backups.RestoreAsync(_s, Path.GetFileName(file), _log);
        Assert.Equal("from the zip", Read("world/level.dat"));
        Assert.Empty(Directory.GetFiles(_root, "escaped.txt", SearchOption.AllDirectories));
        await Assert.ThrowsAsync<InvalidOperationException>(() => Backups.RestoreAsync(_s, "../x.zip", _log));
    }

    [Fact]
    public async Task KeepsASecondCopyAndRestoresFromIt()
    {
        var other = Folder("usb");
        Backups.SetCopyTo(_s, other);
        _s.UpdateConfig(c => c.BackupKeep = 2);
        var first = await Backups.CreateAsync(_s, "manual", _log);
        var copy = Path.Combine(Backups.CopyDir(_s)!, Path.GetFileName(first));
        Assert.Equal(File.ReadAllBytes(first), File.ReadAllBytes(copy));
        Assert.True((await Backups.ListAsync(_s)).Single() is { Here: true, Copied: true });

        // This PC lost its backups: the copy is still listed, and restores.
        File.Delete(first);
        Assert.True((await Backups.ListAsync(_s)).Single() is { Here: false, Copied: true });
        Write(_s.Dir, "world/level.dat", "second");
        await Backups.RestoreAsync(_s, Path.GetFileName(first), _log);
        Assert.Equal("first", Read("world/level.dat"));

        await Backups.CreateAsync(_s, "manual");
        await Backups.CreateAsync(_s, "manual");
        Assert.Equal(2, Directory.GetFiles(Backups.CopyDir(_s)!).Length); // cleaned up there too, and no .part left
    }

    [Fact]
    public async Task ASecondPlaceThatIsGoneNeverFailsTheBackup()
    {
        var other = Folder("usb");
        Backups.SetCopyTo(_s, other);
        Directory.Delete(other, true); // unplugged
        var file = await Backups.CreateAsync(_s, "manual", _log);
        Assert.True(File.Exists(file));
        Assert.False(Directory.Exists(other)); // not recreated as an ordinary folder
        Assert.NotNull(_s.BackupCopyProblem);
        Assert.Contains(_lines, l => l.Contains("second copy"));

        Directory.CreateDirectory(other); // back again: what it missed is copied too
        await Backups.CopyNowAsync(_s, _log);
        Assert.Null(_s.BackupCopyProblem);
        Assert.True((await Backups.ListAsync(_s)).Single().Copied);
    }

    [Fact]
    public void RefusesASecondPlaceThatIsNoHelp()
    {
        Assert.Throws<InvalidOperationException>(() => Backups.SetCopyTo(_s, "usb"));
        Assert.Throws<InvalidOperationException>(() => Backups.SetCopyTo(_s, Path.Combine(_root, "not-there")));
        Assert.Throws<InvalidOperationException>(() => Backups.SetCopyTo(_s, Paths.Backups));
        Assert.Null(_s.Config.BackupCopyTo);
        Backups.SetCopyTo(_s, Folder("ok"));
        Assert.NotNull(_s.Config.BackupCopyTo);
        Backups.SetCopyTo(_s, "");
        Assert.Null(_s.Config.BackupCopyTo);
    }

    [Fact]
    public void KnowsWhatIsInsideWhat()
    {
        var a = Path.Combine(_root, "HostPilot");
        Assert.True(Backups.Inside(a, a));
        Assert.True(Backups.Inside(Path.Combine(a, "backups"), a));
        Assert.False(Backups.Inside(a + "-copies", a));
    }

    [Fact]
    public async Task HoldsTheServerStillWhileItsFilesAreReplaced()
    {
        using (_s.Exclusive("restoring a backup"))
        {
            await _s.StartAsync();
            Assert.Equal(ServerState.Stopped, _s.State);
            Assert.Throws<InvalidOperationException>(() => _s.Exclusive("importing a world"));
        }
        Assert.Null(_s.Work);
        _s.Exclusive("importing a world").Dispose();
    }

    [Fact]
    public async Task TheBackupClockCarriesOverARestart()
    {
        var file = await Backups.CreateAsync(_s, "auto");
        var then = DateTime.Now.AddHours(-20);
        File.SetLastWriteTime(file, then);
        var reopened = new ServerInstance(_s.Dir, new Hub()).LastBackup;
        Assert.True(Math.Abs((reopened - then).TotalSeconds) < 5, $"{reopened} instead of {then}");
    }

    [Fact]
    public void ReadsWhereDropboxIs()
    {
        Assert.Equal([@"C:\Users\me\Dropbox"], OtherPlaces.DropboxFolders("""{"personal":{"path":"C:\\Users\\me\\Dropbox","host":1},"business":null}"""));
        Assert.Empty(OtherPlaces.DropboxFolders("not json"));
    }

    [Fact]
    public async Task TheSummarySaysWhenTheLastBackupWasMade()
    {
        Assert.Null(Backups.NewestSeen(_s.Id));
        await Backups.CreateAsync(_s, "manual");
        var made = Backups.NewestSeen(_s.Id);
        Assert.True(made != null && Math.Abs((made.Value.ToUniversalTime() - DateTime.UtcNow).TotalMinutes) < 5);
        var json = System.Text.Json.JsonSerializer.SerializeToElement(_s.Summary());
        Assert.True(Math.Abs(Field(json, "BackupAt")!.Value - DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()) < 300_000);
        Assert.Null(Field(json, "OnSince")); // it isn't running

        static long? Field(System.Text.Json.JsonElement e, string name) =>
            e.EnumerateObject().First(p => p.Name.Equals(name, StringComparison.OrdinalIgnoreCase)).Value is { ValueKind: System.Text.Json.JsonValueKind.Number } v ? v.GetInt64() : null;
    }
}
