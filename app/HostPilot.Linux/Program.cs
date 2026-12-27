using System.Diagnostics;
using System.Net;
using System.Runtime.InteropServices;
using HostPilot.Core;

namespace HostPilot;

/// <summary>
/// HostPilot without a window, for a Linux computer that's always on. The panel opens on the owner's other computer
/// (OwnerPanel), or through SSH. "hostpilot install" makes systemd keep it running.
/// </summary>
public static class Program
{
    const int CantWork = 2; // see LinuxInstall.Unit

    public static async Task<int> Main(string[] args)
    {
        PlainNumbers.Use();
        try
        {
            return args.FirstOrDefault() switch
            {
                "run" => await RunAsync(),
                "link" => await LinkAsync(args.Contains("--home")),
                "install" => await InstallAsync(),
                "uninstall" => await UninstallAsync(),
                "version" or "--version" => Say(0, $"HostPilot {WebHost.AppVersion}"),
                _ => Say(args.Length == 0 || args[0] is "help" or "--help" or "-h" ? 0 : 1, Help),
            };
        }
        catch (Exception e) when (e is InvalidOperationException or IOException or UnauthorizedAccessException) { return Say(1, e.Message); }
    }

    const string Help = """
        HostPilot: your own game servers.

          hostpilot install     Keep HostPilot running in the background, also after a restart
          hostpilot link        A link that opens HostPilot on your other computer. Add --home to allow your home network
          hostpilot uninstall   Take HostPilot off this computer. Your servers and backups stay
          hostpilot run         Run it here, in this terminal
          hostpilot version
        """;

    static int Say(int code, string text)
    {
        (code == 0 ? Console.Out : Console.Error).WriteLine(text);
        return code;
    }

    // ---------- running ----------

