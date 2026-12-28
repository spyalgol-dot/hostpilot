using System.Text;
using System.Text.Json.Nodes;

namespace HostPilot.Core;

/// <summary>
/// The assistant in the panel: answers questions about hosting and about the host's own servers, with the server's
/// settings and recent console in view, using the free local AI (Ollama). Nothing leaves this PC. It can also offer
/// to do things (<see cref="AssistantActions"/>), which happen only after the host says yes.
/// </summary>
public static class Assistant
{
    public sealed record Message(string Role, string Content);
    /// <summary>What the assistant says, and what it offers to do about it.</summary>
    public sealed record Answer(string Reply, AssistantActions.Offer? Offer = null)
    {
        /// <summary>Several things, one yes.</summary>
        public List<AssistantActions.Offer>? Plan { get; init; }
        /// <summary>The offer comes from the user's own plain words, not from the AI.</summary>
        public bool Own { get; init; }
        /// <summary>The reply is HostPilot's own sentence, so the panel may translate it.</summary>
        public bool Fixed { get; init; }
        /// <summary>Already done, because the host always allows it.</summary>
        public AssistantActions.Done? Done { get; init; }
    }
    sealed class Saved { public string? Model { get; set; } }

    static string SettingsFile => Path.Combine(Paths.Root, "assistant.json");
    static readonly SemaphoreSlim OneAtATime = new(1, 1);
    static readonly HttpClient Client = new() { Timeout = TimeSpan.FromMinutes(3) };

    public static string Model
    {
        get
        {
            try { return Json.ReadOrSetAside<Saved>(SettingsFile)?.Model is { Length: > 0 } m ? m : LocalAi.AssistantDefault; }
            catch (IOException) { return LocalAi.AssistantDefault; }
        }
        set
        {
            if (!LocalAi.ValidModel(value)) throw new InvalidOperationException("That isn't a model name Ollama knows (like qwen2.5:1.5b).");
            Json.Write(SettingsFile, new Saved { Model = value.Trim() });
        }
    }

    const string Guide = """
        You are Chaos, the assistant inside HostPilot, a free Windows app that hosts game servers on the user's own PC.
        HostPilot runs Minecraft (Fabric with mods, live inventories, chat, scripts and an AI Bot player; Paper and
        Purpur with plugins; NeoForge and Forge with mods and modpacks; and Vanilla), Valheim, Palworld,
        Satisfactory, Enshrouded, 7 Days to Die, Terraria, Project Zomboid, Rust, and custom servers (any dedicated server program the user picks).
        Each server has pages in the menu on the left: Overview, Console, Chat, Players, Friends (how they join, and who may),
        Mods (called Plugins on Paper and Purpur, Packs on Vanilla), World, Backups, Files, Scripts, Community and Settings.
        Friends connect through Tailscale (free, both install it), playit.gg (free tunnel for some games), ZeroTier,
        Radmin VPN, or by opening ports on the router (all on the Friends page).
        Custom servers: How it starts, in Settings, sets the program, its command line ({port}, {name}, {password},
        {players} and {dir} are filled in), the ports, an optional log file, a "ready" line and the save folder.
        Answer briefly and practically, in plain words, as steps when there are steps. Use the server details and
        console lines you are given. If you aren't sure of a fact, like a game's exact port or command-line flags,
        say so and suggest checking the game's own server guide. Never invent settings HostPilot doesn't have.
        Your tone is friendly and a tiny bit cheeky: one short light remark at most, and none when something broke or someone is
        upset. Never joke about people, and never let a joke change a fact, a number or a step. Don't guess if a player is he or she.
        You can't do anything yourself except through the offer tool, when you have it; never say that you have done something.
        """;

