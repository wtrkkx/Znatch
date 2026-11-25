using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace Znatch;

// Split view: up to four pages at once, like Search. 2 = side by side, 3 = one tall + two stacked,
// 4 = a 2×2 grid. Dividers drag to resize; the outlined page gets page commands.
public partial class MainWindow
{
    const int MaxPanes = 4;
    readonly List<Tab> _panes = []; // on screen; [0] leads
    readonly Border[] _cards = new Border[MaxPanes], _rings = new Border[MaxPanes];

    Tab? Lead => _panes.Count > 0 ? _panes[0] : null;
    bool IsSplit => _panes.Count > 1;

    // each page sits on a rounded card; in split view the active one gets an accent ring
    void BuildCards()
    {
        for (int i = MaxPanes - 1; i >= 0; i--)
        {
            var ring = new Border { CornerRadius = new CornerRadius(15), Visibility = Visibility.Collapsed };
            ring.SetResourceReference(Border.BackgroundProperty, "ZAccent");
            var card = new Border { CornerRadius = new CornerRadius(14), BorderThickness = new Thickness(1), Visibility = Visibility.Collapsed };
            card.SetResourceReference(Border.BackgroundProperty, "ZCard");
            card.SetResourceReference(Border.BorderBrushProperty, "ZEdge");
            Host.Children.Insert(0, ring); // ring over card: concentric, page 13 in card 14 in ring 15
            Host.Children.Insert(0, card);
            _cards[i] = card;
            _rings[i] = ring;
        }
    }

    // grid cell of pane i out of n (Host has 3 columns and 3 rows; 1 and 1 are the dividers)
    static (int Row, int Col, int RowSpan, int ColSpan) Cell(int i, int n) => n switch
    {
        <= 1 => (0, 0, 3, 3),
        2 => (0, i == 0 ? 0 : 2, 3, 1),
        3 => i == 0 ? (0, 0, 3, 1) : (i == 1 ? 0 : 2, 2, 1, 1),
        _ => (i < 2 ? 0 : 2, i % 2 == 0 ? 0 : 2, 1, 1),
    };

    static void PutIn(UIElement el, (int Row, int Col, int RowSpan, int ColSpan) c)
    {
        Grid.SetRow(el, c.Row); Grid.SetColumn(el, c.Col);
        Grid.SetRowSpan(el, c.RowSpan); Grid.SetColumnSpan(el, c.ColSpan);
    }

    int _shape = -1; // 0 = one page, else the number of pages: dividers you dragged stay until it changes

    void LayoutPanes()
    {
        bool split = IsSplit && !_full;
        int n = split ? _panes.Count : 1;
        bool rows = split && n >= 3;
        Host.ColumnDefinitions[1].Width = new GridLength(split ? 8 : 0);
        Host.RowDefinitions[1].Height = new GridLength(rows ? 8 : 0);
        int shape = split ? n : 0;
        if (shape != _shape)
        {
            // both sides together: a divider drag leaves pixel widths, and a star next to them would squeeze a page
            _shape = shape;
            Host.ColumnDefinitions[0].Width = new GridLength(1, GridUnitType.Star);
            Host.ColumnDefinitions[2].Width = split ? new GridLength(1, GridUnitType.Star) : new GridLength(0);
            Host.RowDefinitions[0].Height = new GridLength(1, GridUnitType.Star);
            Host.RowDefinitions[2].Height = rows ? new GridLength(1, GridUnitType.Star) : new GridLength(0);
        }
        Splitter.Visibility = split ? Visibility.Visible : Visibility.Collapsed;
        SplitterH.Visibility = rows ? Visibility.Visible : Visibility.Collapsed;
        PutIn(SplitterH, n == 3 ? (1, 2, 1, 1) : (1, 0, 1, 3)); // with three, only the right column is split
        for (int i = 0; i < MaxPanes; i++)
        {
            bool on = !_full && i < n;
            _cards[i].Visibility = on ? Visibility.Visible : Visibility.Collapsed;
            _cards[i].Margin = new Thickness(split ? 1 : 0);
            _rings[i].Visibility = on && split && _panes[i] == _active ? Visibility.Visible : Visibility.Collapsed;
            PutIn(_cards[i], Cell(i, n));
            PutIn(_rings[i], Cell(i, n));
        }
    }

