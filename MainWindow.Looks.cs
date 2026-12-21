using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;

namespace Znatch;

// What the looks (Looks.cs) need beyond measurements: the toolbar above the page, the hairlines and cards
// around the parts, the sidebar's footer, and the start page's arrangement.
public partial class MainWindow
{
    static Look L => Look.Current;
    string? _look;   // the one on screen
    bool _stripIn;   // the tab bar takes part in the window's layout (not folded, not floating, not fullscreen)
    double Line => L.Edge ? 1 : 0;

    void NextLook()
    {
        S.Look = Look.Next.Id;
        S.Save();
        OnSettingsChanged();
        ShowToast("\uE771", $"Wygląd {L.Name}  ·  {(Commands.KeyOf("look") is { Length: > 0 } k ? k : "Ustawienia")}: następny");
    }

    // corners, gaps and the start page: once per switch (ApplyLayout does the rest on every layout change)
    void ApplyLook()
    {
        if (_look == L.Id) return;
        _look = L.Id;
        for (int i = 0; i < MaxPanes; i++)
        {
            _cards[i].CornerRadius = new CornerRadius(L.Edge ? 0 : L.Page + 1);
            _cards[i].BorderThickness = new Thickness(L.Edge ? 0 : 1);
            _rings[i].CornerRadius = new CornerRadius(L.Edge ? 0 : L.Page + 2);
        }
        PanelCard.CornerRadius = new CornerRadius(L.Edge ? 0 : L.Panel + (L.Classic ? 2 : 1));
        PanelCard.BorderThickness = L.Edge ? new Thickness(1, 0, 0, 0) : new Thickness(1);
        PanelCard.Margin = new Thickness(L.Edge ? 5 : L.Gap, 0, 0, 0); // the drag handle's room
        PanelGrip.Width = L.Edge ? 5 : 10;
        FloatCard.CornerRadius = new CornerRadius(L.Edge ? 4 : L.Page + 1);
        StripCard.CornerRadius = RailCard.CornerRadius = new CornerRadius(L.Page + 1);
        Resources["AddrR"] = new CornerRadius(L.Field);
        Resources["AddrEdge"] = new Thickness(L.Edge ? 0 : 1);
        Resources["BtnR"] = new CornerRadius(L.Button);
        Resources["TabEdge"] = new Thickness(L.Classic ? 1 : 0);
        Resources["TabWeight"] = L.Classic ? FontWeights.SemiBold : FontWeights.Normal; // the lighter row says it
        Resources["TabSleep"] = L.Classic ? 0.5 : 0.7; // these titles are muted already
        Resources["PillR"] = new CornerRadius(L.Classic ? 10 : L.Button);
        BrandText.FontSize = L.Classic ? 17 : 15;
        MarksBox.CornerRadius = new CornerRadius(L.TabR);
        LayoutStart();
        LayoutPanes();
        foreach (var t in _tabs) if (t.View is { } v) v.Margin = PageMargin;
        // pages are windows of their own: cut their corners again once the new sizes are in
        Dispatcher.InvokeAsync(() =>
        {
            foreach (var t in _tabs) if (t.View is { } v) Round(v);
            foreach (var (_, p) in _panelViews) Round(p.View, L.Panel);
        }, DispatcherPriority.Loaded);
    }

    // inset inside its card (1) or inside the accent ring in split view (2); edge to edge in fullscreen
    Thickness PageMargin => new(_full ? 0 : IsSplit ? 2 : L.Edge ? 0 : 1);

    // ---------- the toolbar: back, forward, reload, address ----------

    void OnNavBack(object sender, RoutedEventArgs e) { if (Core?.CanGoBack == true) Core.GoBack(); }
    void OnNavForward(object sender, RoutedEventArgs e) { if (Core?.CanGoForward == true) Core.GoForward(); }
    void OnNavReload(object sender, RoutedEventArgs e) => Core?.Reload();

    void UpdateNav()
    {
        void Set(Button b, bool on) { b.IsEnabled = on; b.Opacity = on ? 1 : 0.35; }
        Set(NavBack, Core?.CanGoBack == true);
        Set(NavForward, Core?.CanGoForward == true);
        Set(NavReload, Core != null);
    }

    void PlaceToolbar()
    {
        bool top = S.TopTabs && _stripIn;
        double left = _stripIn && !S.TopTabs ? Strip.Width + Strip.Margin.Left + Strip.Margin.Right + Line : 0;
        if (!L.Toolbar) // icons only: just the address, from the page's edge to the window buttons
        {
            TopAddress.Margin = new Thickness(left + 4, 4, CaptionReserve, 0);
            return;
        }
        double y = (top ? L.TopStrip + Line : 0) + (L.Band - 36) / 2;
        double pad = left > 0 && !L.Edge ? 0 : L.Edge ? 4 : L.Gap;
        TopAddress.Margin = new Thickness(left + pad, y, top ? Math.Max(L.Gap, 4) : CaptionReserve, 0);
    }

