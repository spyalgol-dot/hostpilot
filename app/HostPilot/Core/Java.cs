using System.Formats.Tar;
using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;

namespace HostPilot.Core;

/// <summary>
/// Finds a Java runtime of the right major version, or downloads Temurin.
/// Never trusts PATH: on this kind of machine PATH java is often an old Java 8.
/// </summary>
public static class Java
{
    /// <summary>Two servers that need the same Java at once wait for one download instead of fighting over it.</summary>
    static readonly SemaphoreSlim Gate = new(1, 1);

    public static async Task<string> ResolveAsync(int major, IProgress<string>? log = null, CancellationToken ct = default)
    {
        if (Find(major) is { } have) return have;
        await Gate.WaitAsync(ct);
        try { return Find(major) ?? await DownloadAsync(major, log, ct); }
        finally { Gate.Release(); }
    }

    static string? Find(int major) => Candidates().Where(home => MajorOf(home) == major)
        .Select(Program).FirstOrDefault(File.Exists);

    static string Program(string home) => Path.Combine(home, "bin", OperatingSystem.IsWindows() ? "java.exe" : "java");

    static IEnumerable<string> Candidates()
    {
        var pf = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        var appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        string[] roots = !OperatingSystem.IsWindows() ? [Paths.Java, "/usr/lib/jvm"] :
        [
            Paths.Java,
            Path.Combine(pf, "Eclipse Adoptium"),
            Path.Combine(pf, "Java"),
            Path.Combine(pf, "Microsoft"),
            Path.Combine(pf, "Zulu"),
            Path.Combine(appData, ".auto-mcs", "Tools", "java"),
        ];
        foreach (var root in roots.Where(Directory.Exists))
        foreach (var dir in Directory.GetDirectories(root))
            yield return dir;
    }

    /// <summary>Major version from the JDK's release file ("1.8.0_331" → 8, "25.0.4" → 25), or 0.</summary>
    public static int MajorOf(string home)
    {
        var release = Path.Combine(home, "release");
        if (!File.Exists(release)) return 0;
        var m = Regex.Match(File.ReadAllText(release), "JAVA_VERSION=\"(\\d+)(?:\\.(\\d+))?");
        if (!m.Success) return 0;
        var first = int.Parse(m.Groups[1].Value);
        return first == 1 && m.Groups[2].Success ? int.Parse(m.Groups[2].Value) : first;
    }

    static async Task<string> DownloadAsync(int major, IProgress<string>? log, CancellationToken ct)
    {
        log?.Report($"Downloading Java {major} (Eclipse Temurin)…");
        var windows = OperatingSystem.IsWindows();
        var file = Path.Combine(Paths.Cache, $"temurin-{major}{(windows ? ".zip" : ".tar.gz")}");
        await Http.DownloadAsync(
            $"https://api.adoptium.net/v3/binary/latest/{major}/ga/{Build}/jre/hotspot/normal/eclipse",
            file, null, log, ct);
        var tmp = Path.Combine(Paths.Java, $".extract-{major}");
        if (Directory.Exists(tmp)) Directory.Delete(tmp, true);
        if (windows) ZipFile.ExtractToDirectory(file, tmp);
        else
        {
            // A tar keeps what a zip here would lose: which files are programs, and the links between them.
            Directory.CreateDirectory(tmp);
            await using var packed = File.OpenRead(file);
            await using var tar = new GZipStream(packed, CompressionMode.Decompress);
            await TarFile.ExtractToDirectoryAsync(tar, tmp, overwriteFiles: true, ct);
        }
        var inner = Directory.GetDirectories(tmp).Single();
        var home = Path.Combine(Paths.Java, $"temurin-{major}");
        if (Directory.Exists(home)) Directory.Delete(home, true);
        Directory.Move(inner, home);
        Directory.Delete(tmp, true);
        File.Delete(file);
        return Program(home);
    }

    /// <summary>Which of Adoptium's builds fits this PC, as its web address names it.</summary>
    static string Build => OperatingSystem.IsWindows() ? "windows/x64"
        : $"linux/{(RuntimeInformation.OSArchitecture == Architecture.Arm64 ? "aarch64" : "x64")}";

    /// <summary>
    /// JVM flags: Aikar's G1 set, tuned for a host who plays on the same PC. Xms is a quarter of Xmx
    /// rather than equal: the whole Xms is committed at launch and the heap never shrinks below it.
    /// G1 hands memory back to Windows when it's mostly free (JEP 346) and, via the periodic GC, once the
    /// server goes quiet; a busy server collects every few seconds, so the periodic GC never fires there.
    /// </summary>
    public static List<string> Flags(int ramMb, int major)
    {
        var big = ramMb >= 12 * 1024;
        var flags = new List<string>
        {
            $"-Xms{Math.Max(512, ramMb / 4)}M", $"-Xmx{ramMb}M",
            "-XX:MinHeapFreeRatio=15", "-XX:MaxHeapFreeRatio=40",
            "-XX:+UseG1GC", "-XX:+ParallelRefProcEnabled", "-XX:MaxGCPauseMillis=200",
            "-XX:+UnlockExperimentalVMOptions", "-XX:+DisableExplicitGC",
            $"-XX:G1NewSizePercent={(big ? 40 : 30)}", $"-XX:G1MaxNewSizePercent={(big ? 50 : 40)}",
            $"-XX:G1HeapRegionSize={(big ? 16 : 8)}M", $"-XX:G1ReservePercent={(big ? 15 : 20)}",
            "-XX:G1HeapWastePercent=5", "-XX:G1MixedGCCountTarget=4",
            $"-XX:InitiatingHeapOccupancyPercent={(big ? 20 : 15)}",
            "-XX:G1MixedGCLiveThresholdPercent=90", "-XX:G1RSetUpdatingPauseTimePercent=5",
            "-XX:SurvivorRatio=32", "-XX:+PerfDisableSharedMem", "-XX:MaxTenuringThreshold=1",
            "-Dusing.aikars.flags=https://mcflags.emc.gs", "-Daikars.new.flags=true",
            "-Dlog4j2.formatMsgNoLookups=true",
        };
        // Java 12+ only (JEP 346): Java 8 refuses to start on an option it doesn't know (1.8.9 modpacks need Java 8).
        if (major >= 12) flags.Insert(2, "-XX:G1PeriodicGCInterval=60000");
        if (major >= 24) flags.AddRange(["--enable-native-access=ALL-UNNAMED", "--sun-misc-unsafe-memory-access=allow"]);
        // Java 25 (JEP 519): 8-byte object headers. Minecraft is millions of tiny objects, so the same world
        // fits in roughly 10–20% less heap, which means fewer and shorter GC pauses (the lag spikes).
        if (major >= 25) flags.Add("-XX:+UseCompactObjectHeaders");
        return flags;
    }
}
