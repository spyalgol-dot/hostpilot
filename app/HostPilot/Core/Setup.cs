namespace HostPilot.Core;

/// <summary>
/// What the Setup page shows: each optional extra HostPilot can use, whether this PC has it, and what it's for.
/// Everything here is free. HostPilot can set up the AI, Java and SteamCMD by itself; Tailscale and the Bot are
/// installed separately and HostPilot only finds them.
/// </summary>
public static class Setup
{
    public sealed record Ai(bool Installed, bool Running, string? Version, List<LocalAi.Model> Models,
        string AssistantModel, bool AssistantReady, string ScriptModel, string? BotModel,
        List<Suggestion> Suggested);
    public sealed record Suggestion(string Name, string Size, string Note, bool Downloaded);
    public sealed record Net(bool Installed, bool Running, string? DnsName);
    public sealed record Bot(bool Installed, string Folder);
    public sealed record Overview(Ai Ai, List<int> Java, bool SteamCmd, Net Tailscale, Bot Bot, int Missing);

    public static async Task<Overview> OverviewAsync()
    {
        var ai = await LocalAi.StatusAsync();
        var assistant = Assistant.Model;
        var bot = BotPlayer.Installed;
        Tailscale.State? ts = null;
        if (Tailscale.Installed)
            try { ts = await Tailscale.StatusAsync(); }
            catch (Exception e) when (e is IOException or InvalidOperationException or System.ComponentModel.Win32Exception) { }
        var aiOut = new Ai(ai.Installed, ai.Running, ai.Version, ai.Models, assistant, LocalAi.Has(ai, assistant),
            ScriptAi.DefaultModel, bot ? BotPlayer.ReadSettings().Model : null,
            LocalAi.Suggested.Select(s => new Suggestion(s.Name, s.Size, s.Note, LocalAi.Has(ai, s.Name))).ToList());
        var net = new Net(Tailscale.Installed, ts?.Running == true, ts?.DnsName);
        // "Missing" counts what most hosts want: the free AI with the assistant's model, and a way for friends to join.
        var missing = (aiOut.AssistantReady ? 0 : 1) + (net.Installed ? 0 : 1);
        return new(aiOut, JavaVersions(), File.Exists(Path.Combine(Paths.SteamCmd, "steamcmd.exe")), net, new(bot, BotPlayer.Dir), missing);
    }

    /// <summary>Java versions HostPilot has downloaded itself (it gets the right one for each Minecraft version when needed).</summary>
    static List<int> JavaVersions()
    {
        try
        {
            if (!Directory.Exists(Paths.Java)) return [];
            return Directory.GetDirectories(Paths.Java)
                .Select(d => System.Text.RegularExpressions.Regex.Match(Path.GetFileName(d), @"^temurin-(\d+)$"))
                .Where(m => m.Success).Select(m => int.Parse(m.Groups[1].Value)).Where(v => v is >= 8 and <= 99)
                .Distinct().Order().ToList();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return []; }
    }

    /// <summary>Points HostPilot at the Bot's game folder (the "run-bot" folder that `gradlew botLauncher` makes).</summary>
    public static string UseBotFolder(string? path)
    {
        var dir = (path ?? "").Trim().Trim('"');
        if (dir.Length == 0) throw new InvalidOperationException("Paste the Bot's folder.");
        if (!Path.IsPathFullyQualified(dir)) throw new InvalidOperationException("Use the folder's full path, like C:\\Users\\you\\Documents\\Autopilot\\run-bot.");
        if (!Directory.Exists(dir)) throw new InvalidOperationException("That folder doesn't exist.");
        if (!File.Exists(Path.Combine(dir, "launch.args")))
            throw new InvalidOperationException("That folder has no launch.args, so it isn't the Bot's folder. It's the \"run-bot\" folder that gradlew botLauncher makes.");
        BotPlayer.Dir = Path.GetFullPath(dir);
        Files.WriteAtomic(Path.Combine(Paths.Root, "bot-folder.txt"), BotPlayer.Dir);
        return BotPlayer.Dir;
    }
}