    // The address at rest: the site stands out, the rest of the link steps back. The whole link is there once you click it.
    void ShowAddress()
    {
        bool rest = L.Toolbar && !_editing && Uri.TryCreate(Address.Text, UriKind.Absolute, out var u) && u.Scheme is "http" or "https";
        AddressView.Visibility = Vis(rest);
        if (!rest) { Address.ClearValue(ForegroundProperty); return; }
        Address.Foreground = Brushes.Transparent;
        var at = new Uri(Address.Text);
        AddressScheme.Text = at.Scheme == "http" ? "http://" : ""; // not encrypted: say so
        AddressHost.Text = at.Authority.StartsWith("www.") ? at.Authority[4..] : at.Authority;
        AddressRest.Text = at.PathAndQuery + at.Fragment is { Length: > 1 } r ? r : "";
    }

    // ---------- the tab bar's footer: spaces, extensions, settings ----------

    void LayoutFooter(bool top, bool tiny)
    {
        bool row = !L.Classic && !top && !tiny; // one row: spaces on the left, buttons on the right
        if (Foot.Children.IndexOf(Buttons) == 0 != row)
        {
            Foot.Children.Remove(Buttons);
            Foot.Children.Insert(row ? 0 : 1, Buttons);
        }
        DockPanel.SetDock(FootBox, top ? Dock.Right : Dock.Bottom);
        DockPanel.SetDock(Buttons, top || row ? Dock.Right : Dock.Bottom);
        DockPanel.SetDock(SpaceScroll, top ? Dock.Right : row ? Dock.Left : Dock.Bottom);
        // the address isn't at the right end of the tabs any more: keep the window buttons' room free here
        FootBox.Margin = new Thickness(0, 0, top && L.Toolbar ? CaptionReserve : 0, 0);
        FootBox.BorderThickness = new Thickness(0, L.Edge && !top ? 1 : 0, 0, 0);
        double size = L.Edge ? 30 : 36;
        foreach (var b in new[] { LayoutBtn, ExtBtn, SettingsBtn }) { b.Width = L.Edge ? 32 : 36; b.Height = size; }
        Buttons.Orientation = tiny ? Orientation.Vertical : Orientation.Horizontal;
        Buttons.HorizontalAlignment = tiny && !L.Classic ? HorizontalAlignment.Center : HorizontalAlignment.Stretch;
        if (L.Classic)
        {
            Buttons.Margin = top ? new Thickness(0, 8, 0, 8) : new Thickness(8, 4, 8, 8);
            SpaceScroll.Margin = top ? new Thickness(0, 8, 2, 8) : new Thickness(8, 0, 8, 2);
        }
        else
        {
            Buttons.VerticalAlignment = SpaceScroll.VerticalAlignment = VerticalAlignment.Center;
            double pad = L.Edge ? 1 : 6;
            Buttons.Margin = top ? new Thickness(0) : new Thickness(0, pad, row ? Math.Max(2, pad) : 0, pad);
            SpaceScroll.Margin = top ? new Thickness(0, 0, 2, 0) : row ? new Thickness(L.BrandX - 9, pad, 4, pad) : new Thickness(0, 0, 0, pad);
        }
        SpaceScroll.HorizontalAlignment = top || tiny ? HorizontalAlignment.Center : HorizontalAlignment.Left;
    }

    // ---------- the start page: the same pieces, arranged per look ----------

