using System.Diagnostics;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Jint;
using Jint.Native;
using Jint.Native.Function;

namespace HostPilot.Core;

/// <summary>
/// "ai" in scripts: a small local model through Ollama on THIS PC, the one door out of the script sandbox, and it
/// only opens to 127.0.0.1:11434. Answers arrive later through a callback, so a slow answer never trips the
/// script's 10-second limit. One answer at a time across HostPilot, and Ollama is asked to unload the model
/// after a minute of quiet, so it costs nothing while nobody is chatting.
/// </summary>
public sealed partial class ScriptAi(ScriptRuntime script)
{
    public const string DefaultModel = "qwen2.5:0.5b";
    internal static string BaseUrl = "http://127.0.0.1:11434"; // tests point this at a fake
    static readonly SemaphoreSlim OneAtATime = new(1, 1);
    static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(90) };
    static DateTime _triedStart;

    /// <summary>ai.ask(prompt, (reply, error) => …, { model, system, history, maxWords })</summary>
    public void Ask(string prompt, JsValue callback, JsValue options)
    {
        if (callback is not Function) throw new ArgumentException("ai.ask(prompt, callback): the second part must be a function like (reply, error) => …");
        prompt = (prompt ?? "").Trim();
        if (prompt.Length == 0) throw new ArgumentException("ai.ask(): ask something.");
        if (prompt.Length > 1000) prompt = prompt[..1000];

        var o = options is { } v && v.IsObject() ? v.AsObject() : null;
        string? Str(string key) => o?.Get(key) is { } x && x.IsString() ? x.AsString() : null;
        var model = Str("model") ?? DefaultModel;
        var system = Str("system");
        var maxWords = o?.Get("maxWords") is { } mw && mw.IsNumber() ? (int)mw.AsNumber() : 60;
        var history = new List<(string role, string text)>();
        if (o?.Get("history") is { } h && h.IsArray())
        {
            // Through JSON, so whatever the script built becomes plain data before it leaves the sandbox.
            var json = JsonNode.Parse(new Jint.Native.Json.JsonSerializer(script.Engine).Serialize(h).ToString()) as JsonArray;
            foreach (var m in (json ?? []).OfType<JsonObject>().TakeLast(10))
                if ((string?)m["role"] is "user" or "assistant" && (string?)m["content"] is { } c)
                    history.Add(((string)m["role"]!, c.Length > 1000 ? c[..1000] : c));
        }

        _ = Task.Run(async () =>
        {
            string? reply = null, error = null;
            try { reply = await AskAsync(model, system, history, prompt, maxWords); }
            catch (Exception e) when (e is HttpRequestException or TaskCanceledException or InvalidOperationException or System.Text.Json.JsonException)
            {
                error = e is TaskCanceledException ? "the model took too long to answer" : e.Message;
            }
            script.Later(callback, reply, error);
        });
    }

    internal static async Task<string> AskAsync(string model, string? system, List<(string role, string text)> history, string prompt, int maxWords)
    {
        if (!await OneAtATime.WaitAsync(TimeSpan.FromSeconds(60))) throw new InvalidOperationException("the bot is busy, try again in a moment");
        try
        {
            var messages = new JsonArray();
            if (!string.IsNullOrWhiteSpace(system)) messages.Add(new JsonObject { ["role"] = "system", ["content"] = system });
            foreach (var (role, content) in history) messages.Add(new JsonObject { ["role"] = role, ["content"] = content });
            messages.Add(new JsonObject { ["role"] = "user", ["content"] = prompt });
            var body = new JsonObject
            {
                ["model"] = model,
                ["messages"] = messages,
                ["stream"] = false,
                ["keep_alive"] = "1m", // unloads a minute after the last question: no memory used while nobody chats
                ["options"] = new JsonObject { ["num_predict"] = Math.Clamp(maxWords * 2, 16, 400), ["temperature"] = 0.7 },
            };
            using var res = await PostAsync(body);
            var text = await res.Content.ReadAsStringAsync();
            if (!res.IsSuccessStatusCode)
            {
                var err = (string?)Json.ParseOrNull(text)?["error"] ?? res.ReasonPhrase;
                throw new InvalidOperationException(err != null && err.Contains("not found")
                    ? $"the model {model} isn't downloaded (run: ollama pull {model})" : $"Ollama said: {err}");
            }
            return Tidy((string?)Json.ParseOrNull(text)?["message"]?["content"] ?? "");
        }
        finally { OneAtATime.Release(); }
    }

    /// <summary>Posts to Ollama; if it isn't running, starts it once (it's installed on this PC) and tries again.</summary>
    static async Task<HttpResponseMessage> PostAsync(JsonObject body)
    {
        HttpContent Content() => new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json");
        try { return await Http.PostAsync($"{BaseUrl}/api/chat", Content()); }
        catch (HttpRequestException) when (BaseUrl.Contains("11434") && StartOllama())
        {
            for (var i = 0; i < 30; i++)
            {
                await Task.Delay(500);
                try { return await Http.PostAsync($"{BaseUrl}/api/chat", Content()); }
                catch (HttpRequestException) { }
            }
            throw new InvalidOperationException("Ollama didn't start; open the Ollama app and try again");
        }
        catch (HttpRequestException)
        {
            throw new InvalidOperationException("Ollama isn't running on this PC (install it from ollama.com)");
        }
    }

    static bool StartOllama()
    {
        var exe = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", "Ollama", "ollama.exe");
        if (!File.Exists(exe) || DateTime.UtcNow - _triedStart < TimeSpan.FromMinutes(5)) return false;
        _triedStart = DateTime.UtcNow;
        Process.Start(new ProcessStartInfo(exe, "serve") { UseShellExecute = false, CreateNoWindow = true });
        return true;
    }

    /// <summary>One chat-friendly line: no line breaks or markdown, at most ~240 characters, cut at a sentence end.</summary>
    internal static string Tidy(string text)
    {
        text = MarkdownRegex().Replace(text, "");
        text = SpacesRegex().Replace(text, " ").Trim().Trim('"');
        if (text.Length <= 240) return text;
        var cut = text[..240];
        var end = cut.LastIndexOfAny(['.', '!', '?']);
        return end > 80 ? cut[..(end + 1)] : cut.TrimEnd() + "…";
    }

    [GeneratedRegex(@"[*_`#>]+")]
    private static partial Regex MarkdownRegex();

    [GeneratedRegex(@"\s+")]
    private static partial Regex SpacesRegex();
}
