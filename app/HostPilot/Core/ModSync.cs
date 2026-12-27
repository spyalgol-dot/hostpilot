using System.Text.RegularExpressions;

namespace HostPilot.Core;

/// <summary>
/// Friends' mods that stay current by themselves, with AutoModpack: a friend adds that one mod, joins once and presses
/// Install. Later changes reach them when they join. The files come over the server's own port, so it works with every
/// way of connecting, and the address in the invite carries the server's fingerprint, so a friend's game knows it's
/// talking to the right server before it takes anything from it.
/// </summary>
public static partial class ModSync
{
    public const string Id = "automodpack";
    const string Pin = "#amp2=";

    public sealed record Status(bool Fits, bool On, string? Address, string? Waiting);

    public static bool Fits(ServerInstance s) => s.IsMinecraft && ServerTypes.AddonDir(s.Config) == "mods";

    static Mods.Installed? Jar(ServerInstance s) => Mods.List(s).FirstOrDefault(m => m.Id == Id);
    public static bool On(ServerInstance s) => Fits(s) && Jar(s) is { Enabled: true };

    public static async Task AddAsync(ServerInstance s, IProgress<string> log, CancellationToken ct = default)
    {
        if (!Fits(s)) throw new InvalidOperationException("Friends don't need any mods for this server, so there's nothing to keep current.");
        if (s.IsRunning) throw new InvalidOperationException("Stop the server first.");
        if (Jar(s) is { } jar) { if (!jar.Enabled) Mods.SetEnabled(s, jar.File, true); }
        else await Mods.InstallAsync(s, Id, log, ct);
        log.Report("Ready. Start the server once, and the new invite is there.");
    }

    public static void Remove(ServerInstance s)
    {
        if (s.IsRunning) throw new InvalidOperationException("Stop the server first.");
        if (Jar(s) is { } jar) Mods.Retire(s, jar.File);
        s.UpdateConfig(c => c.ModSyncPin = null);
    }

    /// <summary>
    /// AutoModpack turns away everyone without it unless told otherwise, phones and voice-only friends included. Its
    /// settings file has had several names and forms; whichever is there gets that one word changed.
    /// </summary>
    internal static bool LetOthersIn(ServerInstance s)
    {
        var changed = false;
        foreach (var file in new[] { "server.toml", "server.conf", "automodpack-server.json" }.Select(f => Path.Combine(s.Dir, "automodpack", f)).Where(File.Exists))
        {
            var text = File.ReadAllText(file);
            var next = Required().Replace(text, "$1false", 1);
            if (next == text) continue;
            Files.WriteAtomic(file, next);
            changed = true;
        }
        return changed;
    }

    [GeneratedRegex("""^([ \t]*"?(?:require-automodpack|require-modpack|requireAutoModpackOnClient)"?[ \t]*[:=][ \t]*)true\b""", RegexOptions.Multiline)]
    private static partial Regex Required();

    /// <summary>The fingerprint in AutoModpack's answer to "automodpack invite", or null.</summary>
    internal static string? PinIn(string answer) => Fingerprint().Match(answer) is { Success: true } m ? m.Groups[1].Value : null;

    [GeneratedRegex("#amp2=([A-Za-z0-9:_=+/-]{16,200})")] private static partial Regex Fingerprint();

    /// <summary>Once the server answers: lets friends without the mod in too, and learns the fingerprint for the invite.</summary>
    public static async Task LearnAsync(ServerInstance s)
    {
        if (!Directory.Exists(Path.Combine(s.Dir, "automodpack")) || !On(s)) return;
        if (LetOthersIn(s)) await s.SendAsync("automodpack config reload");
        // The address only gets the fingerprint put behind it; any will do, and this one says nothing about the PC.
        if (PinIn(await s.SendAsync("automodpack invite localhost")) is { } pin && pin != s.Config.ModSyncPin) s.UpdateConfig(c => c.ModSyncPin = pin);
    }

    /// <summary>The address friends paste, with the fingerprint, or null while either is missing.</summary>
    public static string? Address(ServerInstance s, string? address) =>
        address != null && s.Config.ModSyncPin is { } pin && On(s) ? address + Pin + pin : null;

    public static async Task<Status> StatusAsync(ServerInstance s)
    {
        if (!Fits(s)) return new(false, false, null, null);
        if (!On(s)) return new(true, false, null, null);
        if (s.Config.ModSyncPin == null && s.State == ServerState.Running)
            try { await LearnAsync(s); }
            catch (Exception e) when (e is InvalidOperationException or IOException) { } // it answers once its pack is ready
        var address = await Connections.AddressAsync(s);
        return new(true, true, Address(s, address), address == null ? "Set up How friends join first." : s.Config.ModSyncPin != null ? null
            : s.State == ServerState.Running ? "It's still putting the mods together. Look again in a minute." : "Start the server once to make the address.");
    }
}
