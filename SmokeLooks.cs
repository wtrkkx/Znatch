#if DEBUG
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace Znatch;

// Debug-only: "Znatch.exe --smoke-looks" goes through the new looks in every layout, checks where the parts are
// and leaves ui-look-*.png and looks.txt in the ZNATCH_DATA folder. The full check is --smoke.
public partial class MainWindow
{
    async Task SmokeLooks()
    {
        // written as it goes: a crash shows where it got to
        void Note(string line) => File.AppendAllText(Path.Combine(Store.Dir, "looks.txt"), line + "\n");
        void Check(string name, bool ok) => Note($"{(ok ? "PASS" : "FAIL")} {name}");
        // "--smoke-looks a": one look only, so all of them can be checked at the same time; "switch": the switching itself
        var only = Environment.GetCommandLineArgs().SkipWhile(x => x != "--smoke-looks").Skip(1).FirstOrDefault();
        static async Task Until(Func<bool> cond, int ms = 15000)
        {
            var sw = Stopwatch.StartNew();
            while (!cond() && sw.ElapsedMilliseconds < ms) await Task.Delay(100);
        }
        Closing += (_, _) => Note("INFO closing: " + string.Join(" < ", new StackTrace().GetFrames().Select(f => f.GetMethod()?.Name).Where(n => n != null).Take(14)));
        Rect At(FrameworkElement el) => new(el.TranslatePoint(new Point(), this), el.RenderSize);
        try
        {
            // something to show: history, bookmarks, a pinned tab, a group, sleeping tabs
            foreach (var (u, t) in new[] { ("https://pl.wikipedia.org/wiki/Mapa", "Mapa – Wikipedia"), ("https://github.com/", "GitHub"), ("https://www.youtube.com/", "YouTube"),
                ("https://allegro.pl/", "Allegro"), ("https://stackoverflow.com/questions", "Newest Questions"), ("https://news.ycombinator.com/", "Hacker News") })
                History.Add(u, t);
            Znatch.Bookmarks.Add([new("MDN Web Docs", "https://developer.mozilla.org/", null), new("OpenStreetMap", "https://www.openstreetmap.org/", null)]);
            S.Theme = "czern"; S.TopTabs = S.IconsOnly = S.Folded = false;
            _tabs.Add(new Tab { Url = "https://github.com/", Title = "GitHub", Pinned = true });
            _tabs.Add(new Tab { Url = "https://www.youtube.com/", Title = "YouTube", Pinned = true });
            var page = Open("https://en.wikipedia.org/wiki/Map");
            await Until(() => page.Title == "Map - Wikipedia" && !page.Loading); await Task.Delay(500);
            foreach (var n in new[] { "Allegro", "Newest Questions - Stack Overflow, a longer title", "Hacker News" })
                _tabs.Add(new Tab { Url = "https://example.com/" + n.Length, Title = n });
            var second = new Tab { Url = "https://example.com/", Title = "Example Domain" };
            _tabs.Add(second);

            if (only == "fixes") { await FixesCheck(page, Check); Note("DONE"); return; }
            if (only?.StartsWith("about-") == true) { await AboutLooks(only[6..], page, ScreenShot, Check); Note("DONE"); return; }
            if (only == "update") // against the real GitHub page; build with -p:Version= of an older one
            {
                var said = await Updates.CheckAsync();
                Check($"GitHub has a newer version ({said})", Updates.Found != null);
                if (Updates.Found is { } r) Check($"the installer comes down whole and its SHA-256 matches ({r.File}, {r.Size})", await Updates.DownloadAsync(r, _ => { }) is { } file && new FileInfo(file).Length == r.Size);
                Note("DONE"); return;
            }
            if (only?.StartsWith("youtube") == true) { await YouTubeCheck(only.Length > 8 ? only[8..] : "", Check, Note); Note("DONE"); return; }
            if (only?.StartsWith("cookies") == true) { await CookieCheck(only.Length > 8 ? only[8..] : "", Check, Note); Note("DONE"); return; }
            if (only == "fixes2") { await FixesCheck2(page, Check); Note("DONE"); return; }
            if (only == "history") { await HistoryCheck(page, Check, Shot); Note("DONE"); return; }
            if (only == "tabs") { await TabsCheck(page, Check); Note("DONE"); return; }
            if (only?.StartsWith("parts") == true) { Activate(page); await LookPartsCheck(only, page, Check); Note("DONE"); return; }

            foreach (var id in Look.All.Select(x => x.Id).Where(x => only == null || only == x))
            {
                S.Look = id; S.Theme = "czern"; OnSettingsChanged();
                Activate(page); await Task.Delay(700);
                Shot($"ui-look-{id}-left.png");
                var host = At(Host);
                Check($"{id}: the address is {(L.Toolbar ? "above the page" : "in the sidebar")}", AddressBox.IsVisible && (AddressBox.Parent == TopAddress) == L.Toolbar);
                Check($"{id}: the page starts below the window buttons ({At(Caption).Bottom:0} / {host.Top:0})", host.Top >= At(Caption).Bottom - 1);
                Check($"{id}: sidebar, page and rail don't overlap", At(Strip).Right <= host.Left + 1 && host.Right <= At(Rail).Left + 1);
                if (L.Toolbar)
                {
                    var bar = At(AddressBox);
                    Check($"{id}: the toolbar fits between the sidebar and the window buttons", bar.Left > At(Strip).Right && bar.Right <= At(Caption).Left && bar.Bottom <= host.Top && bar.Width > 400);
                    Check($"{id}: the site stands out ({AddressHost.Text} | {AddressRest.Text})", AddressView.IsVisible && AddressHost.Text == "en.wikipedia.org" && AddressRest.Text == "/wiki/Map");
                    for (int i = 0; i < 4 && !Address.IsKeyboardFocused; i++) { Activate(); BeginInput(Mode.Normal); await Task.Delay(300); } // the other instances want the keyboard too
                    Check($"{id}: clicked, the whole address is there to edit", !AddressView.IsVisible && Address.Text == page.Url && Address.Foreground != System.Windows.Media.Brushes.Transparent);
                    Address.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(this)!, 0, Key.Escape) { RoutedEvent = Keyboard.PreviewKeyDownEvent });
                    await Task.Delay(300);
                }
                AddPane(second); await Until(() => second.Title == "Example Domain" && second.View != null); await Task.Delay(700);
                Shot($"ui-look-{id}-split.png");
                Check($"{id}: split view marks the active page", _rings.Count(x => x.IsVisible) == 1);
                Activate(page); _panes.Clear(); _panes.Add(page); await Refresh();
                BuildRail();
                OpenPanel(((List<RailItem>)RailList.ItemsSource)[0]); await Task.Delay(1800);
                Shot($"ui-look-{id}-panel.png");
                ClosePanel(); await Task.Delay(500);

                var st = OpenStart(); await Task.Delay(800);
                Shot($"ui-look-{id}-start.png");
                Check($"{id}: the start page's box takes typing", StartInput.IsVisible && ClockBox.IsVisible && StartLogo.IsVisible && StartModes.IsVisible && StartEngineBtn.IsVisible && TopSites.IsVisible && StartRecent.IsVisible);
                S.Theme = "lod"; OnSettingsChanged(); await Task.Delay(700);
                Shot($"ui-look-{id}-start-lod.png");
                var on = ((System.Windows.Media.SolidColorBrush)FindResource("TabOn")).Color;
                var under = ((System.Windows.Media.SolidColorBrush)FindResource(L.Cards ? "ZCard" : "ZChrome")).Color;
                Check($"{id}: light theme: the active tab differs from what it lies on ({on} on {under})", on != under);
                Close(st); Activate(page); await Task.Delay(700);
                Shot($"ui-look-{id}-left-lod.png");
                S.Theme = "czern";

                S.TopTabs = true; OnSettingsChanged(); await Task.Delay(700);
                Shot($"ui-look-{id}-top.png");
                Check($"{id}: tabs on top: tabs, then {(L.Toolbar ? "the toolbar, then " : "")}the page", At(Strip).Bottom <= At(Host).Top + 1 && AddressBox.IsVisible
                      && (!L.Toolbar || At(TopAddress).Top >= At(Strip).Bottom - 1 && At(TopAddress).Bottom <= At(Host).Top + 1));
                Check($"{id}: tabs on top: nothing under the window buttons", At(Buttons).Right <= At(Caption).Left + 1 && (L.Toolbar || At(AddressBox).Right <= At(Caption).Left + 1));
                if (L.Cards) Check($"{id}: tabs on top: the panels' card starts under the window buttons", At(RailCard).Top >= At(Caption).Bottom && Math.Abs(At(RailCard).Top - At(Rail).Top) < 2);
                WindowState = WindowState.Maximized; await Task.Delay(700);
                Shot($"ui-look-{id}-top-max.png");
                WindowState = WindowState.Normal; await Task.Delay(500);
                var w = Width; Width = MinWidth; await Task.Delay(500);
                if (L.Toolbar) Check($"{id}: narrow window keeps room for tabs ({TabScroll.ActualWidth:0})", TabScroll.ActualWidth >= 120);
                else Note($"INFO {id}: narrowest window, two pinned tabs, the address among the tabs: {TabScroll.ActualWidth:0}px for the rest");
                Shot($"ui-look-{id}-top-narrow.png");
                Width = w; S.TopTabs = false;

                S.IconsOnly = true; OnSettingsChanged(); await Task.Delay(700);
                Shot($"ui-look-{id}-icons.png");
                Check($"{id}: icons only ({Strip.ActualWidth:0})", Strip.ActualWidth < 80 && AddressBox.Parent == TopAddress && At(AddressBox).Left >= At(Strip).Right);
                S.IconsOnly = false;

                S.Folded = true; OnSettingsChanged(); await Task.Delay(500);
                Shot($"ui-look-{id}-folded.png");
                BeginInput(Mode.Normal); await Task.Delay(500);
                Check($"{id}: folded, the address is still within reach", AddressBox.IsVisible && Address.IsFocused && FloatPop.IsOpen != L.Toolbar);
                EndInput(); S.Folded = false; OnSettingsChanged(); await Task.Delay(300);

                Note($"INFO {id}: fullscreen next"); _userFull = true; SetFullscreen(true); await Task.Delay(500);
                Check($"{id}: fullscreen is only the page", !TopAddress.IsVisible && !StripCard.IsVisible && !RailCard.IsVisible && Host.Margin == new Thickness(0));
                _userFull = false; SetFullscreen(false); await Task.Delay(500);
            }
            if (only is not (null or "switch")) { Note("DONE"); return; }
            S.Look = "b"; Check("a dropped look (B) becomes A", L.Id == "a"); OnSettingsChanged();
            NextLook(); await Task.Delay(300); Check("the shortcut goes from A to C", S.Look == "c" && Toast.IsOpen);
            NextLook(); Check("and back to A", S.Look == "a" && AddressBox.Parent == TopAddress);
            S.Look = "classic"; OnSettingsChanged(); Check("the classic look keeps its address in the sidebar", AddressBox.Parent == Strip && !TopAddress.IsVisible);
            OpenStart(); await Task.Delay(500);
            Check("the start page: classic is neither A nor C, the key is shown", StartLook.IsVisible && StartLooks.SelectedItem == null && StartLookKey.Text == Commands.KeyOf("look") && StartLookKey.Text != "");
            NextLook(); await Task.Delay(300); Check("from classic the shortcut goes to A", S.Look == "a");
            Check("the start page's switch follows the shortcut", StartLooks.SelectedIndex == 0);
            Shot("ui-start-look-a.png");
            StartLooks.SelectedIndex = 1; await Task.Delay(500);
            Check("and switches the look itself", S.Look == "c" && _look == "c" && StartLooks.SelectedIndex == 1);
            Shot("ui-start-look-c.png");
            S.StartShowLook = false; OnSettingsChanged(); Check("it can be switched off", !StartLook.IsVisible);
            S.StartShowLook = true; S.Look = "a"; OnSettingsChanged();
            var wel = new WelcomeWindow(this, OnSettingsChanged); wel.Show(); await Task.Delay(900);
            Check("the welcome screen shows the look and its key", ((ListBoxItem)wel.LookList.SelectedItem).Tag is "a" && wel.LookKey.Text == Commands.KeyOf("look"));
            wel.LookList.SelectedIndex = 1; await Task.Delay(600);
            Check("picking C there switches the window behind it", S.Look == "c" && _look == "c");
            ShotOf(wel, "ui-welcome-look.png"); await Task.Delay(300); ShotOf(wel, "ui-welcome-look.png");
            wel.Press(System.Windows.Input.Key.F8); Check("the key works on the welcome screen too", S.Look == "a" && wel.LookList.SelectedIndex == 0);
            wel.Close();
            S.Look = "a"; OnSettingsChanged();
            var set = new SettingsWindow(this, OnSettingsChanged); set.Show(); await Task.Delay(700);
            ShotOf(set, "ui-look-settings.png");
            set.LookList.SelectedIndex = 2; await Task.Delay(400);
            Check("settings switch the look", S.Look == "c" && _look == "c");
            set.Close();
            Note("DONE");
        }
        catch (Exception ex) { Note("FAIL exception: " + ex); }
        finally { Close(); }
    }

    // "parts-a-czern": Settings, the welcome screen, chat, menus and cards in one look and theme
    async Task LookPartsCheck(string which, Tab page, Action<string, bool> Check)
    {
        var (id, theme) = (which.Split('-')[1], which.Split('-')[2]);
        string File_(string name) => $"ui-part-{id}-{theme}-{name}.png";
        void Card(FrameworkElement el, string name) // pop-ups don't show in a window's capture
        {
            var bmp = new System.Windows.Media.Imaging.RenderTargetBitmap((int)el.ActualWidth + 40, (int)el.ActualHeight + 40, 96, 96, System.Windows.Media.PixelFormats.Pbgra32);
            bmp.Render(el);
            var enc = new System.Windows.Media.Imaging.PngBitmapEncoder(); enc.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(bmp));
            using var f = File.Create(Path.Combine(Store.Dir, File_(name))); enc.Save(f);
        }
        static System.Windows.Media.Color Of(object b) => b is System.Windows.Media.SolidColorBrush s ? s.Color : default;

        // the way there: Settings open in the classic look, the look picked in its own list
        S.Look = "classic"; S.Theme = theme; OnSettingsChanged(); await Task.Delay(400);
        var set = new SettingsWindow(this, OnSettingsChanged); set.Show(); await Task.Delay(700);
        double before = set.TabLook.ActualHeight;
        Check($"{which}: classic Settings keep their corners ({set.CardBox.CornerRadius})", set.CardBox.CornerRadius == new CornerRadius(22));
        set.LookList.SelectedIndex = id == "a" ? 1 : 2; await Task.Delay(900);
        Check($"{which}: open Settings follow the switch ({set.CardBox.CornerRadius}, rows {before:0} → {set.TabLook.ActualHeight:0})",
              S.Look == id && set.CardBox.CornerRadius == new CornerRadius(14) && set.TabLook.ActualHeight < before);
        Check($"{which}: the highlight covers the chosen row ({set.TabInd.ActualHeight:0} / {set.TabLook.ActualHeight:0})", Math.Abs(set.TabInd.ActualHeight - set.TabLook.ActualHeight) < 1);
        var sel = Of(set.TabInd.Background);
        Check($"{which}: the chosen category can be told apart ({sel} on {Of(set.CardBox.Background)})", sel.A is > 15 and < 255);
        foreach (var (tab, name) in new[] { (set.TabLook, "look"), (set.TabSearch, "search"), (set.TabPanels, "panels"), (set.TabCustom, "custom"), (set.TabPrivacy, "privacy"), (set.TabAi, "ai"), (set.TabKeys, "keys") })
        {
            tab.IsChecked = true; await Task.Delay(600);
            ShotOf(set, File_("set-" + name));
        }
        set.TabAi.IsChecked = true; await Task.Delay(400);
        set.PageAi.ScrollToVerticalOffset(set.AiAgents.TranslatePoint(new Point(), (UIElement)set.PageAi.Content).Y - 40); await Task.Delay(500);
        ShotOf(set, File_("set-agents"));
        set.Close(); await Task.Delay(300);

        var w = new WelcomeWindow(this, OnSettingsChanged); w.Show(); await Task.Delay(900);
        foreach (int step in new[] { 0, 1, 2, 4 }) { w.GoTo(step); await Task.Delay(700); ShotOf(w, File_("welcome-" + step)); }
        w.GoTo(4); await Task.Delay(200);
        w.NextBtn.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent)); await Task.Delay(500);

        var menu = new ContextMenu { PlacementTarget = Frame, Placement = System.Windows.Controls.Primitives.PlacementMode.Relative, HorizontalOffset = 300, VerticalOffset = 200 };
        menu.Items.Add(new MenuItem { Header = "Nowa karta", Icon = "\uE710", InputGestureText = "Ctrl+T" });
        menu.Items.Add(new MenuItem { Header = "Przypnij", Icon = "\uE718" });
        menu.Items.Add(new Separator());
        menu.Items.Add(new MenuItem { Header = "Wycisz stronę", IsCheckable = true, IsChecked = true });
        menu.Items.Add(new MenuItem { Header = "Zamknij", IsEnabled = false });
        menu.IsOpen = true; await Task.Delay(500); Card(menu, "menu"); menu.IsOpen = false;
        OpenShield(); await Task.Delay(500); Card(ShieldCard, "shield"); ShieldPop.IsOpen = false;
        // a real download (into the test folder) from a loaded page. Only one: a page's second one without a click asks first
        var dl = Open("https://example.com/?dl");
        for (int i = 0; i < 150 && dl.Title != "Example Domain"; i++) await Task.Delay(100);
        dl.View!.CoreWebView2.Profile.DefaultDownloadFolderPath = Store.Dir;
        await dl.View.CoreWebView2.ExecuteScriptAsync("var a=document.createElement('a');a.href=URL.createObjectURL(new Blob(['hej']));a.download='test.txt';document.body.appendChild(a);a.click()");
        for (int i = 0; i < 50 && !(_dls.Count > 0 && _dls[0].Done); i++) await Task.Delay(100);
        Check($"{which}: a download shows in Znatch's card", _dls.Count > 0 && _dls[0].Done && _dlPop?.IsOpen == true);
        Close(dl); Activate(page);
        ShowDownloads(true); await Task.Delay(400); Card((FrameworkElement)_dlPop!.Child, "downloads"); ShowDownloads(false);

        // the chat (nothing is sent anywhere: lines are put in by hand)
        S.AiEnabled = true; S.AgentIntroduced = true; UpdateAgentButton(); await Task.Delay(300);
        var chat = OpenZntchPanel(); await Task.Delay(900);
        Shot(File_("chat-hello"));
        Znatch.Agents.ZntchBrain.Add("ty", "Porównaj mx master 4 i 3s");
        Znatch.Agents.ZntchBrain.Add("krok", "read_page {}");
        Znatch.Agents.ZntchBrain.Add(S.AgentName, "MX Master 4 ma **haptykę**.\n\n## Porównanie\n\n| | 3S | 4 |\n|---|---|---|\n| Bateria | 70 dni | 70 dni |\n| Haptyka | nie | tak |\n\n- **3S**, jeśli chcesz taniej.");
        chat.SetAbout(page, null); await Task.Delay(1500);
        Shot(File_("chat"));
        var ask = chat.Ask("Wysłać formularz na example.com?", true, CancellationToken.None); await Task.Delay(900);
        Shot(File_("chat-ask"));
        chat.CancelAsk(); await Task.Delay(300);
        Check($"{which}: an unanswered request for permission means no", ask.IsCompleted && ask.Result == 0);
        var pick = chat.Choose("Którą opcję wybierasz?", ["Otwórz cennik", "Zleć badaczowi"], CancellationToken.None); await Task.Delay(900);
        Shot(File_("chat-choice"));
        chat.Pick(1); await Task.Delay(300);
        Check($"{which}: picking an answer works", pick.IsCompleted && pick.Result == "Zleć badaczowi");
        // the chat stays open while the look changes: its message box goes back and forth
        var input = FindChild<TextBox>(chat, b => b.AcceptsReturn)!;
        input.Text = "pierwsza\ndruga"; bool bare = input.Template == Znatch.Agents.ChatRender.Bare;
        S.Look = "classic"; OnSettingsChanged(); await Task.Delay(400);
        bool boxed = input.Template != Znatch.Agents.ChatRender.Bare;
        S.Look = id; OnSettingsChanged(); await Task.Delay(400);
        Check($"{which}: the open chat's message box follows the look and keeps its text", bare && boxed && input.Template == Znatch.Agents.ChatRender.Bare && input.Text == "pierwsza\ndruga" && input.ActualHeight > 45);
        Shot(File_("chat-typed"));
    }
}
#endif
