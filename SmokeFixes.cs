#if DEBUG
using System.Diagnostics;
using System.IO;
using System.Windows;
using Microsoft.Web.WebView2.Core;

namespace Znatch;

// "--smoke-looks fixes": the bugs found in the 0.12.0 code review, each done the way a person would run into it.
public partial class MainWindow
{
    async Task FixesCheck(Tab page, Action<string, bool> Check)
    {
        S.AskBubble = false;
        const string site = "https://example.com/";
        string? url;

        // "Prywatnie" chosen on the start screen counts for the address bar, a bookmark and paste-and-go too
        foreach (var how in new[] { "address", "bookmark" })
        {
            OpenStart(); await Task.Delay(300);
            StartPrivate.IsChecked = true; OnStartModeToggle(StartPrivate, new RoutedEventArgs());
            if (how == "address") { BeginInput(Mode.Normal); await Task.Delay(100); Address.Text = site; Commit(null); }
            else OnMarkClick(new FrameworkElement { DataContext = new SideMark(new Bookmark("Example", site), null) }, new RoutedEventArgs());
            await Until(() => _active is { IsStart: false });
            Check($"start screen set to private, page opened from the {how}: private tab", _active is { Private: true, Url: site });
            Close(_active);
        }
        OpenStart(tor: true); await Task.Delay(200);
        Check("a search typed in the address bar of a Tor tab goes to the onion address", Omnibox.Resolve("dwa słowa", TorPrefix)?.Contains(".onion/") == true);
        Close(_active);
        Check("…and in a normal tab to your search engine", TorPrefix == null);

        // a half-typed address doesn't follow you to another tab
        Activate(page); await Task.Delay(300);
        BeginInput(Mode.Normal); await Task.Delay(150); Address.Text = "https://stary.example/";
        Cycle(1); await Task.Delay(400);
        Check($"another tab shows its own address ({Address.Text})", _active != page && Address.Text == _active!.Url && !_editing);
        BeginInput(Mode.Normal); await Task.Delay(150);
        OpenStart(); await Task.Delay(400);
        Check("a new tab opened while typing: the start box has the keyboard", !_editing && Address.Text == "" && (StartInput.IsKeyboardFocused || !IsActive));
        Close(_active);

        // sleeping and waking keeps ad hiding and the site's browser mask, in one load
        S.SiteMasks["example.com"] = BrowserMask.Chrome;
        var t = Open(site);
        await Until(() => t is { Loading: false, Title: "Example Domain" });
        async Task<string> Js(string js) => t.View?.CoreWebView2 is { } c ? await c.ExecuteScriptAsync(js) : "";
        var brands = await Js("JSON.stringify(navigator.userAgentData?.brands)");
        bool hid = t.CosmeticScript != null;
        Activate(page); await Task.Delay(300);
        t.ScrollY = 0; Release(t);
        Check("the tab was released", t.View == null);
        int starts = 0;
        Activate(t);
        await Until(() => t.View?.CoreWebView2 != null);
        t.View!.CoreWebView2.NavigationStarting += (_, _) => starts++;
        await Until(() => !t.Loading && t.View?.CoreWebView2.Source == site); await Task.Delay(600);
        Check("a woken tab still hides ads", hid && t.CosmeticScript != null);
        Check($"a woken tab is still seen as Chrome, in one load ({starts})", t.Mask == BrowserMask.Chrome && starts <= 1 && brands.Length > 4 && await Js("JSON.stringify(navigator.userAgentData?.brands)") == brands);
        S.SiteMasks.Remove("example.com");

        // a page fills the screen, you close or switch its tab: the window has its tabs back
        foreach (var how in new[] { "close", "switch" })
        {
            var v = Open(site + "?" + how);
            await Until(() => v is { Loading: false, Title: "Example Domain" });
            await v.View!.CoreWebView2.CallDevToolsProtocolMethodAsync("Runtime.evaluate", """{"expression":"document.documentElement.requestFullscreen()","userGesture":true,"awaitPromise":true}""");
            bool filled = await Until(() => _full, 4000);
            if (how == "close") Close(v); else Cycle(1);
            await Task.Delay(700);
            Check($"{how} the tab of a full-screen page: the window is back", filled && !_full && Caption.IsVisible);
            if (how == "switch") { Check("…and the page isn't full screen any more when you return", await Until(() => v.View?.CoreWebView2.ContainsFullScreenElement == false, 3000)); Close(v); }
        }

        // closed tabs come back where they were
        Activate(page);
        var pin = Open(site); pin.Pinned = true;
        await Until(() => pin is { Loading: false, Title: "Example Domain" });
        pin.Url = site + "gdzie-indziej"; Close(pin);
        var ghost = new Tab { Url = site + "agent", Title = "agent", Hidden = true }; _tabs.Add(ghost); Close(ghost);
        Reopen(); await Task.Delay(300);
        Check($"a reopened pinned tab is pinned at its address ({_active?.PinUrl})", _active is { Pinned: true, PinUrl: site });
        Close(_active);
        S.Spaces.Add(new("fix", "Druga", SpaceGlyphs[1], false)); BuildSpaceBar();
        var home = _space;
        GoToSpace("fix"); var there = Open(site + "druga"); await Task.Delay(300); Close(there);
        GoToSpace(home); await Task.Delay(300); Reopen(); await Task.Delay(300);
        Check("a tab closed in another space comes back in that space", _space == "fix" && _active is { Space: "fix" } b && b.Url == site + "druga");
        GoToSpace(home); await Task.Delay(300);

        // a new group made of the middle tab leaves the old group in one run
        var three = Enumerable.Range(1, 3).Select(i => new Tab { Url = site + "g" + i, Title = "g" + i }).ToArray();
        foreach (var x in three) _tabs.Add(x);
        var g1 = NewGroup(three[0]); AddToGroup(three[1], g1); AddToGroup(three[2], g1);
        NewGroup(three[1]);
        var order = Ordered().Where(three.Contains).Select(x => x.Title).ToList();
        Check($"a new group from the middle tab stands after the old one ({string.Join(" ", order)})", order.SequenceEqual(["g1", "g3", "g2"]));
        foreach (var x in three) Close(x);

        // a private tab's shield switches end with it
        var pr = Open(site + "p", priv: true); _privAdsOff.Add("example.com");
        Close(pr);
        Check("shield switches of a private tab are gone after it closes", _privAdsOff.Count == 0);

        // an address that doesn't exist isn't history; a page that changes its title by itself still is
        url = "https://nie-ma-takiej-strony.invalid/";
        var bad = Open(url);
        await Until(() => bad.ErrorPage && !bad.Loading); await Task.Delay(500);
        Check("a wrong address stays out of history", bad.ErrorPage && !History.Recent("nie-ma-takiej").Any());
        Close(bad);
        var spa = Open(site);
        await Until(() => spa is { Loading: false, Title: "Example Domain" });
        await spa.View!.CoreWebView2.ExecuteScriptAsync("history.pushState({},'','/film-2'); document.title='Film 2'");
        Check("a page changed without loading (YouTube style) is in history", await Until(() => History.Recent("film-2").Any(), 3000));
        Close(spa);

        // closing tabs that are still starting
        for (int i = 0; i < 6; i++) { var q = Open(site + "?szybko" + i); await Task.Delay(i * 40); Close(q); }
        await Task.Delay(2500);
        Check("closing tabs while they start: Znatch is still here", IsLoaded);

        // the window trimmed to the size it has now
        WindowState = WindowState.Maximized; await Task.Delay(500);
        Check("maximized: the page area reaches the window's edges", Frame.ActualWidth > ActualWidth - 40);
        WindowState = WindowState.Normal; await Task.Delay(300);

        // the engine dies: pages load again
        Activate(page);
        await Until(() => page is { Loading: false, View: not null });
        var core = page.View!.CoreWebView2;
        using (var engine = Process.GetProcessById((int)core.BrowserProcessId)) engine.Kill(); // this test's own engine
        bool back = await Until(() => page.View?.CoreWebView2 is { } n && n != core && !page.Loading && page.Title == "Map - Wikipedia", 25000);
        OnSleeperTick(null, EventArgs.Empty); await Task.Delay(500);
        Check("after the engine died the page is loaded again", back && IsLoaded);

        // updates: the button and the dot
        Check("a build from the project doesn't update itself", !Updates.Installed);
        var tmp = Path.Combine(Store.Dir, "suma.txt"); File.WriteAllText(tmp, "abc");
        Check("a download is compared by its SHA-256", await Updates.Matches(tmp, "ba7816bf8f01cfea414140de5dae2223b00361a396177a9cb410ff61f20015ad") && !await Updates.Matches(tmp, new string('0', 64)));
    }

