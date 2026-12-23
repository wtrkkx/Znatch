using System.IO;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Microsoft.Web.WebView2.Core;

namespace Znatch;

// Features from Search's tour: ask an AI about anything, tab numbers under Ctrl, per-site dark mode,
// page capture, a tab's own history, the hidden-elements list, and the folded strip coming back at the edge.
public partial class MainWindow
{
    // ================= "Zapytaj …" =================

    string _askText = "";
    Tab? _askTab;
    DateTime _askShownAt, _pointerAt, _shiftAt;

    // test hook: the smoke test can't press real keys or buttons
    internal static bool AssumeUserInput;

    [DllImport("user32.dll")] static extern short GetAsyncKeyState(int vk);

    // was there a real mouse button press or Shift just now? (the keyboard and mouse state is global,
    // a page can only post messages; so a page alone can't make Znatch act)
    bool RecentUserInput(TimeSpan within)
    {
        if (AssumeUserInput) return true;
        var now = DateTime.Now;
        if (Down(0x01) || (GetAsyncKeyState(0x01) & 1) != 0) _pointerAt = now;
        if (Down(0x10)) _shiftAt = now;
        return now - _pointerAt < within || now - _shiftAt < within;
    }

    // a real mouse button press within the last moment (for Shift+click previews)
    bool RecentClick()
    {
        if (AssumeUserInput) return true;
        RecentUserInput(TimeSpan.Zero); // refreshes _pointerAt
        return DateTime.Now - _pointerAt < TimeSpan.FromMilliseconds(900);
    }

