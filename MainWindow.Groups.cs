using System.Windows;
using System.Windows.Controls;

namespace Znatch;

// Tab groups: right-click a tab → "Dodaj do grupy". The group's tabs stay together, the header folds them away.
public partial class MainWindow
{
    readonly List<TabGroup> _groups = [];

    List<TabGroup> GroupsHere() => [.. _groups.Where(g => g.Space == _space)];

    TabGroup NewGroup(Tab t)
    {
        RemoveFromGroup(t); // out of the middle of its old group first: that one stays one run of tabs
        int n = GroupsHere().Count;
        var g = new TabGroup { Space = _space, Name = $"Grupa {n + 1}", Color = TabGroup.Colors[n % TabGroup.Colors.Length] };
        _groups.Add(g);
        AddToGroup(t, g);
        return g;
    }

    // the tab joins the group and moves next to its other tabs (a group is one run of tabs)
    void AddToGroup(Tab t, TabGroup g)
    {
        if (t.Pinned) t.Pinned = false;
        var last = _tabs.LastOrDefault(x => x.Group == g && x != t && !x.Closing);
        t.Group = g;
        if (last != null)
        {
            int from = _tabs.IndexOf(t), to = _tabs.IndexOf(last);
            _tabs.Move(from, from > to ? to + 1 : to);
        }
        g.Collapsed = false;
    }

    // out of the group, placed just after it
    void RemoveFromGroup(Tab t)
    {
        if (t.Group is not { } g) return;
        var last = _tabs.LastOrDefault(x => x.Group == g && x != t && !x.Closing);
        t.Group = null;
        if (last != null)
        {
            int from = _tabs.IndexOf(t), to = _tabs.IndexOf(last);
            _tabs.Move(from, from > to ? to + 1 : to);
        }
        DropEmptyGroups();
    }

    void DropEmptyGroups() => _groups.RemoveAll(g => !_tabs.Any(t => t.Group == g && !t.Closing));

    void OnGroupClick(object sender, RoutedEventArgs e)
    {
        if (((FrameworkElement)sender).DataContext is TabGroup g) g.Collapsed = !g.Collapsed;
    }

    void OnGroupMenu(object sender, ContextMenuEventArgs e)
    {
        if (((FrameworkElement)sender).DataContext is not TabGroup g || ((FrameworkElement)sender).ContextMenu is not { } m) return;
        m.Items.Clear();
        var box = new TextBox { Text = g.Name, MinWidth = 160 };
        box.KeyDown += (_, k) => { if (k.Key == System.Windows.Input.Key.Enter) { g.Name = box.Text.Trim().Length > 0 ? box.Text.Trim() : g.Name; m.IsOpen = false; SaveSession(); } };
        m.Items.Add(new MenuItem { Header = box, StaysOpenOnClick = true, ToolTip = "Wpisz nazwę i naciśnij Enter" });
        var colors = new MenuItem { Header = "Kolor" };
        foreach (var c in TabGroup.Colors)
        {
            var swatch = new System.Windows.Shapes.Rectangle { Width = 28, Height = 12, RadiusX = 4, RadiusY = 4, Fill = new TabGroup { Color = c }.Brush };
            var mi = new MenuItem { Header = swatch };
            mi.Click += (_, _) => { g.Color = c; SaveSession(); };
            colors.Items.Add(mi);
        }
        m.Items.Add(colors);
        Item(m, g.Collapsed ? "Rozwiń" : "Zwiń", () => g.Collapsed = !g.Collapsed);
        Item(m, "Rozgrupuj", () => { foreach (var t in _tabs.Where(x => x.Group == g).ToList()) t.Group = null; DropEmptyGroups(); });
        Item(m, "Zamknij grupę", () => { foreach (var t in _tabs.Where(x => x.Group == g && !x.Closing).OrderBy(x => x == _active).ToList()) Close(t); DropEmptyGroups(); });
        m.Opened += (_, _) => { box.Focus(); box.SelectAll(); };
    }

    // "Dodaj do grupy" in a tab's menu
    void AddGroupItems(ContextMenu m, Tab t)
    {
        if (t.IsStart) return;
        var add = new MenuItem { Header = "Dodaj do grupy", Icon = "" };
        Item(add, "Nowa grupa", () => NewGroup(t));
        foreach (var g in GroupsHere().Where(g => g != t.Group)) Item(add, g.Name, () => AddToGroup(t, g));
        m.Items.Add(add);
        if (t.Group != null) Item(m, "Usuń z grupy", () => RemoveFromGroup(t));
    }
}
