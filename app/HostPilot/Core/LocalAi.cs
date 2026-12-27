using System.Diagnostics;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace HostPilot.Core;

/// <summary>
/// The free AI that runs on this PC: Ollama, set up from the Setup page. HostPilot installs it (the official
/// installer from ollama.com, per user, no admin needed), starts it, and downloads models with progress. The
/// assistant, scripts' "ai" and the Bot all ask the same Ollama on 127.0.0.1:11434; nothing leaves this PC.
/// </summary>
public static partial class LocalAi
{
    /// <summary>What the assistant uses unless the host picks another: about 1 GB, answers in a few seconds on most PCs.</summary>
    public const string AssistantDefault = "qwen2.5:1.5b";
    public const string InstallerUrl = "https://ollama.com/download/OllamaSetup.exe";

    /// <summary>Models offered on the Setup page, with what they're good for.</summary>
    public static readonly (string Name, string Size, string Note)[] Suggested =
    [
        ("qwen2.5:1.5b", "1 GB", "Quick, fits beside a game. Good for the assistant and scripts."),
        ("qwen2.5:3b", "1.9 GB", "Smarter answers. Wants about 3 GB free."),
        ("qwen2.5:0.5b", "0.4 GB", "Tiny and fast. Scripts' default for chat replies."),
        ("llama3.2:3b", "2 GB", "A good all-rounder from Meta."),
    ];

    static string BaseUrl => ScriptAi.BaseUrl;
    static readonly HttpClient Quick = new() { Timeout = TimeSpan.FromSeconds(3) };
    static readonly HttpClient Long = new() { Timeout = Timeout.InfiniteTimeSpan };

    public sealed record Model(string Name, long SizeMb);
    public sealed record Status(bool Installed, bool Running, string? Version, List<Model> Models);

