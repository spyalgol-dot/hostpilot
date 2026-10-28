using System.Drawing;
using System.Drawing.Drawing2D;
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
        _single = new Mutex(true, "HostPilot.Single." + Paths.Root.GetHashCode(), out var first);
        var show = new EventWaitHandle(false, EventResetMode.AutoReset, "HostPilot.Show." + Paths.Root.GetHashCode());
        if (!first)
        {
            show.Set(); // wake the copy that's already running
            Shutdown();
            return;
        }

        var settingsPath = Path.Combine(Paths.Root, "settings.json");
        var settings = Json.Read<Settings>(settingsPath) ?? new Settings();
        if (!File.Exists(settingsPath)) Json.Write(settingsPath, settings);

        var webRoot = Environment.GetEnvironmentVariable("HOSTPILOT_WEBROOT") is { Length: > 0 } wr
            ? wr
            : Path.Combine(AppContext.BaseDirectory, "wwwroot");
        LinkSetup.AppPort = settings.Port;
        _mgr = new ServerManager(new Hub());
        _web = WebHost.Build(_mgr, settings.Port, webRoot);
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
        _url = $"http://127.0.0.1:{settings.Port}/";
        WebHost.Quit = () => Dispatcher.Invoke(Shutdown);
        if (e.Args.Contains("--headless")) return;

        CreateTray();
        ShowWindow();
        new Thread(() =>
        {
            while (show.WaitOne()) Dispatcher.Invoke(ShowWindow);
        }) { IsBackground = true }.Start();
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
        _tray = new Forms.NotifyIcon { Icon = MakeIcon(), Text = "HostPilot", ContextMenuStrip = menu, Visible = true };
        _tray.DoubleClick += (_, _) => ShowWindow();
    }

    /// <summary>A green rounded square with an "H", drawn at runtime instead of shipping an .ico.</summary>
    static Icon MakeIcon()
    {
        using var bmp = new Bitmap(32, 32);
        using (var g = Graphics.FromImage(bmp))
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            using var path = new GraphicsPath();
            path.AddArc(1, 1, 10, 10, 180, 90);
            path.AddArc(21, 1, 10, 10, 270, 90);
            path.AddArc(21, 21, 10, 10, 0, 90);
            path.AddArc(1, 21, 10, 10, 90, 90);
            path.CloseFigure();
            using var fill = new SolidBrush(Color.FromArgb(0x3f, 0xb9, 0x50));
            g.FillPath(fill, path);
            using var font = new Font("Segoe UI", 15, System.Drawing.FontStyle.Bold, GraphicsUnit.Pixel);
            var size = g.MeasureString("H", font);
            g.DrawString("H", font, Brushes.White, (32 - size.Width) / 2, (32 - size.Height) / 2);
        }
        return Icon.FromHandle(bmp.GetHicon());
    }

    [System.Runtime.InteropServices.DllImport("psapi.dll")]
    static extern bool EmptyWorkingSet(IntPtr process);

    protected override void OnExit(ExitEventArgs e)
    {
        if (_tray != null) _tray.Visible = false;
        _web?.StopAsync().Wait(TimeSpan.FromSeconds(3));
        base.OnExit(e);
    }
}
