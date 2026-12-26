using System.Drawing;
using System.Windows;
using HostPilot.Core;
using Microsoft.AspNetCore.Builder;
using Forms = System.Windows.Forms;

namespace HostPilot;

/// <summary>
/// Starts the backend, then shows the panel in a WebView2 window. Closing the window keeps
/// HostPilot in the tray; servers are separate processes and keep running even if it quits.
/// "--headless" runs only the backend (dev and testing); "--tray" starts without the window (opened by Windows).
/// </summary>
public partial class App : Application
{
    Mutex? _single;
    WebApplication? _web;
    PhonePanel? _phones;
    OwnerPanel? _away;
    ServerManager? _mgr;
    Forms.NotifyIcon? _tray;
    MainWindow? _window;
    string _url = "";
    bool _toldAboutTray;

    protected override async void OnStartup(StartupEventArgs e)
    {
        ShutdownMode = ShutdownMode.OnExplicitShutdown;
        PlainNumbers.Use();
        // The window is only a frame around WebView2: no Direct3D device needed to draw it.
        System.Windows.Media.RenderOptions.ProcessRenderMode = System.Windows.Interop.RenderMode.SoftwareOnly;
        // Never vanish silently: say what broke and keep a log to send.
        DispatcherUnhandledException += (_, ev) =>
        {
            var log = HostPilot.Core.ProblemReport.CrashFile; // "Report a problem" reads it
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

        var settings = AppSettings.Now;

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
        _away = new OwnerPanel(_mgr, new Owners(), _phones, webRoot, settings.Port);
        _away.MapHost(_web);
        try
        {
            await _web.StartAsync();
        }
        catch (IOException ex)
        {
            MessageBox.Show($"HostPilot couldn't use port {settings.Port}: {ex.Message}\n\nChange \"port\" in {AppSettings.Where}.",
                "HostPilot", MessageBoxButton.OK, MessageBoxImage.Error);
            Shutdown();
            return;
        }
        _phones.Start();
        _away.Start();
        _url = $"http://127.0.0.1:{settings.Port}/";
        WebHost.Quit = () => Dispatcher.Invoke(Shutdown);
        WebHost.Show = () => Dispatcher.Invoke(ShowWindow);
        SaveServersBeforeShutdown();
        var withWindows = e.Args.Contains(ThisPc.TrayArg);
        if (settings.ComeBack)
        {
            // Written again each time: the program may have been installed somewhere else since.
            try { ThisPc.OpenWithWindows(true); }
            catch (Exception ex) when (ex is UnauthorizedAccessException or IOException or System.Security.SecurityException) { ServerManager.NoteProblem($"Opening with Windows: {ex.Message}"); }
            // Right after signing in, Windows is still busy starting everything else.
            _ = _mgr.StartAgainAsync(TimeSpan.FromSeconds(withWindows ? 15 : 1));
        }
        DiscordBot.Start(_mgr);
        if (e.Args.Contains("--headless")) return;

        CreateTray();
        if (!withWindows) ShowWindow();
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
        _tray.BalloonTipClicked += (_, _) => ShowWindow();
        Notices.Show = (title, text) => Dispatcher.BeginInvoke(() => _tray?.ShowBalloonTip(10_000, title, text, Forms.ToolTipIcon.Warning));
    }

    /// <summary>
    /// Windows closes programs without a window (every server) with no chance to save. HostPilot asks to be closed before
    /// them, and stops the servers properly first; Windows shows the reason if that takes more than a few seconds.
    /// </summary>
    void SaveServersBeforeShutdown()
    {
        SetProcessShutdownParameters(0x3FF, 0); // the first to be asked; programs start at 0x280
        var window = new System.Windows.Interop.HwndSource(new System.Windows.Interop.HwndSourceParameters("HostPilot") { Width = 0, Height = 0, WindowStyle = 0 });
        SessionEnding += (_, _) =>
        {
            ShutdownBlockReasonCreate(window.Handle, "Saving your servers");
            try { Task.Run(() => _mgr!.PcShutsDownAsync()).Wait(TimeSpan.FromSeconds(60)); }
            catch (AggregateException ex) { ServerManager.NoteProblem($"Saving before shutdown: {ex.InnerException?.Message}"); }
            ShutdownBlockReasonDestroy(window.Handle);
        };
    }

    [System.Runtime.InteropServices.DllImport("kernel32.dll")]
    static extern bool SetProcessShutdownParameters(uint level, uint flags);
    [System.Runtime.InteropServices.DllImport("user32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
    static extern bool ShutdownBlockReasonCreate(IntPtr window, string reason);
    [System.Runtime.InteropServices.DllImport("user32.dll")]
    static extern bool ShutdownBlockReasonDestroy(IntPtr window);

    [System.Runtime.InteropServices.DllImport("psapi.dll")]
    static extern bool EmptyWorkingSet(IntPtr process);

    protected override void OnExit(ExitEventArgs e)
    {
        if (_tray != null) _tray.Visible = false;
        Task.Run(() => Task.WhenAll(_phones?.DisposeAsync().AsTask() ?? Task.CompletedTask, _away?.DisposeAsync().AsTask() ?? Task.CompletedTask))
            .Wait(TimeSpan.FromSeconds(3));
        _web?.StopAsync().Wait(TimeSpan.FromSeconds(3));
        base.OnExit(e);
    }
}
