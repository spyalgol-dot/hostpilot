using System.Diagnostics;
using HostPilot.Core;

namespace HostPilot.Tests;

/// <summary>Runs only where HOSTPILOT_LIVE=1 (the "server types" workflow): it downloads real servers.</summary>
public sealed class LiveTheoryAttribute : TheoryAttribute
{
    public LiveTheoryAttribute()
    {
        if (Environment.GetEnvironmentVariable("HOSTPILOT_LIVE") != "1") Skip = "Downloads real servers; set HOSTPILOT_LIVE=1 to run it.";
    }
}

/// <summary>
/// Installs each server type for real and starts it, without accepting Minecraft's EULA: a server that's put together
/// right then stops by itself and asks for that. It proves the download, the arguments and the Java version.
/// </summary>
public class LiveServerTypeTests
{
    /// <summary>Hangar's search, versions, download and fingerprint, with a plugin that has been there for years; and the mod that keeps friends' mods current.</summary>
    [LiveTheory]
    [InlineData("ViaVersion", "1.21.4")]
    public async Task HangarFindsAndInstallsAPlugin(string name, string mc)
    {
        var hits = (await Hangar.SearchAsync(name, mc))["hits"]!.AsArray();
        Assert.Contains(hits.Take(5), h => (string?)h!["title"] == name);
        var id = (string)hits.First(h => (string?)h!["title"] == name)!["project_id"]!;
        var version = await Hangar.LatestAsync(id, mc) ?? throw new Exception($"No {name} for {mc}");
        var dir = Directory.CreateTempSubdirectory("hp-live-").FullName;
        await Hangar.InstallAsync(version, dir);
        Assert.Single(Directory.GetFiles(dir, "*.jar"));
        Assert.Equal((string?)version["id"], (string?)(await Hangar.VersionAsync((string)version["id"]!))["id"]);
        foreach (var loader in new[] { "fabric", "neoforge", "forge" })
            Assert.NotNull(await Mods.LatestAsync(ModSync.Id, "1.21.1", [loader], default));
    }

    [LiveTheory]
    [InlineData("fabric", null)]
    [InlineData("vanilla", null)]
    [InlineData("paper", "1.21.4")]
    [InlineData("paper", "1.12.2")]
    [InlineData("purpur", "1.21.4")]
    [InlineData("neoforge", "1.21.1")]
    [InlineData("forge", "1.20.1")]
    [InlineData("forge", "1.12.2")]
    public async Task InstallsAndStarts(string type, string? mc)
    {
        var versions = await ServerTypes.VersionsAsync(type);
        mc ??= versions[0];
        Assert.Contains(mc, versions);
        var dir = Directory.CreateTempSubdirectory("hp-live-").FullName;
        var log = new Progress<string>(Console.WriteLine);
        var installed = await ServerTypes.InstallAsync(type, mc, null, dir, log);
        Assert.DoesNotContain(Directory.GetFiles(dir), f => f.Contains("installer"));

        var major = await Versions.JavaMajorAsync(mc);
        var psi = new ProcessStartInfo(await Java.ResolveAsync(major, log))
            { WorkingDirectory = dir, UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (var a in Java.Flags(1024, major).Concat(installed.LaunchArgs)) psi.ArgumentList.Add(a);
        using var p = Process.Start(psi)!;
        var (output, errors) = (p.StandardOutput.ReadToEndAsync(), p.StandardError.ReadToEndAsync());
        using var limit = new CancellationTokenSource(TimeSpan.FromMinutes(8));
        try { await p.WaitForExitAsync(limit.Token); }
        catch (OperationCanceledException) { p.Kill(true); }
        var text = await output + await errors;
        Assert.True(File.Exists(Path.Combine(dir, "eula.txt")) || text.Contains("EULA", StringComparison.OrdinalIgnoreCase),
            $"{type} {mc} didn't get as far as the EULA:\n{text[Math.Max(0, text.Length - 3000)..]}");
    }
}
