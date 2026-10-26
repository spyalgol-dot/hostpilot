namespace HostPilot.Core;

/// <summary>The "make it fast" mod set: server-side only, vanilla-behaving, all with 26.3 builds on Modrinth.</summary>
public static class Optimizer
{
    /// <summary>Modrinth slug → what it does (shown in the log). Moonrise is left out on purpose: it conflicts with C2ME.</summary>
    public static readonly (string Slug, string Why)[] Mods =
    [
        ("lithium", "general game-logic speedups"),
        ("c2me-fabric", "faster chunk loading and generation on all CPU cores"),
        ("ferrite-core", "less memory"),
        ("scalablelux", "faster lighting"),
        ("krypton", "lighter networking"),
        ("spark", "lag profiler"),
        ("chunky", "pre-generate the world ahead of players"),
    ];

    public static async Task InstallAsync(string mc, string modsDir, IProgress<string> log, CancellationToken ct = default)
    {
        if (!Directory.GetFiles(modsDir, "fabric-api*.jar").Any())
            await Try("fabric-api", "needed by most mods");
        foreach (var (slug, why) in Mods) await Try(slug, why);

        async Task Try(string slug, string why)
        {
            try
            {
                var file = await Modrinth.InstallLatestAsync(slug, mc, "fabric", modsDir, ct);
                log.Report($"Added {file} ({why}).");
            }
            catch (Exception e) when (e is InvalidOperationException or HttpRequestException)
            {
                log.Report($"Skipped {slug}: {e.Message}");
            }
        }
    }
}
