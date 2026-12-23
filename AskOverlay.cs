using System.Runtime.InteropServices;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;

namespace Znatch;

// "Zapytaj AI", Siri style: a card in the browser's lower-right corner with a slowly turning, glowing rainbow
// edge. Inside, the AI's own page in a new chat; Znatch types the question in and sends it, so the answer
// simply appears. The browser stays usable underneath. Esc or × closes it; it can move to the side panel or a tab.
public sealed class AskOverlay : Window
{
    const double W = 440, Radius = 8, Glow = 30; // 8: Windows' own window corners
    internal const double Gap = 16;

    readonly Window _main, _glow;
    readonly FrameworkElement _area; // the pages: the card stays off the tabs, the side panel and the rail
    readonly TextBlock _question;
    Vector _dragged; // how far you moved it from its corner
    readonly WebView2 _view = new();
    readonly PanelDef _ai;
    readonly string _prompt;
    readonly RotateTransform _spin = new() { CenterX = 0.5, CenterY = 0.5 };
    bool _closing, _sent;

    public event Action<PanelDef, string>? ToPanel; // the page's address, to continue there
    public event Action<string>? ToTab;
    internal string? SendResult { get; private set; } // for the smoke test
    internal CoreWebView2? Core => _view.CoreWebView2;
    internal Window GlowWindow => _glow;

    public AskOverlay(Window main, FrameworkElement area, Task<CoreWebView2Environment> env, PanelDef ai, string prompt)
    {
        _main = main;
        _area = area;
        _ai = ai;
        _prompt = prompt;
        Owner = main;
        WindowStyle = WindowStyle.None;
        ResizeMode = ResizeMode.NoResize;
        ShowInTaskbar = false;
        WindowStartupLocation = WindowStartupLocation.Manual;
        SetResourceReference(BackgroundProperty, "ZSurface");
        SetResourceReference(ForegroundProperty, "ZText");
        FontFamily = new FontFamily("Segoe UI Variable Text, Segoe UI");
        FontSize = 13;

        // the glow: the same turning gradient twice, once blurred (the light), once sharp (the edge)
        var brush = new LinearGradientBrush { StartPoint = new Point(0, 0), EndPoint = new Point(1, 1), RelativeTransform = _spin };
        foreach (var (c, o) in new[] { ("#FF6EC7", 0.0), ("#FFB86B", 0.25), ("#7AA2FF", 0.5), ("#B67CFF", 0.75), ("#FF6EC7", 1.0) })
            brush.GradientStops.Add(new GradientStop((Color)ColorConverter.ConvertFromString(c), o));
        var light = new Border
        {
            Margin = new Thickness(Glow - 6), CornerRadius = new CornerRadius(Radius + 6), BorderThickness = new Thickness(9),
            BorderBrush = brush, Effect = new BlurEffect { Radius = 26 }, Opacity = 0.9,
        };
        var edge = new Border { Margin = new Thickness(Glow - 2), CornerRadius = new CornerRadius(Radius + 2), BorderThickness = new Thickness(2.5), BorderBrush = brush };
        var glowRoot = new Grid();
        glowRoot.Children.Add(light);
        glowRoot.Children.Add(edge);
        _glow = new Window
        {
            Owner = main, WindowStyle = WindowStyle.None, AllowsTransparency = true, Background = Brushes.Transparent,
            ShowInTaskbar = false, ResizeMode = ResizeMode.NoResize, WindowStartupLocation = WindowStartupLocation.Manual,
            Opacity = 0, IsHitTestVisible = false, Focusable = false, ShowActivated = false, Content = glowRoot,
        };

        // header: the AI, the question, and where else it can go
        var logo = new Image { Source = ai.Logo, Width = 20, Height = 20, Margin = new Thickness(0, 0, 10, 0), VerticalAlignment = VerticalAlignment.Center };
        var name = new TextBlock { Text = ai.Name, FontWeight = FontWeights.SemiBold, FontSize = 14 };
        var question = _question = new TextBlock { Text = Ai.Topic(prompt), FontSize = 11.5, TextTrimming = TextTrimming.CharacterEllipsis };
        question.SetResourceReference(TextBlock.ForegroundProperty, "ZMuted");
        var titles = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        titles.Children.Add(name);
        titles.Children.Add(question);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        buttons.Children.Add(HeaderButton("", "Przenieś do panelu bocznego", () => { ToPanel?.Invoke(_ai, Source()); CloseAnimated(); }));
        buttons.Children.Add(HeaderButton("", "Otwórz w karcie", () => { ToTab?.Invoke(Source()); CloseAnimated(); }));
        buttons.Children.Add(HeaderButton("", "Zamknij (Esc)", CloseAnimated));
        var header = new DockPanel { Height = 54, Margin = new Thickness(16, 0, 8, 0) };
        DockPanel.SetDock(logo, Dock.Left);
        DockPanel.SetDock(buttons, Dock.Right);
        header.Children.Add(logo);
        header.Children.Add(buttons);
        header.Children.Add(titles);
        header.MouseLeftButtonDown += (_, e) =>
        {
            if (e.ClickCount != 1) return;
            var from = new Point(Left, Top);
            try { DragMove(); } catch (InvalidOperationException) { return; }
            _dragged += new Point(Left, Top) - from; // it stays where you put it when the browser moves
        };

        _view.Margin = new Thickness(8, 0, 8, 8);
        var root = new DockPanel();
        DockPanel.SetDock(header, Dock.Top);
        root.Children.Add(header);
        root.Children.Add(_view);
        Content = root;

        PreviewKeyDown += (_, e) => { if (e.Key == Key.Escape) { CloseAnimated(); e.Handled = true; } };
        // Windows rounds it: a region of our own is taken away again by the theme's window frame (square corners in a round glow)
        SourceInitialized += (_, _) => WindowRect.RoundCorners(this);
        SizeChanged += (_, _) => FollowGlow();
        LocationChanged += (_, _) => FollowGlow();
        _view.SizeChanged += (_, _) => RoundPage();
        DpiChanged += (_, _) => RoundPage(); // another monitor, another scale
        _glow.SourceInitialized += (_, _) => GlowIgnoresInput();
        main.LocationChanged += OnMainMoved;
        main.StateChanged += OnMainMoved;
        area.SizeChanged += OnMainMoved; // the window, the side panel or the tabs changed size
        Loaded += async (_, _) => { Enter(); await Load(env); };
        Closed += (_, _) =>
        {
            _closing = true;
            main.LocationChanged -= OnMainMoved;
            main.StateChanged -= OnMainMoved;
            area.SizeChanged -= OnMainMoved;
            _glow.Close();
            _view.Dispose();
        };
        Place();
    }

