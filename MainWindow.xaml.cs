using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Shell;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;

namespace Znatch;

public partial class MainWindow : Window
{
    // Low RAM: background tabs get a low memory target at once, are suspended after 5 min
    // and fully unloaded (WebView2 disposed, only URL kept) after 30 min.
    // Spared: tabs playing audio and sites marked "keep awake".
    // Background tabs: a low memory target at once, frozen (TrySuspend) after a minute, released (WebView
    // disposed, address and scroll kept) after 15 minutes, and never more than 6 awake. RAM saver: 10 s, 2 min, 2.
    static TimeSpan SuspendAfter => S.RamSaver ? TimeSpan.FromSeconds(10) : TimeSpan.FromMinutes(1);
    static TimeSpan DiscardAfter => S.RamSaver ? TimeSpan.FromMinutes(2) : TimeSpan.FromMinutes(15);
    static int MaxAwake => S.RamSaver ? 2 : 6;

    enum Mode { Normal, NewTab, NewPrivate, FindTab, History }

    static Settings S => Settings.Current;

    readonly ObservableCollection<Tab> _tabs = [];
    readonly Stack<SavedTab> _closed = new();
    readonly List<Tab> _visited = []; // the tabs you were on, the latest last: closing one goes back to the one before
    readonly DispatcherTimer _sleeper = new() { Interval = TimeSpan.FromSeconds(10) };
    Task<CoreWebView2Environment>? _env;
    Tab? _active;       // gets page commands and keyboard focus
    Mode _mode;
    bool _editing, _full;
    WindowState _preFull;

    CoreWebView2? Core => _active?.View?.CoreWebView2;

    public MainWindow()
    {
        InitializeComponent();
        // previews, pop-ups, panels and the AI card ask the browser's per-site switches, like the tabs do
        PageShield.AdsOn = (host, priv) => S.AdBlock && !(priv ? _privAdsOff : S.AdBlockOff).Contains(host);
        PageShield.AdsOffSites = priv => priv ? _privAdsOff : S.AdBlockOff;
        PageShield.TrackOn = (host, priv) => S.AntiTracking && !(priv ? _privTrackingOff : S.TrackingOff).Contains(host);
        PageShield.CookiesOn = (host, priv) => S.HideCookies && !(priv ? _privCookiesOff : S.CookiesOff).Contains(host);
        BuildCards();
        PinnedList.ItemsSource = Live(pinned: true);
        TabsList.ItemsSource = Live(pinned: false);
        _sleeper.Tick += OnSleeperTick;
        _keyPoll.Tick += OnKeyPoll;
        _clock.Tick += (_, _) => TickClock();
        Znatch.Bookmarks.Changed += () => { BuildMarks(); if (StartPage.IsVisible) UpdateStart(); };
        Activated += (_, _) => { _keyPoll.Start(); UpdateStoreBar(); };
        LocationChanged += (_, _) =>
        {
            HideAsk();
            if (_storeBar is { IsOpen: true } bar) { bar.IsOpen = false; bar.IsOpen = true; } // follows the window
            Refloat();
        };
        AlignHint(StartInput, StartHint);
        AlignHint(Address, Hint);
        _lastEngine = S.Engine;
        UpdateTips();
        TabScroll.ScrollChanged += (_, _) => UpdateScrollMask();
        ((System.Collections.Specialized.INotifyCollectionChanged)PinnedList.Items).CollectionChanged += (_, _) => FitAddress();
        Microsoft.Win32.SystemEvents.UserPreferenceChanged += OnSystemPreference;
        ApplyLayout();
    }

    ListCollectionView Live(bool pinned)
    {
        var v = new ListCollectionView(_tabs) { Filter = o => ((Tab)o).Pinned == pinned && ((Tab)o).Space == _space && !((Tab)o).Hidden, IsLiveFiltering = true };
        v.LiveFilteringProperties.Add(nameof(Tab.Pinned));
        v.LiveFilteringProperties.Add(nameof(Tab.Hidden));
        if (!pinned)
        {
            // each group under one header; an ungrouped tab is its own "group" without a header, so order stays as is
            v.GroupDescriptions.Add(new PropertyGroupDescription(nameof(Tab.GroupKey)));
            v.IsLiveGrouping = true;
            v.LiveGroupingProperties.Add(nameof(Tab.GroupKey));
        }
        return v;
    }

    // what the user sees: pinned first, then the rest
    List<Tab> Ordered() => [.. _tabs.Where(t => t.Pinned && !t.Closing && !t.Hidden && t.Space == _space), .. _tabs.Where(t => !t.Pinned && !t.Closing && !t.Hidden && t.Space == _space)];

    // every space, for the session file
    List<Tab> AllOrdered() => [.. _tabs.Where(t => t.Pinned && !t.Closing && !t.Hidden), .. _tabs.Where(t => !t.Pinned && !t.Closing && !t.Hidden)];

    // ---------- session ----------

    void OnLoaded(object sender, RoutedEventArgs e)
    {
#if DEBUG
        if (Environment.GetCommandLineArgs().Contains("--smoke")) { _ = Smoke(); return; }
        if (Environment.GetCommandLineArgs().Contains("--smoke-looks")) { _ = SmokeLooks(); return; }
#endif
        if (KioskUrl is { } kiosk) // kiosk: one page, no session, nothing saved
        {
            _space = Tab.CurrentSpace = S.Spaces[0].Id;
            RefreshTabViews();
            StartKiosk(kiosk);
            return;
        }
        var s = Store.Load<Session?>("session.json", null);
        if (S.Spaces.Count == 0) S.Spaces.Add(new("main", "Główna", SpaceGlyphs[0], false));
        _space = SpaceById(S.Space)?.Id ?? S.Spaces[0].Id;
        if (s is { Tabs.Count: > 0 })
        {
            if (s.Groups != null) _groups.AddRange(s.Groups);
            foreach (var x in s.Tabs)
                _tabs.Add(new Tab { Group = _groups.FirstOrDefault(g => g.Id == x.Group), Url = x.Url, Title = x.Title, Pinned = x.Pinned, Space = SpaceById(x.Space)?.Id ?? S.Spaces[0].Id,
                                    ScrollY = x.ScrollY, RestoreScroll = x.ScrollY > 0, Rewake = true });
            // restored tabs sleep until opened: their sites' icons come from the icon cache meanwhile
            foreach (var t in _tabs.Where(t => t.RawIcon == null && Logos.Site(t.Host) is System.Windows.Media.Imaging.BitmapSource)) { t.RawIcon = (System.Windows.Media.Imaging.BitmapSource)Logos.Site(t.Host)!; t.Icon = Themed(t.RawIcon); }
            var left = s.Active >= 0 && s.Active < _tabs.Count ? _tabs[s.Active] : null;
            if (left != null) _space = left.Space; // the space you left it in
            // Znatch opens on your first pinned tab there; without pins, on the tab you left
            var lead = _tabs.FirstOrDefault(x => x.Pinned && x.Space == _space) ?? left;
            if (lead != left) s = s with { Panes = null, Split = -1 }; // the split you left belonged to the other tab
            Tab.CurrentSpace = _space;
            RefreshTabViews();
            if (lead == null) { if (Ordered() is { Count: > 0 } o) Activate(o[0]); else OpenStart(); }
            else
            {
                Activate(lead);
                var more = s.Panes ?? (s.Split >= 0 ? [s.Active, s.Split] : []);
                foreach (var i in more)
                    if (i >= 0 && i < _tabs.Count && _tabs[i].Space == _space && !_panes.Contains(_tabs[i]) && _panes.Count < MaxPanes)
                        _panes.Add(_tabs[i]);
                if (IsSplit) _ = Refresh();
            }
        }
        else if (!HasUrlArgs()) { Tab.CurrentSpace = _space; RefreshTabViews(); OpenStart(); } // a fresh start: the start screen, ready to type
        else { Tab.CurrentSpace = _space; RefreshTabViews(); }
        // command line: "Znatch.exe https://a.pl https://b.pl" opens each as a tab (also used by tools/bench-ram.ps1)
        foreach (var url in UrlArgs()) Open(url);
        App.ThemeOverride = CurrentSpace.Theme;
        if (App.ThemeOverride != null) OnSettingsChanged();
        BuildSpaceBar();
        BuildRail();
        _sleeper.Start();
        ServeCli(); // Znatch.exe --cli …
        UpdateAgentButton();
        StartUpdateTimer();
        StartScheduleTimer(); // only with the assistant on and something scheduled
        if (S.AdBlock || S.AntiTracking) _ = AdBlock.LoadAsync(); // the lists (~10 MB) only when something uses them
        if (S.HideCookies) _ = Cookies.LoadAsync();
        // first start: the welcome screen, once (finishing or skipping marks it done)
        if (!S.Onboarded)
            Dispatcher.InvokeAsync(() => new WelcomeWindow(this, OnSettingsChanged).ShowDialog(), DispatcherPriority.ApplicationIdle);
    }

