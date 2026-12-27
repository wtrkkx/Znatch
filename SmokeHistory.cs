#if DEBUG
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;

namespace Znatch;

// "--smoke-looks history": taking single addresses, a span of time or everything out of the history.
public partial class MainWindow
{
    async Task HistoryCheck(Tab page, Action<string, bool> Check, Action<string> Shot)
    {
        S.AskBubble = false;
        bool Known(string url) => History.Recent(url, 50).Any(v => v.Url == url);
        Visit Seen(string name, TimeSpan ago) => new($"https://{name}.test/", name, 3, DateTime.Now - ago);
        string Saved() => File.ReadAllText(Path.Combine(Store.Dir, "history.json"));

        History.Merge([Seen("teraz", TimeSpan.FromMinutes(5)), Seen("trzy-dni", TimeSpan.FromDays(3)), Seen("miesiac", TimeSpan.FromDays(30))]);
        var copy = Path.Combine(Backup.Make("test")!, "history.json"); // what an update leaves behind

        // one address, from the list under the address field
        Activate(); BeginInput(Mode.History); Address.Text = "trzy-dni"; await Task.Delay(500);
        Button? Cross() => SuggestList.ItemContainerGenerator.ContainerFromIndex(0) is { } row ? Inside<Button>(row) : null;
        Check($"Ctrl+H: an entry has its own delete button ({SuggestList.Items.Count})", SuggestList.Items.Count == 1 && Cross() is { IsVisible: true });
        if (Cross() is { } cross)
        {
            cross.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, 0, MouseButton.Left) { RoutedEvent = Mouse.PreviewMouseUpEvent });
            Check("pressing it doesn't open the page", _editing && _mode == Mode.History && page.Url.Contains("wikipedia"));
            cross.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
        }
        Check("…the entry is gone and the rest stays", !Known("https://trzy-dni.test/") && Known("https://teraz.test/") && Known("https://miesiac.test/"));
        Check("…from the file at once", !Saved().Contains("trzy-dni.test") && Saved().Contains("teraz.test"));
        Check("…and from the copies made before updates", !File.ReadAllText(copy).Contains("trzy-dni.test") && File.ReadAllText(copy).Contains("teraz.test"));
        Address.Text = ""; await Task.Delay(400);
        int rows = SuggestList.Items.Count;
        SuggestList.SelectedIndex = 2;
        var third = (Suggestion)SuggestList.SelectedItem;
        Shot("ui-history.png"); ShotOfPopup("ui-history-list.png");
        Check("Shift+Delete takes out the selected one", ForgetSelected() && !Known(third.Url!));
        Check($"…the list stays open, on the next one ({SuggestList.SelectedIndex} of {rows})", Suggest.IsOpen && SuggestList.SelectedIndex == 2);
        EndInput();
        BeginInput(Mode.FindTab); await Task.Delay(300); SuggestList.SelectedIndex = 0;
        Check("an open tab on the list has nothing to delete", SuggestList.Items.Count > 0 && Cross() is not { IsVisible: true } && !ForgetSelected());
        EndInput();

        // a page still open doesn't put itself back when its title changes or when it wakes up
        await page.View!.CoreWebView2.ExecuteScriptAsync("document.title='Zmieniony 1'"); await Task.Delay(500);
        Check("an open page is in the history", Known(page.Url));
        Forget(page.Url);
        await page.View!.CoreWebView2.ExecuteScriptAsync("document.title='Zmieniony 2'"); await Until(() => page.Title == "Zmieniony 2"); await Task.Delay(300);
        Check("deleted, it stays out when its title changes", page.Title == "Zmieniony 2" && !Known(page.Url));
        Unload(page); page.Forgotten = null; page.Rewake = true; Activate(page); // as after a restart
        await Until(() => page is { Loading: false, View.CoreWebView2: not null } && page.Title.Contains("Map")); await Task.Delay(500);
        Check($"…and when it wakes up ({page.Title})", page.Title.Contains("Map") && !Known(page.Url));
        page.View!.CoreWebView2.Reload(); await Task.Delay(300); await Until(() => !page.Loading && Known(page.Url));
        Check("…until you really open it again", Known(page.Url));

        // a span of time, then everything; the engine keeps a list of its own
        Check("Ctrl+Shift+Delete is the shortcut", Commands.Find("Ctrl+Shift+Delete")?.Id == "clear-history" && Actions().ContainsKey("clear-history"));
        var menu = HistoryMenu(Host);
        Check($"the menu offers spans of time ({string.Join(", ", menu.Items.OfType<MenuItem>().Select(m => m.Header))})", menu.Items.OfType<MenuItem>().Count(m => m.IsEnabled) == 4);
        await ClearHistory(DateTime.Now.AddSeconds(5)); // nothing is that new: both lists keep what they have
        Check($"pages from before the span stay, with the engine too ({EngineKnows()})", Known("https://teraz.test/") && await Until(() => EngineKnows() > 0, 20000));
        await ClearHistory(DateTime.Now.AddHours(-1));
        Check("the last hour goes, older entries stay", !Known("https://teraz.test/") && !Known(page.Url) && Known("https://miesiac.test/"));
        Check("…in the copies too", !File.ReadAllText(copy).Contains("teraz.test") && File.ReadAllText(copy).Contains("miesiac.test"));
        Check("…and the open page stays open", !page.Closing && _tabs.Contains(page) && page.Url.Contains("wikipedia"));
        Check($"…the engine forgets it as well ({EngineKnows()} left)", await Until(() => EngineKnows() == 0, 20000));
        var set = new SettingsWindow(this, OnSettingsChanged, "privacy"); set.Show();
        await Task.Delay(500); set.Cleared.BringIntoView(); await Task.Delay(400); ShotOf(set, "ui-history-settings.png");
        string said = "";
        ((MenuItem)HistoryMenu(set.Cleared, x => said = x).Items[^1]!).RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        await Until(() => said != ""); set.Close();
        Check($"the last one in the menu clears it all and says so ({said})", said == "Usunięto całą historię.");
        Check("everything goes", !History.Recent("", 5000).Any() && !Saved().Contains("http") && !File.ReadAllText(copy).Contains("http"));
        UpdateStart();
        Check("the start screen has no most visited and last pages left", TopSites.Items.Count == 0 && StartRecent.Items.Count == 0);
    }

    // how many addresses of web pages the engine's own database has; -1 = can't read it
    static int EngineKnows()
    {
        try
        {
            var from = Directory.EnumerateFiles(Store.Dir, "History", SearchOption.AllDirectories).First(f => f.Contains("EBWebView"));
            var to = Path.Combine(Store.Dir, "history-check.db");
            foreach (var end in new[] { "", "-journal" })
            {
                File.Delete(to + end);
                if (!File.Exists(from + end)) continue;
                using var src = new FileStream(from + end, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                using var dst = File.Create(to + end);
                src.CopyTo(dst);
            }
            using var db = new Microsoft.Data.Sqlite.SqliteConnection($"Data Source={to};Pooling=False");
            db.Open();
            using var cmd = db.CreateCommand();
            cmd.CommandText = "SELECT count(*) FROM urls WHERE url LIKE 'http%'";
            return Convert.ToInt32(cmd.ExecuteScalar());
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or Microsoft.Data.Sqlite.SqliteException) { return -1; }
    }

    static T? Inside<T>(DependencyObject o) where T : DependencyObject
    {
        for (int i = 0; i < System.Windows.Media.VisualTreeHelper.GetChildrenCount(o); i++)
        {
            var c = System.Windows.Media.VisualTreeHelper.GetChild(o, i);
            if ((c as T ?? Inside<T>(c)) is { } hit) return hit;
        }
        return null;
    }

    // popups are windows of their own: the usual picture leaves them out
    void ShotOfPopup(string name)
    {
        var el = (FrameworkElement)Suggest.Child;
        var s = System.Windows.Media.VisualTreeHelper.GetDpi(el);
        var bmp = new System.Windows.Media.Imaging.RenderTargetBitmap((int)((el.ActualWidth + 24) * s.DpiScaleX), (int)((el.ActualHeight + 14) * s.DpiScaleY), s.PixelsPerInchX, s.PixelsPerInchY, System.Windows.Media.PixelFormats.Pbgra32);
        bmp.Render(el);
        var png = new System.Windows.Media.Imaging.PngBitmapEncoder();
        png.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(bmp));
        using var f = File.Create(Path.Combine(Store.Dir, name));
        png.Save(f);
    }
}
#endif
