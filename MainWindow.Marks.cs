using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace Znatch;

// one bookmark row in the sidebar
public sealed record SideMark(Bookmark Mark, ImageSource? Icon)
{
    public string Title => Mark.Title;
    public string Name => Mark.Title;
    public string Place => MainWindow.HostOf(Url);
    public string Mono => Letter;
    public string Url => Mark.Url;
    public Visibility IconVisibility => Icon == null ? Visibility.Collapsed : Visibility.Visible;
    public Visibility NoIconVisibility => Icon == null ? Visibility.Visible : Visibility.Collapsed;
    public string Letter => Uri.TryCreate(Url, UriKind.Absolute, out var u) && u.Host.Length > 0
        ? char.ToUpperInvariant(u.Host.Replace("www.", "")[0]).ToString() : "•";
}

// Bookmarks in the sidebar (tabs on the left): this space's own plus the shared ones. Drag a tab here to
// bookmark it; click to open; right-click to remove. Collapsible, and hidden with tabs on top or icons only.
public partial class MainWindow
{
    bool _marksOpen = true;

    void BuildMarks()
    {
        var marks = Znatch.Bookmarks.ForSpace(_space).Take(40)
            .Select(b => new SideMark(b, Uri.TryCreate(b.Url, UriKind.Absolute, out var u) ? Logos.Site(u.Host.Replace("www.", "")) : null)).ToList();
        MarksList.ItemsSource = marks;
        MarksList.Visibility = _marksOpen ? Visibility.Visible : Visibility.Collapsed;
        MarksChevron.Text = _marksOpen ? "" : "";
        MarksEmpty.Visibility = marks.Count == 0 && _marksOpen ? Visibility.Visible : Visibility.Collapsed;
        bool sidebar = !S.TopTabs && !Tiny && S.ShowSidebarMarks;
        MarksBox.Visibility = sidebar && (marks.Count > 0 || _dragging) ? Visibility.Visible : Visibility.Collapsed;
    }

    void OnMarksToggle(object sender, RoutedEventArgs e)
    {
        _marksOpen = !_marksOpen;
        BuildMarks();
    }

    void OnMarkClick(object sender, RoutedEventArgs e)
    {
        if (((FrameworkElement)sender).DataContext is not SideMark m) return;
        // a new tab that is still empty takes the page; otherwise the bookmark opens in a new tab
        if (_active is { IsStart: true } t) Go(t, m.Url); else Open(m.Url);
    }

    void OnMarkMenu(object sender, ContextMenuEventArgs e)
    {
        if (((FrameworkElement)sender).DataContext is not SideMark m || ((FrameworkElement)sender).ContextMenu is not { } menu) return;
        menu.Items.Clear();
        Item(menu, "Otwórz w nowej karcie", () => Open(m.Url));
        if (Znatch.Bookmarks.Contains(m.Url, _space)) Item(menu, "Usuń z zakładek", () => Znatch.Bookmarks.Remove(m.Url, m.Mark.Space ?? _space));
        else Item(menu, "Dodaj do zakładek", () => Znatch.Bookmarks.Add([new(m.Title, m.Url, _space)]));
    }

    // a tab dropped on the bookmarks section becomes a bookmark of this space
    bool OverMarks(Point p) => MarksBox.IsVisible && new Rect(MarksBox.TranslatePoint(new Point(), this), MarksBox.RenderSize).Contains(p);

    void BookmarkTab(Tab t)
    {
        if (t.IsStart || t.Private) { ShowToast("", "Karty prywatne nie trafiają do zakładek", shake: true); return; }
        int n = Znatch.Bookmarks.Add([new(t.Title, t.Url, _space)]);
        ShowToast("", n > 0 ? "Dodano do zakładek" : "Ta strona już jest w zakładkach");
    }
}