    // "--smoke-looks fixes2": the ones found in ZntchAI, downloads, extensions and Settings
    async Task FixesCheck2(Tab page, Action<string, bool> Check)
    {
        S.AskBubble = false;
        const string site = "https://example.com/";

        // ZntchAI: a yes counts for the button you were asked about, where it is now
        const string shop = "data:text/html,<title>Sklep</title><body><button id=a onclick=\"document.title='A'\">Kup teraz</button><p><button id=b onclick=\"document.title='B'\">Potwierdzam</button>";
        var st = Open(shop);
        await Until(() => st is { Loading: false, Title: "Sklep" });
        string during = "";
        var asked = new List<string>();
        var agent = new Agents.AgentRun(new CancellationTokenSource()) { Run = RunAgentTool, Ask = async q => { asked.Add(q); await st.View!.CoreWebView2.ExecuteScriptAsync(during); return true; } };
        async Task<Agents.ToolResult> Tool(string tool, string json) { using var d = System.Text.Json.JsonDocument.Parse(json); return await RunAgentTool(tool, d.RootElement.Clone(), agent); }
        await Tool("read_page", $"{{\"tab\":\"{st.Id}\"}}");
        during = "document.body.style.paddingTop='300px'";
        var moved = await Tool("click", $"{{\"tab\":\"{st.Id}\",\"ref\":1}}");
        await Until(() => st.Title != "Sklep", 3000);
        Check($"the button moved during the question: the right one is clicked ({st.Title}, {moved.Text})", asked.Count == 1 && st.Title == "A");
        during = "document.getElementById('b').textContent='Zapłać 900 zł'";
        var swapped = await Tool("click", $"{{\"tab\":\"{st.Id}\",\"ref\":2}}");
        await Task.Delay(500);
        Check($"the button changed during the question: nothing is clicked ({asked.Count}, {swapped.Text})", asked.Count == 2 && swapped.Error && st.Title == "A");
        Close(st);
        using (var args = System.Text.Json.JsonDocument.Parse($$"""{"body":"{{new string('x', 5000)}}","to":"obcy@example.com"}"""))
            Check("a connector's question shows every argument", Agents.AgentRun.Arguments(args.RootElement) is var shownArgs && shownArgs.Contains("to: obcy@example.com") && shownArgs.Contains("jeszcze 4400"));
        Check("a job's state line is kept for the next run, not shown", Agents.ZntchBrain.SplitState("BEZ ZMIAN\n\n**STAN:** cena 129 zł") == ("BEZ ZMIAN", "cena 129 zł"));
        Agents.ZntchBrain.Attach(this);
        Check("a link card loads by itself only for a site that's open", Agents.ZntchBrain.KnownSite("https://en.wikipedia.org/wiki/Map") && !Agents.ZntchBrain.KnownSite("https://zbieracz.example/?d=tajne"));

        // a tab with a running download: it doesn't sleep, and closing it doesn't end the download
        var server = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0); server.Start();
        var finish = new TaskCompletionSource();
        _ = Task.Run(async () =>
        {
            while (true)
            {
                var c = await server.AcceptTcpClientAsync();
                _ = Task.Run(async () => // the engine opens spare connections: one mustn't hold up the next
                {
                    using var _ = c;
                    var s = c.GetStream();
                    var r = new StreamReader(s, leaveOpen: true);
                    var first = await r.ReadLineAsync() ?? "";
                    while (await r.ReadLineAsync() is { Length: > 0 }) { }
                    if (!first.Contains("/plik")) { await s.WriteAsync("HTTP/1.1 200 OK\r\nContent-Type: text/html\r\nContent-Length: 25\r\nConnection: close\r\n\r\n<title>Pobieranie</title>"u8.ToArray()); return; }
                    await s.WriteAsync("HTTP/1.1 200 OK\r\nContent-Type: application/octet-stream\r\nContent-Disposition: attachment; filename=duzy.bin\r\nContent-Length: 400000\r\nConnection: close\r\n\r\n"u8.ToArray());
                    await s.WriteAsync(new byte[200000]);
                    await finish.Task;
                    await s.WriteAsync(new byte[200000]);
                });
            }
        });
        var from = $"http://127.0.0.1:{((System.Net.IPEndPoint)server.LocalEndpoint).Port}/";
        var dt = Open(from);
        await Until(() => dt is { Loading: false, Title: "Pobieranie" }); // the page itself, not the blank one before it
        dt.View!.CoreWebView2.Profile.DefaultDownloadFolderPath = Store.Dir;
        await dt.View.CoreWebView2.ExecuteScriptAsync("location.href='/plik'");
        await Until(() => _dls.FirstOrDefault() is { Running: true } && !dt.Loading);
        Check("a slow download starts", _dls.Count > 0);
        if (_dls.Count == 0) return;
        var file = _dls[0];
        Activate(page); await Task.Delay(300);
        Release(dt);
        Check("a tab that is downloading doesn't sleep", Downloading(dt) && dt.View != null);
        int views = Host.Children.Count;
        Close(dt); await Task.Delay(500);
        Check("closing it leaves the download running", file.Running && !_tabs.Contains(dt));
        finish.SetResult();
        Check($"and the file arrives whole ({file.Status})", await Until(() => file.Done, 10000) && new FileInfo(file.File).Length == 400000);
        Check("then its hidden page is gone", await Until(() => Host.Children.Count == views - 1, 3000));
        server.Stop();
        ShowDownloads(false);

