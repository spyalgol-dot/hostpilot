using System.Diagnostics;
using System.Windows;
using HostPilot.Core;
using Microsoft.Web.WebView2.Core;

namespace HostPilot;

/// <summary>The desktop window: just the web panel in WebView2. Links to other sites open in the real browser.</summary>
public partial class MainWindow : Window
{
    public MainWindow(string url)
    {
        InitializeComponent();
        Closed += (_, _) => Web.Dispose(); // ends the WebView2 browser processes; the tray app stays small
        Loaded += async (_, _) =>
        {
            var env = await CoreWebView2Environment.CreateAsync(null, Path.Combine(Paths.Root, "webview2"));
            await Web.EnsureCoreWebView2Async(env);
            Web.CoreWebView2.NewWindowRequested += (_, e) =>
            {
                e.Handled = true;
                Process.Start(new ProcessStartInfo(e.Uri) { UseShellExecute = true });
            };
            Web.CoreWebView2.Navigate(url);
        };
    }
}
