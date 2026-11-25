using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using Microsoft.Web.WebView2.Core;

namespace Znatch;

// Spaces, like Search and Arc: separate sets of tabs (work, home, a side project). Swipe sideways over the
// tabs (or Ctrl+Alt+[ / ]) to move between them; swipe past the last one to make a new one, either signed
// in like here or completely fresh (its own profile, like a Chrome profile).
public partial class MainWindow
{
    public static readonly string[] SpaceGlyphs = ["", "", "", "", "", "", "", "", "", ""];

    string _space = "main";
    readonly Dictionary<string, (Tab? Active, List<Tab> Panes)> _spaceState = [];

    SpaceDef CurrentSpace => S.Spaces.FirstOrDefault(x => x.Id == _space) ?? S.Spaces[0];
    static SpaceDef? SpaceById(string id) => S.Spaces.FirstOrDefault(x => x.Id == id);

    void SwitchSpace(int step)
    {
        var list = S.Spaces;
        int j = list.FindIndex(x => x.Id == _space) + step;
        if (j >= list.Count) { NewSpaceMenu(); return; } // past the last one: make a new one
        if (j < 0) { ShowToast(CurrentSpace.Glyph, "To pierwsza przestrzeń", shake: true); return; }
        GoToSpace(list[j].Id, step);
    }

