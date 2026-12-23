using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;

namespace Znatch;

// Start screen, side panels (Opera GX style), Tor tabs and link preview.
public partial class MainWindow
{
    // ================= start screen =================

    string _startEngine = Settings.Current.Engine;
    bool _wantPrivate, _wantTor;

    // a new tab: no WebView until you go somewhere, the start screen shows meanwhile
    Tab OpenStart(bool priv = false, bool tor = false)
    {
        if (_editing) EndInput(); // what you type next goes to the start screen's box, not into the old address
        var t = Open("", priv, tor);
        t.Title = tor ? "Nowa karta Tor" : priv ? "Nowa karta prywatna" : "Nowa karta";
        return t;
    }

    bool ShowsStart => Lead == null || (Lead.IsStart && !IsSplit);

    void UpdateStart()
    {
        var t = Lead;
        _wantTor = t?.Tor == true;
        _wantPrivate = t?.Private == true && !_wantTor;
        StartPrivate.IsChecked = _wantPrivate;
        StartTor.IsChecked = _wantTor;
        StartMode.Visibility = _wantPrivate || _wantTor ? Visibility.Visible : Visibility.Collapsed;
        StartModeText.Text = _wantTor ? "Karta Tor · ruch idzie przez sieć Tor" : "Karta prywatna · nic nie zostaje po zamknięciu";
        RenderEngine();
        var sites = BuildTopSites();
        TopSites.ItemsSource = sites;
        var marks = Znatch.Bookmarks.ForSpace(_space).Take(12)
            .Select(b => new SiteTile(b.Title, b.Url, Mono(b.Title, b.Url), Logos.Site(HostOf(b.Url)))).ToList();
        StartBookmarks.ItemsSource = marks;
        if (StartPage.IsVisible && S.StartShowClock) { TickClock(); _clock.Start(); } else _clock.Stop();
        var recent = _wantPrivate || _wantTor ? [] : History.Recent("", 5)
            .Select(v => new SideMark(new Bookmark(v.Title, v.Url), Logos.Site(HostOf(v.Url)))).ToList();
        StartRecent.ItemsSource = recent;
        ClockBox.Visibility = Vis(S.StartShowClock);
        RecentBox.Visibility = Vis(S.StartShowRecent && recent.Count > 0);
        TickClock();
        // customization, and empty sections never show a lonely heading
        StartLogo.Visibility = Vis(S.StartShowLogo);
        StartModes.Visibility = Vis(S.StartShowModes);
        StartLook.Visibility = Vis(S.StartShowLook);
        ShowStartLook();
        TopSitesBox.Visibility = Vis(S.StartShowTopSites && sites.Count > 0);
        BookmarksBox.Visibility = Vis(S.StartShowBookmarks && marks.Count > 0);
        PlaceStartColumns();
    }

    static Visibility Vis(bool on) => on ? Visibility.Visible : Visibility.Collapsed;

    // the start page's clock: a timer only while the page is on screen
    readonly System.Windows.Threading.DispatcherTimer _clock = new() { Interval = TimeSpan.FromSeconds(15) };

    void TickClock()
    {
        var now = DateTime.Now;
        StartClock.Text = now.ToString("HH:mm");
        StartDate.Text = now.ToString("dddd, d MMMM", new System.Globalization.CultureInfo("pl-PL"));
    }

    static string Mono(string title, string url)
    {
        var s = title.Trim().Length > 0 ? title.Trim() : HostOf(url);
        return s.Length > 0 ? char.ToUpperInvariant(s[0]).ToString() : "•";
    }

    void RenderEngine()
    {
        var def = Settings.EngineByName(_startEngine);
        StartEngineBtn.Tag = _wantTor ? Logos.For("tor") : def.Logo;
        StartEngineBtn.IsEnabled = !_wantTor; // Tor tabs always search DuckDuckGo's onion service
        StartHint.Text = _wantTor ? "Szukaj przez Tor (DuckDuckGo .onion) lub wpisz adres" : $"Szukaj w {def.Name} lub wpisz adres";
    }

