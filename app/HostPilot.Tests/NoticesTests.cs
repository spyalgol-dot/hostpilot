using HostPilot.Core;

namespace HostPilot.Tests;

/// <summary>Problems are told once, not every minute, and again when they come back.</summary>
public sealed class NoticesTests : IDisposable
{
    readonly string _dir = Directory.CreateTempSubdirectory("hp-notice-").FullName;
    readonly string _drive = $"Z{Guid.NewGuid():n}:\\"; // told problems are remembered for the whole run

    public NoticesTests() => new ServerConfig { Name = "Test", McVersion = "1.21.4" }.Save(_dir);
    public void Dispose() => Directory.Delete(_dir, true);

    [Fact]
    public void AFullDriveIsToldOnceADay()
    {
        var now = DateTime.UtcNow;
        Assert.False(Notices.CheckDisk(_drive, 50L << 30, now));
        Assert.True(Notices.CheckDisk(_drive, 1L << 30, now));
        Assert.False(Notices.CheckDisk(_drive, 1L << 30, now.AddMinutes(1)));
        Assert.True(Notices.CheckDisk(_drive, 1L << 30, now.AddHours(25)));
    }

    [Fact]
    public void AFullDriveIsNewsAgainAfterItWasFixed()
    {
        var now = DateTime.UtcNow;
        Assert.True(Notices.CheckDisk(_drive, 1L << 30, now));
        Notices.CheckDisk(_drive, Notices.Low + 1000, now); // barely above: not fixed
        Assert.False(Notices.CheckDisk(_drive, 1L << 30, now.AddMinutes(1)));
        Notices.CheckDisk(_drive, 20L << 30, now);
        Assert.True(Notices.CheckDisk(_drive, 1L << 30, now.AddMinutes(2)));
    }

    [Fact]
    public void AnUnpluggedDriveIsNoError() => Notices.CheckDisks(["/", @"Q:\nothing-here", _dir]);

    [Fact]
    public async Task ABrokenSecondCopyIsTold()
    {
        var told = new List<string>();
        Action<string, string> show = (title, text) => { lock (told) told.Add($"{title}|{text}"); };
        Notices.Show += show;
        try
        {
            File.WriteAllText(Path.Combine(_dir, "server.properties"), "motd=x\n");
            var s = new ServerInstance(_dir, new Hub());
            var name = "Broken copy " + Guid.NewGuid().ToString("N")[..6]; // other tests, running beside this one, break copies too
            s.UpdateConfig(c => { c.Name = name; c.BackupCopyTo = Path.Combine(_dir, "gone"); });
            await Backups.CreateAsync(s, "manual");
            await Backups.CreateAsync(s, "manual");
            lock (told) Assert.Single(told.Where(t => t.StartsWith(name) && t.Contains("second backup copy") && t.Contains("isn't there")));
            Directory.Delete(Path.Combine(Paths.Backups, s.Id), true);
        }
        finally { Notices.Show -= show; }
    }
}
