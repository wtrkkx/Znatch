using System.IO;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
using System.Windows.Media.Imaging;
using Microsoft.Web.WebView2.Core;

namespace Znatch;

// Chrome extensions: "Dodaj do Znatch" on Chrome Web Store pages, and the puzzle button with your extensions
// (switch on/off, open the extension's window, its options, remove). They run in the shared profile;
// private, Tor and "fresh" spaces stay without them.
public partial class MainWindow
{
    Popup? _storeBar, _extMenu;
    string? _storeBarFor;

    // ---------- the profile extensions live in ----------

    // any page of the shared profile will do; with none open, a hidden one is made for the job
    async Task<T?> WithMainProfile<T>(Func<CoreWebView2Profile, Task<T>> job)
    {
        var page = MainCore();
        if (page != null) return await job(page.Profile);
        var env = await (_env ??= CreateEnv());
        var ctl = await env.CreateCoreWebView2ControllerAsync(new System.Windows.Interop.WindowInteropHelper(this).Handle);
        try { ctl.IsVisible = false; return await job(ctl.CoreWebView2.Profile); }
        finally { ctl.Close(); }
    }

    // ---------- the bar on a Chrome Web Store page ----------

    void UpdateStoreBar()
    {
        var t = _active;
        var id = t is { Private: false, Tor: false } && IsActive ? Extensions.StoreId(t.Url) : null;
        if (id == null || SpaceById(t!.Space)?.ProfileName != null) { HideStoreBar(); return; }
        if (_storeBar is { IsOpen: true } && _storeBarFor == id) return;
        _storeBarFor = id;
        bool have = S.ExtensionFolders.ContainsValue(Path.Combine(Extensions.Dir, id));
        ShowStoreBar(have ? "To rozszerzenie jest już w Znatch" : "Dodaj to rozszerzenie do Znatch",
                     have ? "Znajdziesz je pod przyciskiem z puzzlem" : "Pobierzemy je ze sklepu Chrome i pokażemy, o co prosi",
                     have ? null : ("Dodaj do Znatch", () => InstallFromStore(id)));
    }

    void HideStoreBar()
    {
        if (_storeBar != null) _storeBar.IsOpen = false;
        _storeBarFor = null;
    }