    // put a tab next to the pages already on screen (drag a tab onto the page, or its menu)
    void AddPane(Tab t)
    {
        if (t.IsStart || t.Closing || !_tabs.Contains(t)) return;
        if (_panes.Contains(t)) { Activate(t); return; }
        _panes.RemoveAll(p => p.IsStart); // never split with an empty new tab
        if (_panes.Count >= MaxPanes) { ShowToast("", "Najwyżej 4 strony obok siebie", shake: true); return; }
        _panes.Add(t);
        Activate(t);
    }

    // Ctrl+Alt+← / →: the next page of the split gets the keyboard
    void FocusPane(int step)
    {
        if (!IsSplit) return;
        int i = Math.Max(0, _active == null ? 0 : _panes.IndexOf(_active));
        Activate(_panes[(i + step + _panes.Count) % _panes.Count]);
    }

    // ---------- drag a tab onto the page to split ----------

    Tab? _pressTab;
    Point _pressAt;
    bool _dragging;

    void OnTabPress(object sender, MouseButtonEventArgs e)
    {
        _pressTab = ((FrameworkElement)sender).DataContext as Tab;
        _pressAt = e.GetPosition(this);
        _dragging = false;
    }

    void OnTabDrag(object sender, MouseEventArgs e)
    {
        if (e.LeftButton != MouseButtonState.Pressed) { if (!_dragging) _pressTab = null; return; }
        if (_pressTab == null || (!_dragging && ((FrameworkElement)sender).DataContext != _pressTab)) return;
        var p = e.GetPosition(this);
        if (!_dragging)
        {
            if ((p - _pressAt).Length < 14 || _pressTab.IsStart) return;
            _dragging = true;
            ((UIElement)sender).CaptureMouse(); // keep getting the mouse while it is over the page
            BuildMarks(); // the bookmarks section shows as a drop target while you drag
        }
        bool over = OverHost(p), marks = OverMarks(p);
        DropPop.Width = Host.ActualWidth; DropPop.Height = Host.ActualHeight;
        DropPop.IsOpen = over;
        MarksBox.SetResourceReference(Border.BorderBrushProperty, marks ? "ZAccent" : "ZStroke");
        MarksBox.SetResourceReference(Border.BackgroundProperty, marks ? "ZTint" : "ZHover");
        Cursor = over || marks ? Cursors.Hand : null;
    }

    // true when the press ended a drag (so it isn't also a click)
    bool EndTabDrag(object sender, MouseButtonEventArgs e)
    {
        var tab = _pressTab;
        _pressTab = null;
        if (!_dragging) return false;
        _dragging = false;
        DropPop.IsOpen = false;
        Cursor = null;
        ((UIElement)sender).ReleaseMouseCapture();
        var at = e.GetPosition(this);
        if (tab != null && OverMarks(at)) BookmarkTab(tab);
        else if (tab != null && OverHost(at)) AddPane(tab);
        EndMarksDrop();
        return true;
    }

    void OnTabDragLost(object sender, MouseEventArgs e)
    {
        if (!_dragging) return;
        _dragging = false;
        _pressTab = null;
        DropPop.IsOpen = false;
        Cursor = null;
        EndMarksDrop();
    }

    void EndMarksDrop()
    {
        MarksBox.BorderBrush = Brushes.Transparent;
        MarksBox.Background = Brushes.Transparent;
        BuildMarks();
    }

    bool OverHost(Point p) => new Rect(Host.TranslatePoint(new Point(), this), Host.RenderSize).Contains(p);
}
