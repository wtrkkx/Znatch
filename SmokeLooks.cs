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
            NextLook(); Check("from classic the shortcut goes to A", S.Look == "a");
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
}
#endif