    // a small pop when you switch engine or mode — only then, never on a plain refresh
    void PopEngineButton()
    {
        var pop = new DoubleAnimation(0.6, 1, TimeSpan.FromMilliseconds(340)) { EasingFunction = new LookEase { Amplitude = 0.7, EasingMode = EasingMode.EaseOut } };
        var sc = (ScaleTransform)StartEngineBtn.RenderTransform;
        sc.BeginAnimation(ScaleTransform.ScaleXProperty, pop);
        sc.BeginAnimation(ScaleTransform.ScaleYProperty, pop);
    }

    // The placeholder starts just right of the caret. It used to start under it, so the blinking caret
    // cut through the first letter ("S|zukaj").
    static void AlignHint(TextBox box, TextBlock hint)
    {
        void Fit()
        {
            if (!box.IsLoaded || hint.Parent is not UIElement parent) return;
            var r = box.GetRectFromCharacterIndex(0);
            if (r.IsEmpty || double.IsNaN(r.X) || double.IsInfinity(r.X)) return;
            var x = box.TranslatePoint(new Point(r.X, 0), parent).X;
            hint.Margin = new Thickness(x + 3, hint.Margin.Top, hint.Margin.Right, hint.Margin.Bottom);
        }
        box.Loaded += (_, _) => box.Dispatcher.InvokeAsync(Fit, DispatcherPriority.Loaded);
        box.SizeChanged += (_, _) => Fit();
    }

    // frequency of use: the sites you open most (and lately) are one click away
    static List<SiteTile> BuildTopSites() =>
        [.. History.Recent("", 5000)
            .Where(v => Uri.TryCreate(v.Url, UriKind.Absolute, out _))
            .GroupBy(v => HostOf(v.Url))
            .Select(g => (Host: g.Key, Score: g.Sum(History.Frecency), Url: g.OrderByDescending(History.Frecency).First().Url))
            .Where(x => x.Host.Length > 0)
            .OrderByDescending(x => x.Score)
            .Take(8)
            .Select(x => new SiteTile(x.Host, x.Url, char.ToUpperInvariant(x.Host[0]).ToString(), Logos.Site(x.Host)))];

