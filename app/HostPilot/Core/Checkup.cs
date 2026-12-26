namespace HostPilot.Core;

/// <summary>
/// "Performance check": the settings that make a friends' server heavy, each with a one-click fix. Only reads
/// files (no server commands), so it's free to run whenever the Overview opens. Fixes change settings only; they
/// take effect at the next restart, which the host chooses.
/// </summary>
public static class Checkup
{
    public sealed record Finding(string Id, string Level, string Title, string Text, string? FixLabel);

    public static List<Finding> Run(ServerInstance s)
    {
        var p = s.Props();
        var list = new List<Finding>();
        var view = p.GetInt("view-distance", 10);
        if (view > 12)
            list.Add(new("view", view > 16 ? "bad" : "warn", $"View distance is {view} chunks",
                $"Every player is sent all chunks {view} away: about {Math.Pow(2 * view + 1, 2) / 441:0.#}× what 10 sends. " +
                "That fills the server's memory, sends chunks in big bursts (lag over Tailscale) and makes your own game work harder too. " +
                "Players can still see further with client mods like Distant Horizons or Bobby.", "Set to 10"));
        if (p.GetInt("simulation-distance", 10) > 8)
            list.Add(new("sim", "warn", $"Simulation distance is {p.GetInt("simulation-distance", 10)} chunks",
                "Mobs, crops and redstone tick this far around every player. 6 is plenty for friends and costs far less CPU.", "Set to 6"));
        if (p.Get("sync-chunk-writes") != "false")
            list.Add(new("sync", "warn", "Chunk saves wait for the disk",
                "With sync-chunk-writes on, the server pauses on every chunk save until Windows confirms the write: the classic once-a-minute stutter.",
                "Turn off"));
        var mods = Directory.Exists(Path.Combine(s.Dir, "mods"))
            ? Directory.GetFiles(Path.Combine(s.Dir, "mods"), "*.jar").Select(f => Path.GetFileName(f).ToLowerInvariant()).ToList() : [];
        if (mods.Any(m => m.StartsWith("moonrise")) && mods.Any(m => m.StartsWith("c2me")))
            list.Add(new("conflict", "bad", "Moonrise and C2ME are both installed",
                "Both replace the chunk system and fight each other (crashes, broken chunks). Keep one: remove C2ME on the Mods page.", null));
        // Only once the view distance is sane: 4 GB isn't enough for 64 chunks.
        if (s.Config.RamMb > 4096 && view <= 12 && p.GetInt("max-players", 20) <= 12)
            list.Add(new("ram", "info", $"Memory limit is {s.Config.RamMb / 1024.0:0.#} GB",
                "4 GB is enough for up to 10 friends at this view distance. Java grows to its limit and keeps it, so a lower limit leaves more for your own game.",
                "Set to 4 GB"));
        return list;
    }

    /// <summary>Applies one fix; returns what changed, in words.</summary>
    public static string Fix(ServerInstance s, string id)
    {
        string done;
        if (id == "ram")
        {
            s.UpdateConfig(c => c.RamMb = 4096);
            done = "Memory limit set to 4 GB";
        }
        else
        {
            var (key, value) = id switch
            {
                "view" => ("view-distance", "10"),
                "sim" => ("simulation-distance", "6"),
                "sync" => ("sync-chunk-writes", "false"),
                _ => throw new InvalidOperationException("Nothing to fix there."),
            };
            var p = s.Props();
            p.Set(key, value);
            p.Save(Path.Combine(s.Dir, "server.properties"));
            s.Push();
            done = $"{key} set to {value}";
        }
        return done + (s.IsRunning ? ". It applies at the next restart." : ".");
    }
}
