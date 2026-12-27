using HostPilot.Core;

namespace HostPilot.Tests;

/// <summary>Which mod gets the blame for a crash, for each way the loaders say it.</summary>
public sealed class CrashReportTests : IDisposable
{
    readonly string _dir = Directory.CreateTempSubdirectory("hp-crash-").FullName;
    public CrashReportTests() => new ServerConfig { Name = "Test", McVersion = "1.21.4", Loader = "paper" }.Save(_dir);
    public void Dispose() => Directory.Delete(_dir, true);

    static Mods.Installed Mod(string id, bool on = true) => new($"{id}.jar", on, id, id.ToUpperInvariant(), "1", "*", 1, "");
    static readonly List<Mods.Installed> Have = [Mod("lithium"), Mod("create"), Mod("waystones"), Mod("fabric-api"), Mod("off", false)];

    static CrashReport.Fix? First(string text) => CrashReport.Blame(text, Have).FirstOrDefault();

    [Fact]
    public void AMissingLibraryIsOfferedForDownload()
    {
        var fix = First("[main/ERROR]: Incompatible mods found!\n\t - Mod 'Waystones' (waystones) 21.4.1 requires any version of balm, which is missing!\n")!;
        Assert.Equal(("waystones.jar", "requires any version of balm, which is missing", "balm"), (fix.File, fix.Why, fix.Install));
        // Not one of the well-known libraries: a page with that name could be anyone's.
        Assert.Null(First("\t - Mod 'Waystones' (waystones) 1 requires any version of somethingelse, which is missing!")!.Install);
        // Already there, only the wrong version: getting it again changes nothing.
        Assert.Null(First("\t - Mod 'Waystones' (waystones) 1 requires version 9 or later of mod 'Fabric API' (fabric-api), but only the wrong version is present: 1!")!.Install);
    }

    [Fact]
    public void ReadsNeoForgesList()
    {
        var fix = First("Missing or unsupported mandatory dependencies:\n\tMod ID: 'geckolib', Requested by: 'create', Expected range: '[4.4,)', Actual version: '[MISSING]'")!;
        Assert.Equal(("create.jar", "needs geckolib, which is missing", "geckolib"), (fix.File, fix.Why, fix.Install));
    }

    [Fact]
    public void ReadsACrashReport()
    {
        const string list = "\n-- System Details --\nDetails:\n\tMinecraft Version: 1.21.4\n\tMods:\n\t\tlithium: LITHIUM 1\n\t\tcreate: CREATE 1\n";
        Assert.Equal("create.jar", First("Description: Ticking entity\n\tat net.x.handler$zza000$create$tick(X.java:1)" + list)!.File);
        Assert.Equal("lithium.jar", First("Description: Exception in server tick loop\n\nat x" + list + "\tSuspected Mods: Lithium (lithium)\n")!.File);
        Assert.Equal("waystones.jar", First("-- MOD waystones --\nDetails:\n\tMod File: /mods/waystones.jar" + list)!.File);
        Assert.Null(First("Description: Watching Server\n\tat java.lang.Thread.run" + list)); // the mod list alone blames nobody
        Assert.Null(First("x from mod off" + list)); // switched off already
        Assert.Null(First("[main/INFO]: Loading config from mod create")); // an ordinary log line
    }

    [Fact]
    public void AnOldReportIsNotThisCrash()
    {
        var s = new ServerInstance(_dir, new Hub());
        Assert.Null(CrashReport.Read(s));
        Directory.CreateDirectory(Path.Combine(_dir, "crash-reports"));
        Directory.CreateDirectory(Path.Combine(_dir, "logs"));
        var report = Path.Combine(_dir, "crash-reports", "crash-1-server.txt");
        File.WriteAllText(report, "---- Minecraft Crash Report ----\nDescription: Exception in server tick loop\njava.lang.OutOfMemoryError: Java heap space\n");
        File.WriteAllText(Path.Combine(_dir, "logs", "latest.log"), "[Server thread/INFO]: Done\n");
        var r = CrashReport.Read(s)!;
        Assert.Equal("Exception in server tick loop", r.Cause);
        Assert.Contains("more RAM", r.Hint!);
        File.SetLastWriteTimeUtc(report, DateTime.UtcNow.AddDays(-3));
        Assert.Null(CrashReport.Read(s));
    }
}
