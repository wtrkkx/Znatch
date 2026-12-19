using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
using System.Windows.Shell;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;

namespace Znatch;

// The floating card behind the link preview and sign-in pop-ups (Search's page preview):
// the browser dims, a card rises with the system's own soft shadow and no border line, and the page sits
// inside it as a second, inset layer. The card is a normal window (WebView2 can't render in a transparent one);
// a separate layered window behind it does the dimming.
public abstract class FloatingCard : Window
{
    protected readonly Window Dim;
    protected readonly WebView2 View = new();
    internal Microsoft.Web.WebView2.Core.CoreWebView2? Core => View.CoreWebView2; // for the smoke test
    protected readonly StackPanel Actions = new() { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
    readonly TextBlock _title = new() { FontSize = 13.5, FontWeight = FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis };
    readonly TextBlock _host = new() { FontSize = 11.5, TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(0, 1, 0, 0) };
    readonly Image _icon = new() { Width = 16, Height = 16 };
    readonly TextBlock _glyph = new() { FontSize = 13, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
    readonly ScaleTransform _progress = new(0, 1);
    readonly Border _progressBar = new() { Height = 2, CornerRadius = new CornerRadius(1), VerticalAlignment = VerticalAlignment.Bottom, Opacity = 0 };
    protected bool IsClosing;

    const double PageRadius = 12;

    protected FloatingCard(Window owner, double width, double height, string glyph)
    {
        Owner = owner;
        ShowInTaskbar = false;
        ResizeMode = ResizeMode.NoResize;
        WindowStartupLocation = WindowStartupLocation.Manual;
        // a real frame, drawn by nobody: Windows gives it its rounded corners and shadow
        WindowChrome.SetWindowChrome(this, new WindowChrome
        {
            CaptionHeight = 0, GlassFrameThickness = new Thickness(0, 0, 0, 1), ResizeBorderThickness = new Thickness(0),
            CornerRadius = new CornerRadius(0), UseAeroCaptionButtons = false,
        });
        SetResourceReference(BackgroundProperty, "ZSurface");
        SetResourceReference(ForegroundProperty, "ZText");
        FontFamily = new FontFamily("Segoe UI Variable Text, Segoe UI");
        FontSize = 13;

        var main = Application.Current.MainWindow ?? owner;
        var r = WindowRect.Of(main);
        Width = Math.Min(width, r.Width - 40);
        Height = Math.Min(height, r.Height - 40);
        Left = r.Left + (r.Width - Width) / 2;
        Top = r.Top + (r.Height - Height) / 2;

        Dim = new Window
        {
            Owner = owner, WindowStyle = WindowStyle.None, AllowsTransparency = true, ShowInTaskbar = false,
            ResizeMode = ResizeMode.NoResize, WindowStartupLocation = WindowStartupLocation.Manual,
            Background = new SolidColorBrush(Color.FromArgb(118, 0, 0, 0)), Opacity = 0,
            Left = r.Left, Top = r.Top, Width = r.Width, Height = r.Height,
        };
        Dim.MouseLeftButtonDown += (_, _) => CloseAnimated();

        // header: the site's icon on a small tile, title over host, actions, close
        _glyph.Text = glyph;
        _glyph.FontFamily = (FontFamily)Application.Current.FindResource("Icons");
        _glyph.SetResourceReference(TextBlock.ForegroundProperty, "ZMuted");
        var tile = new Border { Width = 30, Height = 30, CornerRadius = new CornerRadius(9), Margin = new Thickness(0, 0, 12, 0) };
        tile.SetResourceReference(Border.BackgroundProperty, "ZField");
        var tileGrid = new Grid();
        tileGrid.Children.Add(_glyph);
        tileGrid.Children.Add(_icon);
        tile.Child = tileGrid;
        _host.SetResourceReference(TextBlock.ForegroundProperty, "ZMuted");
        var titles = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        titles.Children.Add(_title);
        titles.Children.Add(_host);
        var close = new Button { Content = "", Margin = new Thickness(4, 0, 0, 0) };
        close.SetResourceReference(StyleProperty, "CardIcon");
        close.Click += (_, _) => CloseAnimated();
        System.Windows.Automation.AutomationProperties.SetName(close, "Zamknij");
        close.ToolTip = "Zamknij (Esc)";

        var header = new DockPanel { Height = 58, Margin = new Thickness(14, 0, 10, 0), LastChildFill = true };
        DockPanel.SetDock(tile, Dock.Left);
        DockPanel.SetDock(close, Dock.Right);
        DockPanel.SetDock(Actions, Dock.Right);
        header.Children.Add(tile);
        header.Children.Add(close);
        header.Children.Add(Actions);
        header.Children.Add(titles);

        // loading: a thin accent line under the header that fills and fades
        _progressBar.SetResourceReference(Border.BackgroundProperty, "ZAccent");
        _progressBar.RenderTransform = _progress;
        _progressBar.Margin = new Thickness(14, 0, 14, 0);

        // the page: a second layer, inset with a soft shadow of its own (depth: card, then page)
        var page = new Border { CornerRadius = new CornerRadius(PageRadius + 1), Margin = new Thickness(10, 0, 10, 10), BorderThickness = new Thickness(1) };
        page.SetResourceReference(Border.BackgroundProperty, "ZCard");
        page.SetResourceReference(Border.BorderBrushProperty, "ZStroke");
        page.Effect = new DropShadowEffect { BlurRadius = 18, ShadowDepth = 2, Direction = 270, Opacity = 0.22 };
        View.Margin = new Thickness(1);
        page.Child = View;
        View.SizeChanged += (_, _) => RoundPage();

        var top = new Grid();
        top.Children.Add(header);
        top.Children.Add(_progressBar);
        var root = new DockPanel();
        DockPanel.SetDock(top, Dock.Top);
        root.Children.Add(top);
        root.Children.Add(page);
        Content = root;

        PreviewKeyDown += (_, e) => { if (e.Key == System.Windows.Input.Key.Escape) { CloseAnimated(); e.Handled = true; } };
        SourceInitialized += (_, _) => Frameless();
        Loaded += (_, _) =>
        {
            Dim.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(220)) { EasingFunction = new SineEase { EasingMode = EasingMode.EaseInOut } });
            // rises into place and settles (a window can't scale, so it glides)
            BeginAnimation(TopProperty, new DoubleAnimation(Top + 26, Top, TimeSpan.FromMilliseconds(380))
                { EasingFunction = new BackEase { Amplitude = 0.35, EasingMode = EasingMode.EaseOut } });
        };
        Closed += (_, _) => { IsClosing = true; Dim.Close(); View.Dispose(); };
    }

