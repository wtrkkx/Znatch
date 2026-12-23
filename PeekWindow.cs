using System.Runtime.InteropServices;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;

namespace Znatch;

public static class WindowRect
{
    struct RECT { public int Left, Top, Right, Bottom; }
    [DllImport("user32.dll")] static extern bool GetWindowRect(IntPtr h, out RECT r);
    [DllImport("dwmapi.dll")] static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int value, int size);

    // a window's real on-screen rectangle in WPF units (works when maximized, unlike Left/Top)
    public static Rect Of(Window w)
    {
        var src = PresentationSource.FromVisual(w);
        var hwnd = new WindowInteropHelper(w).Handle;
        if (src?.CompositionTarget == null || !GetWindowRect(hwnd, out var r))
            return new Rect(w.Left, w.Top, w.ActualWidth, w.ActualHeight);
        var m = src.CompositionTarget.TransformFromDevice;
        // the visible content, not the raw window: a maximized window hangs past the screen edge
        if (w.Content is FrameworkElement c && c.IsLoaded && c.ActualWidth > 0 && PresentationSource.FromVisual(c) != null)
            return new Rect(m.Transform(c.PointToScreen(new Point())), m.Transform(c.PointToScreen(new Point(c.ActualWidth, c.ActualHeight))));
        return new Rect(m.Transform(new Point(r.Left, r.Top)), m.Transform(new Point(r.Right, r.Bottom)));
    }

    public static void RoundCorners(Window w)
    {
        int round = 2; // DWMWCP_ROUND
        DwmSetWindowAttribute(new WindowInteropHelper(w).Handle, 33, ref round, sizeof(int));
    }
}

// Search's page preview: Shift+click a link and it opens in a floating card over the page.
// Ctrl+Enter or the button keeps it as a tab, Esc or a click outside closes it. The browser's tab shortcuts
// (Ctrl+T, Ctrl+Tab…) work in it too: the preview steps aside for them.
public sealed class PeekWindow : FloatingCard
{
    readonly Action<string> _openInTab;
    readonly Func<KeyEventArgs, bool> _browserKey;
    readonly string? _profile;
    readonly Task<CoreWebView2Environment> _env;
    readonly string _url;

    // profile: the browser profile of the page the link came from (a "fresh" space has its own)
    public PeekWindow(Window owner, string url, Task<CoreWebView2Environment> env, Action<string> openInTab, Func<KeyEventArgs, bool> browserKey, string? profile = null)
        : base(owner, WindowRect.Of(Application.Current.MainWindow ?? owner).Width * 0.78,
               WindowRect.Of(Application.Current.MainWindow ?? owner).Height * 0.86, "\uE774")
    {
        _openInTab = openInTab;
        _browserKey = browserKey;
        _profile = profile;
        _env = env;
        _url = url;
        SetHeader("Podgląd", url);
        AddAction("Otwórz w karcie", "Ctrl+Enter", KeepAsTab);
        PreviewKeyDown += (_, e) =>
        {
            if (IsKeepKey(e)) { KeepAsTab(); e.Handled = true; }
            else if (!e.Handled && _browserKey(e)) e.Handled = true;
        };
        Loaded += async (_, _) => await Load(url);
    }

    async Task Load(string url)
    {
        try
        {
            var e = await _env;
            if (_profile == null) await View.EnsureCoreWebView2Async(e);
            else
            {
                var o = e.CreateCoreWebView2ControllerOptions();
                o.ProfileName = _profile;
                await View.EnsureCoreWebView2Async(e, o);
            }
        }
        catch (Exception) when (IsClosing) { return; } // closed before it finished loading
        if (IsClosing) return;
        PageReady();
        var core = View.CoreWebView2;
        await PageShield.Attach(core, await _env); // the same ad and tracking protection as a tab
        if (IsClosing) return;
        Follow(core, "Podgląd");
        core.NewWindowRequested += (_, e) =>
        {
            if (PopupWindow.IsPopup(e)) new PopupWindow(this, _env, e, _profile, openInTab: _openInTab).Show(); // sign-in pop-ups keep their opener
            else { e.Handled = true; _openInTab(e.Uri); }
        };
        // Esc inside the page closes the preview (plain keys never reach WPF while the page has focus)
        await core.AddScriptToExecuteOnDocumentCreatedAsync(
            "addEventListener('keydown',e=>{if(e.key==='Escape'&&!document.fullscreenElement)chrome.webview.postMessage({peekClose:1})},true)");
        if (IsClosing) return;
        core.WebMessageReceived += (_, e) =>
        {
            try
            {
                using var d = JsonDocument.Parse(e.WebMessageAsJson);
                if (d.RootElement.ValueKind == JsonValueKind.Object && d.RootElement.TryGetProperty("peekClose", out JsonElement _)) CloseAnimated();
            }
            catch (JsonException) { }
        };
        core.Navigate(url);
        View.Focus();
    }

    internal void KeepAsTab()
    {
        _openInTab(View.CoreWebView2?.Source is { } at && at.StartsWith("http") ? at : _url); // still loading: the link itself
        CloseAnimated();
    }
}
