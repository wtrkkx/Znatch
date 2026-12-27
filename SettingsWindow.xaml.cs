using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace Znatch;

public sealed class PanelToggle(PanelDef def, bool on)
{
    public PanelDef Def { get; } = def;
    public bool On { get; set; } = on;
}

// Settings as a popup over the browser (like Search's page preview): dimmed backdrop, a card that springs in,
// section tabs across the top with a gliding indicator.
public partial class SettingsWindow : Window
{
    readonly Action _changed;
    bool _ready;
    bool _closing;

    public SettingsWindow(Window owner, Action changed, string? page = null)
    {
        _changed = changed;
        Owner = owner;
        InitializeComponent();
        CoverOwner();
        // the card always fits the window it covers, close button included
        // one size for every category: switching never makes the card jump
        CardBox.Width = Math.Min(920, Width - 24);
        CardBox.Height = Math.Max(200, Math.Min(720, Height - (Height > 520 ? 80 : 24)));

        var s = Settings.Current;
        Layout.SelectedIndex = s.LayoutIndex;
        LookList.ItemsSource = Look.All;
        LookList.SelectedItem = Look.Current;
        LookNote.Text = $"A: pasek z adresem nad stroną. C: osobne karty, adres w pasku bocznym. Przełącz A i C: {(Commands.KeyOf("look") is { Length: > 0 } k ? k : "bez skrótu")}.";
        var themes = new ListCollectionView(App.Themes.ToList());
        themes.GroupDescriptions.Add(new PropertyGroupDescription("Value.Group"));
        Theme.ItemsSource = themes;
        Theme.SelectedItem = App.Themes.FirstOrDefault(p => p.Key == s.Theme, App.Themes.First());
        var engines = new ListCollectionView(Settings.Engines.ToList());
        engines.GroupDescriptions.Add(new PropertyGroupDescription(nameof(EngineDef.Group)));
        Engine.ItemsSource = engines;
        Engine.SelectedItem = Settings.EngineByName(s.Engine);
        AdBlockBox.IsChecked = s.AdBlock;
        AdInfo.Text = $"EasyList: {AdBlock.AdCount:N0} domen reklamowych, odświeżane co tydzień";
        TrackingBox.IsChecked = s.AntiTracking;
        UpdateBox.IsChecked = s.UpdateCheck;
        MaskBox.IsChecked = s.AutoMask;
        CookieBox.IsChecked = s.HideCookies;
        CookieInfo.Text = $"Znatch sam klika „odrzuć”, a okna bez takiego przycisku ukrywa. Nigdy nie klika „akceptuj”. EasyList Cookie: {Cookies.Count:N0} reguł";
        TrackInfo.Text = $"EasyPrivacy: {AdBlock.TrackerCount:N0} domen śledzących · usuwa znaczniki z linków (utm, fbclid, gclid…) · wysyła „nie śledź” (GPC)";
        RefreshPanels();
        OptionList.ItemsSource = SharedUi.Options();
        var imports = SharedUi.Imports();
        ImportList.ItemsSource = imports;
        ImportEmpty.Visibility = imports.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        SharedUi.Wire(this, changed); // customization switches and import buttons
        var keys = new ListCollectionView(Commands.All);
        keys.GroupDescriptions.Add(new PropertyGroupDescription(nameof(Command.Group)));
        KeyList.ItemsSource = keys;
        LoadAi();
        ShowDefault();
        ShowUpdate();
        _ready = true;

        if (page == "panels") TabPanels.IsChecked = true;
        else if (page == "privacy") TabPrivacy.IsChecked = true;
        else if (page == "ai") TabAi.IsChecked = true;
    }

    // the popup covers the browser window exactly, wherever and however big it is
    void CoverOwner()
    {
        var r = WindowRect.Of(Owner);
        Left = r.Left; Top = r.Top; Width = r.Width; Height = r.Height;
    }