    public new void Show()
    {
        Dim.Show();
        base.Show();
        Activate();
    }

    // header text, icon and the loading line follow the page
    protected void Follow(CoreWebView2 core, string fallbackTitle)
    {
        SetHeader(fallbackTitle, core.Source);
        core.DocumentTitleChanged += (_, _) => SetHeader(core.DocumentTitle.Length > 0 ? core.DocumentTitle : fallbackTitle, core.Source);
        core.SourceChanged += (_, _) => SetHeader(_title.Text, core.Source);
        core.FaviconChanged += async (_, _) =>
        {
            var icon = await MainWindow.Favicon(core);
            if (IsClosing) return;
            _icon.Source = icon;
            _glyph.Visibility = icon == null ? Visibility.Visible : Visibility.Collapsed;
        };
        core.NavigationStarting += (_, _) =>
        {
            _progressBar.BeginAnimation(OpacityProperty, null);
            _progressBar.Opacity = 1;
            _progress.BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(0.08, 0.8, TimeSpan.FromSeconds(2.4))
                { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } });
        };
        core.NavigationCompleted += (_, _) =>
        {
            _progress.BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(1, TimeSpan.FromMilliseconds(180)));
            _progressBar.BeginAnimation(OpacityProperty, new DoubleAnimation(0, TimeSpan.FromMilliseconds(260)) { BeginTime = TimeSpan.FromMilliseconds(160) });
        };
    }

    protected void SetHeader(string title, string url)
    {
        _title.Text = title;
        _host.Text = Uri.TryCreate(url, UriKind.Absolute, out var u) && u.Host.Length > 0
            ? (u.Scheme == "https" ? "" : "niezabezpieczona · ") + (u.Host.StartsWith("www.") ? u.Host[4..] : u.Host)
            : url;
    }

    protected Button AddAction(string text, string tip, Action click)
    {
        var b = new Button { Content = text, ToolTip = tip, Margin = new Thickness(6, 0, 0, 0) };
        b.SetResourceReference(StyleProperty, "Pill");
        b.Click += (_, _) => click();
        Actions.Children.Add(b);
        return b;
    }

    // Ctrl+Enter, from the real keyboard: WPF's own modifier state is stale while the page (another process) has focus
    protected static bool IsKeepKey(System.Windows.Input.KeyEventArgs e) =>
        e.Key == System.Windows.Input.Key.Enter && MainWindow.Down(0x11) && !MainWindow.Down(0x10) && !MainWindow.Down(0x12);

    protected void CloseAnimated()
    {
        if (IsClosing) return;
        IsClosing = true;
        var fade = new DoubleAnimation(0, TimeSpan.FromMilliseconds(150)) { EasingFunction = new SineEase { EasingMode = EasingMode.EaseIn } };
        fade.Completed += (_, _) => Close();
        Dim.BeginAnimation(OpacityProperty, fade);
        BeginAnimation(TopProperty, new DoubleAnimation(Top + 16, TimeSpan.FromMilliseconds(150)) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseIn } });
    }

    // ---------- native bits ----------

    [DllImport("dwmapi.dll")] static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int value, int size);
    [DllImport("user32.dll")] static extern int SetWindowRgn(IntPtr hWnd, IntPtr hRgn, bool redraw);
    [DllImport("gdi32.dll")] static extern IntPtr CreateRoundRectRgn(int x1, int y1, int x2, int y2, int w, int h);

    void Frameless()
    {
        var hwnd = new WindowInteropHelper(this).Handle;
        int round = 2;              // DWMWA_WINDOW_CORNER_PREFERENCE = round
        DwmSetWindowAttribute(hwnd, 33, ref round, sizeof(int));
        int none = unchecked((int)0xFFFFFFFE); // DWMWA_BORDER_COLOR = DWMWA_COLOR_NONE: no 1px outline, shadow only
        DwmSetWindowAttribute(hwnd, 34, ref none, sizeof(int));
    }

    // the page is its own HWND, which WPF can't clip: round its corners with a region
    void RoundPage()
    {
        if (View.Handle == IntPtr.Zero || View.ActualWidth < 1) return;
        var s = VisualTreeHelper.GetDpi(View);
        int w = (int)Math.Round(View.ActualWidth * s.DpiScaleX), h = (int)Math.Round(View.ActualHeight * s.DpiScaleY);
        int d = (int)Math.Round(2 * PageRadius * s.DpiScaleX);
        SetWindowRgn(View.Handle, CreateRoundRectRgn(0, 0, w + 1, h + 1, d, d), true);
    }

    protected void PageReady() => RoundPage(); // after the page's HWND exists
}
