namespace HostPilot.Core;

/// <summary>
/// Around <see cref="AssistantActions"/>: does what the host said yes to, keeps a list of it with a way back where there
/// is one, runs a plan of several steps, and knows which harmless actions the host switched to "always allow". Those only
/// go by themselves when the host's own plain sentence asked for them: what the AI works out waits for a press, always,
/// because the AI also reads the console, where players can type.
/// </summary>
public static class Chaos
{
    /// <summary>One thing that was done. Undo is what puts it back, null when nothing can.</summary>
    public sealed record Did(string Id, DateTime At, string? Server, string? On, string Text, AssistantActions.Act? Undo = null, bool Undone = false);

    sealed class Saved { public List<string> Always { get; set; } = []; public List<Did> Done { get; set; } = []; }

    /// <summary>What "always allow" can be switched on for: nothing here disconnects anyone, lets anyone in or changes a file.</summary>
    public static readonly string[] Harmless = ["start", "backup", "say", "weather", "time", "give", "teleport", "theme"];

    public const int MostSteps = 8;
    const int MostKept = 100;
    static readonly object Gate = new();
    static string File => Path.Combine(Paths.Root, "chaos.json");

    static Saved Read() => Json.ReadOrSetAside<Saved>(File) ?? new();
    static T Change<T>(Func<Saved, T> f)
    {
        lock (Gate)
        {
            var saved = Read();
            var r = f(saved);
            Json.Write(File, saved);
            return r;
        }
    }

    public static List<string> Always { get { lock (Gate) return [.. Read().Always.Where(Harmless.Contains)]; } }
    /// <summary>Newest first.</summary>
    public static List<Did> Done { get { lock (Gate) return [.. Read().Done.AsEnumerable().Reverse()]; } }

    public static void Allow(string? what, bool on)
    {
        if (!Harmless.Contains(what)) throw new InvalidOperationException("That always waits for your yes.");
        Change(s => { s.Always.RemoveAll(a => a == what || !Harmless.Contains(a)); if (on) s.Always.Add(what!); return 0; });
    }

    public static void Forget() => Change(s => { s.Done.Clear(); return 0; });

    /// <summary>Asks the assistant. An action that's always allowed, asked for in plain words, is done straight away.</summary>
    public static async Task<Assistant.Answer> AskAsync(ServerManager mgr, List<Assistant.Message> messages, ServerInstance? s, bool crash, string? theme, CancellationToken ct = default)
    {
        var a = await Assistant.AskAsync(messages, s, crash, ct, theme);
        if (!a.Own || a.Offer is not { } o || !Always.Contains(o.Do)) return a;
        try { return a with { Reply = "", Done = await DoAsync(mgr, s, new(o.Do, o.Name, o.Value), ct) }; }
        catch (InvalidOperationException e) { return new(e.Message) { Fixed = true }; }
    }

    /// <summary>The host's yes to one thing: checked again, done, and written down.</summary>
    public static async Task<AssistantActions.Done> DoAsync(ServerManager mgr, ServerInstance? s, AssistantActions.Act act, CancellationToken ct = default) =>
        act.Do == "command" && ChaosCommands.Check(act.Value).Big ? throw new InvalidOperationException("That can change many blocks, so it only goes as a plan with a backup first.")
        : await OneAsync(mgr, s, act, ct);

    static async Task<AssistantActions.Done> OneAsync(ServerManager mgr, ServerInstance? s, AssistantActions.Act act, CancellationToken ct = default)
    {
        // Adding a mod is named by its id by now, so there's nothing to look up again.
        var (title, back) = act.Do == "add" ? ("Add a mod or plugin", null)
            : (await AssistantActions.OfferAsync(s, act, ct) is var o ? o.Title : "", AssistantActions.Back(s, act));
        var done = await AssistantActions.RunAsync(mgr, s, act, ct);
        var id = Guid.NewGuid().ToString("N")[..12];
        Change(x =>
        {
            x.Done.Add(new(id, DateTime.UtcNow, act.Do == "theme" ? null : s?.Id, act.Do == "theme" ? null : s?.Config.Name, title, back));
            if (x.Done.Count > MostKept) x.Done.RemoveRange(0, x.Done.Count - MostKept);
            return 0;
        });
        return done with { Id = id, CanUndo = back != null };
    }