    void GoToSpace(string id, int dir = 1)
    {
        if (id == _space || SpaceById(id) == null) return;
        HideAsk();
        if (_editing) EndInput();
        _spaceState[_space] = (_active, [.. _panes]);
        _space = id;
        Tab.CurrentSpace = id;
        S.Space = id;
        S.Save();
        RefreshTabViews();
        _active = null;
        _panes.Clear();
        if (_spaceState.TryGetValue(id, out var st) && st.Active is { Closing: false } a && _tabs.Contains(a) && a.Space == id)
        {
            // the pages come back in their places, then the one you were on gets the keyboard
            _panes.AddRange(st.Panes.Where(p => !p.Closing && _tabs.Contains(p) && p.Space == id).Take(MaxPanes));
            if (!_panes.Contains(a)) _panes.Clear();
            Activate(a);
        }
        else if (Ordered() is { Count: > 0 } o) Activate(o[0]);
        else OpenStart();
        BuildSpaceBar();
        // pose to pose: the new space's tabs slide in from the side you swiped towards
        foreach (UIElement el in new UIElement[] { TabScroll, PinnedList })
        {
            var tr = new TranslateTransform();
            el.RenderTransform = tr;
            tr.BeginAnimation(TranslateTransform.XProperty, new DoubleAnimation(dir * 28, 0, TimeSpan.FromMilliseconds(260))
                { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } });
            el.BeginAnimation(OpacityProperty, new DoubleAnimation(0.2, 1, TimeSpan.FromMilliseconds(200)));
        }
        var sp = CurrentSpace;
        App.ThemeOverride = sp.Theme; // the space's own theme, if it has one
        BuildMarks();
        OnSettingsChanged();
        ShowToast(sp.Glyph, sp.Fresh ? $"{sp.Name} · osobny profil" : sp.Name);
    }

    void RefreshTabViews()
    {
        (PinnedList.ItemsSource as ListCollectionView)?.Refresh();
        (TabsList.ItemsSource as ListCollectionView)?.Refresh();
    }

    // ---------- making, renaming, removing ----------

    void NewSpaceMenu()
    {
        var m = new ContextMenu { PlacementTarget = SpaceBar, Placement = PlacementMode.Top };
        m.Items.Add(new MenuItem { Header = "Nowa przestrzeń", IsEnabled = false });
        Item(m, "Zalogowana jak tutaj", () => NewSpace(fresh: false));
        Item(m, "Zupełnie od nowa (osobny profil, jak w Chrome)", () => NewSpace(fresh: true));
        m.IsOpen = true;
    }

    internal SpaceDef NewSpace(bool fresh)
    {
        var used = S.Spaces.Select(x => x.Glyph).ToHashSet();
        var glyph = SpaceGlyphs.FirstOrDefault(g => !used.Contains(g)) ?? SpaceGlyphs[S.Spaces.Count % SpaceGlyphs.Length];
        var sp = new SpaceDef(Guid.NewGuid().ToString("N")[..8], $"Przestrzeń {S.Spaces.Count + 1}", glyph, fresh);
        S.Spaces.Add(sp);
        S.Save();
        GoToSpace(sp.Id, 1);
        return sp;
    }

    void RenameSpace(SpaceDef sp, string name, string? glyph = null)
    {
        int i = S.Spaces.FindIndex(x => x.Id == sp.Id);
        if (i < 0) return;
        S.Spaces[i] = sp with { Name = name.Trim().Length > 0 ? name.Trim() : sp.Name, Glyph = glyph ?? sp.Glyph };
        S.Save();
        BuildSpaceBar();
    }

    void SetSpaceTheme(SpaceDef sp, string? theme)
    {
        int i = S.Spaces.FindIndex(x => x.Id == sp.Id);
        if (i < 0) return;
        S.Spaces[i] = S.Spaces[i] with { Theme = theme };
        S.Save();
        if (sp.Id == _space) { App.ThemeOverride = theme; OnSettingsChanged(); }
        BuildSpaceBar();
    }

    // its tabs move to the first space; a fresh space's own profile (logins, cookies) is deleted
    void RemoveSpace(SpaceDef sp)
    {
        if (S.Spaces.Count <= 1 || sp.Id == S.Spaces[0].Id) return;
        var home = S.Spaces[0];
        foreach (var t in _tabs.Where(x => x.Space == sp.Id).ToList())
        {
            if (sp.Fresh) Unload(t); // wakes again in the shared profile
            t.Space = home.Id;
        }
        foreach (var g in _groups.Where(g => g.Space == sp.Id)) g.Space = home.Id;
        Znatch.Bookmarks.MoveSpace(sp.Id, home.Id);
        if (sp.Fresh) _ = DeleteProfile("space-" + sp.Id);
        S.Spaces.RemoveAll(x => x.Id == sp.Id);
        _spaceState.Remove(sp.Id);
        S.Save();
        if (_space == sp.Id) { _space = ""; GoToSpace(home.Id, -1); }
        else { RefreshTabViews(); BuildSpaceBar(); }
        ShowToast("", $"Usunięto „{sp.Name}” · karty są w „{home.Name}”");
    }

    void MoveToSpace(Tab t, SpaceDef sp)
    {
        bool otherProfile = (SpaceById(t.Space)?.Fresh ?? false) || sp.Fresh;
        if (otherProfile) Unload(t);
        bool wasShown = _panes.Remove(t);
        t.Group = null; // groups live in one space
        DropEmptyGroups();
        t.Space = sp.Id;
        RefreshTabViews();
        if (t == _active)
        {
            _active = null;
            if (_panes.Count > 0) Activate(_panes[0]);
            else if (Ordered() is { Count: > 0 } o) Activate(o[0]);
            else OpenStart();
        }
        else if (wasShown) _ = Refresh();
        ShowToast(sp.Glyph, $"Przeniesiono do „{sp.Name}”");
    }

    // A profile is deleted through a page of that profile. Its tabs may all be asleep or closed, so a
    // hidden controller of that profile is made just for this. Deleting closes every page still using it.
    async Task DeleteProfile(string name)
    {
        try
        {
            _env ??= CreateEnv();
            var env = await _env;
            var o = env.CreateCoreWebView2ControllerOptions();
            o.ProfileName = name;
            var ctl = await env.CreateCoreWebView2ControllerAsync(new WindowInteropHelper(this).Handle, o);
            ctl.IsVisible = false;
            ctl.CoreWebView2.Profile.Delete();
            ctl.Close();
        }
        catch (Exception ex) when (ex is System.Runtime.InteropServices.COMException or InvalidOperationException or ArgumentException)
        {
            ShowToast("\uE7BA", "Nie udało się usunąć danych tej przestrzeni", shake: true);
        }
    }

    // ---------- the space bar: one small button per space, plus "+" ----------

    void BuildSpaceBar()
    {
        SpaceBar.Children.Clear();
        SpaceBar.Orientation = Tiny ? Orientation.Vertical : Orientation.Horizontal;
        foreach (var sp in S.Spaces)
        {
            bool on = sp.Id == _space;
            var b = new Button
            {
                Content = sp.Glyph, Style = (Style)FindResource("Ghost"), Width = 30, Height = 30, FontSize = 12,
                ToolTip = sp.Fresh ? $"{sp.Name} (osobny profil)" : sp.Name, Tag = sp.Id,
            };
            System.Windows.Automation.AutomationProperties.SetName(b, $"Przestrzeń {sp.Name}");
            if (on) b.SetResourceReference(ForegroundProperty, "ZAccent");
            else b.Opacity = 0.6;
            b.Click += (_, _) => GoToSpace(sp.Id, S.Spaces.FindIndex(x => x.Id == sp.Id) > S.Spaces.FindIndex(x => x.Id == _space) ? 1 : -1);
            b.ContextMenu = SpaceMenu(sp);
            SpaceBar.Children.Add(b);
        }
        var add = new Button { Content = "", Style = (Style)FindResource("Ghost"), Width = 30, Height = 30, FontSize = 10, Opacity = 0.6, ToolTip = "Nowa przestrzeń" };
        System.Windows.Automation.AutomationProperties.SetName(add, "Nowa przestrzeń");
        add.Click += (_, _) => NewSpaceMenu();
        SpaceBar.Children.Add(add);
        FitStrip(); // whether the bar fits depends on how many spaces there are
    }

    ContextMenu SpaceMenu(SpaceDef sp)
    {
        var m = new ContextMenu();
        var box = new TextBox { Text = sp.Name, MinWidth = 160 };
        box.KeyDown += (_, e) => { if (e.Key == System.Windows.Input.Key.Enter) { RenameSpace(sp, box.Text); m.IsOpen = false; } };
        m.Items.Add(new MenuItem { Header = box, StaysOpenOnClick = true, ToolTip = "Wpisz nazwę i naciśnij Enter" });
        var icons = new MenuItem { Header = "Ikona" };
        foreach (var g in SpaceGlyphs)
        {
            var mi = new MenuItem { Header = new TextBlock { Text = g, FontFamily = (FontFamily)FindResource("Icons"), FontSize = 14 } };
            mi.Click += (_, _) => RenameSpace(sp, sp.Name, g);
            icons.Items.Add(mi);
        }
        m.Items.Add(icons);
        var themes = new MenuItem { Header = "Motyw przestrzeni" };
        var global = new MenuItem { Header = "Jak wszędzie (Ustawienia)", IsCheckable = true, IsChecked = sp.Theme == null };
        global.Click += (_, _) => SetSpaceTheme(sp, null);
        themes.Items.Add(global);
        foreach (var (key, def) in App.Themes.Where(x => x.Key != "system"))
        {
            var mi = new MenuItem { Header = def.Name, IsCheckable = true, IsChecked = sp.Theme == key };
            mi.Click += (_, _) => SetSpaceTheme(sp, key);
            themes.Items.Add(mi);
        }
        m.Items.Add(themes);
        if (S.Spaces.Count > 1 && sp.Id != S.Spaces[0].Id)
            Item(m, sp.Fresh ? "Usuń (karty i dane logowania tej przestrzeni)" : "Usuń (karty przejdą do pierwszej)", () => RemoveSpace(sp));
        m.Opened += (_, _) => { box.Focus(); box.SelectAll(); };
        return m;
    }

    // ---------- two-finger swipe over the tabs ----------

    int _swipe;
    DateTime _swipeAt, _swipeLock;

    IntPtr OnWndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        const int WM_MOUSEHWHEEL = 0x020E, WM_SYSCOMMAND = 0x0112, SC_KEYMENU = 0xF100;
        // Alt on its own (held to see tab numbers) must not open the window menu; Alt+Space still does
        if (msg == WM_SYSCOMMAND && (wParam.ToInt64() & 0xFFF0) == SC_KEYMENU && lParam == IntPtr.Zero) { handled = true; return IntPtr.Zero; }
        if (msg != WM_MOUSEHWHEEL || !Strip.IsMouseOver || S.Spaces.Count == 0) return IntPtr.Zero;
        int delta = (short)((wParam.ToInt64() >> 16) & 0xFFFF);
        var now = DateTime.Now;
        if (now - _swipeAt > TimeSpan.FromMilliseconds(250)) _swipe = 0; // a new gesture
        _swipeAt = now;
        handled = true;
        if (now < _swipeLock) { _swipeLock = now.AddMilliseconds(250); return IntPtr.Zero; } // one switch per swipe
        _swipe += delta;
        if (Math.Abs(_swipe) >= 240)
        {
            SwitchSpace(Math.Sign(_swipe));
            _swipe = 0;
            _swipeLock = now.AddMilliseconds(250);
        }
        return IntPtr.Zero;
    }

    void HookSwipe() => HwndSource.FromHwnd(new WindowInteropHelper(this).Handle)?.AddHook(OnWndProc);
}