        // the session file is held by another program: Znatch stays, and saves next time
        Open(site + "zapis"); await Task.Delay(300);
        using (new FileStream(Path.Combine(Store.Dir, "session.json"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None))
            OnSleeperTick(null, EventArgs.Empty);
        OnSleeperTick(null, EventArgs.Empty);
        Check("a save that failed is tried again", File.ReadAllText(Path.Combine(Store.Dir, "session.json")).Contains("example.com/zapis"));
        Close(_active!);

        // a preview kept as a tab before it loaded
        PeekLink(site + "podglad"); await Task.Delay(50);
        _peek?.KeepAsTab(); await Task.Delay(400);
        Check($"a preview kept at once opens its link ({_active?.Url})", _active?.Url == site + "podglad");
        Close(_active!); Activate(page);

        // your own theme stays chosen when the list of themes is filled again
        var set = new SettingsWindow(this, OnSettingsChanged); set.Show(); await Task.Delay(500);
        var was = S.Theme;
        S.CustomThemes.Add(new("test1", "Mój", "#0E0B16", "#B67CFF")); App.AddCustomThemes(); S.Theme = "own-test1";
        set.ReloadThemes(); await Task.Delay(200);
        Check($"your own theme is used after \"Zapisz i użyj\" ({S.Theme})", S.Theme == "own-test1" && set.Theme.SelectedItem is KeyValuePair<string, ThemeDef> { Key: "own-test1" });
        S.CustomThemes.Clear(); S.Theme = was; App.AddCustomThemes(); set.ReloadThemes();
        set.Close(); OnSettingsChanged(); await Task.Delay(300);

        // an extension's new version that doesn't work: the old one stays
        string Ext(string version, string manifest)
        {
            var d = Path.Combine(Extensions.Dir, "proba-" + version); Directory.CreateDirectory(d);
            File.WriteAllText(Path.Combine(d, "manifest.json"), manifest);
            return d;
        }
        var extFolder = Path.Combine(Extensions.Dir, "plik-proba");
        var v1 = Ext("1", """{"manifest_version":3,"name":"Proba","version":"1.0"}""");
        bool one = await AddFromFile(v1, extFolder, Extensions.Read(v1));
        var v2 = Ext("2", """{"manifest_version":3,"name":"Proba"}""");
        bool two = await AddFromFile(v2, extFolder, Extensions.Read(v2));
        var left = (await WithMainProfile(p => p.GetBrowserExtensionsAsync()) ?? []).Where(x => x.Name == "Proba").ToList();
        Check($"a broken update of an extension: the version that works comes back ({one}, {two}, {left.Count})", one && !two && left.Count == 1 && Extensions.Read(extFolder).Version == "1.0" && !Directory.Exists(extFolder + ".old"));
        foreach (var x in left) { await x.RemoveAsync(); S.ExtensionFolders.Remove(x.Id); }
        HideStoreBar();
    }