    // a newer Znatch on GitHub: a dot on the settings button, and one word about it
    void StartUpdateTimer()
    {
        Updates.Changed += ShowUpdateDot;
        Closed += (_, _) => Updates.Changed -= ShowUpdateDot;
        if (!Updates.Installed || Kiosk) return;
        var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(30) }; // not while Znatch is still starting
        timer.Tick += async (_, _) =>
        {
            timer.Interval = TimeSpan.FromHours(1); // asks GitHub only when a day has passed
            var before = Updates.Found;
            await Updates.DailyAsync();
            if (Updates.Found is { } r && before == null) ShowToast("\uE896", $"Jest Znatch {r.Version} · Ustawienia → Wygląd → Aktualizacje");
        };
        timer.Start();
    }

    internal void ShowUpdateDot()
    {
        UpdateTips();
        if (Updates.Found == null) { SettingsBtn.Content = "\uE713"; return; }
        var dot = new System.Windows.Shapes.Ellipse { Width = 7, Height = 7, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, -2, -3, 0) };
        dot.SetResourceReference(System.Windows.Shapes.Shape.FillProperty, "ZAccent");
        SettingsBtn.Content = new Grid { Children = { new TextBlock { Text = "\uE713" }, dot } };
    }

    // web addresses and page files Znatch was started with (as the default browser, or from the command line)
    internal static IEnumerable<string> UrlArgs() => Environment.GetCommandLineArgs().Skip(1).Select(Cli.Target).OfType<string>();
    static bool HasUrlArgs() => UrlArgs().Any();

    // The WPF WebView2 control closes the window it sits in when its page closes itself (window.close(), or a new
    // tab that only downloaded a file). Tabs, panels and the chat preview sit in Znatch's own window, so that closed
    // the whole browser: the control's handler comes off, and our own WindowCloseRequested closes just the tab.
    // shortcut: reads CoreWebView2's private list of WindowCloseRequested handlers; the smoke test "a tab that closes
    // itself" fails if an SDK update renames it
    static readonly System.Reflection.FieldInfo? CloseHandlers =
        typeof(CoreWebView2).GetField("privateWindowCloseRequested", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance);
    internal static void KeepWindowOpen(IWebView2 wv)
    {
        if (wv.CoreWebView2 is not { } core || CloseHandlers?.GetValue(core) is not Delegate handlers) return;
        foreach (var d in handlers.GetInvocationList())
            if (d.Target?.GetType().Assembly == typeof(WebView2).Assembly) core.WindowCloseRequested -= (EventHandler<object>)d; // the control's own, not ours
    }

    void OnClosing(object? sender, CancelEventArgs e)
    {
        Microsoft.Win32.SystemEvents.UserPreferenceChanged -= OnSystemPreference; // static event: don't leak the window
        SaveSession();
        if (!Kiosk) History.Flush(); // a kiosk leaves no history (and mustn't write over a running Znatch's)
    }

    string? _savedSession;

    void SaveSession()
    {
        if (Kiosk) return;
        var keep = AllOrdered().Where(t => !t.Private && !t.IsStart).ToList(); // private and Tor tabs leave no trace
        int Ix(Tab? t) => t == null ? -1 : keep.IndexOf(t);
        var session = new Session(
            // the first page on screen that is kept (a new or private tab in front isn't), or none
            // a pinned tab is saved at its pinned address: it opens there next time, wherever it wandered
            [.. keep.Select(t => t.Pinned && t.PinUrl is { Length: > 0 } pin && pin != t.Url ? new SavedTab(pin, t.Title, true, t.Space, 0, t.Group?.Id)
                                 : new SavedTab(t.Url, t.Title, t.Pinned, t.Space, Math.Round(t.ScrollY), t.Group?.Id))], _panes.Select(Ix).FirstOrDefault(i => i >= 0, -1),
            Panes: IsSplit ? [.. _panes.Select(Ix).Where(i => i >= 0)] : null,
            Groups: [.. _groups.Where(g => keep.Any(t => t.Group == g))]);
        // the sleeper saves every 10 s: only write when something changed
        var json = JsonSerializer.Serialize(session);
        if (json == _savedSession) return;
        Store.Save("session.json", session);
        _savedSession = json;
    }

    // ---------- tabs ----------

    Tab Open(string url, bool priv = false, bool tor = false)
    {
        var t = new Tab { Url = url, Title = url, Private = priv || tor || _space == SpaceDef.IncognitoId, Tor = tor };
        Insert(t);
        Activate(t);
        return t;
    }

    internal void OpenTab(string url) => Open(url);

    // a tab for a page's own pop-up: the same space, privacy and network as the page it came from
    void OpenFrom(Tab from, string url)
    {
        if (BlocksAds(from) && ToAd(from, url)) { ShowToast("\uE72E", $"Zablokowano wyskakujące okno ({PageShield.HostOf(url)})"); return; }
        var t = new Tab { Url = url, Title = url, Private = from.Private, Tor = from.Tor, Space = from.Space, LockerAt = from.LockerAt };
        Insert(t);
        if (t.Space == _space) Activate(t); else _ = Wake(t);
    }

    void Insert(Tab t)
    {
        int at = _active == null ? _tabs.Count : _tabs.IndexOf(_active) + 1;
        var g = t.Group ?? _active?.Group; // a group stays one run of tabs
        if (g != null && _tabs.Any(x => x.Group == g && x != t))
            at = _tabs.IndexOf(_tabs.Last(x => x.Group == g && x != t)) + 1;
        _tabs.Insert(at, t);
    }

    async void Activate(Tab? t)
    {
        if (t == null) return;
        if (_active != null) _active.LastActive = DateTime.Now;
        if (_active != t) LeavePageFullscreen();
        HideAsk();
        if (t.Group is { Collapsed: true } fg) fg.Collapsed = false;
        if (!_panes.Contains(t)) { _panes.Clear(); _panes.Add(t); } // a tab not on screen replaces the split
        _active = t;
        _visited.Remove(t);
        _visited.Add(t);
        t.LastActive = DateTime.Now;
        if (!_editing) Address.Text = t.Url;
        Title = t.Title.Length > 0 ? $"{t.Title} — Znatch" : "Znatch";
        UpdateShield();
        UpdateStoreBar();
        _ = Dispatcher.InvokeAsync(() => (TabsList.ItemContainerGenerator.ContainerFromItem(t) as FrameworkElement)?.BringIntoView(),
                               DispatcherPriority.Loaded);
        UpdateNav();
        await Refresh();
        if (_active != t) return;
        UpdateNav();
        if (_editing) return;
        if (t.IsStart) StartInput.Focus(); else t.View?.Focus();
    }

    async Task Refresh()
    {
        foreach (var t in _tabs)
        {
            bool shown = _panes.Contains(t);
            if (t.IsShown && !shown) { t.LastActive = DateTime.Now; RememberScroll(t); } // leaving the screen: its scroll is kept for later
            t.IsShown = shown;
            if (t.View is { } v) Place(t, v);
        }
        LayoutPanes(); // the outlined pane receives page commands
        StartPage.Visibility = ShowsStart ? Visibility.Visible : Visibility.Collapsed;
        if (StartPage.IsVisible) UpdateStart(); // a different kind of new tab (private, Tor) may now be shown
        foreach (var t in _tabs.Where(t => t.IsShown && t.View == null && !t.IsStart).ToList()) await Wake(t);
    }

    void Place(Tab t, WebView2 v)
    {
        bool visible = t.IsShown && (!_full || t == _active);
        v.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
        int i = _panes.IndexOf(t);
        PutIn(v, Cell(Math.Max(i, 0), _full ? 1 : _panes.Count));
        v.Margin = PageMargin;
        Round(v);
        if (v.CoreWebView2 is not { } c) return;
        if (visible && t.Suspended) { c.Resume(); t.Suspended = false; }
        c.MemoryUsageTargetLevel = visible ? CoreWebView2MemoryUsageTargetLevel.Normal : CoreWebView2MemoryUsageTargetLevel.Low;
    }

    async Task Wake(Tab t)
    {
        CoreWebView2Environment? torEnv = null;
        if (t.Tor && (torEnv = await TorEnv()) == null)
        {
            ShowToast("\uE7BA", "Tor nie działa · włącz Tor Browser albo usługę tor", shake: true);
            Close(t);
            return;
        }
        if (t.View != null || t.Closing) return; // woken or closed while we were looking for Tor
        // one shared environment = one browser process for all normal and private tabs
        _env ??= CreateEnv();
        var wv = new WebView2 { DefaultBackgroundColor = CardColor() };
        t.View = wv;
        Place(t, wv);
        Host.Children.Add(wv);
        wv.SizeChanged += (_, _) => Round(wv);
        wv.GotFocus += (_, _) => { if (_active != t && t.IsShown) Activate(t); }; // clicked into the other split pane

        var env = torEnv ?? await _env;
        try
        {
            if (t.Private)
            {
                var o = env.CreateCoreWebView2ControllerOptions();
                o.IsInPrivateModeEnabled = true; // own cookie jar, nothing written to disk
                if (t.Space == SpaceDef.IncognitoId) o.ProfileName = "incognito"; // apart from Ctrl+Shift+N tabs
                await wv.EnsureCoreWebView2Async(env, o);
            }
            else if (!t.Tor && SpaceById(t.Space)?.ProfileName is { } profile)
            {
                // a space with its own profile: separate logins, cookies and history in the engine
                var o = env.CreateCoreWebView2ControllerOptions();
                o.ProfileName = profile;
                await wv.EnsureCoreWebView2Async(env, o);
            }
            else await wv.EnsureCoreWebView2Async(env);
        }
        catch (Exception) when (t.View != wv) { return; } // tab closed while loading
        if (t.View != wv) return;
        KeepWindowOpen(wv);
        Round(wv); // the HWND exists now

        var core = wv.CoreWebView2;
        core.Settings.IsPasswordAutosaveEnabled = !t.Private;
        core.Settings.IsGeneralAutofillEnabled = !t.Private;
        if (Kiosk) { core.Settings.AreDevToolsEnabled = false; core.Settings.AreBrowserAcceleratorKeysEnabled = false; } // no F12, Ctrl+P…
        ApplyProfile(t, core);
        try
        {
            await core.AddScriptToExecuteOnDocumentCreatedAsync(Scripts.Peek); // Shift+click a link → preview
            if (S.AntiTracking) await core.AddScriptToExecuteOnDocumentCreatedAsync(Privacy.GpcScript); // "do not sell or share"
            if (!t.Tor && S.AskBubble) await core.AddScriptToExecuteOnDocumentCreatedAsync(Scripts.Selection); // "Zapytaj …" over selected text
            if (!t.Tor) await core.AddScriptToExecuteOnDocumentCreatedAsync(BrowserMask.OprScript);
            await core.AddScriptToExecuteOnDocumentCreatedAsync(Lockers.ClipScript); // fake captchas can't fill the clipboard
            // a new engine knows no mask yet: set it now, so a woken page's first load isn't cancelled to switch it
            if (t.Pending == null && MaskFor(t, t.Url) is { } mask) { await BrowserMask.Apply(core, mask); t.Mask = mask; }
        }
        catch (Exception) when (t.View != wv) { return; } // tab closed meanwhile
        if (t.View != wv) return;
        core.ProcessFailed += (_, e) => { if (e.ProcessFailedKind == CoreWebView2ProcessFailedKind.BrowserProcessExited) Dispatcher.InvokeAsync(() => EngineDied(wv, t.Tor)); };
        core.ContentLoading += (_, e) => { t.ErrorPage = e.IsErrorPage; if (core.Source != "about:blank") t.HadPage = true; };
        Cookies.Attach(core, t.Private);
        core.PermissionRequested += (_, e) => OnPermission(t, e);
        RegisterDark(t, core);
        UpdateCosmetic(t, core);
        core.ContextMenuRequested += (_, e) => ShowPageMenu(t, e);
        core.DownloadStarting += (_, e) =>
        {
            if (Kiosk) { e.Cancel = true; return; } // a kiosk downloads nothing
            if (IsLocker(t) && Lockers.Risky(e.ResultFilePath)) { AskRiskyDownload(t, e); return; }
            RecordDownload(e); AddDownload(e, t);
            CloseIfOnlyDownload(t);
        };

        core.DocumentTitleChanged += (_, _) =>
        {
            t.Title = core.DocumentTitle.Length > 0 ? core.DocumentTitle : t.Host;
            if (!t.Private && !t.ErrorPage) Remember(t, core.Source, visit: false, t.Rewake);
            if (t == _active) Title = $"{t.Title} — Znatch";
        };
        core.SourceChanged += (_, _) =>
        {
            t.Url = core.Source;
            if (t == _active && !_editing) Address.Text = t.Url;
            if (t == _active) { UpdateShield(); UpdateStoreBar(); }
        };
        core.HistoryChanged += (_, _) => { if (t == _active) UpdateNav(); };
        core.FaviconChanged += async (_, _) =>
        {
            t.RawIcon = await Favicon(core);
            t.Icon = Themed(t.RawIcon);
            if (!t.Private && t.RawIcon != null) Logos.RememberSite(t.Host, t.RawIcon); // for the start screen tiles
        };
        core.NavigationStarting += (_, e) =>
        {
            if (!e.IsRedirected)
            {
                UpdateCosmetic(t, core);
                t.BlockedAds = t.BlockedTrackers = 0;
                if (e.Uri != t.CleanedTo) t.CleanedLinks = 0; // the cleaned address keeps its "cleaned" note
                t.CleanedTo = null;
            }
            // tracking tags (utm_*, fbclid, gclid…) come off before the page sees them
            if (Tracks(t, e.Uri) && Privacy.Clean(e.Uri) is { } clean)
            {
                e.Cancel = true;
                t.CleanedLinks++;
                t.CleanedTo = clean;
                Dispatcher.InvokeAsync(() => { try { core.Navigate(clean); } catch (ArgumentException) { } });
                return;
            }
            // a tab the agent works in goes only where the run has a yes for (redirects and scripts included)
            if (!AgentMayGo(t, e.Uri)) { e.Cancel = true; return; }
            // a pinned tab keeps its site: a link to another one opens beside it (redirects, e.g. a sign-in, pass)
            if (!e.IsRedirected && !t.Rewake && e.NavigationKind == CoreWebView2NavigationKind.NewDocument && t.LeavesPin(e.Uri)
                && e.Uri.StartsWith("http", StringComparison.OrdinalIgnoreCase))
            {
                e.Cancel = true;
                var away = e.Uri;
                Dispatcher.InvokeAsync(() => Open(away, t.Private, t.Tor));
                return;
            }
            // "always open this site in that space": the page goes there (an empty tab goes with it)
            if (!e.IsRedirected && !t.Private && !t.Hidden && !t.Rewake && e.NavigationKind == CoreWebView2NavigationKind.NewDocument
                && RuleSpace(S.SpaceRules, e.Uri) is { } rs && rs != t.Space && SpaceById(rs) != null)
            {
                e.Cancel = true;
                bool empty = !core.CanGoBack && !t.Pinned;
                var url = e.Uri;
                Dispatcher.InvokeAsync(() =>
                {
                    if (t.Space != _space) _tabs.Add(new Tab { Url = url, Title = url, Space = rs }); // waits there, doesn't pull you over
                    else
                    {
                        GoToSpace(rs);
                        if (_active is { IsStart: true, Private: false } st) Go(st, url); else Open(url);
                    }
                    if (empty) Close(t);
                });
                return;
            }
            if (Lockers.IsLockerHost(PageShield.HostOf(e.Uri))) t.LockerAt = DateTime.Now; // known locker: careful from the first byte
            // a locker page sending you on to an ad site doesn't get to
            if (!e.IsRedirected && e.NavigationKind == CoreWebView2NavigationKind.NewDocument && IsLocker(t) && ToAd(t, e.Uri))
            {
                e.Cancel = true;
                ShowToast("\uE72E", $"Zablokowano przekierowanie na reklamę ({PageShield.HostOf(e.Uri)})");
                return;
            }
            // a site set to see another browser: the engine changes identity before the page loads
            // (shortcut: back/forward and redirects keep the identity they had, only a new page switches it)
            if (!e.IsRedirected && e.NavigationKind == CoreWebView2NavigationKind.NewDocument && MaskFor(t, e.Uri) is var want && want != t.Mask)
            {
                e.Cancel = true;
                var to = e.Uri;
                Dispatcher.InvokeAsync(async () =>
                {
                    await BrowserMask.Apply(core, want);
                    t.Mask = want;
                    try { core.Navigate(to); } catch (ArgumentException) { }
                });
                return;
            }
            if (Uri.TryCreate(e.Uri, UriKind.Absolute, out var u)) t.NavHost = u.Host;
            if (!e.IsRedirected && !t.RestoreScroll) t.ScrollX = t.ScrollY = 0; // a new page starts at the top
            t.Loading = true; // spinner shows at once: feedback well under the 400 ms Doherty threshold
            if (t == _askTab) HideAsk();
            t.Capturing = t.Picking = false; // a new page can't answer an overlay the old one showed
        };
        core.NavigationCompleted += async (_, e) =>
        {
            t.Loading = false;
            bool rewake = t.Rewake;
            t.Rewake = false;
            if (e.IsSuccess && !t.Private) Remember(t, core.Source, visit: !rewake, rewake); // one visit per real navigation
            if (e.IsSuccess) CheckPage(t, core);
            bool restore = t.RestoreScroll;
            t.RestoreScroll = false;
            if (restore && e.IsSuccess)
            {
                var to = $"scrollTo({t.ScrollX:0},{t.ScrollY:0})";
                Run(t, to);
                await Task.Delay(900); // pages that build themselves late: once more
                Run(t, to);
            }
        };
        core.NewWindowRequested += (_, e) =>
        {
            if (Kiosk) { e.Handled = true; try { core.Navigate(e.Uri); } catch (ArgumentException) { } return; } // kiosk: one page only
            if (!AgentMayGo(t, e.Uri)) { e.Handled = true; return; } // the agent's page can't open windows to sites without a yes
            if (t.Hidden) { e.Handled = true; try { core.Navigate(e.Uri); } catch (ArgumentException) { } return; } // never a tab of yours
            // pop-ups to ad sites (anywhere ads are blocked), and on a locker any window nobody clicked for
            if ((BlocksAds(t) && ToAd(t, e.Uri)) || (IsLocker(t) && !e.IsUserInitiated))
            {
                e.Handled = true; // no window: window.open gets null
                ShowToast("\uE72E", $"Zablokowano wyskakujące okno ({PageShield.HostOf(e.Uri)})");
                return;
            }
            // sign-in pop-ups ("Continue with Google"…) float over the page like a preview, in the tab's own
            // engine and profile (private, Tor and fresh spaces included), and close themselves when done
            if (PopupWindow.IsPopup(e, sizedOnly: true))
            {
                var profile = t.Private ? (t.Space == SpaceDef.IncognitoId ? "incognito" : null) : SpaceById(t.Space)?.ProfileName;
                new PopupWindow(this, Task.FromResult(env), e, profile, inPrivate: t.Private, u => OpenFrom(t, u)).Show();
                return;
            }
            // give the page a real new window (keeps window.opener, so sign-in pop-ups work), shown as a tab
            // same network and profile as the opener: WebView2 can only adopt a window from its own environment,
            // and a Tor page's popup must never load outside Tor
            var nt = new Tab { Url = e.Uri, Title = e.Uri, Private = t.Private, Tor = t.Tor, Space = t.Space, Group = t.Group, Pending = (e, e.GetDeferral()) };
            nt.LockerAt = t.LockerAt; // where a locker sends you is watched the same way (the "download" usually opens there)
            // a window the agent's page opens is the agent's too: its navigations need the same yes
            if (_agentRuns.TryGetValue(t, out var ar) && !ar.Token.IsCancellationRequested) { Mark(ar, nt); ar.Opened.Add(nt); }
            Insert(nt);
            // a page in another space opened it: it waits there, it doesn't pull you over
            if (t.Space == _space) Activate(nt); else _ = Wake(nt);
        };
        core.WindowCloseRequested += (_, _) => Close(t);
        core.DOMContentLoaded += (_, _) => InjectHidden(t);
        core.WebMessageReceived += (_, e) => OnPageMessage(t, e);
        // shortcut: every request crosses into .NET for the domain check; fine for a domain list, move to a
        // native filter if it ever shows up in profiles
        core.AddWebResourceRequestedFilter("*", CoreWebView2WebResourceContext.All, CoreWebView2WebResourceRequestSourceKinds.All);
        core.WebResourceRequested += (_, e) => Filter(t, env, e);
        core.ContainsFullScreenElementChanged += (_, _) => SetFullscreen(core.ContainsFullScreenElement || _userFull);

        Place(t, wv);
        if (t.Pending is { } p)
        {
            t.Pending = null;
            p.Req.NewWindow = core;
            p.Req.Handled = true;
            p.Deferral.Complete();
        }
        else Go(t, t.Url);
        if (t == _active && !_editing) wv.Focus();
    }

    static async void ApplyProfile(Tab t, CoreWebView2 c)
    {
        c.Profile.PreferredColorScheme = App.Scheme;
        // Edge's built-in tracker blocking, on top of our list
        c.Profile.PreferredTrackingPreventionLevel = S.AntiTracking
            ? CoreWebView2TrackingPreventionLevel.Strict : CoreWebView2TrackingPreventionLevel.Balanced;
        if (!t.Private) return;
        // the InPrivate profile ignores PreferredColorScheme, so emulate the media feature for this page instead
        var value = App.Scheme switch
        {
            CoreWebView2PreferredColorScheme.Light => "light",
            CoreWebView2PreferredColorScheme.Dark => "dark",
            _ => "",
        };
        try
        {
            await c.CallDevToolsProtocolMethodAsync("Emulation.setEmulatedMedia",
                JsonSerializer.Serialize(new { features = new[] { new { name = "prefers-color-scheme", value } } }));
        }
        catch (Exception ex) when (ex is COMException or InvalidOperationException or ArgumentException) { } // page closed meanwhile
    }

    // light themes: multiply-style so white icon backgrounds melt into the tab
    static ImageSource? Themed(BitmapSource? raw) => raw == null || App.Dark ? raw : Favicons.Multiply(raw);

    internal static async Task<BitmapSource?> Favicon(CoreWebView2 c)
    {
        try
        {
            using var s = await c.GetFaviconAsync(CoreWebView2FaviconImageFormat.Png);
            var ms = new MemoryStream();
            await s.CopyToAsync(ms);
            if (ms.Length == 0) return null;
            ms.Position = 0;
            var b = new BitmapImage();
            b.BeginInit();
            b.CacheOption = BitmapCacheOption.OnLoad;
            b.DecodePixelWidth = 32;
            b.StreamSource = ms;
            b.EndInit();
            b.Freeze();
            return b;
        }
        catch (Exception) { return null; } // broken or missing icon: the letter stays
    }

    void Go(Tab t, string url)
    {
        if (t.LeavesPin(url)) { Open(url, t.Private, t.Tor); return; }
        t.Url = url;
        if (t.Pinned && t.PinUrl is not { Length: > 0 }) t.PinUrl = url; // pinned while empty: its first address is the one
        if (t.View == null && t.IsShown) { _ = Refresh(); return; } // a start tab gets its WebView now; Wake navigates
        if (t.View?.CoreWebView2 is not { } c || url.Length == 0) return; // Wake() navigates when ready
        try { c.Navigate(url); }
        catch (ArgumentException) { c.Navigate(Omnibox.SearchFor(url)); } // malformed URL: search it instead
    }

    void Close(Tab? t)
    {
        if (t == null || t.Closing || !_tabs.Contains(t)) return;
        var order = Ordered();
        int i = order.IndexOf(t);
        // a pinned tab comes back at its pinned address, as after a restart; the assistant's own tabs aren't yours to reopen
        if (!t.Private && !t.IsStart && !t.Hidden && !t.OnlyDownload)
            _closed.Push(new SavedTab(t.Pinned && t.PinUrl is { Length: > 0 } pin ? pin : t.Url, t.Title, t.Pinned, t.Space));
        if (t == _active) LeavePageFullscreen();
        // the state changes now (next tab active at once, a second Ctrl+W hits the next tab);
        // only the row stays a moment to play its wind-up and fold away
        t.Closing = true;
        _visited.Remove(t);
        var icon = t.Icon;
        if (Downloading(t)) KeepForDownload(t); else Unload(t);
        t.Icon = icon; // keep the favicon on screen while it folds away
        t.Loading = false;
        var removal = new DispatcherTimer(DispatcherPriority.Normal) { Interval = TimeSpan.FromMilliseconds(260) };
        removal.Tick += (_, _) => { removal.Stop(); _tabs.Remove(t); t.Group = null; DropEmptyGroups(); };
        removal.Start();
        if (t.Pending is { } p) { p.Req.Handled = true; p.Deferral.Complete(); t.Pending = null; }
        if (t.Private && !_tabs.Any(x => x.Private && !x.Closing)) { _privAdsOff.Clear(); _privTrackingOff.Clear(); _privCookiesOff.Clear(); } // as the shield card says
        if (t.Tor && !_tabs.Any(x => x != t && x.Tor && !x.Closing)) _torEnv = null; // the Tor engine goes with its last tab

        int pane = _panes.IndexOf(t);
        if (IsSplit && pane >= 0)
        {
            // the other pages keep their places (one left alone gets the full area); the next one takes over
            _panes.RemoveAt(pane);
            if (t == _active) Activate(_panes[Math.Min(pane, _panes.Count - 1)]);
            else _ = Refresh();
            return;
        }
        if (t != _active) return;
        _active = null;
        _panes.Clear();
        var rest = Ordered();
        if (_visited.LastOrDefault(rest.Contains) is { } back) Activate(back); // the one you were on before
        else if (rest.Count > 0) Activate(rest[Math.Clamp(i, 0, rest.Count - 1)]); // none yet (just started): the neighbour
        else { Title = "Znatch"; OpenStart(); } // never an empty window: the start screen comes back
    }

    // a link straight to a file (an installer) opened a tab with nothing to show: it goes, the download stays (KeepForDownload)
    void CloseIfOnlyDownload(Tab t)
    {
        if (t.HadPage || t.Pinned || t.Hidden || _agentRuns.ContainsKey(t)) return;
        t.OnlyDownload = true;
        Dispatcher.InvokeAsync(() => Close(t)); // not from inside the engine's own event
    }

    void Reopen()
    {
        if (!_closed.TryPop(out var c)) { ShowToast("", "Brak zamkniętych kart", shake: true); return; }
        GoToSpace(c.Space); // back where it was, with that space's logins (a removed space: here)
        var t = Open(c.Url);
        t.Title = c.Title;
        t.Pinned = c.Pinned;
    }

    // you leave a page that fills the screen (a video): the window comes back with its tabs and buttons
    void LeavePageFullscreen()
    {
        if (!_full || _userFull) return;
        Run("document.fullscreenElement && document.exitFullscreen()");
        SetFullscreen(false);
    }

    // you picked another tab: a half-typed address doesn't come along
    void SwitchTo(Tab t)
    {
        if (_editing) EndInput();
        Activate(t);
    }

    // a background tab gives its WebView back; address and scroll stay, it loads again when you come back
    void Release(Tab t)
    {
        if (t.View == null || t.IsShown || t.Loading || Downloading(t)) return; // a download ends with its page
        t.RestoreScroll = t.ScrollY > 0 || t.ScrollX > 0;
        t.Rewake = true; // its reload is no new visit
        Unload(t);
    }

    // remember where a page is scrolled to while it's still running (before it sleeps or is released)
    async void RememberScroll(Tab t)
    {
        if (t.View?.CoreWebView2 is not { } c || t.Suspended) return;
        try
        {
            var r = JsonSerializer.Deserialize<double[]>(await c.ExecuteScriptAsync("[scrollX, scrollY]"));
            if (r is { Length: 2 }) { t.ScrollX = r[0]; t.ScrollY = r[1]; }
        }
        catch (Exception ex) when (ex is JsonException or COMException or InvalidOperationException) { }
    }

    void Unload(Tab t)
    {
        if (t.View is not { } v) return;
        t.View = null;
        t.Suspended = false; // the favicon stays: a sleeping tab still shows its site
        t.Styles = new(); t.DarkScript = t.Mask = null; // they lived in that engine page; the next one starts without them
        Host.Children.Remove(v);
        v.Dispose();
    }

    // the engine's main process is gone (a crash, or ended in Task Manager): every page it ran is dead, and asking
    // a dead page anything throws. The pages on screen load again in a new engine, the others when you open them.
    void EngineDied(WebView2 dead, bool tor)
    {
        // another page of the same engine has reported it already
        if (!_tabs.Any(x => x.View == dead) && !_panelViews.Values.Any(p => p.View == dead)) return;
        if (tor) _torEnv = null; else _env = null;
        foreach (var t in _tabs.Where(x => x.Tor == tor && x.View != null).ToList())
        {
            t.Loading = false;
            t.RestoreScroll = t.ScrollY > 0 || t.ScrollX > 0;
            t.Rewake = true;
            Unload(t);
        }
        if (!tor) { if (_openPanel != null) ClosePanel(); foreach (var name in _panelViews.Keys.ToList()) DropPanel(name); }
        if (_full && !_userFull) SetFullscreen(false);
        ShowToast("\uE7BA", "Silnik stron przestał działać: wczytuję karty od nowa");
        _ = Refresh();
    }

    async void OnSleeperTick(object? sender, EventArgs e)
    {
        // tabs that may sleep: in the background, not playing sound, not marked "keep awake"
        var sleepy = _tabs.Where(t => !t.IsShown && !t.Closing && !t.Loading && t.View?.CoreWebView2 is { } c && !c.IsDocumentPlayingAudio
                                      && !S.AwakeHosts.Contains(t.Host) && !Downloading(t)).OrderByDescending(t => t.LastActive).ToList();
        for (int i = 0; i < sleepy.Count; i++)
        {
            var t = sleepy[i];
            if (t.View?.CoreWebView2 is not { } c) continue;
            var idle = DateTime.Now - t.LastActive;
            if (i >= MaxAwake || idle > DiscardAfter) Release(t); // beyond the awake limit, or long unused
            else if (idle > SuspendAfter && !t.Suspended)
            {
                try { t.Suspended = await c.TrySuspendAsync(); }
                catch (Exception) { } // tab closed or shown meanwhile
            }
        }
        foreach (var t in _panes) RememberScroll(t); // the session keeps scroll at most one tick old
        // also survive crashes, not just clean exits. A full disk or a file held by another program: tried again next time
        try { SaveSession(); History.Flush(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        SleepPanels();
    }

    void Cycle(int step)
    {
        var o = Ordered();
        if (o.Count == 0) return;
        int i = _active == null ? 0 : o.IndexOf(_active);
        SwitchTo(o[(i + step + o.Count) % o.Count]);
    }

    // Alt+1…9 count only the ordinary tabs: pinned ones are always in view, they don't take up numbers
    List<Tab> Numbered() => [.. Ordered().Where(t => !t.Pinned)];

    void Nth(int i)
    {
        var o = Numbered();
        if (o.Count > 0) SwitchTo(i == 8 ? o[^1] : o[Math.Min(i, o.Count - 1)]); // Alt+9 = last tab
    }

    void ToggleSplit()
    {
        if (IsSplit) { _panes.Clear(); if (_active != null) _panes.Add(_active); _ = Refresh(); return; }
        if (_active == null || _active.IsStart) return;
        var o = Ordered().Where(x => !x.IsStart).ToList();
        int i = o.IndexOf(_active);
        var partner = i + 1 < o.Count ? o[i + 1] : i > 0 ? o[i - 1] : null;
        if (partner == null) { partner = new Tab { Url = _active.Url, Title = _active.Title, Private = _active.Private, Tor = _active.Tor }; Insert(partner); }
        _panes.Clear();
        _panes.Add(_active);
        _panes.Add(partner);
        _ = Refresh();
    }

    void SetFullscreen(bool on)
    {
        if (on == _full) return;
        _full = on;
        if (on)
        {
            _preFull = WindowState;
            WindowChrome.SetWindowChrome(this, null); // a chromed window maximizes to the work area, not the screen
            WindowStyle = WindowStyle.None;
            if (WindowState == WindowState.Maximized) WindowState = WindowState.Normal;
            WindowState = WindowState.Maximized;
        }
        else
        {
            // leave the full-monitor maximize first: a style change doesn't recompute the maximized rect
            WindowState = WindowState.Normal;
            WindowStyle = WindowStyle.SingleBorderWindow;
            WindowChrome.SetWindowChrome(this, _chrome);
            WindowState = _preFull;
        }
        Caption.Visibility = on ? Visibility.Collapsed : Visibility.Visible;
        ApplyInset();
        UpdateStrip();
        _ = Refresh();
    }

    // ---------- adblock & page features ----------

    // per site, ads and tracking switch separately; a private tab's switches last until it closes
    readonly HashSet<string> _privAdsOff = [], _privTrackingOff = [], _privCookiesOff = [];
    bool BlocksAds(Tab t) => S.AdBlock && !(t.Private ? _privAdsOff : S.AdBlockOff).Contains(t.Host);
    bool Tracks(Tab t, string? url = null)
    {
        var host = url != null && Uri.TryCreate(url, UriKind.Absolute, out var u) ? (u.Host.StartsWith("www.") ? u.Host[4..] : u.Host) : t.Host;
        return S.AntiTracking && !(t.Private ? _privTrackingOff : S.TrackingOff).Contains(host);
    }

    void Filter(Tab t, CoreWebView2Environment env, CoreWebView2WebResourceRequestedEventArgs e)
    {
        bool ads = BlocksAds(t), track = Tracks(t);
        if (track) PageShield.Mark(e);
        if (!ads && !track) return;
        if (!Uri.TryCreate(e.Request.Uri, UriKind.Absolute, out var u)) return;
        var kind = PageShield.Judge(u, e.ResourceContext, t.Host, t.NavHost, ads, track);
        if (kind == AdBlock.Kind.None) return;
        e.Response = PageShield.Blocked(env, e.ResourceContext);
        if (kind == AdBlock.Kind.Ad) t.BlockedAds++; else t.BlockedTrackers++;
        if (t == _active) UpdateShield();
    }

    // ---------- "this browser isn't supported" ----------
    readonly Dictionary<string, string> _privMasks = []; // a private tab's choices last until Znatch closes, never saved
    Dictionary<string, string> Masks(Tab t) => t.Private ? _privMasks : S.SiteMasks;

    // a Tor tab always looks like every other Tor user
    string? MaskFor(Tab t, string url) =>
        !t.Tor && Masks(t).GetValueOrDefault(PageShield.HostOf(url)) is { } m && m != BrowserMask.Itself ? m : null;

    // the page's text, once at load and once more for pages that build themselves late: does it want another
    // browser, is it a link locker?
    async void CheckPage(Tab t, CoreWebView2 core)
    {
        var url = core.Source;
        bool gate = !t.Tor && S.AutoMask && !Masks(t).ContainsKey(PageShield.HostOf(url));
        foreach (var wait in new[] { 0, 1500 })
        {
            await Task.Delay(wait);
            if (t.View?.CoreWebView2 != core || core.Source != url) return;
            string text;
            try { text = JsonSerializer.Deserialize<string>(await core.ExecuteScriptAsync(BrowserMask.TextScript)) ?? ""; }
            catch (Exception ex) when (ex is COMException or InvalidOperationException or JsonException) { return; }
            if (Lockers.Looks(text) && !IsLocker(t))
            {
                t.LockerAt = DateTime.Now;
                ShowToast("\uE72E", "Strona z zadaniami: blokuję wyskakujące okna i powiadomienia, zapytam przed pobraniem programu");
            }
            if (gate && BrowserMask.Gate(text) is { } mask) { SetMask(t, mask, auto: true); return; }
        }
    }

    // ---------- link lockers (Lockers) ----------
    bool IsLocker(Tab t) => DateTime.Now - t.LockerAt < TimeSpan.FromMinutes(15);
    static bool ToAd(Tab t, string url) => PageShield.HostOf(url) is { Length: > 0 } h && h != t.Host && AdBlock.Classify(h) == AdBlock.Kind.Ad;

    // notification prompts: refused on a locker, and anywhere you didn't just click for one (the spam kind)
    void OnPermission(Tab t, CoreWebView2PermissionRequestedEventArgs e)
    {
        if (e.PermissionKind != CoreWebView2PermissionKind.Notifications || (e.IsUserInitiated && !IsLocker(t))) return;
        e.State = CoreWebView2PermissionState.Deny;
        if (t.NotifyTold) return;
        t.NotifyTold = true;
        ShowToast("\uE7ED", $"{t.Host} chciał wysyłać powiadomienia: odmówiono");
    }

    void AskRiskyDownload(Tab t, CoreWebView2DownloadStartingEventArgs e)
    {
        var deferral = e.GetDeferral();
        var name = Path.GetFileName(e.ResultFilePath);
        Dispatcher.InvokeAsync(() =>
        {
            bool go = !OnTestScreen && MessageBox.Show(this,
                $"„{name}” pobiera się ze strony z zadaniami ({t.Host}) albo zaraz po niej.\n\n" +
                "Programy i archiwa z takich stron to bardzo często wirusy albo adware, nawet gdy wyglądają jak to, po co przyszedłeś. " +
                "Pobieraj tylko, jeśli ufasz źródłu, a archiwum z hasłem omijaj szerokim łukiem.\n\nPobrać mimo to?",
                "Znatch: uwaga na ten plik", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) == MessageBoxResult.Yes;
            if (go) { RecordDownload(e); AddDownload(e, t); CloseIfOnlyDownload(t); }
            else { e.Cancel = true; RiskyStopped = name; ShowToast("\uE7BA", $"Nie pobrano {name}"); }
            deferral.Complete();
        });
    }
    internal string? RiskyStopped, ClipWarned; // for the tests

    // a page tried to put a system command in the clipboard (ClipScript held it back)
    void OnRiskyCopy(Tab t, string text)
    {
        if (DateTime.Now - t.LastClipWarn < TimeSpan.FromSeconds(3)) return;
        t.LastClipWarn = DateTime.Now;
        ClipWarned = text;
        ShowToast("\uE7BA", $"Zablokowano kopiowanie polecenia ze strony {t.Host}", shake: true);
        if (OnTestScreen) return;
        var shown = text.Length > 400 ? text[..400] + "…" : text;
        Dispatcher.InvokeAsync(() =>
        {
            if (MessageBox.Show(this,
                    $"Strona {t.Host} próbowała skopiować do schowka polecenie:\n\n{shown}\n\n" +
                    "Jeśli strona kazała ci wcisnąć Win+R (albo otworzyć terminal) i wkleić to, żeby „potwierdzić, że jesteś człowiekiem”, " +
                    "to atak: takie polecenie instaluje wirusa. Prawdziwa weryfikacja nigdy tego nie wymaga.\n\n" +
                    "Skopiować mimo to? (Tak tylko wtedy, gdy sam kopiujesz polecenie np. z dokumentacji.)",
                    "Znatch: zablokowano kopiowanie", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) == MessageBoxResult.Yes)
                TryClipboard(() => Clipboard.SetText(text));
        });
    }

    // remembered for the site (Itself too, so it isn't checked again), then the page reloads as that browser
    async void SetMask(Tab t, string? mask, bool auto = false)
    {
        if (t.Host.Length == 0 || t.Tor) return;
        Masks(t)[t.Host] = mask ?? BrowserMask.Itself;
        if (!t.Private) S.Save();
        if (t.View?.CoreWebView2 is not { } core) return;
        await BrowserMask.Apply(core, mask);
        t.Mask = mask;
        try { core.Reload(); } catch (InvalidOperationException) { }
        ShowToast("\uE774", mask == null ? $"{t.Host}: Znatch jako on sam"
            : auto ? $"{t.Host} nie wpuszczał tej przeglądarki: Znatch przedstawia się tam jako {BrowserMask.Name(mask)}"
            : $"{t.Host}: Znatch przedstawia się jako {BrowserMask.Name(mask)}");
    }

    // the ad-hiding styles follow the switches; call it for every tab before the reload that shows a change
    async void UpdateCosmetic(Tab t, CoreWebView2 c) => await PageShield.Cosmetic(c, t.Private, t.Styles);

    void UpdateCosmetics()
    {
        foreach (var t in _tabs) if (t.View?.CoreWebView2 is { } c) UpdateCosmetic(t, c);
    }

    async void InjectHidden(Tab t)
    {
        if (t.View?.CoreWebView2 is not { } c) return;
        var list = S.Hidden.GetValueOrDefault(t.Host) ?? [];
        // one rule per selector: a single bad selector must not cancel the rest
        var css = string.Concat(list.Select(s => s + "{display:none!important}"));
        try
        {
            await c.ExecuteScriptAsync(
                $"(()=>{{let s=document.getElementById('__zn_hidden');if(!s){{if({(list.Count == 0 ? "true" : "false")})return;s=document.createElement('style');s.id='__zn_hidden';document.documentElement.appendChild(s)}}s.textContent={JsonSerializer.Serialize(css)}}})()");
        }
        catch (Exception ex) when (ex is COMException or InvalidOperationException) { } // tab closed meanwhile
    }

    void OnPageMessage(Tab t, CoreWebView2WebMessageReceivedEventArgs e)
    {
        if (Kiosk) return; // no previews, no "Zapytaj AI", no hiding in a kiosk
        // trust boundary: only the top page of this site may add hide rules or open a preview
        if (t.Host.Length == 0 || !Uri.TryCreate(e.Source, UriKind.Absolute, out var src) ||
            src.Host.Replace("www.", "") != t.Host.Replace("www.", "")) return;
        try
        {
            using var d = JsonDocument.Parse(e.WebMessageAsJson);
            if (d.RootElement.TryGetProperty("sel", out var selection)) { OnSelection(t, selection); return; }
            if (d.RootElement.TryGetProperty("capture", out var cap)) { OnCapture(t, cap.Clone()); return; }
            if (d.RootElement.TryGetProperty("clip", out var clip)) { OnRiskyCopy(t, clip.GetString() ?? ""); return; }
            if (d.RootElement.TryGetProperty("peek", out var pk))
            {
                // a real Shift+click: Shift held while Znatch is the active window (the keyboard state is global)
                // …and a real mouse click just now; at most one a second (a page can't flood tabs)
                if (!IsActive || !Down(0x10) || !RecentClick() || DateTime.Now - t.LastPeek < TimeSpan.FromSeconds(1)
                    || pk.GetString() is not { } link || !Uri.TryCreate(link, UriKind.Absolute, out var lu) || lu.Scheme is not ("http" or "https"))
                    return;
                t.LastPeek = DateTime.Now;
                if (t.Private) Open(lu.AbsoluteUri, true, t.Tor);
                else Peek(lu.AbsoluteUri, t);
                return;
            }
            if (!d.RootElement.TryGetProperty("hide", out var h)) return;
            if (h.ValueKind == JsonValueKind.Null) { t.Picking = false; return; } // picker cancelled
            if (h.GetString() is not { Length: > 0 and < 1000 } sel || sel.Contains('{') || sel.Contains('}')) return;
            // a page can't add rules on its own: only while your Ctrl+Shift+H picker runs, for 2 minutes at most
            if (!t.Picking || DateTime.Now - t.PickingAt > TimeSpan.FromMinutes(2)) return;
            t.Picking = false;
            if (t.Private) { ShowToast("\uED1A", "Ukryto (tylko do zamknięcia karty prywatnej)"); return; }
            if (!S.Hidden.TryGetValue(t.Host, out var list)) S.Hidden[t.Host] = list = [];
            if (!list.Contains(sel)) list.Add(sel);
            S.Save();
            _lastHide = (t, t.Host, sel, DateTime.Now);
            ShowToast("", $"Ukryto · {Commands.KeyOf("undo-hide")} cofa, {Commands.KeyOf("hidden")} pokazuje ukryte");
        }
        catch (JsonException) { }
    }

    void ShowHidden(Tab? t)
    {
        if (t == null || !S.Hidden.Remove(t.Host)) return;
        S.Save();
        t.View?.CoreWebView2?.Reload();
        ShowToast("", "Przywrócono ukryte elementy");
    }

    // ---------- feedback ----------

    DispatcherTimer? _toastTimer;
    [DllImport("user32.dll")] static extern int GetWindowLong(IntPtr hWnd, int index);
    [DllImport("user32.dll")] static extern int SetWindowLong(IntPtr hWnd, int index, int value);

    // Exaggerated feedback: a pill pops in with a big overshoot near the top of the page and leaves quickly.
    // Errors also shake, so "nothing happened" never looks like "it didn't hear me".
    void ShowToast(string glyph, string text, bool shake = false)
    {
        if (Host.ActualWidth < 1) return;
        ToastIcon.Text = glyph;
        ToastText.Text = text;
        ToastBody.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        Toast.HorizontalOffset = (Host.ActualWidth - ToastBody.DesiredSize.Width) / 2;
        Toast.VerticalOffset = 6;
        Toast.IsOpen = true;
        if (PresentationSource.FromVisual(ToastBody) is HwndSource src) // click-through: WS_EX_TRANSPARENT
            SetWindowLong(src.Handle, -20 /*GWL_EXSTYLE*/, GetWindowLong(src.Handle, -20) | 0x20);

        var g = (TransformGroup)ToastBody.RenderTransform;
        var scale = (ScaleTransform)g.Children[0];
        var move = (TranslateTransform)g.Children[1];
        ToastBody.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(110)));
        var pop = new DoubleAnimation(0.55, 1, TimeSpan.FromMilliseconds(380)) { EasingFunction = new LookEase { Amplitude = 0.9, EasingMode = EasingMode.EaseOut } };
        scale.BeginAnimation(ScaleTransform.ScaleXProperty, pop);
        scale.BeginAnimation(ScaleTransform.ScaleYProperty, pop);
        move.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(-12, 0, TimeSpan.FromMilliseconds(260)) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } });
        if (shake)
        {
            var k = new DoubleAnimationUsingKeyFrames { Duration = TimeSpan.FromMilliseconds(420) };
            double[] xs = [0, -12, 10, -7, 5, -2, 0];
            for (int i = 0; i < xs.Length; i++)
                k.KeyFrames.Add(new EasingDoubleKeyFrame(xs[i], KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(i * 60))));
            move.BeginAnimation(TranslateTransform.XProperty, k);
        }

        _toastTimer?.Stop();
        _toastTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(shake ? 1700 : 1400) };
        _toastTimer.Tick += (_, _) =>
        {
            _toastTimer!.Stop();
            var fade = new DoubleAnimation(0, TimeSpan.FromMilliseconds(140)) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseIn } };
            fade.Completed += (_, _) => { if (ToastBody.Opacity < 0.01) Toast.IsOpen = false; };
            ToastBody.BeginAnimation(OpacityProperty, fade);
            var shrink = new DoubleAnimation(0.94, TimeSpan.FromMilliseconds(140));
            scale.BeginAnimation(ScaleTransform.ScaleXProperty, shrink);
            scale.BeginAnimation(ScaleTransform.ScaleYProperty, shrink);
        };
        _toastTimer.Start();
    }

    // Staging: while you type an address, everything else in the strip steps back
    void Stage(bool focus)
    {
        var to = new DoubleAnimation(focus ? 0.35 : 1, TimeSpan.FromMilliseconds(focus ? 140 : 180))
            { EasingFunction = new SineEase { EasingMode = EasingMode.EaseInOut } };
        foreach (UIElement el in new UIElement[] { PinnedList, TabScroll, Buttons, Brand })
            el.BeginAnimation(OpacityProperty, to);
    }

    // Pose to pose: switching tabs top/left jumps between two layouts, the strip slides in from its new edge
    void ToggleLayout()
    {
        S.TopTabs = !S.TopTabs;
        S.Save();
        ApplyLayout();
        var spring = new LookEase { Amplitude = 0.35, EasingMode = EasingMode.EaseOut };
        var tr = (TranslateTransform)Strip.RenderTransform;
        tr.BeginAnimation(TranslateTransform.XProperty, S.TopTabs ? null : new DoubleAnimation(-16, 0, TimeSpan.FromMilliseconds(300)) { EasingFunction = spring });
        tr.BeginAnimation(TranslateTransform.YProperty, S.TopTabs ? new DoubleAnimation(-12, 0, TimeSpan.FromMilliseconds(300)) { EasingFunction = spring } : null);
        Strip.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(180)));
        ((RotateTransform)LayoutBtn.RenderTransform).BeginAnimation(RotateTransform.AngleProperty,
            new DoubleAnimation(S.TopTabs ? 0 : 90, S.TopTabs ? 90 : 0, TimeSpan.FromMilliseconds(320)) { EasingFunction = new LookEase { Amplitude = 0.5, EasingMode = EasingMode.EaseOut } });
    }

    void OnLayoutClick(object sender, RoutedEventArgs e)
    {
        if (S.TopTabs) ToggleLayout(); else ToggleIconsOnly();
    }

    // right-click on the sidebar button: tabs on top / on the left
    void OnLayoutRightClick(object sender, System.Windows.Input.MouseButtonEventArgs e)
    {
        ToggleLayout();
        e.Handled = true;
    }

    // the sidebar folds to its logos and back, smoothly (ease-in-out, like macOS)
    // ---------- resizing the sidebar by its edge ----------

    double _dragW;

    void OnStripDragStart(object sender, System.Windows.Controls.Primitives.DragStartedEventArgs e) => _dragW = Strip.ActualWidth;

    void OnStripDrag(object sender, System.Windows.Controls.Primitives.DragDeltaEventArgs e)
    {
        // the edge follows the mouse, any width from 64 to 460: no jumps; narrow enough shows icons only, at that width
        _dragW = Math.Clamp(Mouse.GetPosition(Strip).X, 64, 460);
        S.StripWidth = _dragW;
        bool icons = _dragW < 120;
        if (icons != S.IconsOnly) { S.IconsOnly = icons; OnSettingsChanged(); } // the layout changes, the width doesn't
        Strip.BeginAnimation(WidthProperty, null);
        FitStrip();
    }

    void OnStripDragDone(object sender, System.Windows.Controls.Primitives.DragCompletedEventArgs e) => S.Save();

    void OnStripGripReset(object sender, System.Windows.Input.MouseButtonEventArgs e)
    {
        S.StripWidth = 0; // back to a fifth of the window
        S.Save();
        FitStrip();
        e.Handled = true;
    }

    void ToggleIconsOnly()
    {
        double from = Strip.ActualWidth;
        S.IconsOnly = !S.IconsOnly;
        S.StripWidth = 0; // the button: the usual widths (logos only / a fifth of the window)
        S.Save();
        OnSettingsChanged();
        Strip.BeginAnimation(WidthProperty, new DoubleAnimation(from, Strip.Width, TimeSpan.FromMilliseconds(280))
            { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseInOut }, FillBehavior = FillBehavior.Stop });
    }

    // keyboard move of a tab within its group (Jakob: Ctrl+Shift+PgUp/PgDn like Chrome)
    void MoveTab(int step)
    {
        if (_active == null) return;
        var group = Ordered().Where(x => x.Pinned == _active.Pinned).ToList();
        int i = group.IndexOf(_active), j = i + step;
        if (j < 0 || j >= group.Count) return;
        _tabs.Move(_tabs.IndexOf(_active), _tabs.IndexOf(group[j]));
        _active.Group = group[j].Group;
        DropEmptyGroups();
    }

    async void Run(string js)
    {
        try { if (Core is { } c) await c.ExecuteScriptAsync(js); }
        catch (Exception ex) when (ex is COMException or InvalidOperationException) { } // tab closed meanwhile
    }

    async void Cdp(string method, object args)
    {
        if (Core is not { } c) return;
        try { await c.CallDevToolsProtocolMethodAsync(method, JsonSerializer.Serialize(args)); }
        catch (Exception ex) when (ex is COMException or InvalidOperationException or ArgumentException) { }
    }

    // ---------- tab strip ----------

    const double CaptionReserve = 150; // 3 window buttons (46 each) + gap, kept free at the right of the top strip

    void ApplyLayout()
    {
        bool top = S.TopTabs;
        ApplyLook();
        DockPanel.SetDock(Strip, top ? Dock.Top : Dock.Left);
        FitStrip();
        Strip.Height = top ? L.TopStrip : double.NaN;

        DockPanel.SetDock(Brand, top ? Dock.Left : Dock.Top);
        Brand.Height = top ? double.NaN : L.Band;
        double logo = Tiny && !L.Classic ? (L.Narrow - 18) / 2 : L.BrandX;
        Brand.Margin = top ? new Thickness(18, 0, 12, 0) : new Thickness(logo, 0, 0, 0);
        BrandText.Visibility = top ? Visibility.Collapsed : Visibility.Visible;

        DockPanel.SetDock(AddressBox, top ? Dock.Right : Dock.Top);
        FitAddress();
        if (AddressBox.Parent != TopAddress) // up there it has its own margins (MoveAddress)
            AddressBox.Margin = top ? new Thickness(6, 8, L.Cards ? 8 : CaptionReserve, 8) : new Thickness(10, 2, 10, 10);

        DockPanel.SetDock(PinnedList, top ? Dock.Left : Dock.Top);
        PinnedList.ItemsPanel = (ItemsPanelTemplate)Resources[top ? "HPanel" : "Wrap"];
        // maximized + tabs on top: the top screen edge belongs to the tabs (Fitts). Hit areas start at the edge,
        // the visible pills keep their place through TabInset.
        // (C's bar is a card, away from the edge)
        bool edge = top && WindowState == WindowState.Maximized && !_full && !L.Cards;
        double pad = L.TopPad, upper = edge ? 0 : pad;
        PinnedList.Margin = top ? new Thickness(0, upper, 4, pad) : new Thickness(L.Side, 0, L.Side, 6);

        // the layout button shows where the tabs are: dock-left glyph, turned 90° = dock-top (follows through)
        var turn = (RotateTransform)LayoutBtn.RenderTransform;
        turn.BeginAnimation(RotateTransform.AngleProperty, null);
        turn.Angle = top ? 90 : 0;

        DockPanel.SetDock(MarksBox, Dock.Top);
        MarksBox.Margin = new Thickness(L.Side, 0, L.Side, 6);
        BuildMarks();
        // "Nowa karta" sits right after the last tab: a full-width row on the left, an icon pill on top
        DockPanel.SetDock(NewTabRow, top ? Dock.Right : Dock.Top);
        NewTabRow.Margin = top ? new Thickness(0, upper, 4, pad) : L.Classic ? new Thickness(10, 0, 10, 2) : new Thickness(L.Side, 0, L.Side, 1);
        NewTabText.Visibility = top ? Visibility.Collapsed : Visibility.Visible;
        NewTabRow.Width = top ? 40 : double.NaN;
        // customization: each piece of chrome can be switched off
        NewTabRow.Visibility = S.ShowNewTabRow ? Visibility.Visible : Visibility.Collapsed;
        LayoutBtn.Visibility = S.ShowLayoutButton ? Visibility.Visible : Visibility.Collapsed;
        NewTabRow.HorizontalAlignment = top ? HorizontalAlignment.Left : HorizontalAlignment.Stretch;

        TabsList.ItemsPanel = (ItemsPanelTemplate)Resources[top ? "HPanel" : "VPanel"];
        TabsList.GroupStyle[0].Panel = (ItemsPanelTemplate)Resources[top ? "HPanel" : "VPanel"]; // groups side by side on top
        Resources["GroupHeaderDock"] = top ? Dock.Left : Dock.Top;
        Resources["TopVis"] = top ? Visibility.Visible : Visibility.Collapsed;
        Resources["TabW"] = top ? 198.0 : double.NaN; // on the Root, so the close fold shrinks the whole slot
        TabScroll.HorizontalScrollBarVisibility = top ? ScrollBarVisibility.Hidden : ScrollBarVisibility.Disabled;
        TabScroll.VerticalScrollBarVisibility = top ? ScrollBarVisibility.Disabled : ScrollBarVisibility.Auto;
        TabScroll.Margin = top ? new Thickness(2, upper, 4, pad) : new Thickness(L.Side, 0, L.Side, 0);

        // tabs on top are rounded squares; in the sidebar, rounded rows with an accent marker
        double dense = S.Compact ? 6 : 0;
        Resources["TabH"] = Math.Max(24, top ? L.TopTabH + (edge ? pad : -dense) : L.TabH - dense);
        Resources["TabInset"] = new Thickness(0, edge ? pad : 0, 0, 0);
        Resources["TabR"] = new CornerRadius(top ? L.TopTabR : L.TabR); // rounded squares, not pills
        Resources["TabGap"] = L.Classic || top ? new Thickness(1) : new Thickness(0, 1, 0, 1);
        Resources["PillVis"] = top ? Visibility.Collapsed : Visibility.Visible;
        Resources["MarkVis"] = Vis(!top && L.Classic); // the accent marker; elsewhere the lighter row says it
        // icons only: every tab draws as a tile, the two buttons stack
        bool tiny = Tiny;
        foreach (var t in _tabs) t.Relayout();
        LayoutFooter(top, tiny);
        BuildSpaceBar();
        if (tiny) NewTabText.Visibility = Visibility.Collapsed;
        UpdateStrip();
        ShowAddress();
        UpdateNav();
        _layoutKey = LayoutKey(); // whoever called, settings changes now compare against what is shown
    }

    // Ctrl+Shift+B folds the strip away; it comes back while you type in the address field.
    // Also keeps the page card out of the caption band: a page HWND under the window buttons would swallow them.
    bool Tiny => S.IconsOnly && !S.TopTabs;

    // moves the sidebar into the floating card (out) or back into the window's layout (in)
    void Float(bool open)
    {
        if (open)
        {
            if (Strip.Parent == RootDock) { RootDock.Children.Remove(Strip); FloatCard.Child = Strip; }
            Strip.Visibility = Visibility.Visible;
            FloatPop.VerticalOffset = L.Band - 4;
            FloatCard.Height = Math.Max(200, Frame.ActualHeight - L.Band - 14);
            if (!FloatPop.IsOpen)
            {
                FloatPop.IsOpen = true;
                // slides in from the edge, ease-in-out, like the rest of the motion
                FloatSlide.BeginAnimation(TranslateTransform.XProperty, new DoubleAnimation(-Strip.Width - 30, 0, TimeSpan.FromMilliseconds(220))
                    { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseInOut } });
            }
            return;
        }
        if (FloatPop.IsOpen) FloatPop.IsOpen = false;
        if (Strip.Parent == FloatCard) { FloatCard.Child = null; RootDock.Children.Insert(0, Strip); }
    }

    void UpdateStrip()
    {
        bool typing = _editing && !L.Toolbar; // the toolbar has the address: the bar needn't come out for it
        // floating: tabs on the left, folded; the bar slides over the page instead of pushing it aside
        bool floating = S.Folded && !S.TopTabs && !_full;
        bool floatOut = floating && (_revealed || typing);
        // "visible" = in the window's layout; a floating bar that is out lives in the overlay instead
        bool visible = !_full && !floating && !(S.Folded && !typing && !_revealed);
        _stripIn = visible;
        // C: the bar is a card with room around it; on top it stops before the window buttons
        Strip.Margin = !L.Cards || floating ? new Thickness(0) : S.TopTabs ? new Thickness(L.Gap, L.Gap, CaptionReserve, 0) : new Thickness(L.Gap, L.Gap, 0, L.Gap);
        FitStrip(); // icons-only widens while you type an address
        Float(floatOut);
        Strip.Visibility = visible || floatOut ? Visibility.Visible : Visibility.Collapsed;
        bool topStrip = S.TopTabs && visible;
        bool rail = S.RailVisible && !_full;
        double topGap = _full ? 0 : topStrip ? (L.Toolbar ? L.Band : L.Cards ? L.Gap : 0) : L.Band;
        double gap = L.Gap;
        Host.Margin = _full ? new Thickness(0)
            : new Thickness(topStrip || !visible || L.Cards ? gap : 0, topGap, rail ? 0 : gap, gap);
        Rail.Visibility = Vis(rail);
        Rail.Margin = L.Cards ? new Thickness(gap, topGap, gap, gap) : new Thickness(0, topGap, 0, 0);
        PanelHost.Margin = new Thickness(0, topGap, 0, _full ? 0 : gap);
        PanelHost.Visibility = _full ? Visibility.Collapsed : Visibility.Visible;
        // C's cards
        StripCard.Visibility = Vis(L.Cards && visible);
        StripCard.Margin = Strip.Margin;
        RailCard.Visibility = Vis(L.Cards && rail);
        // the rail starts under the tabs; its card lies outside that layout and has to be told
        RailCard.Margin = new Thickness(0, topGap + (topStrip ? L.TopStrip + Strip.Margin.Top : 0), gap, gap);
        if (_chrome != null) _chrome.CaptionHeight = topStrip ? L.TopStrip + Strip.Margin.Top : L.Band;
        PlaceCaption();
    }

    // Fitts: maximized, the close button reaches the screen corner (an infinitely big target)
    void PlaceCaption() => Caption.Margin = WindowState == WindowState.Maximized ? new Thickness(0)
        : new Thickness(0, L.Cards && S.TopTabs && _stripIn ? L.Gap + (L.TopStrip - 36) / 2 : L.CapTop, L.CapTop, 0);

    // ---------- window chrome ----------

    WindowChrome? _chrome;

    [DllImport("gdi32.dll")] static extern IntPtr CreateRoundRectRgn(int x1, int y1, int x2, int y2, int cx, int cy);
    [DllImport("user32.dll")] static extern int SetWindowRgn(IntPtr hWnd, IntPtr hRgn, bool redraw);
    [DllImport("user32.dll")] static extern uint GetDpiForWindow(IntPtr hWnd);
    [DllImport("user32.dll")] static extern int GetSystemMetricsForDpi(int index, uint dpi);
    [DllImport("dwmapi.dll")] static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int value, int size);

    void OnSourceInitialized(object? sender, EventArgs e)
    {
        _chrome = WindowChrome.GetWindowChrome(this);
        MoveToTestScreen(); // tests never cover the main monitor
        int round = 2; // DWMWA_WINDOW_CORNER_PREFERENCE = DWMWCP_ROUND: rounded window on Windows 11
        DwmSetWindowAttribute(new WindowInteropHelper(this).Handle, 33, ref round, sizeof(int));
        UpdateStrip();
        ApplyInset();
        HookSwipe(); // two-finger sideways swipe over the tabs switches spaces
    }

    // Pages are separate HWNDs that WPF can't clip, so their corners are cut with a window region.
    // shortcut: GDI regions aren't antialiased (corners are slightly stepped); fine at radius 12.
    void Round(WebView2 v) => Round(v, L.Page);

    void Round(WebView2 v, double radius)
    {
        if (v.Handle == IntPtr.Zero || v.ActualWidth < 1 || v.ActualHeight < 1 || !v.IsDescendantOf(this)) return; // (not attached: mid theme switch)
        if (_full || radius <= 0) { SetWindowRgn(v.Handle, IntPtr.Zero, true); return; }
        var s = VisualTreeHelper.GetDpi(v);
        // size the region exactly like HwndHost places the HWND: round both edges, then subtract
        var p = v.TransformToAncestor(this).Transform(new Point());
        static int Px(double x) => (int)Math.Round(x, MidpointRounding.AwayFromZero);
        int w = Px((p.X + v.ActualWidth) * s.DpiScaleX) - Px(p.X * s.DpiScaleX);
        int h = Px((p.Y + v.ActualHeight) * s.DpiScaleY) - Px(p.Y * s.DpiScaleY);
        int d = (int)Math.Round(2 * radius * s.DpiScaleX);
        SetWindowRgn(v.Handle, CreateRoundRectRgn(0, 0, w + 1, h + 1, d, d), true); // the OS owns the region now
    }

    // A maximized window hangs past the screen edge by its resize frame. Pull the content back in and
    // clip the overhang, or it shows as a strip on the neighbouring monitor. Restored windows get no
    // region, so Windows 11 keeps their rounded corners and shadow.
    void ApplyInset()
    {
        var hwnd = new WindowInteropHelper(this).Handle;
        if (hwnd == IntPtr.Zero) return;
        int px = 0;
        uint dpi = GetDpiForWindow(hwnd);
        // fullscreen has no frame hanging past the screen: trimming there left strips of whatever is behind the window
        if (WindowState == WindowState.Maximized && !_full)
            px = GetSystemMetricsForDpi(32 /*SM_CXSIZEFRAME*/, dpi) + GetSystemMetricsForDpi(92 /*SM_CXPADDEDBORDER*/, dpi);
        Frame.Margin = new Thickness(px / (dpi / 96.0));
        if (px == 0) { SetWindowRgn(hwnd, IntPtr.Zero, true); return; }
        GetWindowRect(hwnd, out var r);
        SetWindowRgn(hwnd, CreateRectRgn(px, px, r.Right - r.Left - px, r.Bottom - r.Top - px), true);
    }

    struct RECT { public int Left, Top, Right, Bottom; }
    [DllImport("user32.dll")] static extern bool GetWindowRect(IntPtr hWnd, out RECT r);
    [DllImport("gdi32.dll")] static extern IntPtr CreateRectRgn(int x1, int y1, int x2, int y2);

    // tabs on top: the address pill gives way so tabs and buttons keep room on narrow windows
    void FitAddress() => AddressBox.Width = S.TopTabs && !L.Toolbar
        ? Math.Clamp(ActualWidth - 280 - 48 * PinnedList.Items.Count - 160, 140, 340) // 280 = brand, buttons, margins
        : double.NaN;

    void OnSizeChanged(object sender, SizeChangedEventArgs e)
    {
        FitAddress();
        FitStrip();
        Refloat();
        if (WindowState == WindowState.Maximized) ApplyInset(); // a new resolution or monitor: the old trim would cut the window
    }

    // a Popup doesn't follow its window: the floating bar is re-sized and nudged into place
    void Refloat()
    {
        if (!FloatPop.IsOpen) return;
        FloatCard.Height = Math.Max(200, Frame.ActualHeight - L.Band - 14);
        FloatPop.HorizontalOffset += 1;
        FloatPop.HorizontalOffset -= 1;
    }

    // dynamic viewport: the sidebar takes about a fifth of the window, within limits
    void FitStrip()
    {
        // icons only: the address moves above the page (the bar no longer widens while you type);
        // the folded sidebar that slides out keeps the old way
        // (looks with a toolbar have it up there always)
        bool addressUp = L.Toolbar || Tiny && !S.Folded;
        bool narrow = Tiny && (addressUp || !_editing);
        // a width you dragged wins over the automatic fifth of the window
        Strip.Width = S.TopTabs ? double.NaN
            : S.StripWidth > 0 && (narrow ? S.StripWidth < 120 : !Tiny && S.StripWidth >= 120) ? Math.Min(S.StripWidth, 460) // a width you dragged, in its own mode
            : narrow ? L.Narrow : Math.Clamp(ActualWidth * 0.2, L.Min, L.Max);
        StripGrip.Visibility = S.TopTabs ? Visibility.Collapsed : Visibility.Visible;
        AddressBox.Visibility = narrow && !addressUp ? Visibility.Collapsed : Visibility.Visible;
        MoveAddress(addressUp);
        BrandText.Visibility = S.TopTabs || narrow ? Visibility.Collapsed : Visibility.Visible;
        // tabs on top in a narrow window: with a single space its bar gives the room to the tabs
        SpaceScroll.Visibility = S.ShowSpaces && !(S.TopTabs && ActualWidth < 900 && S.Spaces.Count < 2) ? Visibility.Visible : Visibility.Collapsed;
        // the puzzle button likewise, until there is an extension
        ExtBtn.Visibility = S.TopTabs && ActualWidth < 900 && S.ExtensionFolders.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
        // narrow window with tabs on top: the logo gives its room to the tabs
        Brand.Visibility = !S.ShowBrand || (S.TopTabs && ActualWidth < 720) ? Visibility.Collapsed : Visibility.Visible;
    }

    int _addressAt; // its place among the sidebar's docked children, to go back to

    void MoveAddress(bool up)
    {
        if (up && AddressBox.Parent == Strip)
        {
            _addressAt = Strip.Children.IndexOf(AddressBox);
            Strip.Children.Remove(AddressBox);
            TopAddress.Children.Add(AddressBox);
        }
        else if (!up && AddressBox.Parent == TopAddress)
        {
            TopAddress.Children.Remove(AddressBox);
            Strip.Children.Insert(_addressAt, AddressBox);
            AddressBox.Margin = new Thickness(10, 2, 10, 10);
        }
        TopAddress.Visibility = Vis(up && !_full);
        NavButtons.Visibility = Vis(L.Toolbar);
        if (!up) return;
        AddressBox.Margin = new Thickness(L.Toolbar ? 6 : 0, 0, 0, 0);
        PlaceToolbar();
    }

    // "Jak w systemie": follow Windows switching light/dark while running
    void OnSystemPreference(object sender, Microsoft.Win32.UserPreferenceChangedEventArgs e)
    {
        if (e.Category == Microsoft.Win32.UserPreferenceCategory.General && S.Theme == "system")
            Dispatcher.InvokeAsync(OnSettingsChanged);
    }

    void OnStateChanged(object? sender, EventArgs e)
    {
        ApplyInset();
        Dispatcher.InvokeAsync(Refloat, DispatcherPriority.Loaded);
        if (S.TopTabs) ApplyLayout(); else UpdateStrip(); // tab hit areas reach the screen edge only while maximized
        bool max = WindowState == WindowState.Maximized;
        var glyph = max ? "\uE923" : "\uE922"; // restore / maximize
        if (MaxBtn.Content as string != glyph || MaxBtn.Effect != null) BlurSwap(MaxBtn, () => MaxBtn.Content = glyph, 1);
        MaxBtn.ToolTip = max ? "Przywróć" : "Maksymalizuj";
    }

    // blurred icon swap: the old content blurs and fades out, the new one comes in sharp
    static void BlurSwap(UIElement el, Action swap, double opacity)
    {
        var blur = new BlurEffect { Radius = 0 };
        el.Effect = blur;
        var outTime = TimeSpan.FromMilliseconds(90);
        var inTime = TimeSpan.FromMilliseconds(160);
        var fadeOut = new DoubleAnimation(0, outTime);
        fadeOut.Completed += (_, _) =>
        {
            if (el.Effect != blur) return; // superseded by a newer swap
            swap();
            el.BeginAnimation(OpacityProperty, new DoubleAnimation(opacity, inTime));
            var sharpen = new DoubleAnimation(0, inTime) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } };
            sharpen.Completed += (_, _) => { if (el.Effect == blur) el.Effect = null; }; // no effect left running at rest
            blur.BeginAnimation(BlurEffect.RadiusProperty, sharpen);
        };
        el.BeginAnimation(OpacityProperty, fadeOut);
        blur.BeginAnimation(BlurEffect.RadiusProperty, new DoubleAnimation(6, outTime));
    }

    void SetHint(string text)
    {
        if (Hint.Text != text || Hint.Effect != null) BlurSwap(Hint, () => Hint.Text = text, 0.45);
    }

    // masked edges: the tab list fades out where it continues, instead of being cut hard
    void UpdateScrollMask()
    {
        bool top = S.TopTabs;
        double len = top ? TabScroll.ActualWidth : TabScroll.ActualHeight;
        double off = top ? TabScroll.HorizontalOffset : TabScroll.VerticalOffset;
        double max = top ? TabScroll.ScrollableWidth : TabScroll.ScrollableHeight;
        if (len < 1 || max <= 0) { TabScroll.OpacityMask = null; return; }
        double f = Math.Min(28 / len, 0.3);
        var b = new LinearGradientBrush { StartPoint = new Point(0, 0), EndPoint = top ? new Point(1, 0) : new Point(0, 1) };
        b.GradientStops.Add(new GradientStop(off > 0.5 ? Colors.Transparent : Colors.Black, 0));
        b.GradientStops.Add(new GradientStop(Colors.Black, f));
        b.GradientStops.Add(new GradientStop(Colors.Black, 1 - f));
        b.GradientStops.Add(new GradientStop(off < max - 0.5 ? Colors.Transparent : Colors.Black, 1));
        b.Freeze();
        TabScroll.OpacityMask = b;
    }
    void OnDpiChanged(object sender, DpiChangedEventArgs e)
    {
        ApplyInset();
        Dispatcher.InvokeAsync(() => { foreach (var t in _tabs) if (t.View is { } v) Round(v); }, DispatcherPriority.Loaded);
    }

    void OnMinimize(object sender, RoutedEventArgs e) => SystemCommands.MinimizeWindow(this);
    void OnMaximize(object sender, RoutedEventArgs e)
    {
        if (WindowState == WindowState.Maximized) SystemCommands.RestoreWindow(this);
        else SystemCommands.MaximizeWindow(this);
    }
    void OnCloseWindow(object sender, RoutedEventArgs e) => Close();

    internal static System.Drawing.Color CardColor() =>
        System.Drawing.Color.FromArgb(App.CardColor.R, App.CardColor.G, App.CardColor.B);

    void OnTabWheel(object sender, MouseWheelEventArgs e)
    {
        if (!S.TopTabs) return;
        TabScroll.ScrollToHorizontalOffset(TabScroll.HorizontalOffset - e.Delta);
        e.Handled = true;
    }

    void OnTabClick(object sender, MouseButtonEventArgs e)
    {
        if (EndTabDrag(sender, e)) { e.Handled = true; return; } // the press was a drag onto the page
        if (((FrameworkElement)sender).DataContext is Tab { Closing: false } t) SwitchTo(t);
    }

    // masked edge only where needed: a title that overflows fades out; others keep crisp ClearType text
    void FitTitleMask(object sender, SizeChangedEventArgs e)
    {
        var tb = sender as TextBlock ?? (TextBlock)((Grid)sender).Children[0];
        var box = (Grid)tb.Parent;
        box.OpacityMask = tb.ActualWidth > box.ActualWidth + 0.5 ? (Brush)FindResource("TitleFade") : null;
    }

    void OnTabMouseUp(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton == MouseButton.Middle) Close(((FrameworkElement)sender).DataContext as Tab);
    }

    void OnCloseClick(object sender, RoutedEventArgs e) => Close(((FrameworkElement)sender).DataContext as Tab);
    void OnNewTabClick(object sender, RoutedEventArgs e) => OpenStart();
    void OnSettingsClick(object sender, RoutedEventArgs e) => OpenSettings();

    void OnTabMenu(object sender, ContextMenuEventArgs e)
    {
        var el = (FrameworkElement)sender;
        if (el.DataContext is not Tab t || el.ContextMenu is not { } m) return;
        m.Items.Clear();
        // Hick's law: four everyday actions up front, the per-site switches one level down
        Item(m, t.Pinned ? "Odepnij" : "Przypnij", () => TogglePin(t), icon: t.Pinned ? "" : "");
        if (t.Pinned && t.PinUrl is { Length: > 0 } pinned && pinned != t.Url) Item(m, "Wróć do przypiętej strony", () => Go(t, pinned), icon: "");
        if (!t.IsStart) Item(m, "Duplikuj",() => Open(t.Url, t.Private, t.Tor), Commands.KeyOf("duplicate"), icon: "");
        // bookmarks: never for private or Tor tabs (they leave no trace)
        if (!t.IsStart && !t.Private)
        {
            if (Znatch.Bookmarks.Contains(t.Url, _space))
                Item(m, "Usuń z zakładek", () => { Znatch.Bookmarks.Remove(t.Url, _space); ShowToast("\uE735", "Usunięto z zakładek"); }, icon: "");
            else
                Item(m, "Dodaj do zakładek", () => BookmarkTab(t), Commands.KeyOf("bookmark"), icon: "");
        }
        AddGroupItems(m, t);
        if (S.Spaces.Count > 1 && !t.Private)
        {
            var move = new MenuItem { Header = "Przenieś do przestrzeni", Icon = "" };
            foreach (var sp in S.Spaces.Where(x => x.Id != t.Space)) Item(move, sp.Name, () => MoveToSpace(t, sp));
            m.Items.Add(move);
            if (t.Host.Length > 0 && SpaceById(t.Space) is { } here)
                Item(m, $"Zawsze otwieraj {SiteOf(t)} w „{here.Name}”", () => ToggleRule(t),
                     check: S.SpaceRules.TryGetValue(SiteOf(t), out var rid) && rid == t.Space, icon: "");
        }
        if (_active is { IsStart: false } && !t.IsShown && !t.IsStart)
            Item(m, "Otwórz obok (podziel widok, do 4 stron)", () => AddPane(t), icon: "");
        if (t.Host.Length > 0 && !t.Private) // a private tab leaves no trace, not even in settings
        {
            var site = new MenuItem { Header = $"Ta strona ({t.Host})", Icon = "" };
            Item(site, "Blokuj reklamy", () =>
            {
                Flip(S.AdBlockOff, t.Host);
                UpdateCosmetics();
                t.View?.CoreWebView2?.Reload();
                ShowToast("", S.AdBlockOff.Contains(t.Host) ? $"Reklamy na {t.Host} odblokowane" : $"Blokuję reklamy na {t.Host}");
            }, check: !S.AdBlockOff.Contains(t.Host));
            Item(site, "Blokuj śledzenie", () => { Flip(S.TrackingOff, t.Host); t.View?.CoreWebView2?.Reload(); }, check: !S.TrackingOff.Contains(t.Host));
            Item(site, "Ukrywaj okna o ciasteczkach", () => { Flip(S.CookiesOff, t.Host); t.View?.CoreWebView2?.Reload(); }, check: !S.CookiesOff.Contains(t.Host));
            Item(site, "Nie usypiaj", () => Flip(S.AwakeHosts, t.Host), check: S.AwakeHosts.Contains(t.Host));
            if (S.Hidden.ContainsKey(t.Host)) Item(site, "Pokaż ukryte elementy", () => ShowHidden(t), Commands.KeyOf("hidden"));
            if (!t.Tor)
            {
                var mask = new MenuItem { Header = "Udawaj przeglądarkę" };
                Item(mask, "Nie, Znatch", () => SetMask(t, null), check: t.Mask == null);
                Item(mask, "Chrome", () => SetMask(t, BrowserMask.Chrome), check: t.Mask == BrowserMask.Chrome);
                Item(mask, "Opera GX", () => SetMask(t, BrowserMask.Opera), check: t.Mask == BrowserMask.Opera);
                site.Items.Add(mask);
            }
            if (t.Blocked > 0) site.Items.Add(new MenuItem { Header = $"Zablokowano: {t.Blocked}", IsEnabled = false });
            m.Items.Add(site);
        }
        m.Items.Add(new Separator());
        Item(m, "Zamknij", () => Close(t), Commands.KeyOf("close"), icon: "");
    }

    void TogglePin(Tab t)
    {
        t.Pinned = !t.Pinned;
        if (t.Pinned && t.Group != null) { t.Group = null; DropEmptyGroups(); }
        ShowToast("", t.Pinned ? "Przypięto kartę" : "Odpięto kartę");
    }

    static void Item(ItemsControl m, string header, Action a, string? gesture = null, bool? check = null, string? icon = null)
    {
        var mi = new MenuItem { Header = header, InputGestureText = gesture ?? "", Icon = icon };
        if (check is bool c) { mi.IsCheckable = true; mi.IsChecked = c; }
        mi.Click += (_, _) => a();
        m.Items.Add(mi);
    }

    static void Flip(HashSet<string> set, string host)
    {
        if (!set.Remove(host)) set.Add(host);
        S.Save();
    }

    void OpenSettings(string? page = null)
    {
        Suggest.IsOpen = false;
        new SettingsWindow(this, OnSettingsChanged, page).ShowDialog();
    }

    string? _layoutKey, _lastEngine;

    // Applies only what actually changed. Re-applying everything on each switch restyled the whole
    // window (theme), relaid the tabs and replayed the start screen: that was the jumping UI.
    // hints show your keys, also after you remap them in Settings → Skróty
    void UpdateTips()
    {
        static string Tip(string label, string id) => Commands.KeyOf(id) is { Length: > 0 } k ? $"{label} ({k})" : label;
        LayoutBtn.ToolTip = S.TopTabs ? Tip("Karty po lewej", "layout")
            : (S.IconsOnly ? "Pokaż nazwy kart" : "Same loga") + $" · prawy klik: karty u góry ({Commands.KeyOf("layout")})";
        NewTabRow.ToolTip = Tip("Nowa karta", "new-tab");
        SettingsBtn.ToolTip = Tip(Updates.Found is { } r ? $"Ustawienia · jest Znatch {r.Version}" : "Ustawienia", "settings");
        ExtBtn.ToolTip = "Rozszerzenia";
        PanelCloseBtn.ToolTip = Tip("Zamknij panel", "panel");
        Resources["CloseTip"] = Tip("Zamknij", "close");
    }

    void OnSettingsChanged()
    {
        if ((S.AdBlock || S.AntiTracking) && !AdBlock.Loaded) _ = AdBlock.LoadAsync(); // blocking just switched on
        if (S.HideCookies && !Cookies.Loaded) _ = Cookies.LoadAsync();
        UpdateTips();
        UpdateShield();
        UpdateAgentButton();
        bool theme = App.ApplyTheme();
        if (theme) ThemeChanged?.Invoke(); // the orb and the chat repaint their glass
        if (theme) Logos.ForgetThemeMarks(); // near-black brand marks follow the new text colour
        var layout = LayoutKey();
        if (layout != _layoutKey) ApplyLayout();
        foreach (var t in _tabs)
        {
            if (theme) t.Icon = Themed(t.RawIcon); // sleeping tabs keep their icon too
            if (t.View is not { } v) continue;
            if (theme) v.DefaultBackgroundColor = CardColor();
            if (v.CoreWebView2 is { } c) ApplyProfile(t, c); // adblock / tracker level may have changed
        }
        if (theme)
            foreach (var (_, p) in _panelViews)
            {
                p.View.DefaultBackgroundColor = CardColor();
                if (p.View.CoreWebView2 is { } c) c.Profile.PreferredColorScheme = App.Scheme;
            }
        BuildRail();
        bool engine = S.Engine != _lastEngine;
        if (engine) { _lastEngine = S.Engine; _startEngine = S.Engine; } // a new default engine reaches the start screen
        if (StartPage.IsVisible) UpdateStart(); // its sections follow the customization switches
    }

    string LayoutKey() => string.Join("|", S.Look, S.TopTabs, S.Folded, S.RailVisible, S.Compact, S.ShowBrand, S.ShowLayoutButton, S.ShowNewTabRow, S.IconsOnly, S.ShowSpaces, S.ShowSidebarMarks);

    // ---------- address field ----------

    void BeginInput(Mode m)
    {
        _mode = m;
        _editing = true;
        UpdateStrip();
        ShowAddress();
        if (!_staged) { _staged = true; Stage(true); }
        Address.Text = m == Mode.Normal ? _active?.Url ?? "" : "";
        SetHint(m switch
        {
            Mode.NewTab => "Nowa karta — szukaj lub wpisz adres",
            Mode.NewPrivate => "Nowa karta prywatna",
            Mode.FindTab => "Przejdź do karty…",
            Mode.History => "Szukaj w historii…",
            _ => "Szukaj lub wpisz adres",
        });
        UpdateSuggestions();
        // the strip may have just been unfolded: focus after layout
        Dispatcher.InvokeAsync(() => { Address.Focus(); Address.SelectAll(); }, DispatcherPriority.Input);
    }

    void EndInput()
    {
        _mode = Mode.Normal;
        _editing = false;
        Suggest.IsOpen = false;
        SetHint("Szukaj lub wpisz adres");
        UpdateStrip();
        ShowAddress();
        if (_staged) { _staged = false; Stage(false); }
    }

    bool _staged, _userFull;

    void UpdateSuggestions()
    {
        if (!_editing) { Suggest.IsOpen = false; return; }
        var q = Address.Text.Trim();
        List<Suggestion> items = _mode switch
        {
            Mode.FindTab => [.. Ordered().Where(t => Hit(t, q)).Select(t => new Suggestion(t.Title, t.Url, t, null))],
            Mode.History => [.. History.Recent(q).Take(7).Select(v => new Suggestion(v.Title, v.Url, null, v.Url, Past: true))],
            _ when q.Length == 0 || q == _active?.Url => [],
            _ => [.. Ordered().Where(t => t != _active && Hit(t, q)).Take(3).Select(t => new Suggestion("Przejdź do karty: " + t.Title, t.Url, t, null)),
                  .. History.Match(q).Select(v => new Suggestion(v.Title, v.Url, null, v.Url, Past: true))],
        };
        if (_mode is Mode.Normal or Mode.NewTab or Mode.NewPrivate && Omnibox.Site(q) is { } site)
            items.Insert(0, new Suggestion($"Szukaj w {site.Name}: {site.Query}", site.Url, null, site.Url));
        if (_mode != Mode.FindTab && items.Count > 7) items = items[..7]; // Miller: one glanceable chunk
        SuggestList.ItemsSource = items;
        SuggestList.SelectedIndex = _mode is Mode.FindTab or Mode.History && items.Count > 0 ? 0 : -1;
        double room = ActualWidth - AddressBox.TranslatePoint(new Point(), this).X; // space right of the field
        Suggest.Width = Math.Max(AddressBox.ActualWidth + 24, Math.Min(464, room + 14));
        Suggest.IsOpen = items.Count > 0;
    }

    static bool Hit(Tab t, string q) =>
        t.Title.Contains(q, StringComparison.OrdinalIgnoreCase) || t.Url.Contains(q, StringComparison.OrdinalIgnoreCase);

    void Commit(Suggestion? pick)
    {
        var mode = _mode;
        var text = Address.Text;
        EndInput();
        if (pick?.Tab is { } tab) { Activate(tab); return; }
        var url = pick?.Url ?? (mode == Mode.FindTab ? null : Omnibox.Resolve(text, TorPrefix));
        if (url == null || OpensInternal(url)) return;
        if (mode is Mode.NewTab or Mode.NewPrivate || _active == null) Open(url, mode == Mode.NewPrivate);
        else if (_active.IsStart) GoFromStart(url); // the "Prywatnie" and "Przez Tor" switches count here too
        else { Go(_active, url); _active.View?.Focus(); }
    }

    void OnAddressChanged(object sender, TextChangedEventArgs e)
    {
        Hint.Visibility = Address.Text.Length == 0 ? Visibility.Visible : Visibility.Hidden;
        ShowAddress();
        UpdateSuggestions();
    }

    void OnAddressGotFocus(object sender, KeyboardFocusChangedEventArgs e)
    {
        _editing = true;
        UpdateStrip();
        ShowAddress();
        if (!_staged) { _staged = true; Stage(true); }
    }

    void OnAddressLostFocus(object sender, KeyboardFocusChangedEventArgs e)
    {
        EndInput();
        Address.Text = _active?.Url ?? "";
    }

    void OnSuggestClick(object sender, MouseButtonEventArgs e)
    {
        if (e.OriginalSource is DependencyObject o && FindParent<Button>(o) != null) return; // the row's ✕ (OnForgetClick)
        Commit(((FrameworkElement)sender).DataContext as Suggestion);
        e.Handled = true;
    }

    void OnDeactivated(object? sender, EventArgs e)
    {
        Suggest.IsOpen = false;
        Toast.IsOpen = false; // popups are their own windows: don't leave them floating over other apps
        HideAsk();
        HideStoreBar();
        if (_revealed) { _revealed = false; UpdateStrip(); }
        _keyPoll.Stop();
        ShowNumbers(false);
    }

    void OnAddressKey(object sender, KeyEventArgs e)
    {
        switch (e.Key)
        {
            case Key.Enter:
                Commit(SuggestList.SelectedItem as Suggestion);
                break;
            case Key.Escape:
                EndInput();
                Address.Text = _active?.Url ?? "";
                if (_active?.View is { } v) v.Focus(); else Keyboard.ClearFocus();
                break;
            case Key.Down when Suggest.IsOpen:
                SuggestList.SelectedIndex = Math.Min(SuggestList.SelectedIndex + 1, SuggestList.Items.Count - 1);
                SuggestList.ScrollIntoView(SuggestList.SelectedItem);
                break;
            case Key.Up when Suggest.IsOpen:
                SuggestList.SelectedIndex = Math.Max(SuggestList.SelectedIndex - 1, -1);
                break;
            case Key.Delete when Suggest.IsOpen && Keyboard.Modifiers == ModifierKeys.Shift && ForgetSelected():
                break;
            default:
                return;
        }
        e.Handled = true;
    }

    // ---------- shortcuts (Search's ⌘ = Ctrl here) ----------

    // read the real keyboard: modifier state isn't tracked by WPF while a page (another process) has focus
    internal static bool Down(int vk) => (GetAsyncKeyState(vk) & 0x8000) != 0;

    // what each command does; true = handled (false lets the page have the key)
    Dictionary<string, Func<bool>>? _actions;
    static Func<bool> Do(Action a) => () => { a(); return true; };

    Dictionary<string, Func<bool>> Actions() => new()
    {
        ["address"] = Do(() => BeginInput(Mode.Normal)),
        ["back"] = Do(() => { if (Core?.CanGoBack == true) Core.GoBack(); }),
        ["forward"] = Do(() => { if (Core?.CanGoForward == true) Core.GoForward(); }),
        ["history"] = Do(() => BeginInput(Mode.History)),
        ["tab-history"] = Do(ShowTabHistory),
        ["clear-history"] = Do(ShowHistoryMenu),
        ["downloads"] = Do(() => ShowDownloads(_dlPop?.IsOpen != true)),
        ["paste-go"] = Do(PasteAndGo),
        ["copy-url"] = Do(() => { if (_active != null && TryClipboard(() => Clipboard.SetText(_active.Url))) ShowToast("\uE8C8", "Skopiowano adres"); }),
        ["hard-reload"] = Do(() => Cdp("Page.reload", new { ignoreCache = true })),
        ["new-tab"] = Do(() => OpenStart()),
        ["private"] = Do(() => OpenStart(priv: true)),
        ["private-space"] = Do(ToggleIncognito),
        ["assistant"] = Do(ToggleAgent),
        ["tor"] = Do(() => OpenStart(tor: true)),
        ["close"] = Do(() => Close(_active)),
        ["reopen"] = Do(Reopen),
        ["duplicate"] = Do(() => { if (_active is { IsStart: false }) Open(_active.Url, _active.Private, _active.Tor); }),
        ["bookmark"] = Do(() => { if (_active != null) BookmarkTab(_active); }),
        ["find-tab"] = Do(() => BeginInput(Mode.FindTab)),
        ["next-tab"] = Do(() => Cycle(1)),
        ["prev-tab"] = Do(() => Cycle(-1)),
        ["move-left"] = Do(() => MoveTab(-1)),
        ["move-right"] = Do(() => MoveTab(1)),
        ["next-space"] = Do(() => SwitchSpace(1)),
        ["prev-space"] = Do(() => SwitchSpace(-1)),
        ["look"] = Do(NextLook),
        ["layout"] = Do(ToggleLayout),
        ["sidebar"] = Do(() => { if (!S.TopTabs) ToggleIconsOnly(); }),
        ["fold"] = Do(() => { S.Folded = !S.Folded; S.Save(); UpdateStrip(); _layoutKey = LayoutKey(); }),
        ["panel"] = Do(TogglePanel),
        ["split"] = Do(ToggleSplit),
        ["split-next"] = Do(() => FocusPane(1)),
        ["split-prev"] = Do(() => FocusPane(-1)),
        ["fullscreen"] = Do(() =>
        {
            _userFull = !_full;
            SetFullscreen(_userFull);
            if (!_userFull) Run("document.fullscreenElement && document.exitFullscreen()");
        }),
        ["settings"] = Do(() => OpenSettings()),
        ["ask"] = Do(AskAboutCurrent),
        ["shield"] = Do(OpenShield),
        ["reader"] = Do(() => Run(Scripts.Reader)),
        ["dark"] = Do(ToggleDark),
        ["capture"] = Do(StartCapture),
        // PiP needs a user gesture, which ExecuteScript doesn't give; CDP can
        ["pip"] = Do(() => Cdp("Runtime.evaluate", new { expression = Scripts.Pip, userGesture = true, awaitPromise = true })),
        ["hide"] = Do(() => { if (_active != null) { _active.Picking = true; _active.PickingAt = DateTime.Now; Run(Scripts.Picker); } }),
        ["hidden"] = Do(() => ShowHiddenList(_active)),
        ["undo-hide"] = UndoHide, // only right after hiding; otherwise Ctrl+Z is the page's undo
    };

    void OnKey(object sender, KeyEventArgs e)
    {
        if (Kiosk) return; // no browser shortcuts in a kiosk
        var key = e.Key == Key.System ? e.SystemKey : e.Key;
        bool ctrl = Down(0x11), shift = Down(0x10), leftAlt = Down(0xA4), altGr = Down(0xA5);
        if (altGr) return; // AltGr (ą, ł, ń… on Polish keyboards) arrives as Ctrl+Alt
        // Ctrl+1…9: space N, Alt+1…9: tab N (9 = last); not remappable
        if ((ctrl ^ leftAlt) && !shift && key is >= Key.D1 and <= Key.D9)
        {
            if (ctrl) NthSpace(key - Key.D1); else Nth(key - Key.D1);
            e.Handled = true;
            return;
        }
        if (Commands.Gesture(key, ctrl, shift, leftAlt) is not { } gesture || Commands.Find(gesture) is not { } cmd) return;
        _actions ??= Actions();
        if (_actions.TryGetValue(cmd.Id, out var run) && run()) e.Handled = true;
    }

    void PasteAndGo()
    {
        string text = "";
        TryClipboard(() => text = Clipboard.GetText());
        if (Omnibox.Resolve(text, TorPrefix) is not { } url) { ShowToast("", "Schowek jest pusty", shake: true); return; }
        if (_active == null) Open(url); else if (_active.IsStart) GoFromStart(url); else Go(_active, url);
    }

    // a search in a Tor tab goes to DuckDuckGo's onion address, wherever it was typed; null = your search engine
    string? TorPrefix => _active is { Tor: true } || _active is { IsStart: true } && _wantTor ? Settings.TorSearch : null;

    static bool TryClipboard(Action a)
    {
        try { a(); return true; }
        catch (COMException) { return false; } // clipboard held by another app; the user can retry
    }
}
