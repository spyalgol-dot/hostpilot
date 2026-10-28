using System.Diagnostics;
using System.Windows;
using HostPilot.Core;
using Microsoft.Web.WebView2.Core;

namespace HostPilot;

/// <summary>The desktop window: just the web panel in WebView2. Links to other sites open in the real browser.</summary>
public partial class MainWindow : Window
{
    // A panel of text and small graphs doesn't need a GPU process (~160 MB on its own) or a spare renderer;
    // software drawing is plenty and leaves the memory to the Minecraft servers.
    const string LightArgs = "--disable-gpu --disable-gpu-compositing --disable-features=SpareRendererForSitePerProcess,CalculateNativeWinOcclusion --disable-background-networking";

    public MainWindow(string url)
    {
        InitializeComponent();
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
            Web.CoreWebView2.Navigate(url);
        };
        // Minimised: let WebView2 drop caches; it rebuilds them in a blink when the window comes back.
        StateChanged += (_, _) =>
        {
            if (Web.CoreWebView2 == null) return;
            Web.CoreWebView2.MemoryUsageTargetLevel = WindowState == WindowState.Minimized
                ? CoreWebView2MemoryUsageTargetLevel.Low
                : CoreWebView2MemoryUsageTargetLevel.Normal;
        };
    }
}