    static async Task<int> RunAsync()
    {
        Directory.CreateDirectory(Paths.Root);
        // Keys, worlds and settings: nobody else on this computer has any business in there.
        File.SetUnixFileMode(Paths.Root, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        FileStream onlyOne;
        try { onlyOne = new FileStream(Path.Combine(Paths.Root, "running.lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None); }
        catch (IOException) { return Say(CantWork, "HostPilot is already running on this computer."); }
        using var held = onlyOne;

        // A computer that's there to run servers brings them back after a restart, unless its owner says otherwise.
        if (!File.Exists(AppSettings.Where)) AppSettings.Change(s => s.ComeBack = true);
        var settings = AppSettings.Now;
        var webRoot = Environment.GetEnvironmentVariable("HOSTPILOT_WEBROOT") is { Length: > 0 } wr ? wr : Path.Combine(AppContext.BaseDirectory, "wwwroot");
        LinkSetup.AppPort = settings.Port;
        var mgr = new ServerManager(new Hub());
        var owners = new Owners();
        // Other people may have an account on this computer, so the panel asks who's there on its own address too.
        await using var web = WebHost.Build(mgr, settings.Port, webRoot, owners);
        await using var phones = new PhonePanel(mgr, new People(), webRoot);
        await using var away = new OwnerPanel(mgr, owners, phones, webRoot, settings.Port);
        phones.MapHost(web);
        away.MapHost(web);

        var end = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        void Stop(PosixSignalContext c)
        {
            c.Cancel = true; // not at once: there may be servers to save
            end.TrySetResult();
        }
        using var term = PosixSignalRegistration.Create(PosixSignal.SIGTERM, Stop);
        using var ctrlC = PosixSignalRegistration.Create(PosixSignal.SIGINT, Stop);
        WebHost.Quit = () => end.TrySetResult();

        try { await web.StartAsync(); }
        catch (IOException e) { return Say(CantWork, $"HostPilot couldn't use port {settings.Port}: {e.Message}\nChange \"port\" in {AppSettings.Where}."); }
        phones.Start();
        away.Start();
        LinuxInstall.ClearOld(AppContext.BaseDirectory);
        ServerManager.ClearRemoved(DateTime.UtcNow);
        if (settings.ComeBack) _ = mgr.StartAgainAsync(TimeSpan.FromSeconds(5));
        DiscordBot.Start(mgr);
        Console.WriteLine($"HostPilot {WebHost.AppVersion} is running.{(owners.Any ? "" : " \"hostpilot link\" opens it on your other computer.")}");

        await end.Task;
        // Only when the whole computer goes down. After a restart of HostPilot itself the servers are still there.
        if (await LinuxInstall.PcIsStoppingAsync())
        {
            Console.WriteLine("This computer is shutting down: saving your servers.");
            await Task.WhenAny(mgr.PcShutsDownAsync(), Task.Delay(TimeSpan.FromSeconds(100)));
        }
        using var soon = new CancellationTokenSource(TimeSpan.FromSeconds(3));
        await web.StopAsync(soon.Token);
        return 0;
    }

    // ---------- the way in from another computer ----------

    static async Task<int> LinkAsync(bool home)
    {
        var port = AppSettings.Now.Port;
        if (!await AnswersAsync(port)) return Say(1, "HostPilot isn't running on this computer. Start it with: hostpilot install");
        var code = Owners.NewLink(home);
        var ways = Connections.FriendNetworks().Where(n => n.Vpn || home || new Owners().Home).ToList();
        foreach (var w in ways) Console.WriteLine($"\n{(w.Vpn ? $"If your other computer is on your {w.Name} network too, open this there:" : "On a computer in your home, open:")}\n  http://{w.Ip}:{port}/owner.html#{code}");
        if (ways.Count == 0)
            Console.WriteLine("\nThis computer isn't on Tailscale or ZeroTier. Install one of them (free) here and on your other computer, then try again."
                + (home ? "" : "\nOr, if you trust everyone on your home network: hostpilot link --home"));
        Console.WriteLine($"\n{(ways.Count == 0 ? "Another way, through SSH: run this" : "Or through SSH: run this")} on your other computer and leave it open,\n  ssh -L {port}:localhost:{port} {Environment.UserName}@{SshAddress()}\nthen open there:\n  http://localhost:{port}/owner.html#{code}");
        Console.WriteLine("\nThe link works once, within an hour. Keep it to yourself: whoever opens it can use everything in HostPilot.");
        return 0;
    }

    /// <summary>The address this person came in on, when they're here over SSH.</summary>
    static string SshAddress() =>
        Environment.GetEnvironmentVariable("SSH_CONNECTION")?.Split(' ') is { Length: 4 } c && IPAddress.TryParse(c[2], out var ip) ? ip.ToString()
        : Connections.FriendNetworks().FirstOrDefault()?.Ip.ToString() ?? Environment.MachineName;

    static async Task<bool> AnswersAsync(int port)
    {
        try
        {
            using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(3) };
            return (await http.GetStringAsync($"http://127.0.0.1:{port}/owner.html")).Contains("HostPilot");
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException) { return false; }
    }

    // ---------- installing ----------

    static async Task<int> InstallAsync()
    {
        if (Environment.IsPrivilegedProcess) return Say(1, "Run this as yourself, without sudo: your servers shouldn't run as root.");
        if ((await LinuxInstall.RunAsync("systemctl", "--user", "show-environment")).Code != 0)
            return Say(1, "HostPilot needs systemd to run in the background, and it doesn't answer for this user.\nSigned in with \"su\"? Sign in properly (or over SSH) and try again. Without systemd, \"hostpilot run\" works in any terminal.");

        var from = Path.TrimEndingDirectorySeparator(AppContext.BaseDirectory);
        if (from != LinuxInstall.Program)
        {
            var copy = LinuxInstall.Program + ".new";
            if (Directory.Exists(copy)) Directory.Delete(copy, true);
            Copy(from, copy);
            LinuxInstall.Swap(copy, LinuxInstall.Program);
        }
        Directory.CreateDirectory(Path.GetDirectoryName(LinuxInstall.Command)!);
        File.Delete(LinuxInstall.Command);
        File.CreateSymbolicLink(LinuxInstall.Command, Path.Combine(LinuxInstall.Program, "hostpilot"));
        Directory.CreateDirectory(Path.GetDirectoryName(LinuxInstall.UnitFile)!);
        await File.WriteAllTextAsync(LinuxInstall.UnitFile, LinuxInstall.Unit(LinuxInstall.Program, Environment.GetEnvironmentVariable("HOSTPILOT_HOME") is { Length: > 0 } home ? Path.GetFullPath(home) : null));

        foreach (var step in new[] { "daemon-reload", $"enable {LinuxInstall.Service}", $"restart {LinuxInstall.Service}" })
            if (await LinuxInstall.RunAsync("systemctl", ["--user", .. step.Split(' ')]) is { Code: not 0 } bad) return Say(1, $"systemctl --user {step}: {bad.Said}");
        // Without this, everything of this user's stops when they log out, and nothing starts until they log in.
        var stays = (await LinuxInstall.RunAsync("loginctl", "enable-linger")).Code == 0;

        for (var i = 0; i < 20 && !await AnswersAsync(AppSettings.Now.Port); i++) await Task.Delay(500);
        Console.WriteLine("HostPilot is installed and runs in the background."
            + (stays ? " It starts by itself when this computer does." : $"\nOne more step, so it also runs while you're logged out:\n  sudo loginctl enable-linger {Environment.UserName}"));
        if (Environment.GetEnvironmentVariable("PATH")?.Split(':').Contains(Path.GetDirectoryName(LinuxInstall.Command)) != true)
            Console.WriteLine($"The \"hostpilot\" command works after you log in again. Until then it's {LinuxInstall.Command}");
        return await LinkAsync(home: false);
    }

    static void Copy(string from, string to)
    {
        Directory.CreateDirectory(to);
        foreach (var d in Directory.GetDirectories(from, "*", SearchOption.AllDirectories)) Directory.CreateDirectory(Path.Combine(to, Path.GetRelativePath(from, d)));
        foreach (var f in Directory.GetFiles(from, "*", SearchOption.AllDirectories)) File.Copy(f, Path.Combine(to, Path.GetRelativePath(from, f))); // keeps "may run"
    }

    static async Task<int> UninstallAsync()
    {
        if (Environment.IsPrivilegedProcess) return Say(1, "Run this as yourself, without sudo.");
        if (!File.Exists(LinuxInstall.UnitFile)) return Say(1, "HostPilot isn't installed for this user.");
        await LinuxInstall.RunAsync("systemctl", "--user", "disable", "--now", LinuxInstall.Service);
        // They're programs of their own, and with HostPilot gone nothing would look after them.
        var mgr = new ServerManager(new Hub());
        var on = mgr.All.Where(s => s.IsRunning).ToList();
        if (on.Count > 0)
        {
            Console.WriteLine($"Saving and stopping {string.Join(", ", on.Select(s => s.Config.Name))}…");
            await Task.WhenAll(on.Select(s => s.StopAsync()));
        }
        File.Delete(LinuxInstall.UnitFile);
        await LinuxInstall.RunAsync("systemctl", "--user", "daemon-reload");
        File.Delete(LinuxInstall.Command);
        LinuxInstall.ClearOld(LinuxInstall.Program);
        if (Directory.Exists(LinuxInstall.Program)) Directory.Delete(LinuxInstall.Program, true);
        return Say(0, $"HostPilot is gone. Your servers, worlds and backups are still in {Paths.Root}");
    }
}