    void OnLoaded(object sender, RoutedEventArgs e)
    {
        // backdrop fades, the card springs up from slightly smaller and lower
        Backdrop.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 0.5, Ms(220)));
        var g = (TransformGroup)CardBox.RenderTransform;
        var spring = new LookEase { Amplitude = 0.4, EasingMode = EasingMode.EaseOut };
        var pop = new DoubleAnimation(0.92, 1, Ms(380)) { EasingFunction = spring };
        ((ScaleTransform)g.Children[0]).BeginAnimation(ScaleTransform.ScaleXProperty, pop);
        ((ScaleTransform)g.Children[0]).BeginAnimation(ScaleTransform.ScaleYProperty, pop);
        ((TranslateTransform)g.Children[1]).BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(24, 0, Ms(380)) { EasingFunction = spring });
        CardBox.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, Ms(180)));
        MoveIndicator(animate: false);
        Tabs.SizeChanged += (_, s) => { if (s.HeightChanged) MoveIndicator(animate: true); }; // another look, other rows
        Tor.FindPortAsync().ContinueWith(t => Dispatcher.Invoke(() => ShowTor(t.Result)));
    }

    static Duration Ms(int ms) => new(TimeSpan.FromMilliseconds(ms));

    void CloseAnimated()
    {
        if (_closing) return;
        _closing = true;
        StopRecording(); // the command list outlives this window
        var g = (TransformGroup)CardBox.RenderTransform;
        var shrink = new DoubleAnimation(0.96, Ms(150)) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseIn } };
        ((ScaleTransform)g.Children[0]).BeginAnimation(ScaleTransform.ScaleXProperty, shrink);
        ((ScaleTransform)g.Children[0]).BeginAnimation(ScaleTransform.ScaleYProperty, shrink);
        Backdrop.BeginAnimation(OpacityProperty, new DoubleAnimation(0, Ms(160)));
        var fade = new DoubleAnimation(0, Ms(150));
        fade.Completed += (_, _) => Close();
        CardBox.BeginAnimation(OpacityProperty, fade);
    }

    void OnCloseClick(object sender, RoutedEventArgs e) => CloseAnimated();
    void OnBackdropClick(object sender, MouseButtonEventArgs e) => CloseAnimated();

    void OnKey(object sender, KeyEventArgs e)
    {
        if (_recording != null && Keyboard.FocusedElement == _recordBtn) { RecordKey(e); return; }
        if (e.Key != Key.Escape) return;
        if (Sheet.IsVisible) { HideSheet(); e.Handled = true; return; }
        CloseAnimated();
        e.Handled = true;
    }

    // ---------- shortcuts ----------

    Command? _recording;
    Button? _recordBtn;

    // listening lasts while its button has the keyboard: click or tab elsewhere and it stops
    void OnKeyRecord(object sender, RoutedEventArgs e)
    {
        if (((FrameworkElement)sender).DataContext is not Command c) return;
        StopRecording();
        _recording = c;
        _recordBtn = (Button)sender;
        _recordBtn.Focus();
        _recordBtn.LostKeyboardFocus += OnRecordFocusLost;
        c.Recording = true;
        Note(null);
    }

    void OnRecordFocusLost(object sender, KeyboardFocusChangedEventArgs e) => StopRecording();

    void StopRecording()
    {
        if (_recordBtn != null) _recordBtn.LostKeyboardFocus -= OnRecordFocusLost;
        if (_recording != null) _recording.Recording = false;
        _recording = null;
        _recordBtn = null;
    }

    void OnKeyReset(object sender, RoutedEventArgs e)
    {
        if (((FrameworkElement)sender).DataContext is not Command c) return;
        Commands.Reset(c);
        Settings.Current.Save();
        Note($"{c.Label}: domyślny skrót");
    }

    // the next key combination becomes the command's shortcut
    void RecordKey(KeyEventArgs e)
    {
        var c = _recording!;
        var key = e.Key == Key.System ? e.SystemKey : e.Key;
        e.Handled = true;
        if (key == Key.Escape) { Stop(); return; }
        // the same keys the browser reads: physical state, left Alt only (AltGr types letters like ą, ł)
        if (Commands.Down(0xA5)) { Note("AltGr pisze znaki (ą, ł…) — użyj lewego Alt"); return; }
        if (key == Key.Back && !Commands.Down(0x11) && !Commands.Down(0x10) && !Commands.Down(0xA4))
        {
            Settings.Current.Keys[c.Id] = [];
            Settings.Current.Save();
            Stop();
            Note($"{c.Label}: bez skrótu");
            return;
        }
        if (Commands.Gesture(key, Commands.Down(0x11), Commands.Down(0x10), Commands.Down(0xA4)) is not { } g)
            return; // a modifier on its own: keep listening
        if (!Commands.Valid(g)) { Note("Skrót potrzebuje Ctrl albo Alt (albo klawisza F1–F24)"); return; }
        if (g is "Ctrl+1" or "Ctrl+2" or "Ctrl+3" or "Ctrl+4" or "Ctrl+5" or "Ctrl+6" or "Ctrl+7" or "Ctrl+8" or "Ctrl+9")
        { Note("Ctrl+1–9 przełącza przestrzenie i zostaje"); return; }
        var lost = Commands.Assign(c, g);
        Settings.Current.Save();
        Stop();
        Note(lost != null ? $"{g} → {c.Label} (zabrany z: {lost.Label})" : $"{g} → {c.Label}");

        void Stop() => StopRecording();
    }

    void Note(string? text)
    {
        KeyNote.Text = text ?? "";
        KeyNote.Visibility = text == null ? Visibility.Collapsed : Visibility.Visible;
    }

    // ---------- section tabs ----------

    void OnTab(object sender, RoutedEventArgs e)
    {
        if (Pages == null) return; // during InitializeComponent
        var pages = new FrameworkElement[] { PageLook, PageSearch, PagePanels, PageCustom, PagePrivacy, PageAi, PageKeys };
        var tabs = new[] { TabLook, TabSearch, TabPanels, TabCustom, TabPrivacy, TabAi, TabKeys };
        int i = Array.IndexOf(tabs, sender);
        if (i < 0) return;
        for (int k = 0; k < pages.Length; k++)
            if (k != i) pages[k].Visibility = Visibility.Collapsed;
        var page = pages[i];
        page.Visibility = Visibility.Visible;
        // pose to pose: the new page rises in from the direction you moved, softly blurred into focus
        var tr = new TranslateTransform();
        page.RenderTransform = tr;
        var glide = new CubicEase { EasingMode = EasingMode.EaseOut };
        tr.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(i > _page ? 14 : -14, 0, Ms(320)) { EasingFunction = glide });
        page.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, Ms(240)));
        var blur = new System.Windows.Media.Effects.BlurEffect { Radius = 6 };
        page.Effect = blur;
        var unblur = new DoubleAnimation(6, 0, Ms(260)) { EasingFunction = glide };
        unblur.Completed += (_, _) => page.Effect = null; // a blur left on would cost every frame
        blur.BeginAnimation(System.Windows.Media.Effects.BlurEffect.RadiusProperty, unblur);
        _page = i;
        PageAdd.Visibility = page == PageLook || page == PagePanels || page == PageAi ? Visibility.Visible : Visibility.Collapsed;
        MoveIndicator(animate: IsLoaded);
    }

    int _page;

    void MoveIndicator(bool animate)
    {
        var tabs = new[] { TabLook, TabSearch, TabPanels, TabCustom, TabPrivacy, TabAi, TabKeys };
        var tab = tabs[_page];
        Tabs.UpdateLayout(); // the chosen tab just turned SemiBold and got wider
        if (tab.ActualHeight < 1) { Dispatcher.InvokeAsync(() => MoveIndicator(false), System.Windows.Threading.DispatcherPriority.Loaded); return; }
        double y = tab.TranslatePoint(new Point(), Tabs).Y;
        var tr = (TranslateTransform)TabInd.RenderTransform;
        var ease = new LookEase { Amplitude = 0.25, EasingMode = EasingMode.EaseOut };
        if (!animate) { TabInd.Height = tab.ActualHeight; tr.Y = y; return; }
        TabInd.BeginAnimation(HeightProperty, new DoubleAnimation(tab.ActualHeight, Ms(320)) { EasingFunction = ease });
        tr.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(y, Ms(320)) { EasingFunction = ease });
    }

    // ---------- values ----------

    void OnChanged(object sender, RoutedEventArgs e)
    {
        if (!_ready) return;
        var s = Settings.Current;
        if (sender == Layout) s.SetLayout(Layout.SelectedIndex); // other controls must not reset Folded
        if (LookList.SelectedItem is Look look) s.Look = look.Id;
        var before = s.Theme;
        if (Theme.SelectedItem is KeyValuePair<string, ThemeDef> t) s.Theme = t.Key;
        if (Engine.SelectedItem is EngineDef en) s.Engine = en.Name;
        s.AdBlock = AdBlockBox.IsChecked == true;
        s.AntiTracking = TrackingBox.IsChecked == true;
        s.UpdateCheck = UpdateBox.IsChecked == true;
        s.AutoMask = MaskBox.IsChecked == true;
        s.HideCookies = CookieBox.IsChecked == true;
        s.Save();
        _changed();
        if (s.Theme != before) RefreshLogos();
    }

    // near-black brand marks (OpenAI, X…) are drawn in the text colour: redraw them for the new theme
    void RefreshLogos()
    {
        ((ListCollectionView)Engine.ItemsSource).Refresh();
        RefreshPanels();
    }

    // ---------- assistant ----------

    void LoadAi()
    {
        var s = Settings.Current;
        AiModel.Content ??= Znatch.Agents.ZntchConfig.ModelCard();
        AiPermissions.Content ??= Znatch.Agents.ZntchConfig.PermissionsCard();
        AiAgents.Content ??= Znatch.Agents.ZntchConfig.AgentsCard();
        AiMcp.Content ??= Znatch.Agents.ZntchConfig.McpCard();
        AiMemory.Content ??= Znatch.Agents.ZntchConfig.MemoryCard();
        AiBox.IsChecked = s.AiEnabled;
        AgentNameBox.Text = s.AgentName;
        AgentStyleBox.Text = s.AgentStyle;
        AgentFaceBox.Content = Znatch.Agents.AgentFace.Make(30);
        LimitBox.Text = s.AgentDailyLimitUsd.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture);
        double spent = Znatch.Agents.Usage.Spent();
        SpentText.Text = $"wydano {spent:0.000} $, zostało {Math.Max(0, s.AgentDailyLimitUsd - spent):0.00} $";
        KeyState.Text = Secrets.Has(Secrets.ApiKey) ? "Klucz jest w Menedżerze poświadczeń Windows (zaszyfrowany, nigdy w pliku)." : "Brak klucza. Weź go z platform.claude.com → API Keys.";
        CdpBox.IsChecked = s.CdpEnabled;
        CdpInfo.Text = s.CdpEnabled && MainWindow.CdpPort > 0
            ? $"Działa tylko na tym komputerze: http://127.0.0.1:{MainWindow.CdpPort} (Playwright: chromium.connectOverCDP). Port losowy, zmienia się przy każdym starcie. Chromium nie ma tu tokenu: póki to włączone, programy na tym komputerze mogą sterować przeglądarką i czytać jej ciasteczka."
            : s.CdpEnabled ? "Zadziała po ponownym uruchomieniu Znatch." : "Wyłączone. Włączone działa tylko na 127.0.0.1, na losowym porcie.";
    }

    void OnAgentPicture(object sender, RoutedEventArgs e)
    {
        if (Znatch.Agents.AgentFace.Pick(this) is not { } path) return;
        if (Znatch.Agents.AgentFace.Load(path) is not { } img || !Znatch.Agents.AgentFace.Save(img)) { KeyState.Text = "Nie udało się wczytać tego obrazu."; return; }
        Settings.Current.AgentPictureOwn = true; // yours: it doesn't redraw it without asking
        Settings.Current.Save();
        AgentFaceBox.Content = Znatch.Agents.AgentFace.Make(30);
        Znatch.Agents.ZntchChat.Instance?.RefreshFace();
    }

    void OnAgentPictureRemove(object sender, RoutedEventArgs e)
    {
        Settings.Current.AgentHasPicture = Settings.Current.AgentPictureOwn = false;
        Settings.Current.Save();
        try { System.IO.File.Delete(Znatch.Agents.AgentFace.File); } catch (System.IO.IOException) { }
        AgentFaceBox.Content = Znatch.Agents.AgentFace.Make(30);
        Znatch.Agents.ZntchChat.Instance?.RefreshFace();
    }

    void OnAiChanged(object sender, RoutedEventArgs e)
    {
        if (!_ready) return;
        var s = Settings.Current;
        bool cdpBefore = s.CdpEnabled;
        s.AiEnabled = AiBox.IsChecked == true;
        var nameBefore = s.AgentName;
        s.AgentName = AgentNameBox.Text.Trim() is { Length: > 0 } n ? n : "ZntchAI";
        if (s.AgentName != nameBefore) Znatch.Agents.ZntchChat.Instance?.RefreshFace();
        if (AgentStyleBox.Text.Trim() is var style && style != s.AgentStyle) { s.AgentStyle = style.Length > 600 ? style[..600] : style; Znatch.Agents.ZntchBrain.ForgetLoop(); }
        if (double.TryParse(LimitBox.Text.Replace(',', '.'), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var lim)
            && Math.Clamp(lim, 0, 100_000) is var credits && Math.Abs(credits - s.AgentDailyLimitUsd) > 0.0001)
        {
            s.AgentDailyLimitUsd = credits;
            Znatch.Agents.Usage.Reset(); // new credits entered (e.g. topped up): count from zero again
        }
        s.CdpEnabled = CdpBox.IsChecked == true;
        s.Save();
        LoadAi();
        if (s.CdpEnabled != cdpBefore) CdpInfo.Text = "Zadziała po ponownym uruchomieniu Znatch.";
        _changed();
    }

    void OnSaveKey(object sender, RoutedEventArgs e)
    {
        var k = KeyBox.Password.Trim();
        KeyBox.Clear();
        if (!k.StartsWith("sk-ant-")) { KeyState.Text = "To nie wygląda na klucz Claude (zaczyna się od sk-ant-)."; return; }
        KeyState.Text = Secrets.Set(Secrets.ApiKey, k) ? "Zapisano w Menedżerze poświadczeń Windows." : "Nie udało się zapisać klucza.";
    }

    void OnDeleteKey(object sender, RoutedEventArgs e)
    {
        Secrets.Delete(Secrets.ApiKey);
        LoadAi();
    }

    void OnRestoreBackup(object sender, RoutedEventArgs e)
    {
        var m = new ContextMenu { PlacementTarget = (UIElement)sender };
        var copies = Backup.List();
        if (copies.Count == 0) m.Items.Add(new MenuItem { Header = "Brak kopii (powstają przed każdą aktualizacją)", IsEnabled = false });
        foreach (var c in copies)
        {
            var mi = new MenuItem { Header = $"{c.At:d MMM yyyy HH:mm} · {c.Name}" };
            mi.Click += (_, _) =>
            {
                Backup.Restore(c); // applied on the next start, before anything reads the files
                App.Restart();
            };
            m.Items.Add(mi);
        }
        m.IsOpen = true;
    }

    // ---------- default browser: only the user may choose it in Windows, so this opens Znatch's page in Default apps ----------

    [System.Runtime.InteropServices.DllImport("shell32.dll")] static extern void SHChangeNotify(int e, uint f, IntPtr a, IntPtr b);

    // Newer Windows 11 keeps the choice in UserChoiceLatest\ProgId and leaves the old UserChoice stale.
    internal static string? Chosen(string key)
    {
        using var latest = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(key + @"\UserChoiceLatest\ProgId");
        if (latest?.GetValue("ProgId") is string p && p.Length > 0) return p;
        using var old = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(key + @"\UserChoice");
        return old?.GetValue("ProgId") as string;
    }

    const string UrlKey = @"Software\Microsoft\Windows\Shell\Associations\UrlAssociations\https", HtmlKey = @"Software\Microsoft\Windows\CurrentVersion\Explorer\FileExts\.html";
    internal static bool IsDefault() => Chosen(UrlKey) == "ZnatchURL";

    void ShowDefault()
    {
        bool links = IsDefault(), files = Chosen(HtmlKey) == "ZnatchHTML";
        DefaultState.Text = links && files ? "Znatch jest domyślną przeglądarką: linki i pliki .html z innych programów otwierają się tutaj."
                          : links ? "Linki otwierają się tutaj, ale pliki .html nadal w innym programie. W Windows kliknij „Ustaw domyślną” na górze strony Znatch."
                          : "Linki z innych programów (poczta, Discord, dokumenty) otwierają się teraz w innej przeglądarce. W oknie Windows kliknij „Ustaw domyślną” na samej górze.";
        DefaultBtn.Visibility = links && files ? Visibility.Collapsed : Visibility.Visible;
    }

    // Windows Settings (Default apps) leaves out browsers registered only for one user: the installer's per-user keys
    // are not enough to be chosen there. So the same registration also goes under HKLM, once, with the admin's OK.
    // shortcut: the uninstaller (per-user) can't remove these HKLM keys; upgrade to an all-users install if that matters.
    internal static (string Key, string Name, string Value)[] MachineKeys(string exe)
    {
        const string c = @"Software\Clients\StartMenuInternet\Znatch";
        return
        [
            (@"Software\Classes\ZnatchURL", "", "Znatch URL"), (@"Software\Classes\ZnatchURL", "FriendlyTypeName", "Znatch URL"), (@"Software\Classes\ZnatchURL", "URL Protocol", ""),
            (@"Software\Classes\ZnatchURL\DefaultIcon", "", exe + ",0"), (@"Software\Classes\ZnatchURL\shell\open\command", "", $"\"{exe}\" \"%1\""),
            (@"Software\Classes\ZnatchHTML", "", "Dokument Znatch"), (@"Software\Classes\ZnatchHTML", "FriendlyTypeName", "Dokument Znatch"),
            (@"Software\Classes\ZnatchHTML\DefaultIcon", "", exe + ",0"), (@"Software\Classes\ZnatchHTML\shell\open\command", "", $"\"{exe}\" \"%1\""),
            (c, "", "Znatch"), (c + @"\DefaultIcon", "", exe + ",0"), (c + @"\shell\open\command", "", $"\"{exe}\""),
            (c + @"\Capabilities", "ApplicationName", "Znatch"), (c + @"\Capabilities", "ApplicationDescription", "Mała, szybka, cicha przeglądarka"),
            (c + @"\Capabilities", "ApplicationIcon", exe + ",0"), (c + @"\Capabilities\StartMenu", "StartMenuInternet", "Znatch"),
            (c + @"\Capabilities\URLAssociations", "http", "ZnatchURL"), (c + @"\Capabilities\URLAssociations", "https", "ZnatchURL"),
            (c + @"\Capabilities\FileAssociations", ".htm", "ZnatchHTML"), (c + @"\Capabilities\FileAssociations", ".html", "ZnatchHTML"),
            (c + @"\Capabilities\FileAssociations", ".xhtml", "ZnatchHTML"), (c + @"\Capabilities\FileAssociations", ".shtml", "ZnatchHTML"),
            (c + @"\Capabilities\FileAssociations", ".svg", "ZnatchHTML"), (c + @"\Capabilities\FileAssociations", ".pdf", "ZnatchHTML"),
            (@"Software\RegisteredApplications", "Znatch", c + @"\Capabilities"),
        ];
    }

    // "Znatch.exe --register-browser", started elevated by the button below
    internal static int RegisterForAll()
    {
        try
        {
            foreach (var (key, name, value) in MachineKeys(Environment.ProcessPath!))
            {
                using var k = Microsoft.Win32.Registry.LocalMachine.CreateSubKey(key);
                k.SetValue(name, value);
            }
            SHChangeNotify(0x08000000 /*SHCNE_ASSOCCHANGED*/, 0, IntPtr.Zero, IntPtr.Zero);
            return 0;
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or System.Security.SecurityException or System.IO.IOException) { return 1; }
    }

    // registered for the whole PC, and for this very Znatch.exe (not an older install somewhere else)
    static bool RegisteredForAll()
    {
        using var k = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(@"Software\Clients\StartMenuInternet\Znatch\shell\open\command");
        return k?.GetValue("") as string == $"\"{Environment.ProcessPath}\"";
    }

    async void OnMakeDefault(object sender, RoutedEventArgs e)
    {
        if (!RegisteredForAll())
        {
            try
            {
                using var p = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(Environment.ProcessPath!, "--register-browser") { UseShellExecute = true, Verb = "runas" });
                if (p != null) await p.WaitForExitAsync();
            }
            catch (System.ComponentModel.Win32Exception) { } // the admin prompt was declined: Settings may still not list Znatch
        }
        // Windows 11 opens Znatch's own page there: one click on "Ustaw domyślną". The nudge first, or Settings may keep an old list.
        SHChangeNotify(0x08000000 /*SHCNE_ASSOCCHANGED*/, 0, IntPtr.Zero, IntPtr.Zero);
        var page = RegisteredForAll() ? "registeredAppMachine=Znatch" : "registeredAppUser=Znatch";
        try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("ms-settings:defaultapps?" + page) { UseShellExecute = true }); }
        catch (System.ComponentModel.Win32Exception) { }
        Activated -= OnBackFromWindows;
        Activated += OnBackFromWindows;
    }

    void OnBackFromWindows(object? sender, EventArgs e) => ShowDefault(); // back from Windows Settings: show the new state

    void OnExportSettings(object sender, RoutedEventArgs e)
    {
        var d = new Microsoft.Win32.SaveFileDialog { FileName = $"znatch-{DateTime.Now:yyyy-MM-dd}.json", Filter = "Ustawienia Znatch|*.json" };
        if (d.ShowDialog(this) != true) return;
        try { SettingsFile.Export(d.FileName); CopyNote.Text = "Zapisano."; }
        catch (Exception ex) when (ex is System.IO.IOException or UnauthorizedAccessException) { CopyNote.Text = "Nie udało się zapisać pliku."; }
    }

    void OnImportSettings(object sender, RoutedEventArgs e)
    {
        var d = new Microsoft.Win32.OpenFileDialog { Filter = "Ustawienia Znatch|*.json" };
        if (d.ShowDialog(this) != true) return;
        try { SettingsFile.Import(d.FileName); }
        catch (Exception ex) when (ex is System.Text.Json.JsonException or System.IO.IOException or UnauthorizedAccessException or NotSupportedException)
        {
            CopyNote.Text = "To nie jest plik ustawień Znatch.";
            return;
        }
        // layout, spaces and keys are read at start: Znatch starts again with them (tabs come back)
        App.Restart();
    }

    void OnClearHistory(object sender, RoutedEventArgs e)
    {
        if (Owner is MainWindow w) w.HistoryMenu((UIElement)sender, said => Cleared.Text = said).IsOpen = true;
    }

    // ---------- panels ----------

    void RefreshPanels()
    {
        PanelGroups.ItemsSource = SharedUi.PanelGroups();
        CustomList.ItemsSource = Settings.Current.CustomPanels.ToList();
        CustomLabel.Visibility = CustomBox.Visibility = Settings.Current.CustomPanels.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    void OnPanelToggle(object sender, RoutedEventArgs e) => SharedUi.TogglePanel(sender, _changed);

    // ---------- the "+" in the top corner ----------

    void OnPageAdd(object sender, RoutedEventArgs e)
    {
        var m = new ContextMenu { PlacementTarget = PageAdd, Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom };
        if (_page == 0) m.Items.Add(FormItem("Własny motyw", "\uE790", ThemeForm));
        else if (_page == 2) m.Items.Add(FormItem("Własny panel", "\uE8A9", PanelForm));
        else
        {
            m.Items.Add(new MenuItem { Header = "Własny konektor", Icon = "\uE71B", Command = null });
            ((MenuItem)m.Items[^1]).Click += (_, _) => { Znatch.Agents.ZntchConfig.AddConnector?.Invoke(); AiMcp.BringIntoView(); };
            m.Items.Add(new MenuItem { Header = "Serwer lokalny (zaawansowane)", Icon = "\uE756" });
            ((MenuItem)m.Items[^1]).Click += (_, _) => { Znatch.Agents.ZntchConfig.AddLocalServer?.Invoke(); AiMcp.BringIntoView(); };
            m.Items.Add(new MenuItem { Header = "Własny agent", Icon = "\uE99A" });
            ((MenuItem)m.Items[^1]).Click += (_, _) => { Znatch.Agents.ZntchConfig.AddAgent?.Invoke(); AiAgents.BringIntoView(); };
            m.Items.Add(FormItem("Notatka w pamięci", "\uE8F1", MemoryForm));
        }
        m.IsOpen = true;
    }

    // a menu item that opens its form in a small floating card over settings
    // (inside the menu it flashed: the menu closed as soon as the item it was clicked on went away)
    MenuItem FormItem(string title, string glyph, Func<Action, FrameworkElement> form)
    {
        var mi = new MenuItem { Header = title, Icon = glyph };
        mi.Click += (_, _) => ShowSheet(title, glyph, form);
        return mi;
    }

    internal void ShowSheet(string title, string glyph, Func<Action, FrameworkElement> form)
    {
        SheetTitle.Text = title;
        SheetGlyph.Text = glyph;
        SheetBody.Content = form(HideSheet);
        Sheet.Visibility = Visibility.Visible;
        var pop = new DoubleAnimation(0.94, 1, Ms(260)) { EasingFunction = new LookEase { Amplitude = 0.35, EasingMode = EasingMode.EaseOut } };
        var scale = (ScaleTransform)SheetCard.RenderTransform;
        scale.BeginAnimation(ScaleTransform.ScaleXProperty, pop);
        scale.BeginAnimation(ScaleTransform.ScaleYProperty, pop);
        Sheet.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, Ms(160)));
    }

    void HideSheet()
    {
        var fade = new DoubleAnimation(0, Ms(120));
        fade.Completed += (_, _) => { if (Sheet.Opacity == 0) { Sheet.Visibility = Visibility.Collapsed; SheetBody.Content = null; } };
        Sheet.BeginAnimation(OpacityProperty, fade);
    }

    void OnSheetShade(object sender, MouseButtonEventArgs e) => HideSheet();
    void OnSheetClose(object sender, RoutedEventArgs e) => HideSheet();

    static TextBox Field(StackPanel into, string label, string hint)
    {
        into.Children.Add(new TextBlock { Text = label, FontSize = 11.5, Opacity = 0.7, Margin = new Thickness(0, 6, 0, 3) });
        var box = new TextBox { ToolTip = hint };
        System.Windows.Automation.AutomationProperties.SetName(box, label);
        into.Children.Add(box);
        return box;
    }

    // a note you write yourself: ZntchAI sees it in every conversation
    FrameworkElement MemoryForm(Action close)
    {
        var stack = new StackPanel();
        var note = Field(stack, "Co ZntchAI ma pamiętać", "np. Mieszkam w Krakowie, ceny podawaj w zł");
        note.TextWrapping = TextWrapping.Wrap;
        note.AcceptsReturn = false;
        note.MinHeight = 54;
        var add = new Button { Content = "Zapamiętaj", Style = (Style)FindResource("Btn"), Margin = new Thickness(0, 10, 0, 0), HorizontalAlignment = HorizontalAlignment.Left };
        void Save()
        {
            var t = note.Text.Trim().Replace("\r", " ").Replace("\n", " ");
            if (t.Length == 0) return;
            Znatch.Agents.Memory.Write("- " + t.TrimStart('-', '*', ' '), append: true);
            Znatch.Agents.ZntchBrain.ForgetLoop(); // the next message already knows it
            Znatch.Agents.ZntchConfig.RefreshMemory?.Invoke();
            close();
            AiMemory.BringIntoView();
        }
        add.Click += (_, _) => Save();
        note.KeyDown += (_, e) => { if (e.Key == System.Windows.Input.Key.Enter) { e.Handled = true; Save(); } };
        stack.Children.Add(add);
        Dispatcher.InvokeAsync(() => note.Focus(), System.Windows.Threading.DispatcherPriority.Input);
        return stack;
    }

    internal FrameworkElement PanelForm(Action close)
    {
        var stack = new StackPanel();
        var name = Field(stack, "Nazwa", "np. Notion");
        var url = Field(stack, "Adres", "np. notion.so");
        var error = new TextBlock { FontSize = 11.5, Foreground = Brushes.IndianRed, TextWrapping = TextWrapping.Wrap, MaxWidth = 260 };
        var add = new Button { Content = "Dodaj panel", Style = (Style)FindResource("Btn"), Margin = new Thickness(0, 10, 0, 0), HorizontalAlignment = HorizontalAlignment.Left };
        void Add() { if (AddPanel(name.Text, url.Text) is { } err) error.Text = err; else close(); }
        add.Click += (_, _) => Add();
        url.KeyDown += (_, e) => { if (e.Key == Key.Enter) { e.Handled = true; Add(); } };
        stack.Children.Add(error);
        stack.Children.Add(add);
        Dispatcher.InvokeAsync(() => name.Focus(), System.Windows.Threading.DispatcherPriority.Input);
        return stack;
    }

    FrameworkElement ThemeForm(Action close)
    {
        var stack = new StackPanel();
        var name = Field(stack, "Nazwa", "np. Mój fiolet");
        var bg = Field(stack, "Tło (kolor #rrggbb)", "np. #0E0B16");
        var accent = Field(stack, "Akcent (kolor #rrggbb)", "np. #B67CFF");
        bg.Text = "#0E0B16";
        accent.Text = "#B67CFF";
        // a few accents to start from
        var swatches = new WrapPanel { Margin = new Thickness(0, 8, 0, 0), MaxWidth = 260 };
        foreach (var hex in new[] { "#B67CFF", "#7AA2FF", "#3EE6B8", "#FFB86B", "#FF6EC7", "#FF3B5C", "#F5C542", "#E5E7EB" })
        {
            var b = new Border { Width = 24, Height = 24, CornerRadius = new CornerRadius(12), Margin = new Thickness(0, 0, 6, 6), Cursor = System.Windows.Input.Cursors.Hand,
                                 Background = new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex)), ToolTip = hex };
            b.MouseLeftButtonUp += (_, _) => accent.Text = hex;
            swatches.Children.Add(b);
        }
        stack.Children.Add(swatches);
        var preview = new Border { Height = 34, CornerRadius = new CornerRadius(10), Margin = new Thickness(0, 6, 0, 0), BorderThickness = new Thickness(1) };
        var pill = new Border { Width = 70, Height = 10, CornerRadius = new CornerRadius(5), HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(12, 0, 0, 0) };
        preview.Child = pill;
        void Paint()
        {
            if (App.ParseColor(bg.Text) is { } b) preview.Background = new SolidColorBrush(b);
            if (App.ParseColor(accent.Text) is { } a) { pill.Background = new SolidColorBrush(a); preview.BorderBrush = new SolidColorBrush(a); }
        }
        bg.TextChanged += (_, _) => Paint();
        accent.TextChanged += (_, _) => Paint();
        Paint();
        stack.Children.Add(preview);
        var error = new TextBlock { FontSize = 11.5, Foreground = Brushes.IndianRed, TextWrapping = TextWrapping.Wrap, MaxWidth = 260 };
        var save = new Button { Content = "Zapisz i użyj", Style = (Style)FindResource("Btn"), Margin = new Thickness(0, 10, 0, 0), HorizontalAlignment = HorizontalAlignment.Left };
        save.Click += (_, _) =>
        {
            if (name.Text.Trim().Length == 0 || App.ParseColor(bg.Text) == null || App.ParseColor(accent.Text) == null) { error.Text = "Podaj nazwę i dwa kolory, np. #0E0B16 i #B67CFF."; return; }
            var t = new CustomTheme(Guid.NewGuid().ToString("N")[..6], name.Text.Trim(), bg.Text.Trim(), accent.Text.Trim());
            Settings.Current.CustomThemes.Add(t);
            Settings.Current.Theme = "own-" + t.Id;
            Settings.Current.Save();
            App.AddCustomThemes();
            ReloadThemes();
            _changed();
            close();
        };
        stack.Children.Add(error);
        stack.Children.Add(save);
        // your themes can go again
        foreach (var own in Settings.Current.CustomThemes.ToList())
        {
            var del = new Button { Content = $"Usuń „{own.Name}”", Style = (Style)FindResource("Btn"), Margin = new Thickness(0, 6, 0, 0), HorizontalAlignment = HorizontalAlignment.Left };
            del.Click += (_, _) =>
            {
                Settings.Current.CustomThemes.Remove(own);
                if (Settings.Current.Theme == "own-" + own.Id) Settings.Current.Theme = "system";
                Settings.Current.Save();
                App.AddCustomThemes();
                ReloadThemes();
                _changed();
                close();
            };
            stack.Children.Add(del);
        }
        return stack;
    }

    internal void ReloadThemes()
    {
        var key = Settings.Current.Theme;
        var themes = new ListCollectionView(App.Themes.ToList());
        themes.GroupDescriptions.Add(new PropertyGroupDescription("Value.Group"));
        _ready = false; // filling the list isn't you choosing a theme (WPF picks its first item on the way)
        Theme.ItemsSource = themes;
        Theme.SelectedItem = App.Themes.FirstOrDefault(p => p.Key == key, App.Themes.First());
        _ready = true;
    }

    // a custom panel: returns what's wrong, or null when it was added
    string? AddPanel(string nameText, string urlText)
    {
        var name = nameText.Trim();
        // only real web addresses become panels (Postel, within reason: "notion.so" is fine)
        var url = Omnibox.Resolve(urlText, "x:");
        // a real web address with a host (a bare "https://" or one with spaces would crash Navigate later)
        if (name.Length == 0 || url == null || !Uri.TryCreate(url, UriKind.Absolute, out var u)
            || u.Scheme is not ("http" or "https") || u.Host.Length == 0)
            return "Podaj nazwę i adres strony, np. Notion i notion.so";
        // panels are kept by name: two with one name would share one page
        if (Settings.BuiltinPanels.Concat(Settings.Current.CustomPanels).Any(p => p.Name.Equals(name, StringComparison.OrdinalIgnoreCase)))
            return "Panel o tej nazwie już istnieje";
        url = u.AbsoluteUri;
        Settings.Current.CustomPanels.Add(new PanelDef(name, url, name[..Math.Min(2, name.Length)], "Własne"));
        Settings.Current.Save();
        RefreshPanels();
        _changed();
        return null;
    }

    void OnRemovePanel(object sender, RoutedEventArgs e)
    {
        if (((FrameworkElement)sender).DataContext is not PanelDef p) return;
        Settings.Current.CustomPanels.Remove(p);
        Settings.Current.Save();
        RefreshPanels();
        _changed();
    }

    // ---------- Tor ----------

    // ---------- new versions (Updates) ----------

    void ShowUpdate(string? note = null)
    {
        UpdateState.Text = $"Znatch {Backup.Version}. " + (note ?? (Updates.Found is { } r ? $"Jest nowa wersja: {r.Version}." : ""));
        UpdateBtn.Content = Updates.Found != null && Updates.Installed ? "Zainstaluj" : "Sprawdź";
    }

    async void OnUpdate(object sender, RoutedEventArgs e)
    {
        UpdateBtn.IsEnabled = false;
        try
        {
            if (Updates.Found is not { } r || !Updates.Installed)
            {
                ShowUpdate("Sprawdzam…");
                ShowUpdate(await Updates.CheckAsync());
                return;
            }
            var file = await Updates.DownloadAsync(r, p => UpdateState.Text = $"Pobieram Znatch {r.Version}… {p:P0}");
            if (file == null) { ShowUpdate("Pobrany plik nie zgadza się z tym z GitHuba, usunąłem go. Spróbuj jeszcze raz."); return; }
            if (_closing) return; // Settings closed while it was downloading: nothing starts behind your back
            if (MessageBox.Show(this, $"Zainstalować Znatch {r.Version}? Znatch zamknie się i po chwili otworzy znowu z Twoimi kartami.", "Znatch: nowa wersja",
                    MessageBoxButton.OKCancel, MessageBoxImage.Question) != MessageBoxResult.OK) { ShowUpdate(); return; }
            if (Updates.Install(file)) Application.Current.Shutdown();
            else ShowUpdate("Instalator się nie uruchomił.");
        }
        catch (Exception ex) when (ex is System.Net.Http.HttpRequestException or System.IO.IOException or OperationCanceledException or UnauthorizedAccessException)
        {
            ShowUpdate("Nie udało się pobrać nowej wersji. Spróbuj później.");
        }
        finally { UpdateBtn.IsEnabled = true; }
    }

    void OnGitHub(object sender, RoutedEventArgs e)
    {
        if (Owner is MainWindow w) w.OpenTab(Updates.Page);
        Close();
    }

    async void OnCheckTor(object sender, RoutedEventArgs e)
    {
        TorStatus.Text = "Sprawdzam…";
        ShowTor(await Tor.FindPortAsync());
    }

    void ShowTor(int port) => TorStatus.Text = port > 0
        ? $"Tor działa na porcie {port} — możesz otwierać karty Tor."
        : "Nie widzę Tora. Włącz Tor Browser albo usługę tor i kliknij Sprawdź.";
}
