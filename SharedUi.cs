using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;

namespace Znatch;

// a browser to bring bookmarks and history over from
public sealed class ImportRow(BrowserSource source) : INotifyPropertyChanged
{
    string _status = "Zakładki i historia";
    bool _busy, _done;

    public BrowserSource Source { get; } = source;
    public string Name => Source.Name;
    public string Status { get => _status; private set { _status = value; On(nameof(Status)); } }
    public bool CanImport => !_busy;
    public string Action => _done ? "Jeszcze raz" : "Przenieś";

    public async Task RunAsync(Action changed)
    {
        if (_busy) return;
        _busy = true; On(nameof(CanImport));
        Status = "Przenoszę…";
        BrowserImport.Result r;
        try { r = await BrowserImport.ImportAsync(Source); }
        catch (Exception ex) { r = new(0, 0, ex.Message); } // an import must never take the window down
        var done = $"{r.Bookmarks} nowych zakładek, {r.History} nowych stron w historii";
        Status = r.Error == null ? "Gotowe: " + done
            : r.Bookmarks > 0 ? $"Zakładki przeniesione ({done}), historii nie udało się odczytać: {r.Error}"
            : "Nie udało się: " + r.Error;
        _busy = false; _done = r.Error == null;
        On(nameof(CanImport)); On(nameof(Action));
        changed();
    }

    public event PropertyChangedEventHandler? PropertyChanged;
    void On(string n) => PropertyChanged?.Invoke(this, new(n));
}

// what Settings and the welcome screen share: the customization list, the import list,
// and one click handler that saves a switch or starts an import, whichever was clicked
public static class SharedUi
{
    public static ListCollectionView Options()
    {
        var v = new ListCollectionView(Customize.Options);
        v.GroupDescriptions.Add(new PropertyGroupDescription(nameof(CustomOption.Group)));
        return v;
    }

    // built-in panels in their groups (AI, Komunikatory, Muzyka), each with its on/off state
    public static System.Collections.IEnumerable PanelGroups()
    {
        var on = Settings.Current.Panels;
        return Settings.BuiltinPanels.GroupBy(p => p.Group)
            .Select(g => new { g.Key, Items = g.Select(p => new PanelToggle(p, on.Contains(p.Name))).ToList() }).ToList();
    }

    // a panel switch was clicked: keep the list in sync, save, apply
    public static void TogglePanel(object sender, Action changed)
    {
        if (((FrameworkElement)sender).DataContext is not PanelToggle p) return;
        var list = Settings.Current.Panels;
        list.Remove(p.Def.Name);
        if (((CheckBox)sender).IsChecked == true) list.Add(p.Def.Name);
        Settings.Current.Save();
        changed();
    }

    public static List<ImportRow> Imports() => [.. BrowserImport.Detect().Select(s => new ImportRow(s))];

    public static void Wire(Window w, Action changed) =>
        w.AddHandler(ButtonBase.ClickEvent, new RoutedEventHandler(async (_, e) =>
        {
            if (e.OriginalSource is not FrameworkElement fe) return;
            if (fe.DataContext is CustomOption) { Settings.Current.Save(); changed(); }
            else if (fe is Button && fe.DataContext is ImportRow row) await row.RunAsync(changed);
        }));
}