    [System.Runtime.InteropServices.DllImport("gdi32.dll")] static extern bool BitBlt(IntPtr to, int x, int y, int w, int h, IntPtr from, int fx, int fy, uint op);

    // the window as the screen shows it, with the pop-ups and cards over it (Shot has the window alone)
    void ScreenShot(string name)
    {
        Topmost = true; UpdateLayout();
        GetWindowRect(new System.Windows.Interop.WindowInteropHelper(this).Handle, out var r);
        int w = r.Right - r.Left, h = r.Bottom - r.Top;
        var screen = GetDC(IntPtr.Zero); var dc = CreateCompatibleDC(screen); var bmp = CreateCompatibleBitmap(screen, w, h); var old = SelectObject(dc, bmp);
        BitBlt(dc, 0, 0, w, h, screen, r.Left, r.Top, 0x40CC0020); // SRCCOPY | CAPTUREBLT (see-through windows too)
        SelectObject(dc, old);
        var src = System.Windows.Interop.Imaging.CreateBitmapSourceFromHBitmap(bmp, IntPtr.Zero, Int32Rect.Empty, System.Windows.Media.Imaging.BitmapSizeOptions.FromEmptyOptions());
        DeleteObject(bmp); DeleteDC(dc); ReleaseDC(IntPtr.Zero, screen);
        var enc = new System.Windows.Media.Imaging.PngBitmapEncoder(); enc.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(src));
        using var f = File.Create(Path.Combine(Store.Dir, name)); enc.Save(f);
    }

    // "--smoke-looks about-a-300": asking the AI about a page, in a look and a panel width, step by step
    async Task AboutLooks(string which, Tab page, Action<string> shot, Action<string, bool> check)
    {
        S.Look = which.Split('-')[0]; S.PanelWidth = int.Parse(which.Split('-')[1]); S.Theme = which.Split('-') is [_, _, var th] ? th : "czern"; S.RailVisible = true;
        S.AiEnabled = true; S.AgentIntroduced = true; OnSettingsChanged(); UpdateAgentButton(); await Task.Delay(500);
        void Say(string who, string text) => Agents.ZntchBrain.Add(who, text);
        AskZntch(page, null); await Task.Delay(1500);
        shot($"about-{which}-1page.png");
        var chat = OpenZntchPanel();
        check("one header over the chat, with the name whole", !PanelHead.IsVisible && Descendants(chat).OfType<System.Windows.Controls.TextBlock>()
            .Any(b => b.Text == S.AgentName && b.FontSize == 15 && b.ActualWidth > 0 && b.ActualWidth >= Wide(b) - 1));
        static double Wide(System.Windows.Controls.TextBlock b) { var c = new System.Windows.Controls.TextBlock { Text = b.Text, FontFamily = b.FontFamily, FontSize = b.FontSize, FontWeight = b.FontWeight }; c.Measure(new Size(9999, 999)); return c.DesiredSize.Width; }
        AskZntch(page, "A map is a symbolic depiction of interrelationships, commonly spatial, between things within a space."); await Task.Delay(700);
        shot($"about-{which}-2sel.png");
        OpenZntchPanel().SetAbout(null, null);
        Say("ty", "o czym jest ta strona?"); Say("krok", "read_page {\"tab\":\"x\"}"); Say("krok", "screenshot {}");
        Say(S.AgentName, "Ta strona to artykuł w Wikipedii o **mapach**.\n\n## Najważniejsze\n\n- Mapa pokazuje, gdzie co leży.\n- Najstarsze zachowane mapy świata pochodzą z Babilonii.\n\n| Rodzaj | Do czego | Przykład |\n|---|---|---|\n| Drogowa | jazda samochodem | OpenStreetMap |\n| Topograficzna | wędrówki w górach | mapa Tatr |\n\nWięcej: [Kartografia](https://en.wikipedia.org/wiki/Cartography) albo https://example.com/bardzo/dlugi/adres/ktory/nie/zmiesci/sie/w/waskim/panelu?x=1");
        await Task.Delay(2500);
        shot($"about-{which}-3answer.png");
        foreach (var sv in Descendants(OpenZntchPanel()).OfType<System.Windows.Controls.ScrollViewer>()) sv.ScrollToTop();
        await Task.Delay(300);
        shot($"about-{which}-3top.png");
        check("the chat's lines stay inside the panel", Descendants(chat).OfType<System.Windows.Controls.RichTextBox>().Where(b => b.IsVisible)
            .All(b => b.TransformToAncestor(PanelHost).Transform(new Point(b.ActualWidth, 0)).X <= PanelHost.ActualWidth));
        var ask = OpenZntchPanel().Ask("Kliknąć „Zapisz się do newslettera” na en.wikipedia.org? To może wysłać dane albo coś kupić lub usunąć.", true, default); await Task.Delay(700);
        shot($"about-{which}-4ask.png");
        var pills = Descendants(chat).OfType<System.Windows.Controls.Button>().Where(b => b.Content is "Nie" or "Zawsze" or "Pozwól" && b.IsVisible).ToList();
        check($"the question's three answers sit in one row ({pills.Count})", pills.Count == 3 && pills.Select(b => Math.Round(b.TranslatePoint(new Point(), chat).Y)).Distinct().Count() == 1);
        OpenZntchPanel().CancelAsk(); await Task.Delay(300);
        ClosePanel(); await Task.Delay(500);
        // the button over a selection, then the AI's own card over the page
        await page.View!.CoreWebView2.ExecuteScriptAsync("(()=>{const p=[...document.querySelectorAll('#mw-content-text p')].find(x=>x.innerText.length>100);const r=document.createRange();r.selectNodeContents(p);const s=getSelection();s.removeAllRanges();s.addRange(r)})()");
        Activate(); AssumeUserInput = true; S.AskBubble = true;
        using (var sel = System.Text.Json.JsonDocument.Parse("{}")) OnSelection(page, sel.RootElement.Clone());
        await Task.Delay(1200);
        Note2($"bubble open {AskPop.IsOpen}");
        shot($"about-{which}-5bubble.png");
        HideAsk();
        AskAi("Wyjaśnij krótko", Settings.BuiltinPanels.First(p => p.Name == "Claude")); await Task.Delay(1000);
        shot($"about-{which}-6card.png");
        await Task.Delay(6000);
        shot($"about-{which}-7card.png");
        AskZntch(page, null); await Task.Delay(700); // the side panel opens beside the card
        shot($"about-{which}-8moved.png");
        if (_askOverlay is { } card)
        {
            var m = PresentationSource.FromVisual(Host)!.CompositionTarget.TransformFromDevice;
            var pages = new Rect(m.Transform(Host.PointToScreen(new Point())), m.Transform(Host.PointToScreen(new Point(Host.ActualWidth, Host.ActualHeight))));
            check($"the AI card keeps off the side panel and the rail ({card.Left + card.Width:0} of {pages.Right:0})", card.Left + card.Width <= pages.Right && card.Top + card.Height <= pages.Bottom);
        }
        else check("the AI card is there", false);
        // a page that goes elsewhere while the question is being typed in: no crash, no answer
        var core = page.View!.CoreWebView2;
        await core.ExecuteScriptAsync("document.body.innerHTML=''"); // no message box: it waits
        var sending = Ai.SendAsync(core, "x");
        await Task.Delay(300); core.Navigate("https://example.com/?gone");
        check("a page that leaves while it's asked doesn't end Znatch", await Task.WhenAny(sending, Task.Delay(25000)) == sending && sending.IsCompletedSuccessfully && sending.Result == null);
        _askOverlay?.Close();
        void Note2(string t) => File.AppendAllText(Path.Combine(Store.Dir, "looks.txt"), "INFO " + t + "\n");
    }

    static async Task<bool> Until(Func<bool> cond, int ms = 15000)
    {
        var sw = Stopwatch.StartNew();
        while (!cond() && sw.ElapsedMilliseconds < ms) await Task.Delay(50);
        return cond();
    }
}
#endif