    public static async Task<AssistantActions.Done> UndoAsync(ServerManager mgr, string? id, CancellationToken ct = default)
    {
        var did = Done.FirstOrDefault(d => d.Id == id) ?? throw new InvalidOperationException("That isn't on the list any more.");
        if (did.Undone) throw new InvalidOperationException("That's already undone.");
        if (did.Undo is not { } back) throw new InvalidOperationException("That can't be undone.");
        var done = await AssistantActions.PutBackAsync(mgr, did.Server == null ? null : mgr.Get(did.Server), back, ct);
        Change(s => { var i = s.Done.FindIndex(d => d.Id == id); if (i >= 0) s.Done[i] = s.Done[i] with { Undone = true }; return 0; });
        return done;
    }

    /// <summary>
    /// Words every step of a plan as if the ones before it were done, so a mistake shows before anything runs. Puts a
    /// backup in front when a step can change many blocks.
    /// </summary>
    public static async Task<List<AssistantActions.Offer>> PlanAsync(ServerInstance s, List<AssistantActions.Act> acts, CancellationToken ct = default)
    {
        if (acts.Count == 0) throw new InvalidOperationException("There's nothing in that plan.");
        if (acts.Count > MostSteps) throw new InvalidOperationException($"That's a lot at once. I take up to {MostSteps} steps.");
        var steps = new List<AssistantActions.Offer>();
        bool? on = null;
        foreach (var act in acts)
        {
            if (act.Do == "theme") throw new InvalidOperationException("Ask me to change the theme on its own.");
            var o = await AssistantActions.OfferAsync(s, act, ct, on);
            if (o.Big && !steps.Any(x => x.Do == "backup")) steps.Insert(0, await AssistantActions.OfferAsync(s, new("backup"), ct));
            steps.Add(o);
            on = act.Do switch { "start" or "restart" => true, "stop" => false, _ => on };
        }
        return steps;
    }

    /// <summary>The host's one yes to a whole plan: step by step, and nothing after a step that fails.</summary>
    public static async Task<ServerManager.Job> RunPlanAsync(ServerManager mgr, ServerInstance s, List<AssistantActions.Act> acts, CancellationToken ct = default)
    {
        var steps = await PlanAsync(s, acts, ct);
        return mgr.RunJob($"Do {steps.Count} things on {s.Config.Name}", async log =>
        {
            for (var i = 0; i < steps.Count; i++)
            {
                log.Report($"{i + 1} of {steps.Count}: {steps[i].Title}");
                try { await StepAsync(mgr, s, steps[i]); }
                catch (Exception e)
                {
                    throw new InvalidOperationException($"Step {i + 1} ({steps[i].Title}) didn't work: {e.Message} {(i + 1 < steps.Count ? "The steps after it were left out." : "")}".Trim());
                }
            }
            return s.Id;
        });
    }

    /// <summary>Tests don't wait this long for a server that never comes up.</summary>
    internal static TimeSpan Patience = TimeSpan.FromMinutes(10);

    static async Task StepAsync(ServerManager mgr, ServerInstance s, AssistantActions.Offer o)
    {
        var done = await OneAsync(mgr, s, new(o.Do, o.Name, o.Value));
        if (done.Job is { } job)
        {
            while (!job.Done) await Task.Delay(100);
            if (job.Error != null) throw new InvalidOperationException(job.Error);
        }
        if (o.Do is not ("start" or "restart")) return;
        for (var until = DateTime.UtcNow + Patience; s.State != ServerState.Running; await Task.Delay(250))
        {
            if (s.State is ServerState.Crashed or ServerState.Stopped) throw new InvalidOperationException("The server didn't start. The Console page says why.");
            if (DateTime.UtcNow > until) throw new InvalidOperationException("The server takes too long to start.");
        }
    }
}
