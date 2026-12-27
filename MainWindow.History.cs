using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using Microsoft.Web.WebView2.Core;

namespace Znatch;

// taking things out of the history: one address (✕ or Shift+Delete on the list), a span of time, or all of it
public partial class MainWindow
{
    // a page that is still open mustn't put a deleted address back by changing its title or waking up:
    // only really opening it again does
    static void Remember(Tab t, string url, bool visit, bool rewake)
    {
        if (visit) t.Forgotten = null;
        else if (t.Forgotten == url || (rewake && !History.Knows(url))) { t.Forgotten = url; return; }
        else t.Forgotten = null; // the tab has moved on
        History.Add(url, t.Title, visit);
    }

    void Forget(string url) => Forget(v => v.Url == url);

    void Forget(Func<Visit, bool> which)
    {
        var gone = History.Remove(which);
        foreach (var t in _tabs.Where(t => gone.Contains(t.Url))) t.Forgotten = t.Url;
        if (StartPage.IsVisible) UpdateStart(); // its tiles and last pages come from the history
    }

    bool ForgetSelected()
    {
        if (SuggestList.SelectedItem is not Suggestion { Past: true, Url: { } url }) return false;
        int at = SuggestList.SelectedIndex;
        Forget(url);
        UpdateSuggestions();
        SuggestList.SelectedIndex = Math.Min(at, SuggestList.Items.Count - 1); // the next one: several go in a row
        return true;
    }

    void OnForgetClick(object sender, RoutedEventArgs e)
    {
        e.Handled = true;
        SuggestList.SelectedItem = ((FrameworkElement)sender).DataContext;
        ForgetSelected();
    }

    // done: told in words how it went (Settings shows it in its own window); without it, a toast
    internal ContextMenu HistoryMenu(UIElement at, Action<string>? done = null)
    {
        var menu = new ContextMenu { PlacementTarget = at };
        menu.Items.Add(new MenuItem { Header = "Wyczyść historię", IsEnabled = false });
        foreach (var (label, said, since) in new (string, string, Func<DateTime>?)[]
        {
            ("Ostatnia godzina", "Usunięto historię z ostatniej godziny", () => DateTime.Now.AddHours(-1)),
            ("Dzisiaj", "Usunięto dzisiejszą historię", () => DateTime.Today),
            ("Ostatnie 7 dni", "Usunięto historię z ostatnich 7 dni", () => DateTime.Now.AddDays(-7)),
            ("Cała historia", "Usunięto całą historię", null),
        })
        {
            var mi = new MenuItem { Header = label };
            mi.Click += async (_, _) =>
            {
                bool ok = await ClearHistory(since?.Invoke());
                var text = ok ? said : "Lista wyczyszczona, ale silnik stron nie usunął swojej. Spróbuj jeszcze raz";
                if (done != null) done(text + "."); else ShowToast(ok ? "\uE74D" : "\uE7BA", text, shake: !ok);
            };
            menu.Items.Add(mi);
        }
        return menu;
    }

    void ShowHistoryMenu()
    {
        var menu = HistoryMenu(Host);
        menu.Placement = System.Windows.Controls.Primitives.PlacementMode.Relative;
        menu.HorizontalOffset = 16; menu.VerticalOffset = 12;
        menu.IsOpen = true;
    }

    // since: null = everything. The engine keeps its own list of visited pages, one per profile: it goes too
    async Task<bool> ClearHistory(DateTime? since)
    {
        Forget(v => since == null || v.Last >= since);
        try
        {
            var env = await (_env ??= CreateEnv());
            foreach (var name in S.Spaces.Where(s => !s.Incognito).Select(s => s.ProfileName).Append(null).Distinct().ToList())
            {
                var o = env.CreateCoreWebView2ControllerOptions();
                if (name != null) o.ProfileName = name;
                var ctl = await env.CreateCoreWebView2ControllerAsync(new WindowInteropHelper(this).Handle, o);
                try
                {
                    ctl.IsVisible = false;
                    var profile = ctl.CoreWebView2.Profile;
                    // the end is well past now: cut at this very moment, a page opened just before it stayed on the engine's list
                    if (since is { } from) await profile.ClearBrowsingDataAsync(CoreWebView2BrowsingDataKinds.BrowsingHistory, from, DateTime.Now.AddDays(1));
                    else await profile.ClearBrowsingDataAsync(CoreWebView2BrowsingDataKinds.BrowsingHistory);
                }
                finally { ctl.Close(); }
            }
            return true;
        }
        catch (Exception ex) when (ex is COMException or InvalidOperationException or ArgumentException) { return false; }
    }
}