    string Source() => _view.CoreWebView2?.Source ?? Ai.NewChatUrl(_ai);

    Button HeaderButton(string glyph, string tip, Action click)
    {
        var b = new Button { Content = glyph, ToolTip = tip };
        b.SetResourceReference(StyleProperty, "CardIcon");
        System.Windows.Automation.AutomationProperties.SetName(b, tip);
        b.Click += (_, _) => click();
        return b;
    }

    // lower-right corner of the pages
    void Place()
    {
        if (_main.WindowState == WindowState.Minimized) return;
        var win = WindowRect.Of(_main);
        var r = Area(win);
        Width = Math.Clamp(r.Width - 2 * Gap, 320, W);
        Height = Math.Clamp(r.Height - 2 * Gap, 320, 680);
        // in its corner, or where you dragged it, but always with its header within reach
        Left = Math.Clamp(r.Right - Width - Gap + _dragged.X, Math.Min(win.Left, win.Right - Width), Math.Max(win.Left, win.Right - Width));
        Top = Math.Clamp(r.Bottom - Height - Gap + _dragged.Y, win.Top, Math.Max(win.Top, win.Bottom - 60));
        FollowGlow();
    }

    Rect Area(Rect window)
    {
        if (_area.ActualWidth < 1 || PresentationSource.FromVisual(_area)?.CompositionTarget is not { } to) return window;
        var m = to.TransformFromDevice;
        return new Rect(m.Transform(_area.PointToScreen(new Point())), m.Transform(_area.PointToScreen(new Point(_area.ActualWidth, _area.ActualHeight))));
    }

    void OnMainMoved(object? sender, EventArgs e)
    {
        if (_closing) return;
        if (sender == _main) Place();
        Dispatcher.BeginInvoke(() => { if (!_closing) Place(); }, System.Windows.Threading.DispatcherPriority.Loaded); // again once the new layout is in place
    }

    void FollowGlow()
    {
        _glow.Left = Left - Glow; _glow.Top = Top - Glow;
        _glow.Width = Width + 2 * Glow; _glow.Height = Height + 2 * Glow;
    }

    public new void Show()
    {
        _glow.Show(); // behind: both belong to the browser window, the later one is on top
        base.Show();
        Activate();
    }

