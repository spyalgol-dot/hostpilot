namespace HostPilot.Core;

/// <summary>
/// A map preset for minigame servers (Lucky Block Bedwars, Hunger Games…): a copy of the world in its ready-to-play
/// state, kept in the server folder and put back with one click, or automatically before every start so each round
/// begins on a fresh map.
/// </summary>
public static class MapPreset
{
    public static string Dir(ServerInstance s) => Path.Combine(s.Dir, "hostpilot-map");

    public static DateTime? SavedAt(ServerInstance s) => Directory.Exists(Dir(s)) ? Directory.GetLastWriteTimeUtc(Dir(s)) : null;

    public static Task SaveAsync(ServerInstance s, IProgress<string> log) => Task.Run(() =>
    {
        if (s.IsRunning) throw new InvalidOperationException("Stop the server first, so the map is saved complete.");
        if (!Directory.Exists(s.WorldDir)) throw new InvalidOperationException("This server has no world yet.");
        log.Report("Saving the map as the preset…");
        var temp = Dir(s) + ".new";
        if (Directory.Exists(temp)) Directory.Delete(temp, true);
        WorldImport.Copy(s.WorldDir, temp);
        // Paper's separate Nether and End go inside, as in plain Minecraft; Paper moves them out again when it starts.
        foreach (var (beside, inside) in s.DimensionsBesideWorld()) WorldImport.Copy(beside, Path.Combine(temp, inside));
        if (Directory.Exists(Dir(s))) Directory.Delete(Dir(s), true);
        Directory.Move(temp, Dir(s));
        log.Report("Saved. \"Reset to the preset\" now brings the map back to exactly this.");
    });

    /// <summary>Swaps the world for a fresh copy of the preset.</summary>
    public static Task ResetAsync(ServerInstance s, IProgress<string> log) => Task.Run(() =>
    {
        if (s.IsRunning) throw new InvalidOperationException("Stop the server first.");
        if (!Directory.Exists(Dir(s))) throw new InvalidOperationException("No map preset saved yet.");
        log.Report("Putting the fresh map back…");
        var world = s.WorldDir;
        var temp = world + ".fresh";
        if (Directory.Exists(temp)) Directory.Delete(temp, true);
        WorldImport.Copy(Dir(s), temp); // copy first: a failed copy never leaves the server without a world
        if (Directory.Exists(world)) Directory.Delete(world, true);
        foreach (var (beside, _) in s.DimensionsBesideWorld()) Directory.Delete(beside, true);
        Directory.Move(temp, world);
        log.Report("Fresh map ready.");
    });
}