    // The page only says "the selection changed". Znatch reads the selection itself, in a separate JS world
    // the page's scripts can't reach, and shows its own button above it.
    async void OnSelection(Tab t, JsonElement sel)
    {
        if (sel.ValueKind != JsonValueKind.Object || !S.AskBubble || t.Tor || t != _active || !IsActive
            || t.View?.CoreWebView2 is not { } c || !RecentUserInput(TimeSpan.FromMilliseconds(1200)))
        { HideAsk(); return; }
        var real = await RealSelection(c);
        if (real is not { } r || t != _active || t.View is not { } v || !IsActive) { HideAsk(); return; }
        _askText = r.Text;
        _askTab = t;
        _askAis = await AskTargets();
        if (t != _active || !IsActive) { HideAsk(); return; }
        var ai = _askAis[0];
        AskLogo.Source = ai.Logo;
        AskLabel.Text = _askAis.Count == 1 ? $"Zapytaj {ai.Name}" : "Zapytaj AI";
        AskBtn.ToolTip = _askAis.Count == 1 ? $"„{Ai.Snippet(_askText)}” → {ai.Name}" : $"„{Ai.Snippet(_askText)}” → wybierz AI";
        double zoom = v.ZoomFactor;
        double x = (r.Box.X + r.Box.Width / 2) * zoom, top = r.Box.Y * zoom, bottom = r.Box.Bottom * zoom;
        AskPop.PlacementTarget = v;
        AskBtn.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        double w = AskBtn.DesiredSize.Width, h = AskBtn.DesiredSize.Height;
        // always inside the page: above the selection, below it when there is no room, never over Znatch's own bar
        double maxY = Math.Max(0, v.ActualHeight - h - 4);
        AskPop.HorizontalOffset = Math.Clamp(x - w / 2, 4, Math.Max(4, v.ActualWidth - w - 4));
        AskPop.VerticalOffset = Math.Clamp(top - h - 8 >= 0 ? top - h - 8 : bottom + 8, 0, maxY);
        bool wasOpen = AskPop.IsOpen;
        AskPop.IsOpen = true;
        _askShownAt = DateTime.Now; // a moved button has to settle again
        if (!AskBtn.IsMouseOver) _askHoverAt = DateTime.MaxValue;
        if (!wasOpen)
        {
            var pop = new DoubleAnimation(0.85, 1, TimeSpan.FromMilliseconds(220)) { EasingFunction = new LookEase { Amplitude = 0.5, EasingMode = EasingMode.EaseOut } };
            AskScale.BeginAnimation(ScaleTransform.ScaleXProperty, pop);
            AskScale.BeginAnimation(ScaleTransform.ScaleYProperty, pop);
            AskBtn.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(140)));
        }
    }

    // the selection as the browser has it (text and box in CSS px of the visible page), read in an
    // isolated world so a page can't override getSelection() or toString()
    static async Task<(string Text, Rect Box)?> RealSelection(CoreWebView2 c)
    {
        const string Js = "(()=>{const s=getSelection();if(!s||!s.rangeCount)return null;const t=s.toString().trim();if(t.length<2)return null;"
            + "const r=s.getRangeAt(0).getBoundingClientRect();const v=window.visualViewport||{offsetLeft:0,offsetTop:0,scale:1};"
            + "return {t:t.slice(0,4000),x:(r.left-v.offsetLeft)*v.scale,y:(r.top-v.offsetTop)*v.scale,w:r.width*v.scale,h:r.height*v.scale}})()";
        try
        {
            using var tree = JsonDocument.Parse(await c.CallDevToolsProtocolMethodAsync("Page.getFrameTree", "{}"));
            var frameId = tree.RootElement.GetProperty("frameTree").GetProperty("frame").GetProperty("id").GetString();
            using var world = JsonDocument.Parse(await c.CallDevToolsProtocolMethodAsync("Page.createIsolatedWorld",
                JsonSerializer.Serialize(new { frameId, worldName = "znatch" })));
            int ctx = world.RootElement.GetProperty("executionContextId").GetInt32();
            using var res = JsonDocument.Parse(await c.CallDevToolsProtocolMethodAsync("Runtime.evaluate",
                JsonSerializer.Serialize(new { expression = Js, contextId = ctx, returnByValue = true })));
            if (!res.RootElement.GetProperty("result").TryGetProperty("value", out var o) || o.ValueKind != JsonValueKind.Object) return null;
            double D(string n) => o.TryGetProperty(n, out var x) && x.ValueKind == JsonValueKind.Number && double.IsFinite(x.GetDouble()) ? x.GetDouble() : 0;
            var text = o.TryGetProperty("t", out var tx) ? tx.GetString() ?? "" : "";
            return text.Length < 2 ? null : (text, new Rect(D("x"), D("y"), Math.Max(0, D("w")), Math.Max(0, D("h"))));
        }
        catch (Exception ex) when (ex is COMException or InvalidOperationException or JsonException or KeyNotFoundException or ArgumentException) { return null; }
    }

    void HideAsk() { if (AskPop.IsOpen) AskPop.IsOpen = false; }

    List<PanelDef> _askAis = [];
    ContextMenu? _askList;

    async void OnAskClick(object sender, RoutedEventArgs e)
    {
        // a click right as the button appeared or moved was meant for the page underneath
        if (!AskSettled()) return;
        if (_askAis.Count > 1) { OpenAskList(); return; }
        HideAsk();
        if (await SelectedPrompt() is not { } q) return;
        AskAi(q.Prompt, _askAis.FirstOrDefault());
        Run(q.Tab, "getSelection()?.removeAllRanges()");
    }

    DateTime _askHoverAt = DateTime.MaxValue;

    // a click counts only when the button has sat still under the mouse for a moment: a page can't
    // slide it under a click that was meant for something else
    bool AskSettled()
    {
        var since = _askShownAt > _askHoverAt ? _askShownAt : _askHoverAt;
        return _askHoverAt != DateTime.MaxValue && DateTime.Now - since > TimeSpan.FromMilliseconds(400);
    }

    // several AIs: resting on the button lists them
    async void OnAskHover(object sender, System.Windows.Input.MouseEventArgs e)
    {
        _askHoverAt = DateTime.Now;
        if (_askAis.Count < 2) return;
        await Task.Delay(420);
        if (AskBtn.IsMouseOver && AskSettled()) OpenAskList();
    }

    void OnAskLeave(object sender, System.Windows.Input.MouseEventArgs e) => _askHoverAt = DateTime.MaxValue;

    void OpenAskList()
    {
        if (_askList is { IsOpen: true }) return;
        _askList = new ContextMenu { PlacementTarget = AskBtn, Placement = PlacementMode.Bottom, VerticalOffset = -4 };
        foreach (var ai in _askAis)
        {
            var mi = new MenuItem { Header = AiHeader(ai, ai.Name) };
            mi.Click += async (_, _) =>
            {
                HideAsk();
                if (await SelectedPrompt() is not { } q) return;
                AskAi(q.Prompt, ai);
                Run(q.Tab, "getSelection()?.removeAllRanges()");
            };
            _askList.Items.Add(mi);
        }
        _askList.IsOpen = true;
    }

    // what is selected now, read by Znatch itself (never the page's own report)
    async Task<(Tab Tab, string Prompt)?> SelectedPrompt()
    {
        if (_askTab is not { } t || t.View?.CoreWebView2 is not { } c) return null;
        var text = (await RealSelection(c))?.Text ?? _askText;
        return text.Trim().Length < 2 ? null : (t, Ai.AboutText(text, t.Host));
    }

    // ---------- which AIs to offer ----------

    (List<PanelDef> List, DateTime At) _aiCache = ([], DateTime.MinValue);

    // a page of the shared profile (where AI panels and their sign-ins live), if one is open
    CoreWebView2? MainCore() =>
        _tabs.FirstOrDefault(t => !t.Private && SpaceById(t.Space)?.ProfileName == null && t.View?.CoreWebView2 != null)?.View?.CoreWebView2
        ?? _panelViews.Values.Select(p => p.View.CoreWebView2).FirstOrDefault(c => c != null);

    // the AIs you're signed into; none yet: the one you'd use, which opens at its sign-in
    async Task<List<PanelDef>> AskTargets()
    {
        if (DateTime.Now - _aiCache.At < TimeSpan.FromSeconds(20) && _aiCache.List.Count > 0) return _aiCache.List;
        List<PanelDef> list = [];
        if (MainCore() is { } core)
            list = await Ai.SignedIn(async url => (await core.CookieManager.GetCookiesAsync(url)).Select(c => c.Name).ToList());
        if (list.Count == 0) list = [Ai.Favorite];
        _aiCache = (list, DateTime.Now);
        return list;
    }

    static StackPanel AiHeader(PanelDef ai, string text)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal };
        row.Children.Add(new Image { Source = ai.Logo, Width = 16, Height = 16, Margin = new Thickness(0, 0, 9, 0), VerticalAlignment = VerticalAlignment.Center });
        row.Children.Add(new TextBlock { Text = text, VerticalAlignment = VerticalAlignment.Center });
        return row;
    }

    // "Zapytaj AI o ten link ▸" with one entry per AI, or straight "Zapytaj Claude o ten link" when there is one
    internal MenuItem AskItem(string about, string prompt, List<PanelDef> ais)
    {
        if (ais.Count == 1)
        {
            var one = new MenuItem { Header = AiHeader(ais[0], $"Zapytaj {ais[0].Name} {about}") };
            one.Click += (_, _) => AskAi(prompt, ais[0]);
            return one;
        }
        var parent = new MenuItem { Header = AiHeader(ais[0], $"Zapytaj AI {about}") };
        foreach (var ai in ais)
        {
            var sub = new MenuItem { Header = AiHeader(ai, ai.Name) };
            sub.Click += (_, _) => AskAi(prompt, ai);
            parent.Items.Add(sub);
        }
        return parent;
    }

    // Ctrl+Shift+E: the selection if there is one, else the whole page
    async void AskAboutCurrent()
    {
        if (_active is not { IsStart: false } t || t.Tor || Core is not { } c) return;
        var sel = (await RealSelection(c))?.Text ?? "";
        AskAi(sel.Length >= 2 ? Ai.AboutText(sel, t.Host) : Ai.AboutPage(t.Url), (await AskTargets())[0]);
    }

    // The page's right-click menu in Znatch's own look: the browser's items (and "Zapytaj …"), drawn as a
    // Znatch menu. The choice goes back to the browser, which carries it out as before.
    async void ShowPageMenu(Tab t, CoreWebView2ContextMenuRequestedEventArgs e)
    {
        if (Kiosk) { e.Handled = true; return; } // no menu in a kiosk
        if (e.MenuItems.Count == 0) return;
        var deferral = e.GetDeferral();
        e.Handled = true;
        // WPF doesn't see the mouse over the page (its own window): place the menu at the real cursor
        GetCursorPos(out var np);
        var at = Frame.PointFromScreen(new Point(np.X, np.Y));
        var asks = t.Tor ? [] : AsksFor(t, e.ContextMenuTarget); // a Tor page's content never goes to a normal-network AI
        var ais = asks.Count > 0 ? await AskTargets() : [];
        var menu = new ContextMenu { PlacementTarget = Frame, Placement = PlacementMode.Relative, HorizontalOffset = at.X, VerticalOffset = at.Y };
        if (S.AiEnabled && !t.Private && !t.Tor && t.Url.StartsWith("http"))
        {
            var sel = e.ContextMenuTarget.HasSelection ? e.ContextMenuTarget.SelectionText : null;
            var z = new MenuItem
            {
                Header = sel is { Length: > 1 } ? $"Zapytaj {S.AgentName} o zaznaczenie" : $"Zapytaj {S.AgentName} o tę stronę",
                Icon = new Image { Source = ZntchLogoImage(), Width = 16, Height = 16 },
            };
            z.Click += (_, _) => AskZntch(t, sel is { Length: > 1 } ? sel : null);
            menu.Items.Add(z);
        }
        foreach (var (about, prompt) in asks) menu.Items.Add(AskItem(about, prompt, ais));
        if (asks.Count > 0 || menu.Items.Count > 0) menu.Items.Add(new Separator());
        FillMenu(menu.Items, e.MenuItems, e);
        bool done = false;
        menu.Closed += (_, _) => Dispatcher.InvokeAsync(() => { if (!done) { done = true; deferral.Complete(); } });
        menu.IsOpen = true;
    }

    // what can be asked about where you right-clicked: the selection, a link, an image, or the page
    static List<(string About, string Prompt)> AsksFor(Tab t, CoreWebView2ContextMenuTarget target)
    {
        var asks = new List<(string About, string Prompt)>();
        if (target.HasSelection && target.SelectionText.Trim().Length >= 2)
            asks.Add(($"o „{Ai.Snippet(target.SelectionText)}”", Ai.AboutText(target.SelectionText, t.Host)));
        if (target.HasLinkUri && target.LinkUri.StartsWith("http"))
            asks.Add(("o ten link", Ai.AboutLink(target.LinkUri)));
        if (target.HasSourceUri && target.Kind == CoreWebView2ContextMenuTargetKind.Image && target.SourceUri.StartsWith("http"))
            asks.Add(("o ten obraz", Ai.AboutImage(target.SourceUri)));
        if (asks.Count == 0 && target.Kind == CoreWebView2ContextMenuTargetKind.Page && t.Url.StartsWith("http"))
            asks.Add(("o tę stronę", Ai.AboutPage(t.Url)));
        return asks;
    }

    internal static void FillMenu(ItemCollection into, IList<CoreWebView2ContextMenuItem> items, CoreWebView2ContextMenuRequestedEventArgs? e)
    {
        foreach (var it in items)
        {
            if (it.Kind == CoreWebView2ContextMenuItemKind.Separator)
            {
                if (into.Count > 0 && into[^1] is not Separator) into.Add(new Separator());
                continue;
            }
            // the browser marks access keys with &, WPF with _
            var label = it.Label.Replace("_", "__").Replace("&&", "\u0001").Replace("&", "_").Replace("\u0001", "&");
            var mi = new MenuItem { Header = label, IsEnabled = it.IsEnabled, InputGestureText = it.ShortcutKeyDescription ?? "" };
            if (it.Kind is CoreWebView2ContextMenuItemKind.CheckBox or CoreWebView2ContextMenuItemKind.Radio)
            {
                mi.IsCheckable = true;
                mi.IsChecked = it.IsChecked;
            }
            if (it.Kind == CoreWebView2ContextMenuItemKind.Submenu) FillMenu(mi.Items, it.Children, e);
            else
            {
                int id = it.CommandId;
                mi.Click += (_, _) => { if (e != null) e.SelectedCommandId = id; };
            }
            into.Add(mi);
        }
        if (into.Count > 0 && into[^1] is Separator s) into.Remove(s);
    }

    // open the AI in its side panel with the question typed in (or in a tab when it isn't on the rail)
    AskOverlay? _askOverlay;

    // the AI answers in the Siri-style card (or the side panel); Znatch types the question in and sends it
    void AskAi(string prompt, PanelDef? to = null)
    {
        var ai = to ?? Ai.Favorite;
        Ai.Count(ai);
        S.Save();
        var item = (RailList.ItemsSource as List<RailItem>)?.FirstOrDefault(i => i.Def.Name == ai.Name);
        if (!S.AskOverlay && item != null) { OpenPanel(item, Ai.NewChatUrl(ai), prompt); return; }
        _askOverlay?.Close(); // one at a time: a new question replaces the last card
        _env ??= CreateEnv();
        var card = new AskOverlay(this, Host, _env, ai, prompt);
        card.ToTab += url => Open(url);
        card.ToPanel += (def, url) =>
        {
            var rail = (RailList.ItemsSource as List<RailItem>)?.FirstOrDefault(i => i.Def.Name == def.Name);
            if (rail != null) OpenPanel(rail, url); else Open(url);
        };
        card.Closed += (_, _) => { if (_askOverlay == card) _askOverlay = null; };
        _askOverlay = card;
        card.Show();
    }

    // ================= Ctrl held: tab numbers =================

    readonly DispatcherTimer _keyPoll = new() { Interval = TimeSpan.FromMilliseconds(50) };
    DateTime _ctrlSince = DateTime.MaxValue;
    bool _numbers, _revealed;

    void OnKeyPoll(object? sender, EventArgs e)
    {
        if (!IsActive) { ShowNumbers(false); return; }
        bool alt = Down(0xA4), others = Down(0x11) || Down(0x10) || Down(0xA5) || Down(0x5B);
        // left Alt on its own (AltGr types letters): the numbers Alt+1…9 jump to, at once
        if (alt && !others) { ShowNumbers(true); Renumber(); } else ShowNumbers(false);
        RevealAtEdge();
        // the page can't keep the button up: any click that isn't on it (or its list) hides it
        if (AskPop.IsOpen && Down(0x01) && !AskBtn.IsMouseOver && _askList is not { IsOpen: true }) HideAsk();
    }

    void ShowNumbers(bool on)
    {
        if (on == _numbers) return;
        _numbers = on;
        Renumber();
    }

    // Alt+1…8 and Alt+9 = last tab; badges are only reassigned where they change
    void Renumber()
    {
        var o = Numbered();
        bool show = _numbers && Strip.IsVisible;
        foreach (var t in _tabs)
        {
            int i = o.IndexOf(t);
            t.Badge = !show || i < 0 ? null : i < 8 && !(i == o.Count - 1 && o.Count > 8) ? (i + 1).ToString() : i == o.Count - 1 ? "9" : null;
        }
    }

    // ================= folded strip comes back at the window edge =================

    [DllImport("user32.dll")] static extern bool GetCursorPos(out NativePoint p);
    struct NativePoint { public int X, Y; }

    void RevealAtEdge()
    {
        if (!S.Folded || _editing || _full) { if (_revealed) { _revealed = false; UpdateStrip(); } return; }
        if (!GetCursorPos(out var np)) return;
        var p = Frame.PointFromScreen(new Point(np.X, np.Y)); // the visible content (inset when maximized)
        bool inside = p.X >= 0 && p.Y >= 0 && p.X <= Frame.ActualWidth && p.Y <= Frame.ActualHeight;
        if (!_revealed)
        {
            bool atEdge = inside && (S.TopTabs ? p.Y <= 3 : p.X <= 3);
            if (atEdge) { _revealed = true; UpdateStrip(); }
            return;
        }
        if (_dragging || Mouse.Captured != null) return; // a tab drag or an open menu keeps it out
        // leave it out while the mouse is over it (plus a little slack)
        double reach = S.TopTabs ? Strip.ActualHeight + 30 : Strip.ActualWidth + 30;
        if (!inside || (S.TopTabs ? p.Y > reach : p.X > reach)) { _revealed = false; UpdateStrip(); }
    }

    // ================= per-site dark mode (Ctrl+Shift+D) =================

    readonly HashSet<Tab> _darkTabs = []; // private tabs: dark for this tab only, never saved

    void ToggleDark()
    {
        if (_active is not { IsStart: false } t || t.Host.Length == 0) return;
        if (t.Private)
        {
            bool dark = _darkTabs.Add(t) || !_darkTabs.Remove(t);
            Run(t, Scripts.DarkNow(dark));
            ShowToast(dark ? "\uE708" : "\uE706", dark ? "Ciemny tryb tylko w tej karcie prywatnej" : "Bez ciemnego trybu");
            return;
        }
        bool on = !S.DarkSites.Remove(t.Host);
        if (on) S.DarkSites.Add(t.Host);
        S.Save();
        foreach (var x in _tabs) if (x.View?.CoreWebView2 is { } c) RegisterDark(x, c);
        foreach (var x in _tabs.Where(x => x.Host == t.Host)) Run(x, Scripts.DarkNow(on));
        ShowToast(on ? "" : "", on ? $"Ciemny tryb dla {t.Host}" : $"{t.Host} bez ciemnego trybu");
    }

    // the dark style goes in before the page paints, so a dark site never flashes white
    async void RegisterDark(Tab t, CoreWebView2 c)
    {
        try
        {
            if (t.DarkScript is { } old) { c.RemoveScriptToExecuteOnDocumentCreated(old); t.DarkScript = null; }
            if (S.DarkSites.Count > 0) t.DarkScript = await c.AddScriptToExecuteOnDocumentCreatedAsync(Scripts.Dark(S.DarkSites));
        }
        catch (Exception ex) when (ex is COMException or InvalidOperationException) { } // tab closed meanwhile
    }

    async void Run(Tab t, string js)
    {
        try { if (t.View?.CoreWebView2 is { } c) await c.ExecuteScriptAsync(js); }
        catch (Exception ex) when (ex is COMException or InvalidOperationException) { }
    }

    // ================= capture (Ctrl+Shift+X) =================

    void StartCapture()
    {
        if (_active is not { IsStart: false } t || t.View == null) return;
        t.Capturing = true;
        Run(Scripts.Capture);
    }

    async void OnCapture(Tab t, JsonElement what)
    {
        if (!t.Capturing) return; // a page can't take screenshots on its own
        t.Capturing = false;
        if (what.ValueKind == JsonValueKind.Null || t.View?.CoreWebView2 is not { } c) return;
        try
        {
            object args;
            if (what.ValueKind == JsonValueKind.Object)
            {
                double D(string n) => what.TryGetProperty(n, out var x) && x.ValueKind == JsonValueKind.Number ? x.GetDouble() : 0;
                args = new { format = "png", captureBeyondViewport = true, clip = new { x = D("x"), y = D("y"), width = Math.Max(1, D("w")), height = Math.Max(1, D("h")), scale = 1 } };
            }
            else if (what.GetString() == "full")
            {
                using var m = JsonDocument.Parse(await c.CallDevToolsProtocolMethodAsync("Page.getLayoutMetrics", "{}"));
                var size = m.RootElement.GetProperty("cssContentSize");
                // shortcut: very long pages are cut at 16000 px (the GPU texture limit); stitch tiles if that matters
                double dpr = 1;
                try { dpr = Math.Max(1, JsonSerializer.Deserialize<double>(await c.ExecuteScriptAsync("devicePixelRatio"))); }
                catch (JsonException) { }
                double cap = 16000 / dpr; // the limit is in device pixels
                double w = Math.Min(size.GetProperty("width").GetDouble(), cap), h = Math.Min(size.GetProperty("height").GetDouble(), cap);
                args = new { format = "png", captureBeyondViewport = true, clip = new { x = 0, y = 0, width = w, height = h, scale = 1 } };
            }
            else args = new { format = "png" };
            using var r = JsonDocument.Parse(await c.CallDevToolsProtocolMethodAsync("Page.captureScreenshot", JsonSerializer.Serialize(args)));
            var png = Convert.FromBase64String(r.RootElement.GetProperty("data").GetString() ?? "");
            // test profiles (ZNATCH_DATA) keep their screenshots to themselves and leave the clipboard alone
            var test = Environment.GetEnvironmentVariable("ZNATCH_DATA");
            var dir = test is { Length: > 0 } ? Path.Combine(test, "captures")
                : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyPictures), "Znatch");
            Directory.CreateDirectory(dir);
            var stamp = $"Znatch {DateTime.Now:yyyy-MM-dd HH.mm.ss}";
            var file = Path.Combine(dir, stamp + ".png");
            for (int n = 2; File.Exists(file); n++) file = Path.Combine(dir, $"{stamp} ({n}).png");
            await File.WriteAllBytesAsync(file, png);
            var img = new BitmapImage();
            img.BeginInit(); img.CacheOption = BitmapCacheOption.OnLoad; img.StreamSource = new MemoryStream(png); img.EndInit(); img.Freeze();
            bool copied = test is not { Length: > 0 } && TryClipboard(() => Clipboard.SetImage(img));
            LastCapture = file;
            ShowToast("", copied ? "Zrzut zapisany w Obrazy\\Znatch i skopiowany" : "Zrzut zapisany w Obrazy\\Znatch");
        }
        catch (Exception ex) when (ex is COMException or InvalidOperationException or IOException or JsonException or FormatException or KeyNotFoundException or UnauthorizedAccessException)
        {
            ShowToast("", "Nie udało się zrobić zrzutu", shake: true);
        }
    }

    internal string? LastCapture { get; private set; } // for the smoke test

    // ================= this tab's history (Ctrl+Shift+Y) =================

    async void ShowTabHistory()
    {
        if (Core is not { } c) return;
        try
        {
            using var d = JsonDocument.Parse(await c.CallDevToolsProtocolMethodAsync("Page.getNavigationHistory", "{}"));
            int current = d.RootElement.GetProperty("currentIndex").GetInt32();
            var entries = d.RootElement.GetProperty("entries").EnumerateArray()
                .Select((x, i) => (Index: i, Id: x.GetProperty("id").GetInt32(), Url: x.GetProperty("url").GetString() ?? "", Title: x.GetProperty("title").GetString() ?? ""))
                .Where(x => x.Url.Length > 0 && !x.Url.StartsWith("about:")).Reverse().Take(20).ToList();
            if (entries.Count <= 1) { ShowToast("", "Ta karta nie ma jeszcze historii"); return; }
            var menu = new ContextMenu { PlacementTarget = Host, Placement = PlacementMode.Relative, HorizontalOffset = 16, VerticalOffset = 12 };
            menu.Items.Add(new MenuItem { Header = "Historia tej karty", IsEnabled = false });
            foreach (var x in entries)
            {
                var title = x.Title.Length > 0 ? x.Title : x.Url;
                var mi = new MenuItem { Header = title.Length > 70 ? title[..70] + "…" : title, IsChecked = x.Index == current, ToolTip = x.Url };
                int id = x.Id;
                mi.Click += (_, _) => Cdp("Page.navigateToHistoryEntry", new { entryId = id });
                menu.Items.Add(mi);
            }
            menu.IsOpen = true;
        }
        catch (Exception ex) when (ex is COMException or InvalidOperationException or JsonException or KeyNotFoundException) { }
    }

    // ================= hidden elements: undo, and a list per site =================

    (Tab Tab, string Host, string Sel, DateTime At)? _lastHide;

    bool UndoHide()
    {
        // Ctrl+Z belongs to the page (text undo) except right after hiding something
        if (_lastHide is not { } h || h.Tab != _active || DateTime.Now - h.At > TimeSpan.FromSeconds(12)) return false;
        _lastHide = null;
        if (h.Tab.Host != h.Host) return false; // the tab went to another site meanwhile: Ctrl+Z is the page's
        Unhide(h.Tab, h.Host, h.Sel);
        ShowToast("", "Cofnięto ukrycie");
        return true;
    }

    void Unhide(Tab t, string host, string sel)
    {
        if (S.Hidden.TryGetValue(host, out var list)) { list.Remove(sel); if (list.Count == 0) S.Hidden.Remove(host); S.Save(); }
        if (t.Host != host) return;
        InjectHidden(t);
        // only what the picker hid itself; a page's own hidden elements stay as they are
        Run(t, $"document.querySelectorAll({JsonSerializer.Serialize(sel)}).forEach(e => {{ if (e.dataset.znHid) {{ delete e.dataset.znHid; e.style.removeProperty('display'); }} }})");
    }

    // Ctrl+Shift+U: what's hidden on this site, each one restorable
    void ShowHiddenList(Tab? t)
    {
        if (t == null || !S.Hidden.TryGetValue(t.Host, out var list) || list.Count == 0)
        { ShowToast("", "Nic nie jest ukryte na tej stronie"); return; }
        var menu = new ContextMenu { PlacementTarget = Host, Placement = PlacementMode.Relative, HorizontalOffset = 16, VerticalOffset = 12 };
        menu.Items.Add(new MenuItem { Header = $"Ukryte na {t.Host}", IsEnabled = false });
        foreach (var sel in list.ToList())
        {
            var short_ = sel.Split(" > ")[^1];
            var mi = new MenuItem { Header = "Pokaż: " + (short_.Length > 50 ? short_[..50] + "…" : short_), ToolTip = sel };
            mi.Click += (_, _) => { Unhide(t, t.Host, sel); ShowToast("", "Przywrócono"); };
            menu.Items.Add(mi);
        }
        menu.Items.Add(new Separator());
        var all = new MenuItem { Header = "Przywróć wszystko" };
        all.Click += (_, _) => ShowHidden(t);
        menu.Items.Add(all);
        menu.IsOpen = true;
    }
}
