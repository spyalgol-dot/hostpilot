using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace HostPilot.Core;

/// <summary>A daily job: restart (with warnings), backup, or any console command.</summary>
public sealed class ScheduledTask
{
    public string Time { get; set; } = "05:00"; // local time, HH:mm
    public string Action { get; set; } = "restart"; // restart | backup | command
    public string? Command { get; set; }
}

/// <summary>Scheduled jobs, automatic backups and Discord messages.</summary>
public static class Upkeep
{
    /// <summary>Runs once a minute per server.</summary>
    public static async Task MinuteAsync(ServerInstance s, DateTime now)
    {
        // Everything since the last look, so a round that comes late skips nothing. Not after the PC slept: a restart hours late helps nobody.
        var from = s.ScheduleSeen is { } seen && seen < now && now - seen < TimeSpan.FromMinutes(10) ? seen : now.AddMinutes(-1);
        s.ScheduleSeen = now;
        if (s.State != ServerState.Running) return;
        foreach (var t in s.Config.Schedule)
        {
            if (!TimeSpan.TryParse(t.Time, System.Globalization.CultureInfo.InvariantCulture, out var at)) continue;
            bool Now(int early) => new[] { -1, 0, 1 }.Any(day => now.Date.AddDays(day) + at - TimeSpan.FromMinutes(early) is var due && due > from && due <= now);
            try
            {
                if (t.Action == "restart" && !Now(0) && s.TakesCommands)
                {
                    if (Now(1)) await s.SendAsync("say Scheduled restart in 1 minute.");
                    else if (Now(5)) await s.SendAsync("say Scheduled restart in 5 minutes.");
                }
                if (!Now(0)) continue;
                switch (t.Action)
                {
                    case "restart": _ = s.RestartAsync(); break;
                    case "backup": await Backups.CreateAsync(s, "scheduled"); break;
                    case "command" when !string.IsNullOrWhiteSpace(t.Command): await s.SendAsync(t.Command.TrimStart('/')); break;
                }
                s.AppendLog([$"[HostPilot] Scheduled {t.Action} ran."]);
            }
            catch (Exception e) when (e is InvalidOperationException or IOException or UnauthorizedAccessException)
            {
                s.AppendLog([$"[HostPilot] Scheduled {t.Action} failed: {e.Message}"]);
                if (t.Action == "backup") Notices.BackupFailed(s, e.Message);
            }
        }
        if (s.Config.BackupEveryHours > 0 && now - s.LastBackup > TimeSpan.FromHours(s.Config.BackupEveryHours))
        {
            s.LastBackup = now;
            try
            {
                await Backups.CreateAsync(s, "auto");
                Notices.Over($"backup:{s.Id}");
                await BackupTools.WeeklyAsync(s);
            }
            catch (Exception e) when (e is InvalidOperationException or IOException or UnauthorizedAccessException)
            {
                s.AppendLog([$"[HostPilot] Automatic backup failed: {e.Message}"]);
                Notices.BackupFailed(s, e.Message);
            }
        }
    }

    // ---------- Discord ----------

    static readonly SemaphoreSlim DiscordGate = new(1, 1);

    public static bool ValidWebhook(string? url) =>
        url is { Length: > 0 } && Regex.IsMatch(url, @"^https://(discord\.com|discordapp\.com|ptb\.discord\.com|canary\.discord\.com)/api/webhooks/\d+/[\w-]+$");

    public static async Task DiscordAsync(ServerInstance s, string text)
    {
        if (DiscordBot.Takes(s)) { DiscordBot.Tell(s, text); return; }
        var url = s.Config.DiscordWebhook;
        if (ValidWebhook(url)) await PostAsync(url!, s.Config.Name, text);
    }

    internal static async Task PostAsync(string url, string name, string text)
    {
        await DiscordGate.WaitAsync();
        try
        {
            var body = new JsonObject { ["username"] = name, ["content"] = text, ["allowed_mentions"] = new JsonObject { ["parse"] = new JsonArray() } }; // a player called @everyone calls nobody
            using var res = await Http.Client.PostAsync(url, new StringContent(body.ToJsonString(), System.Text.Encoding.UTF8, "application/json"));
            await Task.Delay(1000); // stay well inside Discord's rate limit
        }
        catch (Exception e) when (e is HttpRequestException or OperationCanceledException) { }
        finally
        {
            DiscordGate.Release();
        }
    }
}
