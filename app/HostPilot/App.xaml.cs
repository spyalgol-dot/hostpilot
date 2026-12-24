using System.Drawing;
using System.Windows;
using HostPilot.Core;
using Microsoft.AspNetCore.Builder;
using Forms = System.Windows.Forms;

namespace HostPilot;

/// <summary>
/// Starts the backend, then shows the panel in a WebView2 window. Closing the window keeps
/// HostPilot in the tray; servers are separate processes and keep running even if it quits.
/// "--headless" runs only the backend (dev and testing).
/// </summary>
public partial class App : Application
{
    public sealed class Settings
    {
        public int Port { get; set; } = 8765;
    }

    Mutex? _single;
    WebApplication? _web;
    PhonePanel? _phones;
    ServerManager? _mgr;
    Forms.NotifyIcon? _tray;
    MainWindow? _window;
    string _url = "";
    bool _toldAboutTray;

    protected override async void OnStartup(StartupEventArgs e)
    {
        ShutdownMode = ShutdownMode.OnExplicitShutdown;
        // The window is only a frame around WebView2: no Direct3D device needed to draw it.
        System.Windows.Media.RenderOptions.ProcessRenderMode = System.Windows.Interop.RenderMode.SoftwareOnly;
        // Never vanish silently: say what broke and keep a log to send.
        DispatcherUnhandledException += (_, ev) =>
        {
            var log = Path.Combine(Path.GetTempPath(), "HostPilot-crash.txt");
            File.WriteAllText(log, ev.Exception.ToString());
            MessageBox.Show($"HostPilot hit an error and has to close:\n\n{ev.Exception.Message}\n\nDetails: {log}",
                "HostPilot", MessageBoxButton.OK, MessageBoxImage.Error);
        };
        // One HostPilot per data folder. The name must be the same in every process: string.GetHashCode() is
        // randomised per run, so up to v0.5.0 a second launch never found the first and failed on the port instead.
        var key = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(
            System.Text.Encoding.UTF8.GetBytes(Paths.Root.ToLowerInvariant())))[..16];
        _single = new Mutex(true, "HostPilot.Single." + key, out var first);
        var show = new EventWaitHandle(false, EventResetMode.AutoReset, "HostPilot.Show." + key);
        if (!first)
        {
            show.Set(); // wake the copy that's already running
            Shutdown();
            return;
        }

        var settingsPath = Path.Combine(Paths.Root, "settings.json");
        var settings = Json.ReadOrSetAside<Settings>(settingsPath) ?? new Settings(); // a damaged file: defaults, kept as settings.json.broken
        if (!File.Exists(settingsPath)) Json.Write(settingsPath, settings);

        // An older HostPilot (before the fix above) may still be running: show it instead of failing on its port.
        // (Asked directly: "is the port free" can't see a loopback-only listener. Nothing there = refused at once.)
        if (await ShowRunningCopyAsync(settings.Port) is { } running)
        {
            if (!running) MessageBox.Show("HostPilot is already running. Open it from its icon in the taskbar tray (the ^ arrow, bottom right).",
                "HostPilot", MessageBoxButton.OK, MessageBoxImage.Information);
            Shutdown();
            return;
        }

        var webRoot = Environment.GetEnvironmentVariable("HOSTPILOT_WEBROOT") is { Length: > 0 } wr
            ? wr
            : Path.Combine(AppContext.BaseDirectory, "wwwroot");
        LinkSetup.AppPort = settings.Port;
        _mgr = new ServerManager(new Hub());
        _web = WebHost.Build(_mgr, settings.Port, webRoot);
        _phones = new PhonePanel(_mgr, new People(), webRoot);
        _phones.MapHost(_web);
        try
        {
            await _web.StartAsync();
        }
        catch (IOException ex)
        {
            MessageBox.Show($"HostPilot couldn't use port {settings.Port}: {ex.Message}\n\nChange \"port\" in {settingsPath}.",
                "HostPilot", MessageBoxButton.OK, MessageBoxImage.Error);
            Shutdown();
            return;
        }
        _phones.Start();
        _url = $"http://127.0.0.1:{settings.Port}/";
        WebHost.Quit = () => Dispatcher.Invoke(Shutdown);
        WebHost.Show = () => Dispatcher.Invoke(ShowWindow);
        if (e.Args.Contains("--headless")) return;