    void LayoutStart()
    {
        bool classic = L.Classic, a = L.Id == "a", b = L.Edge, c = L.Cards;
        bool inline = a || b;
        var side = inline ? HorizontalAlignment.Left : HorizontalAlignment.Center; // A and B: everything starts on one line

        StartBody.MaxWidth = classic ? 660 : a ? 640 : b ? 760 : 480;
        StartBody.VerticalAlignment = b ? VerticalAlignment.Top : VerticalAlignment.Center;
        // a little above the middle; not a negative margin, that would cut the clock off when the page is taller than the window
        StartBody.Margin = classic ? new Thickness(24, 0, 24, 40) : new Thickness(32, b ? 28 : 24, 32, b ? 28 : 48);

        // the clock and the logo: classic has the clock first, the new ones the logo
        StartHead.Children.Clear();
        foreach (var el in classic ? new UIElement[] { ClockBox, StartLogo } : [StartLogo, ClockBox]) StartHead.Children.Add(el);
        StartHead.Orientation = inline ? Orientation.Horizontal : Orientation.Vertical;
        StartHead.HorizontalAlignment = side;
        StartLogo.Width = StartLogo.Height = classic ? 34 : a ? 22 : b ? 15 : 40;
        StartLogo.StrokeThickness = classic ? 3.2 : a ? 2.4 : b ? 1.8 : 3.4;
        StartLogo.Margin = inline ? new Thickness(0, 0, a ? 14 : 10, 0) : new Thickness(0);
        StartLogo.VerticalAlignment = VerticalAlignment.Center;
        ClockBox.Orientation = classic ? Orientation.Vertical : Orientation.Horizontal;
        ClockBox.Margin = classic ? new Thickness(0, 0, 0, 18) : c ? new Thickness(0, 14, 0, 0) : new Thickness(0);
        StartClock.FontSize = classic ? 54 : a ? 28 : b ? 15 : 14;
        StartClock.FontWeight = classic ? FontWeights.Light : a ? FontWeights.Normal : FontWeights.Medium;
        StartDate.Margin = classic ? new Thickness(0) : new Thickness(a ? 12 : 8, 0, 0, a ? 6 : b ? 1.5 : 1);
        StartDate.VerticalAlignment = classic ? VerticalAlignment.Top : VerticalAlignment.Bottom;
        StartMode.HorizontalAlignment = side;

        StartBox.Height = classic ? 56 : a ? 44 : b ? 38 : 50;
        StartBox.Margin = new Thickness(0, classic ? 26 : a ? 16 : b ? 14 : 24, 0, 0);
        double r = classic ? 16 : a ? 10 : b ? 0 : 14;
        StartField.CornerRadius = StartRing.CornerRadius = new CornerRadius(r);
        StartField.BorderThickness = b ? new Thickness(0, 0, 0, 1) : new Thickness(1);
        StartRing.BorderThickness = b ? new Thickness(0, 0, 0, 1.5) : new Thickness(1.5);
        StartField.SetResourceReference(Border.BackgroundProperty, b ? "ZPage" : "ZField");
        StartField.SetResourceReference(Border.BorderBrushProperty, b ? "ZStrokeStrong" : "ZEdge");
        StartField.Effect = classic ? new System.Windows.Media.Effects.DropShadowEffect { BlurRadius = 14, ShadowDepth = 3, Direction = 270, Opacity = 0.12 } : null;
        StartInput.FontSize = StartHint.FontSize = classic ? 17 : b ? 14 : 15;
        // the engine's logo sits 10 inside its button: in B it starts on the common line
        StartEngineBtn.Margin = new Thickness(classic ? 8 : a ? 3 : b ? -10 : 6, 0, 0, 0);
        double text = classic ? 70 : a ? 62 : b ? 50 : 68;
        StartInput.Margin = new Thickness(text, 0, 22, 0);
        StartHint.Margin = new Thickness(text + 2, 0, 22, 0);
        StartModes.HorizontalAlignment = side;
        StartModes.Margin = new Thickness(0, classic ? 14 : 12, 0, 0);

        foreach (var h in new[] { TopHead, RecentHead, MarksHead })
        {
            h.Margin = classic ? new Thickness(10, 0, 0, h == RecentHead ? 2 : 0) : new Thickness(c ? 12 : 0, 0, 0, a ? 10 : 4);
            h.FontWeight = FontWeights.Normal;
        }
        var tiles = (DataTemplate)Resources[a ? "SiteSmall" : b ? "SiteLine" : "SiteTemplate"];
        foreach (var list in new[] { TopSites, StartBookmarks })
        {
            list.ItemTemplate = tiles;
            list.ItemsPanel = (ItemsPanelTemplate)Resources[b ? "VPanel" : "Wrap"];
            list.HorizontalAlignment = b ? HorizontalAlignment.Stretch : side;
        }
        StartRecent.ItemTemplate = (DataTemplate)Resources[b ? "MarkLine" : "MarkRow"];
        StartRecent.MaxWidth = classic ? 520 : double.PositiveInfinity;
        StartRecent.Margin = new Thickness(a ? -12 : 0, a ? -4 : 0, 0, 0); // the rows' icons, not their hover, start on the line
        BookmarksBox.Margin = new Thickness(0, classic ? 18 : 24, 0, 0);
        PlaceStartColumns();
    }

    // A: shortcuts and recent pages side by side; one of them alone takes the whole width
    void PlaceStartColumns()
    {
        bool two = L.Id == "a" && TopSitesBox.Visibility == Visibility.Visible && RecentBox.Visibility == Visibility.Visible;
        double first = L.Classic ? 30 : 28;
        Grid.SetColumnSpan(TopSitesBox, two ? 1 : 2);
        Grid.SetRow(RecentBox, two ? 0 : 1);
        Grid.SetColumn(RecentBox, two ? 1 : 0);
        Grid.SetColumnSpan(RecentBox, two ? 1 : 2);
        TopSitesBox.Margin = new Thickness(0, first, 0, 0);
        RecentBox.Margin = two ? new Thickness(32, first, 0, 0) : new Thickness(0, L.Classic ? 18 : 24, 0, 0);
    }
}