    // like Siri: the light comes up, the card rises into place (ease-in-out), the edge keeps turning while it works
    void Enter()
    {
        var ease = new CubicEase { EasingMode = EasingMode.EaseInOut };
        _glow.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(320)) { EasingFunction = ease });
        double top = Top;
        // Stop, not hold: a held Top would ignore every later move (following the browser, dragging)
        BeginAnimation(TopProperty, new DoubleAnimation(top + 28, top, TimeSpan.FromMilliseconds(360)) { EasingFunction = ease, FillBehavior = FillBehavior.Stop });
        if (SystemParameters.ClientAreaAnimation) // reduced motion: a still glow
            _spin.BeginAnimation(RotateTransform.AngleProperty, new DoubleAnimation(0, 360, TimeSpan.FromSeconds(4)) { RepeatBehavior = RepeatBehavior.Forever });
    }

    public void CloseAnimated()
    {
        if (_closing) return;
        _closing = true;
        var ease = new CubicEase { EasingMode = EasingMode.EaseInOut };
        var fade = new DoubleAnimation(0, TimeSpan.FromMilliseconds(200)) { EasingFunction = ease };
        fade.Completed += (_, _) => Close();
        _glow.BeginAnimation(OpacityProperty, fade);
        BeginAnimation(TopProperty, new DoubleAnimation(Top + 18, TimeSpan.FromMilliseconds(200)) { EasingFunction = ease });
    }

    async Task Load(Task<CoreWebView2Environment> env)
    {
        _view.DefaultBackgroundColor = MainWindow.CardColor(); // no white flash before the page is there
        try { await _view.EnsureCoreWebView2Async(await env); }
        catch (Exception) when (_closing) { return; }
        if (_closing) return;
        RoundPage();
        var core = _view.CoreWebView2;
        await PageShield.Attach(core, await env); // the AI's page gets the tabs' protection
        if (_closing) return;
        core.Profile.PreferredColorScheme = App.Scheme;
        core.NewWindowRequested += (_, e) =>
        {
            // "Continue with Google" stays attached to the card (or the login fails); links from the answer open as tabs
            if (PopupWindow.IsPopup(e)) new PopupWindow(_main, env, e).Show();
            else { e.Handled = true; ToTab?.Invoke(e.Uri); }
        };
        // Esc inside the page closes the overlay (plain keys never reach WPF while the page has focus)
        await core.AddScriptToExecuteOnDocumentCreatedAsync(
            "addEventListener('keydown',e=>{if(e.key==='Escape'&&!document.fullscreenElement)chrome.webview.postMessage({askClose:1})},true)");
        core.WebMessageReceived += (_, e) =>
        {
            try
            {
                using var d = JsonDocument.Parse(e.WebMessageAsJson);
                if (d.RootElement.ValueKind == JsonValueKind.Object && d.RootElement.TryGetProperty("askClose", out JsonElement _)) CloseAnimated();
            }
            catch (JsonException) { }
        };
        // the question goes in once the chat has loaded; signed out, it waits for the page after signing in
        int page = 0;
        var home = Host(Ai.NewChatUrl(_ai));
        core.NavigationCompleted += async (_, e) =>
        {
            int mine = ++page; // every page tries for itself: the one before may still be waiting for its message box
            if (_sent || !e.IsSuccess || _closing || Host(core.Source) != home) return; // never into another site's box (Google's sign-in)
            _ = Hint(() => mine == page);
            var result = await Ai.SendAsync(core, _prompt);
            if (_closing || result == null) return;
            SendResult = result;
            if (result == "no-editor") return; // a sign-in page: the next page tries again
            _sent = true;
            _question.Text = Ai.Topic(_prompt);
        };
        try { core.Navigate(Ai.NewChatUrl(_ai)); } catch (ArgumentException) { CloseAnimated(); }
        _view.Focus();
    }

    internal static string Host(string url) => Uri.TryCreate(url, UriKind.Absolute, out var u) ? (u.Host.StartsWith("www.") ? u.Host[4..] : u.Host) : "";

    // no message box after a few seconds is nearly always a sign-in page: say that the question isn't lost
    async Task Hint(Func<bool> samePage)
    {
        await Task.Delay(4000);
        if (!_sent && !_closing && samePage()) _question.Text = "Zaloguj się, pytanie wyśle się samo";
    }

    // ---------- rounded corners for the page inside (a GDI region) ----------

    [DllImport("user32.dll")] static extern int SetWindowRgn(IntPtr hWnd, IntPtr hRgn, bool redraw);
    [DllImport("user32.dll")] static extern int GetWindowLong(IntPtr hWnd, int index);
    [DllImport("user32.dll")] static extern int SetWindowLong(IntPtr hWnd, int index, int value);

    // the glow is light, not a window you can click or switch to: clicks pass through it
    void GlowIgnoresInput()
    {
        const int GWL_EXSTYLE = -20, WS_EX_TRANSPARENT = 0x20, WS_EX_TOOLWINDOW = 0x80, WS_EX_NOACTIVATE = 0x08000000;
        var h = new WindowInteropHelper(_glow).Handle;
        SetWindowLong(h, GWL_EXSTYLE, GetWindowLong(h, GWL_EXSTYLE) | WS_EX_TRANSPARENT | WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE);
    }
    [DllImport("gdi32.dll")] static extern IntPtr CreateRoundRectRgn(int x1, int y1, int x2, int y2, int w, int h);

    void RoundPage()
    {
        if (_view.Handle == IntPtr.Zero || _view.ActualWidth < 1) return;
        var s = VisualTreeHelper.GetDpi(_view);
        int w = (int)Math.Round(_view.ActualWidth * s.DpiScaleX), h = (int)Math.Round(_view.ActualHeight * s.DpiScaleY), d = (int)Math.Round(2 * Radius * s.DpiScaleX);
        SetWindowRgn(_view.Handle, CreateRoundRectRgn(0, 0, w + 1, h + 1, d, d), true);
    }
}
