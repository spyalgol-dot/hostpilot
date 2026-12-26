namespace HostPilot.Core;

/// <summary>
/// A change to a server that might stop it from starting (new mods, another Minecraft version): backup, change, start to
/// see if it works, and back to how it was when it crashes. A server that was off is off again afterwards.
/// </summary>
public static class SafeChange
{
    public enum Outcome
    {
        Works,
        Crashed,
        /// <summary>Java never ran (a port in use, no memory): that says nothing about the change.</summary>
        NotStarted,
        /// <summary>Still starting after a long time: it isn't stopped, a big pack can really need that.</summary>
        Slow,
    }

    /// <param name="what">For messages and for whoever tries to start it meanwhile: "updating the mods".</param>
    /// <param name="reason">The backup's label.</param>
    /// <param name="change">Changes the server's files; must be quick (downloads come before this).</param>
    /// <param name="back">Undoes what the backup doesn't hold (HostPilot's own settings).</param>
    /// <returns>What to tell the user after it worked.</returns>
    public static async Task<string> RunAsync(ServerInstance s, string what, string reason, Action change, Action? back, IProgress<string> log, CancellationToken ct = default)
    {
        if (!s.BeginChange()) throw new InvalidOperationException("HostPilot is still changing this server. Try again when that's done.");
        try { return await ChangeAsync(s, what, reason, change, back, log, ct); }
        finally
        {
            s.EndChange();
            // Only now can the others in a shared world have it: it works, or it is back to how it was.
            if (!s.IsRunning && s.Shared is { } shared) _ = shared.AfterStopAsync();
        }
    }

    static async Task<string> ChangeAsync(ServerInstance s, string what, string reason, Action change, Action? back, IProgress<string> log, CancellationToken ct)
    {
        var (wasOn, wasAsleep) = (s.IsRunning, s.Asleep);
        if (s.Shared is { } world)
        {
            await world.PauseSendingAsync();
            // The group's newest world has to be here before the backup, or going back would bring an older one to everyone.
            if (!wasOn)
                using (s.Exclusive(what)) await world.BeforeStartAsync(ct);
        }
        if (wasOn && s.State == ServerState.Running && s.Players.Count > 0)
        {
            await s.SendAsync($"say The server restarts in 15 seconds: HostPilot is {what}.");
            await Task.Delay(15_000, ct);
        }
        if (wasOn) log.Report("Stopping the server…");
        await s.StopAsync(); // also wakes a sleeping one, and calls off a restart after a crash
        string backup;
        try
        {
            using var hold = s.Exclusive(what);
            log.Report("Making a backup first…");
            backup = Path.GetFileName(await Backups.CreateAsync(s, reason, null, ct));
        }
        catch // a full drive, say: nothing changed yet, so it goes on as it was
        {
            if (wasOn) await s.StartAsync();
            else BackToSleep();
            throw;
        }
        try
        {
            using (s.Exclusive(what)) change();
        }
        catch
        {
            await GoBackAsync();
            throw;
        }
        log.Report("Starting it to see if it works…");
        var outcome = await TryStart(s, ct);
        if (outcome == Outcome.Crashed)
        {
            var why = CrashReport.Read(s) is { } r ? r.Fixes.FirstOrDefault() is { } f ? $" {f.Name} {f.Why}." : r.Cause is { } c ? $" It said: {c}." : "" : "";
            log.Report("It crashed. Putting everything back…");
            await GoBackAsync();
            throw new InvalidOperationException($"The server didn't start after {what}, so everything is back to how it was.{why}");
        }
        if (outcome == Outcome.NotStarted)
        {
            BackToSleep();
            return $"Done, but not checked, because the server couldn't start: {s.Error ?? "HostPilot was busy with it."}";
        }
        if (outcome == Outcome.Slow) return "Done. The server is still starting: have a look at its console.";
        if (wasOn) return "Done, and the server is on again.";
        log.Report("It works. Turning it off again, as it was…");
        await s.StopAsync();
        BackToSleep();
        return "Done. The server started fine, and is off again as before.";

        async Task GoBackAsync()
        {
            await s.StopAsync();
            await Backups.RestoreAsync(s, backup, log, CancellationToken.None);
            back?.Invoke();
            if (wasOn) await s.StartAsync();
            else BackToSleep();
        }
        void BackToSleep()
        {
            if (!wasAsleep) return;
            s.UpdateConfig(c => c.Asleep = true);
            s.Sleep();
        }
    }

    /// <summary>Starts it and waits until friends could join, plus a moment: some mods only fail on the first ticks. Tests answer for Java.</summary>
    internal static Func<ServerInstance, CancellationToken, Task<Outcome>> TryStart = async (s, ct) =>
    {
        s.Trying = true; // no restarts and no crash notices while HostPilot itself watches
        try
        {
            await s.StartAsync();
            if (!s.IsRunning && s.State != ServerState.Crashed) return Outcome.NotStarted;
            var ready = 0;
            for (var i = 0; i < 15 * 60; i++)
            {
                await Task.Delay(1000, ct);
                if (!s.IsRunning) return Outcome.Crashed; // also "stopped" with exit code 0: nobody asked it to
                if (s.State == ServerState.Running && ++ready >= 15) return Outcome.Works;
            }
            return Outcome.Slow;
        }
        finally { s.Trying = false; }
    };
}