    static string HostOf(string url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var u)) return "";
        var h = u.Host;
        return h.StartsWith("www.") ? h[4..] : h;
    }

    void OnStartVisible(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (!StartPage.IsVisible) _clock.Stop();
        if (StartPage.IsVisible)
        {
            UpdateStart();
            // the pieces settle in one after another, quietly
            int i = 0;
            foreach (UIElement el in StartBody.Children)
            {
                if (el.Visibility != Visibility.Visible) continue;
                var begin = TimeSpan.FromMilliseconds(30 * i++);
                var tr = new TranslateTransform();
                el.RenderTransform = tr;
                el.Opacity = 0;
                el.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(220)) { BeginTime = begin });
                tr.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(8, 0, TimeSpan.FromMilliseconds(300))
                    { BeginTime = begin, EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } });
            }
            Dispatcher.InvokeAsync(() => { if (StartPage.IsVisible && !_editing) StartInput.Focus(); }, DispatcherPriority.Input);
        }
    }

    void OnStartKey(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.System && e.SystemKey == Key.Down) { OpenEngineList(); e.Handled = true; } // Alt+↓, like Firefox
        else if (e.Key == Key.Enter) { CommitStart(_startEngine); e.Handled = true; }
        else if (e.Key == Key.Escape) { StartInput.Clear(); e.Handled = true; }
    }

    void OnStartText(object sender, TextChangedEventArgs e) =>
        StartHint.Visibility = StartInput.Text.Length == 0 ? Visibility.Visible : Visibility.Hidden;

    void OnStartFocus(object sender, KeyboardFocusChangedEventArgs e) =>
        StartRing.BeginAnimation(OpacityProperty, new DoubleAnimation(StartInput.IsKeyboardFocused ? 1 : 0, TimeSpan.FromMilliseconds(140)));

    // like Firefox: the engine button opens a list (popular / private); picking one switches the box to it
    void OnEngineMenu(object sender, RoutedEventArgs e) => OpenEngineList();

    void OpenEngineList()
    {
        if (_wantTor) return;
        var view = new System.Windows.Data.ListCollectionView(Settings.Engines.ToList());
        view.GroupDescriptions.Add(new System.Windows.Data.PropertyGroupDescription(nameof(EngineDef.Group)));
        EngineList.ItemsSource = view;
        EngineList.SelectedItem = Settings.EngineByName(_startEngine);
        EnginePop.Width = Math.Min(StartBox.ActualWidth, 420) + 24;
        EnginePop.IsOpen = true;
        Dispatcher.InvokeAsync(() => (EngineList.ItemContainerGenerator.ContainerFromItem(EngineList.SelectedItem) as ListBoxItem)?.Focus(),
                               DispatcherPriority.Input);
    }

    void OnEnginePicked(object sender, MouseButtonEventArgs e)
    {
        if (((FrameworkElement)sender).DataContext is EngineDef d) PickEngine(d);
    }

    void OnEngineListKey(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && EngineList.SelectedItem is EngineDef d) { PickEngine(d); e.Handled = true; }
        else if (e.Key == Key.Escape) { EnginePop.IsOpen = false; e.Handled = true; }
    }

    void PickEngine(EngineDef d)
    {
        _startEngine = d.Name;
        EnginePop.IsOpen = false;
        RenderEngine();
        PopEngineButton();
    }

    void OnEngineMenuClosed(object? sender, EventArgs e) => StartInput.Focus();

    void OnStartModeToggle(object sender, RoutedEventArgs e)
    {
        // Tor implies private; the two pills behave like a choice of "how"
        if (sender == StartTor && StartTor.IsChecked == true) StartPrivate.IsChecked = false;
        if (sender == StartPrivate && StartPrivate.IsChecked == true) StartTor.IsChecked = false;
        _wantTor = StartTor.IsChecked == true;
        _wantPrivate = StartPrivate.IsChecked == true;
        RenderEngine();
        PopEngineButton();
        StartInput.Focus();
    }

    void CommitStart(string engine) => GoFromStart(Omnibox.Resolve(StartInput.Text,
        _wantTor ? Settings.TorSearch : Settings.EngineByName(engine).Prefix));

    void OnSiteTile(object sender, RoutedEventArgs e)
    {
        if (((FrameworkElement)sender).DataContext is SiteTile s) GoFromStart(s.Url);
    }

    async void GoFromStart(string? url)
    {
        if (url == null) return;
        if (OpensInternal(url)) { StartInput.Clear(); return; }
        if (_wantTor && await Tor.FindPortAsync() == 0)
        {
            ShowToast("\uE7BA", "Tor nie działa · włącz Tor Browser albo usługę tor", shake: true);
            return;
        }
        StartInput.Clear();
        var t = Lead;
        bool priv = _wantPrivate || _wantTor;
        if (t is { IsStart: true } && t.Private == priv && t.Tor == _wantTor)
        {
            Go(t, url);
            return;
        }
        // a different kind of tab was asked for: open it, retire the empty one
        Open(url, priv, _wantTor);
        if (t is { IsStart: true }) Close(t);
    }

    // ================= side panels =================

    readonly Dictionary<string, (WebView2 View, DateTime Hidden)> _panelViews = [];
    RailItem? _openPanel;
    string? _lastPanel;

    void BuildRail()
    {
        var old = RailList.ItemsSource as List<RailItem>;
        // ZntchAI first, while it's on: a chat in the side panel like the other panels
        var defs = S.AiEnabled && !Kiosk ? Settings.Current.ActivePanels.Prepend(ZntchPanel) : Settings.Current.ActivePanels;
        var items = defs
            .Select(p => old?.FirstOrDefault(o => o.Def == p) ?? new RailItem(p) { Active = p.Name == _openPanel?.Def.Name }).ToList();
        foreach (var it in items) if (it.Def.Icon.Length > 0) it.Icon = it.Def.Logo; // follow the theme's text colour
        foreach (var it in items) if (it.Def == ZntchPanel) it.Icon = ZntchLogoImage(); // the theme's accent
        RailList.ItemsSource = items;
        if (_openPanel != null) _openPanel = items.FirstOrDefault(i => i.Def.Name == _openPanel.Def.Name);
        // panels that were switched off give their memory back
        foreach (var name in _panelViews.Keys.Where(n => items.All(i => i.Def.Name != n)).ToList()) DropPanel(name);
        if (_openPanel == null && PanelHost.Width > 0) ClosePanel();
    }

    void OnRailClick(object sender, RoutedEventArgs e)
    {
        if (((FrameworkElement)sender).DataContext is not RailItem item) return;
        if (item == _openPanel) ClosePanel(); else OpenPanel(item);
    }

    void OnRailAdd(object sender, RoutedEventArgs e) => OpenSettings("panels");

    void TogglePanel()
    {
        if (_openPanel != null) { ClosePanel(); return; }
        var items = (List<RailItem>?)RailList.ItemsSource ?? [];
        var item = items.FirstOrDefault(i => i.Def.Name == _lastPanel) ?? items.FirstOrDefault();
        if (item != null) OpenPanel(item);
    }

    // navigateTo: a question for an AI panel ("Zapytaj …"); otherwise the panel opens where it was
    // a question waiting for its panel's page (the panel may still be starting)
    readonly Dictionary<string, (string Url, string Prompt)> _panelAsk = [];

    async void OpenPanel(RailItem item, string? navigateTo = null, string? send = null)
    {
        if (send == null && item.Def != ZntchPanel) Ai.Count(item.Def); // a question counts in AskAi already
        else if (navigateTo != null) _panelAsk[item.Def.Name] = (navigateTo, send);
        bool wasClosed = _openPanel == null;
        if (_openPanel != null) _openPanel.Active = false;
        _openPanel = item;
        _lastPanel = item.Def.Name;
        item.Active = true;
        PanelTitle.Text = item.Def == ZntchPanel ? S.AgentName : item.Def.Name; // the assistant by the name you gave it
        foreach (var (name, p) in _panelViews.ToList()) // the one switched away from starts counting towards sleep
            if (name != item.Def.Name && p.View.Visibility == Visibility.Visible)
            {
                p.View.Visibility = Visibility.Collapsed;
                if (p.View.CoreWebView2 is { } pc) pc.MemoryUsageTargetLevel = CoreWebView2MemoryUsageTargetLevel.Low;
                _panelViews[name] = (p.View, DateTime.Now);
            }

        if (wasClosed)
        {
            // slide out: the page card makes room, the panel eases in (from its current width if it was closing)
            PanelHost.BeginAnimation(WidthProperty, new DoubleAnimation(Math.Clamp(Settings.Current.PanelWidth, 300, MaxPanelWidth()), TimeSpan.FromMilliseconds(260))
                { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } });
        }
        bool zntch = item.Def == ZntchPanel;
        PanelHead.Visibility = zntch ? Visibility.Collapsed : Visibility.Visible; // the chat has a header of its own (one, not two)
        if (_zntch != null && !zntch) _zntch.Visibility = Visibility.Collapsed;
        if (zntch) { ShowZntch(); return; }

        if (_panelViews.TryGetValue(item.Def.Name, out var have))
        {
            have.View.Visibility = Visibility.Visible;
            if (have.View.CoreWebView2 is { } nc && _panelAsk.Remove(item.Def.Name, out var q)) GoAndSend(nc, q.Url, q.Prompt);
            else if (navigateTo != null && send == null && have.View.CoreWebView2 is { } nc2) { try { nc2.Navigate(navigateTo); } catch (ArgumentException) { } }
            if (have.View.CoreWebView2 is { } c) c.MemoryUsageTargetLevel = CoreWebView2MemoryUsageTargetLevel.Normal;
            have.View.Focus();
            return;
        }
        var wv = new WebView2 { DefaultBackgroundColor = CardColor() };
        _panelViews[item.Def.Name] = (wv, DateTime.MaxValue);
        PanelView.Children.Add(wv);
        wv.SizeChanged += (_, _) => Round(wv, L.Panel);
        _env ??= CreateEnv();
        try { await wv.EnsureCoreWebView2Async(await _env); await PageShield.Attach(wv.CoreWebView2, await _env); } // panels get the tabs' protection
        catch (Exception) when (!_panelViews.ContainsKey(item.Def.Name)) { return; } // dropped while loading
        KeepWindowOpen(wv); // a panel page that closes itself doesn't take Znatch with it
        var core = wv.CoreWebView2;
        core.ProcessFailed += (_, e) => { if (e.ProcessFailedKind == CoreWebView2ProcessFailedKind.BrowserProcessExited) Dispatcher.InvokeAsync(() => EngineDied(wv, tor: false)); };
        core.Profile.PreferredColorScheme = App.Scheme;
        core.FaviconChanged += async (_, _) => { if (item.Def.Logo == null) item.Icon = await Favicon(core); };
        core.NewWindowRequested += (_, e) =>
        {
            // "Continue with Google" and other sign-in pop-ups stay attached to the panel, or the login fails
            if (PopupWindow.IsPopup(e)) new PopupWindow(this, _env, e).Show();
            else { e.Handled = true; Open(e.Uri); } // links from a panel open as tabs
        };
        if (_panelAsk.Remove(item.Def.Name, out var ask)) { GoAndSend(core, ask.Url, ask.Prompt); Round(wv, L.Panel); wv.Focus(); return; }
        try { core.Navigate(navigateTo ?? item.Def.Url); }
        catch (ArgumentException) { ShowToast("\uE7BA", $"Nieprawidłowy adres panelu {item.Def.Name}", shake: true); }
        Round(wv, L.Panel);
        wv.Focus();
    }

    // one waiting question per page: a newer question replaces an older one that hasn't gone out
    static readonly Dictionary<CoreWebView2, EventHandler<CoreWebView2NavigationCompletedEventArgs>> _sends = [];

    // go to a page, then type the question in and send it once it has loaded (a failed or cancelled load waits for the next)
    static void GoAndSend(CoreWebView2 core, string url, string prompt)
    {
        if (_sends.Remove(core, out var old)) core.NavigationCompleted -= old;
        var until = DateTime.Now.AddMinutes(10);
        // signed out, the question waits for the page after signing in (a while, not forever), and only on the AI's own site
        async void Once(object? s, CoreWebView2NavigationCompletedEventArgs e)
        {
            if (!e.IsSuccess || AskOverlay.Host(core.Source) != AskOverlay.Host(url)) return;
            if (DateTime.Now < until && await Ai.SendAsync(core, prompt) is null or "no-editor") return;
            core.NavigationCompleted -= Once;
            if (_sends.GetValueOrDefault(core) == Once) _sends.Remove(core);
        }
        _sends[core] = Once;
        core.NavigationCompleted += Once;
        try { core.Navigate(url); } catch (ArgumentException) { }
    }

    internal void ClosePanel()
    {
        if (_openPanel != null) _openPanel.Active = false;
        var closing = _openPanel?.Def.Name;
        _openPanel = null;
        var anim = new DoubleAnimation(0, TimeSpan.FromMilliseconds(180)) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseIn } };
        anim.Completed += (_, _) =>
        {
            if (_openPanel != null) return; // reopened meanwhile
            foreach (var (name, p) in _panelViews.ToList())
            {
                p.View.Visibility = Visibility.Collapsed;
                if (p.View.CoreWebView2 is { } c) c.MemoryUsageTargetLevel = CoreWebView2MemoryUsageTargetLevel.Low;
                if (name == closing) _panelViews[name] = (p.View, DateTime.Now);
            }
        };
        PanelHost.BeginAnimation(WidthProperty, anim);
        if (_active?.View is { } v) v.Focus(); else if (StartPage.IsVisible) StartInput.Focus();
    }

    void DropPanel(string name)
    {
        if (!_panelViews.Remove(name, out var p)) return;
        PanelView.Children.Remove(p.View);
        p.View.Dispose();
    }

    // panels closed for a while are unloaded like sleeping tabs (music that's playing is kept)
    void SleepPanels()
    {
        foreach (var (name, p) in _panelViews.ToList())
            if (name != _openPanel?.Def.Name && DateTime.Now - p.Hidden > (S.RamSaver ? TimeSpan.FromSeconds(30) : TimeSpan.FromMinutes(2))
                && p.View.CoreWebView2?.IsDocumentPlayingAudio != true)
                DropPanel(name);
    }

    void OnPanelResize(object sender, DragDeltaEventArgs e)
    {
        double w = PanelHost.ActualWidth;
        PanelHost.BeginAnimation(WidthProperty, null); // release the slide animation's hold on Width
        PanelHost.Width = Math.Clamp(w - e.HorizontalChange, 300, MaxPanelWidth());
    }

    // the page keeps at least 320px next to the panel, whatever the strip and rail take
    double MaxPanelWidth() => Math.Max(300, Host.ActualWidth + PanelHost.ActualWidth - 320);

    void OnPanelResized(object sender, DragCompletedEventArgs e)
    {
        Settings.Current.PanelWidth = PanelHost.Width;
        Settings.Current.Save();
    }

    void OnPanelReload(object sender, RoutedEventArgs e)
    {
        if (_openPanel != null && _panelViews.TryGetValue(_openPanel.Def.Name, out var p)) p.View.CoreWebView2?.Reload();
    }

    // the panel moves into a tab: the panel itself closes and unloads (no Spotify playing twice)
    void OnPanelToTab(object sender, RoutedEventArgs e)
    {
        if (_openPanel is not { } item || !_panelViews.TryGetValue(item.Def.Name, out var p)) return;
        var url = p.View.CoreWebView2?.Source ?? item.Def.Url;
        ClosePanel();
        DropPanel(item.Def.Name);
        Open(url);
    }

    void OnPanelClose(object sender, RoutedEventArgs e) => ClosePanel();

    internal void RetitleZntch() { if (_openPanel?.Def == ZntchPanel) PanelTitle.Text = S.AgentName; }

    // The shared engine. FedCM is off: it is Chrome's own grey "Sign in with Google" box, drawn by the engine and
    // impossible to style. Without it Google uses its classic sign-in window, which opens in Znatch's own card.
    // Every WebView2 on one data folder must use the same options, so this is the only place that creates it.
    public const string EngineArgs = "--disable-features=FedCm";

    static Task<CoreWebView2Environment> CreateEnv() =>
        CoreWebView2Environment.CreateAsync(null, Path.Combine(Store.Dir, "profile"),
            new CoreWebView2EnvironmentOptions(EngineArgs + CdpArgs() + TestArgs) { AreBrowserExtensionsEnabled = true }); // Chrome extensions

    // a test run (--smoke, ZNATCH_SCREEN=2) is silent: the person at the computer must never hear it
    static string TestArgs => OnTestScreen ? " --mute-audio" : "";

    // ================= DevTools Protocol for Playwright / MCP (Settings → Asystent, off by default) =================

    public static int CdpPort { get; private set; }
    static string CdpFile => Path.Combine(Store.Dir, "cdp.json");

    // Chromium listens on 127.0.0.1 only, on a random free port that changes every start. It has no token of
    // its own: while this is on, programs on this computer can drive the browser (and read its cookies).
    static string CdpArgs()
    {
        if (!Settings.Current.CdpEnabled) { try { File.Delete(CdpFile); } catch (IOException) { } return ""; }
        if (CdpPort == 0)
        {
            var l = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0);
            l.Start();
            CdpPort = ((System.Net.IPEndPoint)l.LocalEndpoint).Port;
            l.Stop();
            // a tool reading the file at this moment must not close the browser: the port still works, the file comes next start
            try
            {
                Directory.CreateDirectory(Store.Dir);
                File.WriteAllText(CdpFile, System.Text.Json.JsonSerializer.Serialize(new { port = CdpPort, endpoint = $"http://127.0.0.1:{CdpPort}" }));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
        return $" --remote-debugging-port={CdpPort} --remote-debugging-address=127.0.0.1";
    }

    // ================= Tor =================

    Task<CoreWebView2Environment>? _torEnv;

    // a separate engine instance whose every request goes through the running Tor
    async Task<CoreWebView2Environment?> TorEnv()
    {
        if (_torEnv != null) return await _torEnv;
        int port = await Tor.FindPortAsync();
        if (port == 0) return null;
        _torEnv ??= CoreWebView2Environment.CreateAsync(null, Path.Combine(Store.Dir, "tor-profile"),
            new CoreWebView2EnvironmentOptions(Tor.BrowserArgs(port) + TestArgs));
        return await _torEnv;
    }

    // ================= link preview =================

    // the tab shortcuts work in a floating card too (link preview, sign-in pop-up): it closes and the browser does it
    // (Ctrl+T opens a new tab…); Ctrl+W closes the card itself. The page ones (reader, dark, capture…) are left out
    static readonly HashSet<string> FromPeek =
    [
        "new-tab", "private", "tor", "private-space", "reopen", "find-tab", "next-tab", "prev-tab", "next-space", "prev-space",
        "address", "history", "downloads", "paste-go", "settings", "assistant", "panel", "split", "look", "layout", "sidebar", "fold",
    ];

    internal bool CardKey(Window card, KeyEventArgs e)
    {
        if (Down(0xA5)) return false; // AltGr: a Polish letter, not a shortcut
        return CardKey(card, e.Key == Key.System ? e.SystemKey : e.Key, Down(0x11), Down(0x10), Down(0xA4));
    }

    internal bool CardKey(Window card, Key key, bool ctrl, bool shift, bool leftAlt)
    {
        if (Kiosk) return false;
        bool nth = (ctrl ^ leftAlt) && !shift && key is >= Key.D1 and <= Key.D9; // Ctrl+N space, Alt+N tab
        var cmd = nth ? null : Commands.Gesture(key, ctrl, shift, leftAlt) is { } g ? Commands.Find(g) : null;
        if (cmd?.Id == "close") { card.Close(); return true; }
        if (!nth && (cmd == null || !FromPeek.Contains(cmd.Id))) return false;
        card.Close(); // at once, so the focus it hands back doesn't land after the shortcut's own
        _peek?.Close(); // the preview a pop-up came from goes with it
        Activate();
        if (nth) { if (ctrl) NthSpace(key - Key.D1); else Nth(key - Key.D1); return true; }
        _actions ??= Actions();
        return _actions.TryGetValue(cmd!.Id, out var run) && run();
    }

    PeekWindow? _peek;

    void Peek(string url, Tab? from = null)
    {
        if (_peek != null) return; // one preview at a time; a page can't stack them
        _env ??= CreateEnv();
        // a link from a "fresh" space previews in that space's own profile, never the shared one
        var profile = from != null ? SpaceById(from.Space)?.ProfileName : null;
        // a link the preview opens in a new tab (Ctrl+click, middle click, target=_blank) shows at once: the preview
        // steps aside instead of covering it
        _peek = new PeekWindow(this, url, _env, u => { _peek?.Close(); Open(u); }, k => _peek is { } card && CardKey(card, k), profile);
        _peek.Closed += (_, _) => { _peek = null; if (_active?.View is { } v) v.Focus(); else if (StartPage.IsVisible) StartInput.Focus(); };
        _peek.Show();
    }
}
