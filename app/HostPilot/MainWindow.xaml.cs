using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using HostPilot.Core;
using Microsoft.Web.WebView2.Core;

namespace HostPilot;

/// <summary>The desktop window: just the web panel in WebView2. Links to other sites open in the real browser.</summary>
public partial class MainWindow : Window
{
    // A panel of text and small graphs doesn't need a GPU process (~160 MB on its own) or a spare renderer;
    // software drawing is plenty and leaves the memory to the Minecraft servers.
    const string LightArgs = "--disable-gpu --disable-gpu-compositing --disable-features=SpareRendererForSitePerProcess,CalculateNativeWinOcclusion --disable-background-networking";

    WindowLook _look = WindowLook.Load();

    public MainWindow(string url)
    {
        InitializeComponent();
        Wear(_look);
        SourceInitialized += (_, _) => Wear(_look); // the title bar exists from here on
        Closed += (_, _) => Web.Dispose(); // ends the WebView2 browser processes; the tray app stays small
        Loaded += async (_, _) =>
        {
            var env = await CoreWebView2Environment.CreateAsync(null, Path.Combine(Paths.Root, "webview2"),
                new CoreWebView2EnvironmentOptions(LightArgs));
            await Web.EnsureCoreWebView2Async(env);
            Web.CoreWebView2.NewWindowRequested += (_, e) =>
            {
                e.Handled = true;
                Process.Start(new ProcessStartInfo(e.Uri) { UseShellExecute = true });
            };
            // The panel's theme changed (show in ui.js).
            Web.CoreWebView2.WebMessageReceived += (_, e) =>
            {
                if (!Uri.TryCreate(e.Source, UriKind.Absolute, out var from) || from.Authority != new Uri(url).Authority) return;
                if (WindowLook.Parse(e.WebMessageAsJson) is not { } look || look == _look) return;
                _look = look;
                Wear(look);
                look.Save();
            };
            Web.CoreWebView2.Navigate(url);
        };
        // Minimised: let WebView2 drop caches; it rebuilds them in a blink when the window comes back.
        // Hiding the view also tells the page it isn't on screen, so it stops drawing frames and gathers
        // live updates until it's shown again (see useLive in app.js).
        StateChanged += (_, _) =>
        {
            var minimised = WindowState == WindowState.Minimized;
            Web.Visibility = minimised ? Visibility.Hidden : Visibility.Visible;
            if (Web.CoreWebView2 == null) return;
            Web.CoreWebView2.MemoryUsageTargetLevel = minimised
                ? CoreWebView2MemoryUsageTargetLevel.Low
                : CoreWebView2MemoryUsageTargetLevel.Normal;
        };
    }
    /// <summary>The window's own surface and its title bar in the panel's colours. Windows 10 only knows light and dark ones.</summary>
    void Wear(WindowLook look)
    {
        var side = (System.Windows.Media.Color)System.Windows.Media.ColorConverter.ConvertFromString(look.Side);
        Background = new System.Windows.Media.SolidColorBrush(side);
        Web.DefaultBackgroundColor = System.Drawing.Color.FromArgb(side.R, side.G, side.B);
        var window = new WindowInteropHelper(this).Handle;
        if (window == IntPtr.Zero) return;
        void Set(int what, int value) => _ = DwmSetWindowAttribute(window, what, ref value, sizeof(int)); // older Windows says no: fine
        Set(20, look.Dark ? 1 : 0); // DWMWA_USE_IMMERSIVE_DARK_MODE
        Set(35, WindowLook.Bgr(look.Side)); // DWMWA_CAPTION_COLOR
        Set(36, WindowLook.Bgr(look.Text)); // DWMWA_TEXT_COLOR
    }

    [DllImport("dwmapi.dll")]
    static extern int DwmSetWindowAttribute(IntPtr window, int attribute, ref int value, int size);
}
