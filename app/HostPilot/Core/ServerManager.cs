using System.Collections.Concurrent;

namespace HostPilot.Core;

/// <summary>All servers, plus background jobs (create, import, downloads) that report progress live.</summary>
public sealed class ServerManager
{
    readonly ConcurrentDictionary<string, ServerInstance> _servers = new();
    readonly ConcurrentDictionary<string, Job> _jobs = new();
    public Hub Hub { get; }

    public sealed class Job
    {
        public string Id { get; } = Guid.NewGuid().ToString("n")[..8];
        public string Title { get; init; } = "";
        public List<string> Lines { get; } = [];
        public bool Done { get; set; }
        public string? Error { get; set; }
        public string? Result { get; set; }
    }

    public ServerManager(Hub hub)
    {
        Hub = hub;
        foreach (var dir in Directory.GetDirectories(Paths.Servers))
            if (File.Exists(Path.Combine(dir, ServerConfig.FileName)))
            {
                var s = Add(dir);
                s.TryReattach();
                if (s.Config.Asleep && !s.IsRunning) s.Sleep();
            }
        BotPlayer.Reattach(this);
        _ = SampleLoop();
    }

    public IEnumerable<ServerInstance> All => _servers.Values.OrderBy(s => s.Config.Name, StringComparer.OrdinalIgnoreCase);

    public ServerInstance Get(string id) =>
        _servers.TryGetValue(id, out var s) ? s : throw new KeyNotFoundException($"No server '{id}'.");

    public ServerInstance Add(string dir)
    {
        var s = new ServerInstance(dir, Hub);
        _servers[s.Id] = s;
        s.Push();
        return s;
    }

    /// <summary>Moves the server folder to the Recycle Bin, so a mistake can be undone.</summary>
    public void Delete(string id)
    {
        var s = Get(id);
        if (s.IsRunning) throw new InvalidOperationException("Stop the server before deleting it.");
        Microsoft.VisualBasic.FileIO.FileSystem.DeleteDirectory(s.Dir,
            Microsoft.VisualBasic.FileIO.UIOption.OnlyErrorDialogs,
            Microsoft.VisualBasic.FileIO.RecycleOption.SendToRecycleBin);
        _servers.TryRemove(id, out _);
        Hub.Broadcast(new { t = "deleted", id });
    }

    public IEnumerable<Job> Jobs => _jobs.Values;

    /// <summary>Run work in the background; its progress lines stream to the panel.</summary>
    public Job RunJob(string title, Func<IProgress<string>, Task<string?>> work)
    {
        var job = new Job { Title = title };
        _jobs[job.Id] = job;
        var progress = new Progress<string>(line =>
        {
            lock (job.Lines) job.Lines.Add(line);
            Hub.Broadcast(new { t = "job", job });
        });
        Hub.Broadcast(new { t = "job", job });
        _ = Task.Run(async () =>
        {
            try { job.Result = await work(progress); }
            catch (Exception e) { job.Error = e.Message; }
            job.Done = true;
            Hub.Broadcast(new { t = "job", job });
            await Task.Delay(TimeSpan.FromMinutes(5));
            _jobs.TryRemove(job.Id, out _);
        });
        return job;
    }

    async Task SampleLoop()
    {
        var tick = 0;
        while (true)
        {
            await Task.Delay(2000);
            tick++;
            if (tick % 30 == 0)
                foreach (var s in _servers.Values) _ = Upkeep.MinuteAsync(s, DateTime.Now);
            // Only while a server runs: no point starting tailscale.exe every 30 s for an idle tray icon.
            if (tick % 15 == 1 && Tailscale.Installed && _servers.Values.Any(s => s.IsRunning))
            {
                var ts = await Tailscale.StatusAsync(fresh: true);
                foreach (var s in _servers.Values) _ = s.Link?.PushSettingsAsync(force: false); // new friends' devices
                // Anyone playing through a relay: keep punching until it's direct (relays are where the lag comes from).
                foreach (var p in _servers.Values.SelectMany(s => s.Link?.Players.Values ?? Enumerable.Empty<LinkSession.Player>()))
                    if (System.Net.IPAddress.TryParse((string?)p.Info?["ip"], out var addr) // Java writes IPv6 in full; Tailscale shortens it
                        && ts?.ByIp.TryGetValue(addr.ToString(), out var peer) == true && !peer.Direct)
                        Tailscale.NudgeDirect(addr.ToString());
            }
            // The Bot is an extra: nothing it does may stop this loop (sampling, sleep, backups, schedules).
            try
            {
                await BotPlayer.GuardMemoryAsync();
                await BotPlayer.TendAsync(_servers.Values);
            }
            catch (Exception e) { _servers.Values.FirstOrDefault(s => s.Config.Bot)?.AppendLog([$"[HostPilot] Bot: {e.Message}"]); }
            foreach (var s in _servers.Values)
            {
                s.Sample();
                _ = s.CheckIdleAsync();
                if (tick % 15 == 0) _ = s.RefreshPlayersAsync(); // catch joins the log missed
                if (tick % 300 == 0 && s.Link is { } link) // every 10 minutes
                    foreach (var p in link.Players.Values) s.Snapshots.Take(p.Uuid, p.Name, "auto", p.Inv, p.Ender, null);
            }
            Hub.Broadcast(new
            {
                t = "stats",
                stats = _servers.Values.Select(s => new { s.Id, Cpu = Math.Round(s.Cpu, 1), s.RamMb }),
            });
        }
    }
}