    void ShowStoreBar(string title, string note, (string Label, Action Click)? action, (string Label, Action Click)? second = null, IEnumerable<string>? bullets = null)
    {
        var body = new StackPanel();
        var head = new DockPanel();
        var tile = IconTile("");
        DockPanel.SetDock(tile, Dock.Left);
        head.Children.Add(tile);
        var texts = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        texts.Children.Add(new TextBlock { Text = title, FontWeight = FontWeights.SemiBold, FontSize = 13.5, TextWrapping = TextWrapping.Wrap });
        texts.Children.Add(Muted(note));
        head.Children.Add(texts);
        body.Children.Add(head);
        if (bullets != null)
            foreach (var b in bullets)
            {
                var row = new DockPanel { Margin = new Thickness(42, 6, 0, 0) };
                var dot = new TextBlock { Text = "•", Margin = new Thickness(0, 0, 8, 0) };
                dot.SetResourceReference(TextBlock.ForegroundProperty, "ZAccent");
                DockPanel.SetDock(dot, Dock.Left);
                row.Children.Add(dot);
                row.Children.Add(new TextBlock { Text = b, TextWrapping = TextWrapping.Wrap, FontSize = 12.5 });
                body.Children.Add(row);
            }
        if (action != null || second != null)
        {
            var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 14, 0, 0) };
            if (second is { } s2) buttons.Children.Add(PillButton(s2.Label, s2.Click, quiet: true));
            if (action is { } a) buttons.Children.Add(PillButton(a.Label, a.Click));
            body.Children.Add(buttons);
        }
        _storeBar ??= CardPopup(Host, PlacementMode.Relative, 340, staysOpen: true);
        ((Border)_storeBar.Child).Child = body;
        _storeBar.HorizontalOffset = Math.Max(0, Host.ActualWidth - 340 - 24 - 12);
        _storeBar.VerticalOffset = 4;
        bool wasOpen = _storeBar.IsOpen;
        _storeBar.IsOpen = true;
        if (!wasOpen) PopIn((Border)_storeBar.Child);
    }

    async void InstallFromStore(string id)
    {
        ShowStoreBar("Pobieram rozszerzenie…", "Ze sklepu Chrome (clients2.google.com)", null);
        string folder;
        ExtInfo info;
        try
        {
            var env = await (_env ??= CreateEnv());
            folder = await Extensions.DownloadAsync(id, env.BrowserVersionString.Split(' ')[0]);
            info = Extensions.Read(folder);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or IOException or InvalidDataException
                                   or JsonException or UnauthorizedAccessException)
        {
            ShowStoreBar("Nie udało się pobrać rozszerzenia", ex.Message, ("Spróbuj jeszcze raz", () => InstallFromStore(id)));
            return;
        }
        // nothing runs until you say so: name and what it may do, in plain words
        var asks = Extensions.Explain(info.Permissions);
        ShowStoreBar($"Dodać „{info.Name}”?", asks.Count == 0 ? $"Wersja {info.Version} · nie prosi o dostęp do Twoich danych" : $"Wersja {info.Version} · będzie mogło:",
                     ("Dodaj rozszerzenie", () => ConfirmInstall(id, folder, info)),
                     ("Anuluj", () => { TryDelete(folder); UpdateStoreBarAfter(); }), asks);
    }

    async void ConfirmInstall(string id, string folder, ExtInfo info)
    {
        try
        {
            var ext = await WithMainProfile(p => p.AddBrowserExtensionAsync(folder));
            if (ext == null) throw new InvalidOperationException("brak profilu");
            S.ExtensionFolders[ext.Id] = folder;
            S.Save();
            HideStoreBar();
            ShowToast("", $"Dodano „{info.Name}” · przycisk z puzzlem");
        }
        catch (Exception ex) when (ex is COMException or ArgumentException or InvalidOperationException or IOException)
        {
            ShowStoreBar("Znatch nie może uruchomić tego rozszerzenia", ex.Message, null);
        }
    }

    internal Task<CoreWebView2BrowserExtension?> InstallFolder(string folder) => // for the smoke test: the confirmed step alone
        WithMainProfile<CoreWebView2BrowserExtension?>(async p =>
        {
            var ext = await p.AddBrowserExtensionAsync(folder);
            S.ExtensionFolders[ext.Id] = folder;
            return ext;
        });

    void UpdateStoreBarAfter() { _storeBarFor = null; UpdateStoreBar(); }

    // ---------- from a file: a .zip or .crx you have ----------

    void PickExtensionFile()
    {
        if (_extMenu != null) _extMenu.IsOpen = false;
        var dlg = new Microsoft.Win32.OpenFileDialog { Title = "Rozszerzenie z pliku", Filter = "Rozszerzenia Chrome (*.zip;*.crx)|*.zip;*.crx" };
        if (dlg.ShowDialog(this) == true) InstallFromFile(dlg.FileName);
    }

    void InstallFromFile(string file)
    {
        string staging;
        ExtInfo info;
        try { (staging, info) = Extensions.Unpack(file); }
        catch (Exception ex) when (ex is IOException or InvalidDataException or JsonException or UnauthorizedAccessException)
        {
            ShowStoreBar("To nie jest rozszerzenie, które Znatch umie dodać", ex.Message, ("Zamknij", HideStoreBar));
            return;
        }
        // the same question as for the store: nothing runs until you say so
        var asks = Extensions.Explain(info.Permissions);
        var note = $"Z pliku {Path.GetFileName(file)} · wersja {info.Version}";
        ShowStoreBar($"Dodać „{info.Name}”?", asks.Count == 0 ? note + " · nie prosi o dostęp do Twoich danych" : note + " · spoza sklepu, sprawdź, skąd jest · będzie mogło:",
                     ("Dodaj rozszerzenie", async () => { if (await AddFromFile(staging, Extensions.FileFolder(file), info)) { HideStoreBar(); ShowToast("", $"Dodano „{info.Name}” · przycisk z puzzlem"); } }),
                     ("Anuluj", () => { TryDelete(staging); HideStoreBar(); }), asks);
    }

    // after your yes: the older copy from the same file goes, the new one takes its folder and is installed
    internal async Task<bool> AddFromFile(string staging, string folder, ExtInfo info)
    {
        var kept = folder + ".old"; // the version that works, until the new one does
        string? hadId = null;
        try
        {
            TryDelete(kept);
            var have = await WithMainProfile(p => p.GetBrowserExtensionsAsync()) ?? [];
            foreach (var old in have.Where(x => S.ExtensionFolders.TryGetValue(x.Id, out var f) && f == folder))
            {
                await old.RemoveAsync();
                S.ExtensionFolders.Remove(old.Id);
                hadId = old.Id;
            }
            if (Directory.Exists(folder)) Directory.Move(folder, kept);
            Directory.Move(staging, folder);
            var ext = await WithMainProfile(p => p.AddBrowserExtensionAsync(folder)) ?? throw new InvalidOperationException("brak profilu");
            S.ExtensionFolders[ext.Id] = folder;
            S.Save();
            TryDelete(kept);
            return true;
        }
        catch (Exception ex) when (ex is COMException or ArgumentException or InvalidOperationException or IOException or UnauthorizedAccessException)
        {
            TryDelete(staging);
            await PutBack(kept, folder, hadId);
            ShowStoreBar("Znatch nie może uruchomić tego rozszerzenia", ex.Message, ("Zamknij", HideStoreBar));
            return false;
        }
    }

    // the new version didn't start: the one you had comes back
    async Task PutBack(string kept, string folder, string? hadId)
    {
        if (!Directory.Exists(kept)) return;
        try
        {
            TryDelete(folder);
            Directory.Move(kept, folder);
            if (hadId != null && await WithMainProfile(p => p.AddBrowserExtensionAsync(folder)) is { } back) S.ExtensionFolders[back.Id] = folder;
        }
        catch (Exception ex) when (ex is COMException or ArgumentException or InvalidOperationException or IOException or UnauthorizedAccessException) { }
        S.Save();
    }

    // znatch://extensions typed in the address bar: the card, not a page
    internal bool OpensInternal(string url)
    {
        if (!Extensions.IsPage(url)) return false;
        if (_extMenu != null) _extMenu.IsOpen = false;
        Dispatcher.InvokeAsync(OpenExtensions, System.Windows.Threading.DispatcherPriority.Input); // after the address bar lets go of the focus
        return true;
    }

    static void TryDelete(string folder)
    {
        try { if (Directory.Exists(folder)) Directory.Delete(folder, true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }

    // ---------- the puzzle button: your extensions ----------

    void OnExtClick(object sender, RoutedEventArgs e) => OpenExtensions();

    async void OpenExtensions()
    {
        if (_extMenu is { IsOpen: true }) { _extMenu.IsOpen = false; return; }
        IReadOnlyList<CoreWebView2BrowserExtension> list;
        try { list = await WithMainProfile(p => p.GetBrowserExtensionsAsync()) ?? []; }
        catch (Exception ex) when (ex is COMException or InvalidOperationException) { list = []; }

        var body = new StackPanel();
        var head = new DockPanel { Margin = new Thickness(0, 0, 0, 8) };
        var store = PillButton("Chrome Web Store", () => { _extMenu!.IsOpen = false; Open("https://chromewebstore.google.com/"); });
        DockPanel.SetDock(store, Dock.Right);
        head.Children.Add(store);
        var fromFile = PillButton("Z pliku…", PickExtensionFile);
        fromFile.ToolTip = "Rozszerzenie z pliku .zip albo .crx";
        fromFile.Margin = new Thickness(0, 0, 6, 0);
        DockPanel.SetDock(fromFile, Dock.Right);
        head.Children.Add(fromFile);
        head.Children.Add(new TextBlock { Text = "Rozszerzenia", Style = (Style)FindResource("Heading"), FontSize = Look.Current.Classic ? 24 : 16, VerticalAlignment = VerticalAlignment.Center });
        body.Children.Add(head);
        if (list.Count == 0)
            body.Children.Add(Muted("Nie masz jeszcze rozszerzeń. Otwórz Chrome Web Store, wybierz rozszerzenie i kliknij „Dodaj do Znatch”."));
        foreach (var ext in list.OrderBy(x => x.Name))
        {
            var info = S.ExtensionFolders.TryGetValue(ext.Id, out var folder) && File.Exists(Path.Combine(folder, "manifest.json"))
                ? SafeRead(folder) : null;
            var row = new DockPanel { Margin = new Thickness(0, 6, 0, 0) };
            var icon = new Image { Width = 22, Height = 22, Margin = new Thickness(0, 0, 10, 0), VerticalAlignment = VerticalAlignment.Center };
            if (info?.Icon is { } path && File.Exists(path)) icon.Source = LoadIcon(path);
            // built-in ones (Edge's PDF viewer, clipboard…) bring no icon file: a glyph tile instead
            FrameworkElement mark = icon;
            if (icon.Source == null)
            {
                var glyph = ext.Name.Contains("PDF", StringComparison.OrdinalIgnoreCase) ? ""
                          : ext.Name.Contains("Clipboard", StringComparison.OrdinalIgnoreCase) ? "" : "";
                var tile = new Border { Width = 22, Height = 22, CornerRadius = new CornerRadius(6), Margin = new Thickness(0, 0, 10, 0), VerticalAlignment = VerticalAlignment.Center,
                                        Child = new TextBlock { Text = glyph, FontFamily = (FontFamily)FindResource("Icons"), FontSize = 12, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center } };
                tile.SetResourceReference(Border.BackgroundProperty, "ZField");
                mark = tile;
            }
            DockPanel.SetDock(mark, Dock.Left);
            row.Children.Add(mark);

            var actions = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            var on = new CheckBox { IsChecked = ext.IsEnabled, Style = (Style)FindResource("Switch"), Margin = new Thickness(0), ToolTip = "Włączone" };
            on.Click += async (_, _) => { try { await ext.EnableAsync(on.IsChecked == true); } catch (COMException) { } };
            if (info?.Popup is { } popup)
                actions.Children.Add(IconButton("", "Otwórz", () => { _extMenu!.IsOpen = false; OpenExtensionWindow(ext.Id, popup, ext.Name); }));
            if (info?.Options is { } options)
                actions.Children.Add(IconButton("", "Opcje", () => { _extMenu!.IsOpen = false; Open($"chrome-extension://{ext.Id}/{options.TrimStart('/')}"); }));
            actions.Children.Add(IconButton("", "Usuń", () => RemoveExtension(ext, folder)));
            actions.Children.Add(on);
            DockPanel.SetDock(actions, Dock.Right);
            row.Children.Add(actions);
            row.Children.Add(new TextBlock { Text = ext.Name, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis });
            body.Children.Add(row);
        }
        body.Children.Add(Muted("Działają w zwykłych kartach; w prywatnych, Tor i osobnych przestrzeniach nie."));
        ((TextBlock)body.Children[^1]).Margin = new Thickness(0, 12, 0, 0);

        _extMenu ??= CardPopup(ExtBtn, PlacementMode.Bottom, 360, staysOpen: false);
        // a hidden puzzle button (narrow window, top tabs): the card opens in the middle of the page instead
        _extMenu.PlacementTarget = ExtBtn.IsVisible ? ExtBtn : Host;
        _extMenu.Placement = !ExtBtn.IsVisible ? PlacementMode.Center : S.TopTabs ? PlacementMode.Bottom : PlacementMode.Top;
        ((Border)_extMenu.Child).Child = body;
        _extMenu.IsOpen = true;
        PopIn((Border)_extMenu.Child);
    }

    static ExtInfo? SafeRead(string folder)
    {
        try { return Extensions.Read(folder); }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException) { return null; }
    }

    async void RemoveExtension(CoreWebView2BrowserExtension ext, string? folder)
    {
        try { await ext.RemoveAsync(); }
        catch (COMException) { }
        S.ExtensionFolders.Remove(ext.Id);
        S.Save();
        if (folder != null) TryDelete(folder);
        if (_extMenu != null) _extMenu.IsOpen = false;
        ShowToast("", $"Usunięto „{ext.Name}”");
    }

    // the extension's own window (what its toolbar button opens in Chrome), as a floating card
    void OpenExtensionWindow(string id, string page, string name)
    {
        _env ??= CreateEnv();
        new ExtensionWindow(this, _env, $"chrome-extension://{id}/{page.TrimStart('/')}", name).Show();
    }

    // ---------- small builders for the cards ----------

    Popup CardPopup(UIElement target, PlacementMode mode, double width, bool staysOpen)
    {
        var card = new Border
        {
            Width = width, Margin = new Thickness(12), Padding = new Thickness(16, 14, 16, 14),
            BorderThickness = new Thickness(1), RenderTransformOrigin = new Point(0.5, 0),
            Effect = new DropShadowEffect { BlurRadius = 22, ShadowDepth = 5, Direction = 270, Opacity = 0.3 },
        }.R(14);
        card.SetResourceReference(Border.BackgroundProperty, "ZSurface");
        card.SetResourceReference(Border.BorderBrushProperty, "ZEdge");
        card.SetResourceReference(TextElement.ForegroundProperty, "ZText");
        // a popup inherits from the button it hangs on: the puzzle button's icon font turned every letter into a box
        card.SetValue(TextElement.FontFamilyProperty, new FontFamily("Segoe UI Variable Text, Segoe UI"));
        card.SetValue(TextElement.FontSizeProperty, 13.0);
        return new Popup { PlacementTarget = target, Placement = mode, AllowsTransparency = true, StaysOpen = staysOpen, Child = card, PopupAnimation = PopupAnimation.None };
    }

    static void PopIn(Border card)
    {
        var s = new ScaleTransform();
        card.RenderTransform = s;
        var pop = new DoubleAnimation(0.94, 1, TimeSpan.FromMilliseconds(220)) { EasingFunction = new LookEase { Amplitude = 0.4, EasingMode = EasingMode.EaseOut } };
        s.BeginAnimation(ScaleTransform.ScaleXProperty, pop);
        s.BeginAnimation(ScaleTransform.ScaleYProperty, pop);
        card.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(140)));
    }

    Border IconTile(string glyph)
    {
        var tile = new Border { Width = 30, Height = 30, Margin = new Thickness(0, 0, 12, 0), VerticalAlignment = VerticalAlignment.Top }.R(9);
        tile.SetResourceReference(Border.BackgroundProperty, "ZTint");
        var g = new TextBlock { Text = glyph, FontFamily = (FontFamily)FindResource("Icons"), FontSize = 14, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        g.SetResourceReference(TextBlock.ForegroundProperty, "ZAccent");
        tile.Child = g;
        return tile;
    }

    static TextBlock Muted(string text)
    {
        var t = new TextBlock { Text = text, FontSize = 11.5, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 2, 0, 0) };
        t.SetResourceReference(TextBlock.ForegroundProperty, "ZMuted");
        return t;
    }

    Button PillButton(string label, Action click, bool quiet = false)
    {
        var b = new Button { Content = label, Margin = new Thickness(6, 0, 0, 0) };
        b.SetResourceReference(StyleProperty, quiet ? "CardIcon" : "Pill");
        if (quiet) { b.Width = double.NaN; b.Padding = new Thickness(10, 0, 10, 0); b.FontFamily = FontFamily; b.FontSize = 12.5; }
        b.Click += (_, _) => click();
        return b;
    }

    Button IconButton(string glyph, string tip, Action click)
    {
        var b = new Button { Content = glyph, ToolTip = tip };
        b.SetResourceReference(StyleProperty, "CardIcon");
        System.Windows.Automation.AutomationProperties.SetName(b, tip);
        b.Click += (_, _) => click();
        return b;
    }

    static ImageSource? LoadIcon(string path)
    {
        try
        {
            var b = new BitmapImage();
            b.BeginInit(); b.CacheOption = BitmapCacheOption.OnLoad; b.DecodePixelWidth = 44; b.UriSource = new Uri(path); b.EndInit(); b.Freeze();
            return b;
        }
        catch (Exception ex) when (ex is IOException or NotSupportedException or UriFormatException) { return null; }
    }
}

// An extension's own page (its toolbar popup in Chrome), shown in the floating card
public sealed class ExtensionWindow : FloatingCard
{
    public ExtensionWindow(Window owner, Task<CoreWebView2Environment> env, string url, string name) : base(owner, 440, 620, "")
    {
        SetHeader(name, url);
        Loaded += async (_, _) =>
        {
            try { await View.EnsureCoreWebView2Async(await env); }
            catch (Exception) when (IsClosing) { return; }
            if (IsClosing) return;
            PageReady();
            Follow(View.CoreWebView2, name);
            View.CoreWebView2.WindowCloseRequested += (_, _) => CloseAnimated();
            try { View.CoreWebView2.Navigate(url); } catch (ArgumentException) { CloseAnimated(); }
            View.Focus();
        };
    }
}
