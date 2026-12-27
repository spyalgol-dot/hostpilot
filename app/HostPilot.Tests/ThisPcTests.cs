using System.Diagnostics;
using HostPilot.Core;

namespace HostPilot.Tests;

/// <summary>Servers that were on come back after the PC restarts, and the PC stays awake only while it should.</summary>
public sealed class ThisPcTests : IDisposable
{
    readonly string _dir = Directory.CreateTempSubdirectory("hp-pc-").FullName;

    public ThisPcTests() => new ServerConfig { Name = "Test", McVersion = "1.21.4" }.Save(_dir);
    public void Dispose() => Directory.Delete(_dir, true);

    string Mark => Path.Combine(_dir, ".hostpilot", "was-on");

    void LeaveMark()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Mark)!);
        File.WriteAllText(Mark, "");
    }

    [Fact]
    public void AServerThatWasOnIsRememberedOnce()
    {
        Assert.False(new ServerInstance(_dir, new Hub()).TakeWasOn()); // never started
        LeaveMark();
        var s = new ServerInstance(_dir, new Hub());
        Assert.True(s.TakeWasOn());
        Assert.False(s.TakeWasOn()); // the next restart doesn't bring it back unless it really started
    }

    [Fact]
    public async Task StoppingItYourselfForgetsIt()
    {
        LeaveMark(); // it crashed, was about to restart, and someone pressed Stop
        var s = new ServerInstance(_dir, new Hub());
        await s.StopAsync();
        Assert.False(File.Exists(Mark));
    }

    [Fact]
    public void AProgramKeepsTheSameMarkForEveryoneWhoLooks()
    {
        using var p = Process.Start(OperatingSystem.IsWindows() ? new ProcessStartInfo("ping", "-n 30 127.0.0.1") { CreateNoWindow = true, RedirectStandardOutput = true } : new ProcessStartInfo("sleep", "30"))!;
        try
        {
            using var again = Process.GetProcessById(p.Id);
            Assert.Equal(ProcessTree.Started(p), ProcessTree.Started(again));
            // Linux: the kernel's own count, because .NET works the clock time out anew in every program that asks.
            if (OperatingSystem.IsLinux())
                Assert.StartsWith(File.ReadAllText($"/proc/{p.Id}/stat").Split(") ")[^1].Split(' ')[19] + "-", ProcessTree.Started(p));
        }
        finally { p.Kill(); }
    }

    [Fact]
    public void ARunningServerIsFoundAgainAndStaysMeantToBeOn()
    {
        using var me = Process.GetCurrentProcess(); // any live process will do
        File.WriteAllText(Path.Combine(_dir, ".hostpilot.pid"), $"{me.Id} {ProcessTree.Started(me)}");
        new ServerConfig { Name = "Test", Game = Games.Custom, GamePort = 27015, Custom = new CustomServer { Exe = "server.exe" }, Loader = "" }.Save(_dir);
        var s = new ServerInstance(_dir, new Hub());
        s.TryReattach();
        Assert.True(s.IsRunning);
        Assert.True(File.Exists(Mark));
        Assert.False(s.TakeWasOn()); // it's on: nothing to start
        Assert.True(File.Exists(Mark));
        Assert.True(ThisPc.ShouldStayAwake("on", [s]));
        Assert.False(ThisPc.ShouldStayAwake("players", [s])); // nobody plays
        Assert.False(ThisPc.ShouldStayAwake("off", [s]));
    }

    [Theory]
    [InlineData(143, true)] // Java, told that the session closes
    [InlineData(1073807364, true)]
    [InlineData(1, false)] // a crash
    [InlineData(0, false)]
    [InlineData(null, false)]
    public void KnowsWindowsClosingFromACrash(int? code, bool windows) => Assert.Equal(windows, ServerInstance.EndedByWindows(code));

    [Fact]
    public void ReadsWindowsStartupSwitch()
    {
        Assert.False(ThisPc.Disabled(null)); // never touched in Task Manager
        Assert.False(ThisPc.Disabled([2, 0, 0, 0]));
        Assert.True(ThisPc.Disabled([3, 0, 0, 0]));
    }

    [Fact]
    public void NobodyOnMeansThePcMaySleep()
    {
        var s = new ServerInstance(_dir, new Hub());
        Assert.False(ThisPc.ShouldStayAwake("players", [s]));
        Assert.False(ThisPc.ShouldStayAwake("on", [s]));
    }
}