        CreateTray();
        ShowWindow();
        new Thread(() =>
        {
            while (show.WaitOne()) Dispatcher.Invoke(ShowWindow);
        }) { IsBackground = true }.Start();
    }

    /// <summary>
    /// Is a HostPilot already answering on this port? true = it showed its window, false = it's HostPilot but too old
    /// to be asked, null = something else has the port.
    /// </summary>
    static async Task<bool?> ShowRunningCopyAsync(int port)
    {
        try
        {
            using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(3) };
            var info = await http.GetStringAsync($"http://127.0.0.1:{port}/api/system");
            if (!info.Contains("\"version\"")) return null;
            using var req = new HttpRequestMessage(HttpMethod.Post, $"http://127.0.0.1:{port}/api/show");
            req.Headers.Add("X-HostPilot", "1");
            using var res = await http.SendAsync(req);
            return res.IsSuccessStatusCode;
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException) { return null; }
    }

    void ShowWindow()
    {
        if (_window == null)
        {
            _window = new MainWindow(_url);
            _window.Closed += (_, _) =>
            {
                _window = null; // WebView2 goes with the window: idle HostPilot stays small
                GC.Collect();
                GC.WaitForPendingFinalizers();
                // Aggressive also gives the freed heap back to Windows: commit, not RAM, is what servers run out of.
                GC.Collect(2, GCCollectionMode.Aggressive, blocking: true, compacting: true);
                EmptyWorkingSet(System.Diagnostics.Process.GetCurrentProcess().Handle);
                if (_toldAboutTray) return;
                _toldAboutTray = true;
                _tray?.ShowBalloonTip(4000, "HostPilot is still running",
                    "Your servers keep going. Open HostPilot from the tray icon.", Forms.ToolTipIcon.Info);
            };
        }
        _window.Show();
        if (_window.WindowState == WindowState.Minimized) _window.WindowState = WindowState.Normal;
        _window.Activate();
    }

    void CreateTray()
    {
        var menu = new Forms.ContextMenuStrip();
        menu.Items.Add("Open HostPilot", null, (_, _) => ShowWindow());
        menu.Items.Add("Open in browser", null, (_, _) =>
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(_url) { UseShellExecute = true }));
        menu.Items.Add(new Forms.ToolStripSeparator());
        menu.Items.Add("Quit (servers keep running)", null, (_, _) => Shutdown());
        menu.Items.Add("Stop all servers and quit", null, async (_, _) =>
        {
            await Task.WhenAll(_mgr!.All.Select(s => s.StopAsync()));
            Shutdown();
        });
        _tray = new Forms.NotifyIcon
        {
            Icon = new Icon(Path.Combine(AppContext.BaseDirectory, "hostpilot.ico"), Forms.SystemInformation.SmallIconSize),
            Text = "HostPilot", ContextMenuStrip = menu, Visible = true,
        };
        _tray.DoubleClick += (_, _) => ShowWindow();
    }

    [System.Runtime.InteropServices.DllImport("psapi.dll")]
    static extern bool EmptyWorkingSet(IntPtr process);

    protected override void OnExit(ExitEventArgs e)
    {
        if (_tray != null) _tray.Visible = false;
        if (_phones is { } phones) Task.Run(() => phones.DisposeAsync().AsTask()).Wait(TimeSpan.FromSeconds(3));
        _web?.StopAsync().Wait(TimeSpan.FromSeconds(3));
        base.OnExit(e);
    }
}