    /// <summary>Where Ollama's installer puts it (per user), or a machine-wide copy; null when it isn't on this PC.</summary>
    public static string? ExePath()
    {
        if (!OperatingSystem.IsWindows()) return new[] { "/usr/local/bin/ollama", "/usr/bin/ollama" }.FirstOrDefault(File.Exists);
        string[] places =
        [
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", "Ollama", "ollama.exe"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Ollama", "ollama.exe"),
        ];
        return places.FirstOrDefault(File.Exists);
    }

    public static async Task<Status> StatusAsync()
    {
        string? version = null;
        var models = new List<Model>();
        try
        {
            version = (string?)Json.ParseOrNull(await Quick.GetStringAsync($"{BaseUrl}/api/version"))?["version"];
            var tags = Json.ParseOrNull(await Quick.GetStringAsync($"{BaseUrl}/api/tags"));
            foreach (var m in tags?["models"]?.AsArray() ?? [])
                if ((string?)m?["name"] is { } name)
                    models.Add(new(name.EndsWith(":latest") ? name[..^7] : name, (m?["size"]?.GetValue<long>() ?? 0) >> 20));
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException or InvalidOperationException or FormatException) { }
        var running = version != null;
        return new(running || ExePath() != null, running, version, models.OrderBy(m => m.Name).ToList());
    }

    public static bool Has(Status s, string model) => s.Models.Any(m => Same(m.Name, model));
    static bool Same(string a, string b) => Tag(a) == Tag(b);
    static string Tag(string m) => m.Contains(':') ? m.ToLowerInvariant() : m.ToLowerInvariant() + ":latest";

    /// <summary>Downloads the official installer and runs it quietly (Ollama installs per user, no admin), then starts it.</summary>
    public static async Task InstallAsync(IProgress<string> log, CancellationToken ct = default)
    {
        if (ExePath() != null)
        {
            log.Report("Ollama is already on this PC.");
            await StartAsync(log);
            return;
        }
        // Ollama's Linux installer asks for the administrator password, so that step is the owner's.
        if (!OperatingSystem.IsWindows()) throw new InvalidOperationException("On Linux, install Ollama yourself: ollama.com/download/linux has the one line to run. HostPilot finds it by itself afterwards.");
        var file = Path.Combine(Paths.Cache, "OllamaSetup.exe");
        log.Report("Downloading Ollama from ollama.com. It's free, and a large download (about 1 GB).");
        await Http.DownloadAsync(InstallerUrl, file, null, log, ct);
        await using (var f = File.OpenRead(file))
            if (f.ReadByte() != 'M' || f.ReadByte() != 'Z')
                throw new InvalidOperationException("ollama.com sent something that isn't an installer. Try again in a minute.");
        log.Report("Installing Ollama…");
        using (var p = Process.Start(new ProcessStartInfo(file, "/VERYSILENT /NORESTART /SUPPRESSMSGBOXES") { UseShellExecute = false })
                   ?? throw new InvalidOperationException("The Ollama installer didn't start."))
        {
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
            limit.CancelAfter(TimeSpan.FromMinutes(10));
            await p.WaitForExitAsync(limit.Token);
            if (p.ExitCode != 0) throw new InvalidOperationException($"The Ollama installer stopped with code {p.ExitCode}. Install it from ollama.com instead.");
        }
        try { File.Delete(file); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        if (ExePath() == null) throw new InvalidOperationException("The installer finished, but Ollama isn't where it should be. Install it from ollama.com instead.");
        await StartAsync(log);
        log.Report("Ollama is set up.");
    }

    /// <summary>Starts Ollama if it isn't running (its tray app when there is one), and waits until it answers.</summary>
    public static async Task StartAsync(IProgress<string>? log = null)
    {
        if ((await StatusAsync()).Running) return;
        var exe = ExePath() ?? throw new InvalidOperationException("Ollama isn't on this PC yet. Set it up first.");
        var tray = Path.Combine(Path.GetDirectoryName(exe)!, "ollama app.exe");
        log?.Report("Starting Ollama…");
        Process.Start(File.Exists(tray)
            ? new ProcessStartInfo(tray) { UseShellExecute = true }
            : new ProcessStartInfo(exe, "serve") { UseShellExecute = false, CreateNoWindow = true });
        for (var i = 0; i < 60; i++)
        {
            await Task.Delay(500);
            if ((await StatusAsync()).Running) return;
        }
        throw new InvalidOperationException("Ollama didn't start. Open it from the Start menu and try again.");
    }

    /// <summary>Downloads a model, reporting progress about every 5%.</summary>
    public static async Task PullAsync(string model, IProgress<string> log, CancellationToken ct = default)
    {
        model = (model ?? "").Trim();
        if (!ValidModel(model)) throw new InvalidOperationException("That isn't a model name Ollama knows (like qwen2.5:1.5b).");
        await StartAsync(log);
        log.Report($"Downloading {model}…");
        using var req = new HttpRequestMessage(HttpMethod.Post, $"{BaseUrl}/api/pull")
        {
            Content = new StringContent(new JsonObject { ["model"] = model, ["stream"] = true }.ToJsonString(), Encoding.UTF8, "application/json"),
        };
        using var res = await Long.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct);
        using var reader = new StreamReader(await res.Content.ReadAsStreamAsync(ct));
        string? lastStatus = null;
        var lastPct = -5L;
        var success = false;
        while (await reader.ReadLineAsync(ct) is { } line)
        {
            var step = ReadPullLine(line);
            if (step.Error != null)
                throw new InvalidOperationException(step.Error.Contains("not exist") || step.Error.Contains("not found")
                    ? $"Ollama has no model called {model}. Check the name on ollama.com/library." : $"Ollama said: {step.Error}");
            if (step.Status == "success") success = true;
            if (step.Percent is { } pct)
            {
                if (pct - lastPct >= 5 || step.Status != lastStatus)
                {
                    log.Report($"  {pct}%");
                    lastPct = pct;
                }
            }
            else if (step.Status != null && step.Status != lastStatus && !step.Status.StartsWith("pulling")) log.Report($"  {step.Status}");
            lastStatus = step.Status;
        }
        if (!res.IsSuccessStatusCode && !success) throw new InvalidOperationException($"Ollama couldn't download {model} ({(int)res.StatusCode}).");
        if (!success) throw new InvalidOperationException($"The download of {model} stopped before it finished. Try again.");
        log.Report($"{model} is ready.");
    }

    /// <summary>One line of Ollama's pull progress: its status, percent done when it's downloading, or its error.</summary>
    internal static (string? Status, long? Percent, string? Error) ReadPullLine(string line)
    {
        var j = Json.ParseOrNull(line);
        if (j is not JsonObject o) return (null, null, null);
        var total = o["total"]?.GetValue<long>() ?? 0;
        var done = o["completed"]?.GetValue<long>() ?? 0;
        return ((string?)o["status"], total > 0 ? Math.Clamp(done * 100 / total, 0, 100) : null, (string?)o["error"]);
    }

    public static bool ValidModel(string? model) => model != null && ModelRegex().IsMatch(model);

    [GeneratedRegex(@"^[A-Za-z0-9][A-Za-z0-9._\-/]{0,60}(:[A-Za-z0-9._\-]{1,40})?$")]
    private static partial Regex ModelRegex();
}