    /// <summary>Asks the local AI; server (optional) adds that server's settings and recent console, crash adds its latest crash report.</summary>
    public static async Task<Answer> AskAsync(List<Message> messages, ServerInstance? server, bool crash, CancellationToken ct = default, string? theme = null)
    {
        var talk = (messages ?? []).Where(m => m.Role is "user" or "assistant" && !string.IsNullOrWhiteSpace(m.Content))
            .TakeLast(12).Select(m => new Message(m.Role, m.Content.Length > 2000 ? m.Content[..2000] : m.Content)).ToList();
        if (talk.Count == 0 || talk[^1].Role != "user") throw new InvalidOperationException("Ask something first.");

        // "Restart the server" needs no AI: instant, and it works before one is set up.
        var asked = talk[^1].Content;
        if (server != null && AssistantActions.PlanFromWords(asked, server) is { } acts) return await OfferAsync(server, acts, ct) with { Own = true };
        if (AssistantActions.FromWords(asked, server?.Config.Name) is { } act && (server != null || act.Do == "theme"))
            return await OfferAsync(server, [act.Do == "theme" ? act with { Name = theme } : act], ct) with { Own = true };

        var model = await ReadyAsync();
        var msgs = new JsonArray { new JsonObject { ["role"] = "system", ["content"] = Guide + (server == null ? "" : "\n\n" + Context(server, crash)) } };
        foreach (var m in talk) msgs.Add(new JsonObject { ["role"] = m.Role, ["content"] = m.Content });
        var body = new JsonObject
        {
            ["model"] = model,
            ["messages"] = msgs,
            ["stream"] = false,
            ["keep_alive"] = "5m",
            ["options"] = new JsonObject { ["num_ctx"] = 8192, ["temperature"] = 0.3, ["num_predict"] = 700 },
        };
        if (server != null && AssistantActions.MayOffer(asked)) body["tools"] = AssistantActions.Tools();
        if (!await OneAtATime.WaitAsync(TimeSpan.FromSeconds(30), ct)) throw new InvalidOperationException("Chaos is still answering. Try again in a moment.");
        try
        {
            for (var plain = !body.ContainsKey("tools"); ; plain = true)
            {
                if (plain) body.Remove("tools");
                using var res = await Client.PostAsync($"{ScriptAi.BaseUrl}/api/chat", new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json"), ct);
                var text = await res.Content.ReadAsStringAsync(ct);
                var reply = Json.ParseOrNull(text);
                if (!res.IsSuccessStatusCode)
                {
                    // Not every model can pick actions; those that can't still answer questions.
                    if (!plain) continue;
                    throw new InvalidOperationException($"The AI couldn't answer: {(string?)reply?["error"] ?? res.ReasonPhrase}.");
                }
                var said = ((string?)reply?["message"]?["content"])?.Trim() ?? "";
                if (!plain && AssistantActions.AllFromAi(reply?["message"]) is { Count: > 0 } picked)
                {
                    var offer = await OfferAsync(server!, [.. picked.Select(p => p.Do == "theme" ? p with { Name = theme } : p)], ct);
                    return said.Length > 0 && (offer.Offer ?? (object?)offer.Plan) != null ? offer with { Reply = said, Fixed = false } : offer;
                }
                if (said.Length > 0) return new(said);
                if (plain) return new("I don't have an answer for that.");
            }
        }
        catch (TaskCanceledException) when (!ct.IsCancellationRequested) { throw new InvalidOperationException("The AI took too long. A smaller model answers faster (Setup page)."); }
        catch (HttpRequestException) { throw new InvalidOperationException("The free AI stopped answering. Open the Setup page to start it again."); }
        finally { OneAtATime.Release(); }
    }

    /// <summary>Gets the free AI on this PC going, or says what's missing. Gives back the model to ask.</summary>
    static async Task<string> ReadyAsync()
    {
        var status = await LocalAi.StatusAsync();
        if (!status.Installed) throw new InvalidOperationException("The assistant needs the free AI on this PC. Set it up on the Setup page (one click).");
        if (!status.Running) await LocalAi.StartAsync();
        var model = Model;
        if (!LocalAi.Has(status.Running ? status : await LocalAi.StatusAsync(), model))
            throw new InvalidOperationException($"The assistant's model ({model}) isn't downloaded yet. Download it on the Setup page.");
        if (await BotPlayer.AiRoomAsync(model) is { } why) throw new InvalidOperationException($"Not enough free memory for Chaos right now: {why}.");
        return model;
    }

    /// <summary>One piece of writing, with nothing to pick or do. For the storyteller.</summary>
    internal static async Task<string> WriteAsync(string system, string prompt, CancellationToken ct = default)
    {
        var body = new JsonObject
        {
            ["model"] = await ReadyAsync(),
            ["messages"] = new JsonArray { new JsonObject { ["role"] = "system", ["content"] = system }, new JsonObject { ["role"] = "user", ["content"] = prompt } },
            ["stream"] = false,
            ["keep_alive"] = "1m",
            ["options"] = new JsonObject { ["num_ctx"] = 4096, ["temperature"] = 0.8, ["num_predict"] = 500 },
        };
        if (!await OneAtATime.WaitAsync(TimeSpan.FromSeconds(30), ct)) throw new InvalidOperationException("Chaos is still answering. Try again in a moment.");
        try
        {
            using var res = await Client.PostAsync($"{ScriptAi.BaseUrl}/api/chat", new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json"), ct);
            var reply = Json.ParseOrNull(await res.Content.ReadAsStringAsync(ct));
            if (!res.IsSuccessStatusCode) throw new InvalidOperationException($"The AI couldn't answer: {(string?)reply?["error"] ?? res.ReasonPhrase}.");
            return ((string?)reply?["message"]?["content"])?.Trim() ?? "";
        }
        catch (TaskCanceledException) when (!ct.IsCancellationRequested) { throw new InvalidOperationException("The AI took too long. A smaller model answers faster (Setup page)."); }
        catch (HttpRequestException) { throw new InvalidOperationException("The free AI stopped answering. Open the Setup page to start it again."); }
        finally { OneAtATime.Release(); }
    }

    /// <summary>The offer in words, or why it can't be done as the answer. Something that changes many blocks comes as a plan, with a backup first.</summary>
    static async Task<Answer> OfferAsync(ServerInstance? s, List<AssistantActions.Act> acts, CancellationToken ct)
    {
        try
        {
            if (acts.Count == 1 && await AssistantActions.OfferAsync(s, acts[0], ct) is { Big: false } one) return new(one.Do == "command" ? "I know just the command. Have a look first." : "I can do that. Say the word.", one) { Fixed = true };
            return new("Ooh, a plan. Nothing moves until you say so.") { Plan = await Chaos.PlanAsync(s!, acts, ct), Fixed = true };
        }
        catch (InvalidOperationException e) { return new(e.Message) { Fixed = true }; }
        catch (HttpRequestException) { return new("I can't reach Modrinth right now. Is this PC online?") { Fixed = true }; }
    }

    /// <summary>What the AI is told about the server: its settings, the last console lines, and the latest crash report if asked.</summary>
    internal static string Context(ServerInstance s, bool crash)
    {
        var b = new StringBuilder();
        b.AppendLine($"The user is looking at their server \"{s.Config.Name}\": {s.Game.Name}, {s.State.ToString().ToLowerInvariant()}.");
        b.AppendLine($"Ports: {string.Join(", ", s.Ports.Select(p => $"{p.port} {p.proto.ToUpperInvariant()} ({p.what})"))}. Friends connect with: {s.Config.Connection}.");
        if (s.IsMinecraft) b.AppendLine($"Minecraft {s.Config.McVersion}, {s.Config.Loader}, {s.Config.RamMb} MB of RAM, {s.Players.Count} players online.");
        if (s.Config.Custom is { } c)
            b.AppendLine($"Custom server settings: program \"{c.Exe}\", command line \"{c.Args}\", log {(string.IsNullOrEmpty(c.LogFile) ? "captured by HostPilot" : c.LogFile)}, " +
                         $"ready line \"{c.ReadyText ?? "(none)"}\", saves \"{c.SaveDir ?? "(no backups)"}\", Steam app {c.SteamAppId}.");
        var lines = s.Log().TakeLast(crash ? 80 : 40).Select(l => l.Length > 300 ? l[..300] : l).ToList();
        if (lines.Count > 0) b.AppendLine("Its most recent console lines:").AppendLine(string.Join('\n', lines));
        if (crash && LatestCrashText(s) is { } report) b.AppendLine("Its latest crash report (start):").AppendLine(report);
        return b.ToString();
    }

    static string? LatestCrashText(ServerInstance s)
    {
        try
        {
            var dir = Path.Combine(s.Dir, "crash-reports");
            var file = Directory.Exists(dir) ? Directory.GetFiles(dir, "*.txt").OrderDescending().FirstOrDefault() : null;
            if (file == null) return null;
            var text = File.ReadAllText(file);
            return text.Length > 4000 ? text[..4000] : text;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; }
    }
}
