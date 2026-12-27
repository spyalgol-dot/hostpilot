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
        if (s.State != ServerState.Running) return;
        foreach (var t in s.Config.Schedule)
        {
            if (!TimeSpan.TryParse(t.Time, out var at)) continue;
            var due = now.Date + at;
            var minutesLeft = (int)Math.Round((due - now).TotalMinutes);
            try
            {
                if (t.Action == "restart" && minutesLeft is 5 or 1 && s.TakesCommands)
                    await s.SendAsync($"say Scheduled restart in {minutesLeft} minute{(minutesLeft == 1 ? "" : "s")}.");
                if (minutesLeft != 0) continue;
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
        if (!ValidWebhook(url)) return;
        await DiscordGate.WaitAsync();
        try
        {
            var body = new JsonObject { ["username"] = s.Config.Name, ["content"] = text };
            using var res = await Http.Client.PostAsync(url, new StringContent(body.ToJsonString(), System.Text.Encoding.UTF8, "application/json"));
            await Task.Delay(1000); // stay well inside Discord's rate limit
        }
        catch (HttpRequestException) { }
        finally
        {
            DiscordGate.Release();
        }
    }
}
