using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace HostPilot.Core;

/// <summary>
/// The AI "Bot" player: a tiny second Minecraft client from the Autopilot project (`gradlew botLauncher` builds its
/// folder) that joins as "Bot", takes orders in chat and lives its own life in between. HostPilot keeps it on the one
/// server that has it switched on, while that server runs: it joins when the server is ready and is closed when the
/// server stops or sleeps. The Bot logs itself out while it's alone and rejoins when someone comes on.
/// </summary>
public static class BotPlayer
{
    public static string Dir { get; set; } = Environment.GetEnvironmentVariable("HOSTPILOT_BOT") is { Length: > 0 } d ? d
        : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "ClaudeWorkSpace", "Excavator", "run-bot");
    public static bool Installed => File.Exists(Path.Combine(Dir, "launch.args"));
    static string PidFile => Path.Combine(Paths.Root, "bot.pid");
    static string SettingsFile => Path.Combine(Dir, "config", "autopilot-bot.json");

    /// <summary>
    /// Its game commits about 2.5 GB. A Windows PC out of commit crashes whichever program asks next (on 2026-10-29 that
    /// was the host's own game), so the Bot only starts with room to spare and is the first thing closed when it runs low.
    /// </summary>
    public const int StartMemoryMb = 3500, LowMemoryMb = 800;

    static readonly object Gate = new();
    static readonly SemaphoreSlim OneStart = new(1, 1);
    static Process? _proc;
    static ServerInstance? _server;

    /// <summary>The server the Bot's game is running for, or null.</summary>
    public static string? ServerId
    {
        get { lock (Gate) return _proc is { HasExited: false } ? _server?.Id : null; }
    }

    /// <summary>Its player name: the launcher's "--username".</summary>
    public static string Name()
    {
        var lines = File.ReadAllLines(Path.Combine(Dir, "launch.args"));
        var i = Array.IndexOf(lines, "--username");
        return i >= 0 && i + 1 < lines.Length ? lines[i + 1].Trim('"') : "Bot";
    }

    /// <summary>Offline mode only: the Bot has no Minecraft account.</summary>
    public static bool CanJoin(ServerInstance s) => s.Props().Get("online-mode") == "false";

    /// <summary>After an app restart, keep track of a Bot that's still playing.</summary>
    public static void Reattach(ServerManager mgr)
    {
        try
        {
            var parts = File.ReadAllText(PidFile).Split(' ');
            var p = Process.GetProcessById(int.Parse(parts[0]));
            if (p.StartTime.ToUniversalTime().Ticks.ToString(CultureInfo.InvariantCulture) != parts[1])
                throw new InvalidOperationException("pid reused");
            Watch(p, mgr.Get(parts[2]));
        }
        catch (Exception)
        {
            File.Delete(PidFile);
        }
    }

    public static async Task StartAsync(ServerInstance s)
    {
        if (!Installed) throw new InvalidOperationException($"The Bot isn't set up on this PC ({Path.Combine(Dir, "launch.args")} is missing).");
        if (!CanJoin(s)) throw new InvalidOperationException("This server checks Minecraft accounts and the Bot doesn't have one. It can join servers with \"Allow TLauncher players\" on.");
        if (s.State != ServerState.Running) throw new InvalidOperationException("The server isn't running.");
        await OneStart.WaitAsync();
        try
        {
            if (ServerId == s.Id) return;
            Stop(); // one Bot per PC: it moves here
            var free = SystemInfo.Memory().freeCommitMb;
            if (free < StartMemoryMb)
                throw new InvalidOperationException($"Not enough memory for the Bot right now: {free / 1024.0:0.#} GB free, and it needs about {StartMemoryMb / 1024.0:0.#} GB. Close something, or give Windows a bigger page file.");
            var props = s.Props();
            if (props.Get("white-list") == "true") await WhitelistAsync(s);
            PointAiHere();
            var java = await Java.ResolveAsync(25);
            var javaw = Path.Combine(Path.GetDirectoryName(java)!, "javaw.exe");
            var psi = new ProcessStartInfo(File.Exists(javaw) ? javaw : java) { WorkingDirectory = Dir, UseShellExecute = false, CreateNoWindow = true };
            psi.ArgumentList.Add("@launch.args");
            psi.ArgumentList.Add("--quickPlayMultiplayer");
            psi.ArgumentList.Add($"127.0.0.1:{props.GetInt("server-port", 25565)}");
            // Built-in graphics, not the NVIDIA card (Optimus laptops; ignored elsewhere): the card belongs to the host's
            // own game, and beside it the Bot ran out of video memory on a 4 GB RTX 2050 seconds after joining.
            psi.Environment["SHIM_MCCOMPAT"] = "0x800000000";
            var p = Process.Start(psi) ?? throw new InvalidOperationException("The Bot's game didn't start.");
            // Below the server and the host's own game: it's the one that can wait.
            try { p.PriorityClass = ProcessPriorityClass.BelowNormal; } catch (Exception e) when (e is InvalidOperationException or System.ComponentModel.Win32Exception) { }
            File.WriteAllText(PidFile, $"{p.Id} {p.StartTime.ToUniversalTime().Ticks.ToString(CultureInfo.InvariantCulture)} {s.Id}");
            Watch(p, s);
            s.AppendLog([$"[HostPilot] The Bot is joining as {Name()}."]);
            _ = MinimizeAsync(p);
        }
        finally { OneStart.Release(); }
    }

    /// <summary>Starts it and writes any problem to the server's console instead of throwing (server start-up).</summary>
    public static async Task TryStartAsync(ServerInstance s)
    {
        try { await StartAsync(s); }
        catch (Exception e) { s.AppendLog([$"[HostPilot] The Bot couldn't join: {e.Message}"]); }
    }

    public static void Stop()
    {
        Process? p;
        lock (Gate) p = _proc;
        if (p is not { HasExited: false }) return;
        try
        {
            p.Kill();
            p.WaitForExit(5000);
        }
        catch (InvalidOperationException) { /* already gone */ }
    }

    /// <summary>
    /// Called every few seconds: the Bot goes before the host's game or a server runs out of memory. Its AI goes first,
    /// since unloading the model gives gigabytes back at once and the Bot keeps playing.
    /// </summary>
    public static async Task GuardMemoryAsync()
    {
        ServerInstance? s;
        lock (Gate) s = _proc is { HasExited: false } ? _server : null;
        if (s == null || SystemInfo.Memory().freeCommitMb >= LowMemoryMb) return;
        if (DateTime.UtcNow - _unloadedAt > TimeSpan.FromSeconds(30) && await UnloadAiAsync())
        {
            _unloadedAt = DateTime.UtcNow;
            s.AppendLog(["[HostPilot] Unloaded the Bot's AI: this PC was almost out of memory."]);
            return;
        }
        Stop();
        s.AppendLog(["[HostPilot] Closed the Bot: this PC was almost out of memory, and the Bot is the one that can wait."]);
    }

    static DateTime _unloadedAt;

    static async Task<bool> UnloadAiAsync()
    {
        var model = ReadSettings().Model!;
        try
        {
            var ps = await Http.GetJsonAsync<JsonObject>($"{ScriptAi.BaseUrl}/api/ps");
            var loaded = ps?["models"]?.AsArray().Select(m => (string?)m?["name"]).FirstOrDefault(n => IsModel(n, model));
            if (loaded == null) return false;
            using var res = await Http.Client.PostAsync($"{ScriptAi.BaseUrl}/api/generate",
                new StringContent(new JsonObject { ["model"] = loaded, ["keep_alive"] = 0 }.ToJsonString(), System.Text.Encoding.UTF8, "application/json"));
            return res.IsSuccessStatusCode;
        }
        catch (HttpRequestException) { return false; }
    }

    // ---------- the Bot's AI, asked through HostPilot (its settings point "ollama" at /bot-ai) ----------

    /// <summary>Where the Bot's game sends its AI questions.</summary>
    static string AiUrl => $"http://127.0.0.1:{LinkSetup.AppPort}/bot-ai";
    static readonly HttpClient Ai = new() { Timeout = TimeSpan.FromMinutes(3) };

    static bool IsModel(string? name, string model) => name != null && (name == model || name == model + ":latest");

    /// <summary>
    /// Passes the Bot's question to Ollama, but only when the model fits. A 4B model takes about 3 GB the moment someone
    /// says "hi"; beside the host's game and two servers that once crossed LowMemoryMb and the guard closed the Bot.
    /// Refused, the Bot says its brain is busy and keeps taking plain orders.
    /// </summary>
    public static async Task<(int Status, string Body)> AskAiAsync(string body)
    {
        var model = (string?)JsonNode.Parse(body)?["model"] ?? "";
        if (await AiRoomAsync(model) is { } why)
        {
            ServerInstance? s;
            lock (Gate) s = _server;
            s?.AppendLog([$"[HostPilot] The Bot's AI didn't load: {why}."]);
            return (503, new JsonObject { ["error"] = "this PC is short on memory right now" }.ToJsonString());
        }
        try
        {
            using var res = await Ai.PostAsync($"{ScriptAi.BaseUrl}/api/chat", new StringContent(body, System.Text.Encoding.UTF8, "application/json"));
            return ((int)res.StatusCode, await res.Content.ReadAsStringAsync());
        }
        catch (HttpRequestException)
        {
            return (502, new JsonObject { ["error"] = "Ollama isn't running" }.ToJsonString());
        }
    }

    /// <summary>Null when the model may load (or already has); otherwise why not.</summary>
    internal static async Task<string?> AiRoomAsync(string model)
    {
        try
        {
            var ps = await Http.GetJsonAsync<JsonObject>($"{ScriptAi.BaseUrl}/api/ps");
            if (ps?["models"]?.AsArray().Any(m => IsModel((string?)m?["name"], model)) == true) return null;
            var tags = await Http.GetJsonAsync<JsonObject>($"{ScriptAi.BaseUrl}/api/tags");
            var size = tags?["models"]?.AsArray().FirstOrDefault(m => IsModel((string?)m?["name"], model))?["size"];
            if (size == null) return null; // not downloaded: Ollama says so itself
            // Weights, plus context and working memory, and it must still leave the guard's margin.
            var needMb = (int)(size.GetValue<long>() >> 20) + 1024 + LowMemoryMb;
            var free = SystemInfo.Memory().freeCommitMb;
            return free >= needMb ? null : $"{model} needs about {needMb / 1024.0:0.#} GB of free memory and {free / 1024.0:0.#} GB is free";
        }
        catch (HttpRequestException) { return null; } // Ollama is off: asking it says so
    }

    /// <summary>The Bot reads its settings when its game starts, so this runs just before each start.</summary>
    static void PointAiHere()
    {
        var o = LoadSettingsFile();
        o["ollama"] = AiUrl;
        WriteSettingsFile(o);
    }

    static void Watch(Process p, ServerInstance s)
    {
        lock (Gate) { _proc = p; _server = s; }
        s.Push();
        _ = Task.Run(async () =>
        {
            await p.WaitForExitAsync();
            lock (Gate)
                if (_proc == p)
                {
                    _proc = null;
                    _server = null;
                    File.Delete(PidFile);
                }
            s.AppendLog(["[HostPilot] The Bot's game closed."]);
            s.Push();
        });
    }

    /// <summary>The whitelist holds offline IDs here; "whitelist add Bot" would store the Minecraft account's.</summary>
    static async Task WhitelistAsync(ServerInstance s)
    {
        var file = Path.Combine(s.Dir, "whitelist.json");
        var list = (File.Exists(file) ? JsonNode.Parse(File.ReadAllText(file)) as JsonArray : null) ?? [];
        var name = Name();
        if (list.Any(e => string.Equals((string?)e?["name"], name, StringComparison.OrdinalIgnoreCase))) return;
        list.Add(new JsonObject { ["uuid"] = UuidMigration.OfflineUuid(name), ["name"] = name });
        Files.WriteAtomic(file, list.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
        await s.SendAsync("whitelist reload");
    }

    /// <summary>A minimized game draws almost nothing but keeps playing at full speed.</summary>
    static async Task MinimizeAsync(Process p)
    {
        for (var i = 0; i < 120 && !p.HasExited; i++)
        {
            await Task.Delay(500);
            p.Refresh();
            if (p.MainWindowHandle == IntPtr.Zero) continue;
            await Task.Delay(3000);
            ShowWindow(p.MainWindowHandle, 6); // SW_MINIMIZE
            return;
        }
    }

    [DllImport("user32.dll")]
    static extern bool ShowWindow(IntPtr hWnd, int cmd);

    // ---------- the Bot's own settings (config/autopilot-bot.json in its game folder, read when its game starts) ----------

    public sealed record Settings(string? Model, bool? OwnThing, bool? Fast, bool? Gpu, int? LeaveAloneMinutes);

    static JsonObject LoadSettingsFile() => (File.Exists(SettingsFile) ? JsonNode.Parse(File.ReadAllText(SettingsFile)) as JsonObject : null) ?? [];

    static void WriteSettingsFile(JsonObject o)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(SettingsFile)!);
        Files.WriteAtomic(SettingsFile, o.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
    }

    public static Settings ReadSettings()
    {
        var o = LoadSettingsFile();
        return new((string?)o["model"] ?? "scarlett-base", (bool?)o["ownThing"] ?? true, (bool?)o["fast"] ?? true,
            (bool?)o["gpu"] ?? true, (int?)o["leaveAloneMinutes"] ?? 5);
    }

    /// <summary>Changes only what's given and keeps every other key the Bot has.</summary>
    public static void SaveSettings(Settings u)
    {
        var o = LoadSettingsFile();
        if (u.Model is { } m)
        {
            if (string.IsNullOrWhiteSpace(m)) throw new InvalidOperationException("Pick an AI model.");
            o["model"] = m.Trim();
        }
        if (u.OwnThing is { } own) o["ownThing"] = own;
        if (u.Fast is { } fast) o["fast"] = fast;
        if (u.Gpu is { } gpu) o["gpu"] = gpu;
        if (u.LeaveAloneMinutes is { } leave) o["leaveAloneMinutes"] = Math.Clamp(leave, 0, 120);
        WriteSettingsFile(o);
    }
}
