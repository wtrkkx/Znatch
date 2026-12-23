using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;

namespace Znatch;

// Shown once, the first time Znatch starts: the few choices that matter, each applied live,
// so the browser behind the card changes as you pick. Everything stays editable in Settings.
public partial class WelcomeWindow : Window
{
    static readonly (string Title, string Sub)[] Steps =
    [
        ("Witaj w Znatch", "Ustawmy kilka rzeczy — to chwila. Wszystko zmienisz potem w Ustawieniach."),
        ("Wyszukiwarka", "Ta, w której szukasz domyślnie. Na nowej karcie zawsze możesz wybrać inną."),
        ("Panele boczne", "Strony obok tej, którą czytasz — jak w Operze GX. Włącz te, których używasz."),
        ("Przenieś swoje dane", "Zakładki i historia z przeglądarki, której używałeś do tej pory."),
        ("Dostosuj po swojemu", "Zostaw tylko to, czego potrzebujesz — jak w Firefoksie."),
    ];
    static readonly string[] ThemePicks = ["system", "czern", "ocean", "neon", "las", "wisnia", "lod", "biel"];

    readonly Action _changed;
    readonly bool _ready;
    int _step;
    bool _closing;

    FrameworkElement[] Pages_ => [P0, P1, P2, P3, P4];

    public WelcomeWindow(Window owner, Action changed)
    {
        _changed = changed;
        Owner = owner;
        InitializeComponent();
        var r = WindowRect.Of(owner);
        Left = r.Left; Top = r.Top; Width = r.Width; Height = r.Height;
        CardBox.Width = Math.Min(640, Width - 24);
        // one fixed height for every step: a card that resized per step made the whole thing jump
        CardBox.Height = Math.Max(300, Math.Min(620, Height - 48));

        var s = Settings.Current;
        Theme.ItemsSource = App.Themes.Where(t => ThemePicks.Contains(t.Key)).ToList();
        Theme.SelectedItem = App.Themes.FirstOrDefault(p => p.Key == s.Theme, App.Themes.First());
        Layout.SelectedIndex = s.LayoutIndex;
        LookList.SelectedItem = LookList.Items.Cast<ListBoxItem>().FirstOrDefault(i => (string)i.Tag == s.Look);
        LookKey.Text = Commands.KeyOf("look");
        LookKeyBox.Visibility = LookKey.Text == "" ? Visibility.Collapsed : Visibility.Visible;
        var engines = new ListCollectionView(Settings.Engines.ToList());
        engines.GroupDescriptions.Add(new PropertyGroupDescription(nameof(EngineDef.Group)));
        Engine.ItemsSource = engines;
        Engine.SelectedItem = Settings.EngineByName(s.Engine);
        PanelGroups.ItemsSource = SharedUi.PanelGroups();
        var imports = SharedUi.Imports();
        ImportList.ItemsSource = imports;
        ImportEmpty.Visibility = imports.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        OptionList.ItemsSource = SharedUi.Options();
        SharedUi.Wire(this, changed);
        for (int i = 0; i < Steps.Length; i++)
            Dots.Children.Add(new Rectangle { Height = 6, Width = 6, RadiusX = 3, RadiusY = 3, Margin = new Thickness(0, 0, 6, 0) });
        _ready = true;
        ShowStep(0, animate: false);
    }

    void OnLoaded(object sender, RoutedEventArgs e)
    {
        Backdrop.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 0.55, Ms(260)));
        var g = (TransformGroup)CardBox.RenderTransform;
        var spring = new LookEase { Amplitude = 0.35, EasingMode = EasingMode.EaseOut };
        var pop = new DoubleAnimation(0.94, 1, Ms(420)) { EasingFunction = spring };
        ((ScaleTransform)g.Children[0]).BeginAnimation(ScaleTransform.ScaleXProperty, pop);
        ((ScaleTransform)g.Children[0]).BeginAnimation(ScaleTransform.ScaleYProperty, pop);
        ((TranslateTransform)g.Children[1]).BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(28, 0, Ms(420)) { EasingFunction = spring });
        CardBox.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, Ms(220)));
        NextBtn.Focus();
    }

    static Duration Ms(int ms) => new(TimeSpan.FromMilliseconds(ms));

    // ---------- steps ----------

    void ShowStep(int i, bool animate = true)
    {
        int from = _step;
        _step = i;
        var pages = Pages_;
        for (int k = 0; k < pages.Length; k++) pages[k].Visibility = k == i ? Visibility.Visible : Visibility.Collapsed;
        StepTitle.Text = Steps[i].Title;
        StepSub.Text = Steps[i].Sub;
        BackBtn.Visibility = i == 0 ? Visibility.Collapsed : Visibility.Visible;
        NextBtn.Content = i == Steps.Length - 1 ? "Zaczynamy" : "Dalej";
        SkipBtn.Visibility = i == Steps.Length - 1 ? Visibility.Collapsed : Visibility.Visible;

        // progress: the current dot stretches into a short bar in the accent
        for (int k = 0; k < Dots.Children.Count; k++)
        {
            var dot = (Rectangle)Dots.Children[k];
            dot.SetResourceReference(Shape.FillProperty, k == i ? "ZAccent" : "ZStrokeStrong");
            dot.BeginAnimation(WidthProperty, new DoubleAnimation(k == i ? 22 : 6, Ms(animate ? 260 : 0))
                { EasingFunction = new LookEase { Amplitude = 0.4, EasingMode = EasingMode.EaseOut } });
        }
        if (!animate) return;
        // pose to pose: the new step slides in from the side you're heading to
        var page = pages[i];
        var tr = new TranslateTransform();
        page.RenderTransform = tr;
        tr.BeginAnimation(TranslateTransform.XProperty, new DoubleAnimation(i > from ? 26 : -26, 0, Ms(300))
            { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } });
        page.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, Ms(220)));
        foreach (UIElement t in new UIElement[] { StepTitle, StepSub })
            t.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, Ms(240)));
    }

    void OnNext(object sender, RoutedEventArgs e)
    {
        if (_step < Steps.Length - 1) ShowStep(_step + 1);
        else Finish();
    }

    void OnBack(object sender, RoutedEventArgs e)
    {
        if (_step > 0) ShowStep(_step - 1);
    }

    void OnSkip(object sender, RoutedEventArgs e) => Finish();

    void OnKey(object sender, KeyEventArgs e)
    {
        var m = Keyboard.Modifiers;
        if (Press(e.Key == Key.System ? e.SystemKey : e.Key, m)) e.Handled = true;
    }

    internal bool Press(Key key, ModifierKeys m = ModifierKeys.None)
    {
        if (key == Key.Escape) { Finish(); return true; }
        // the key this screen teaches works here too
        if (Commands.Gesture(key, m.HasFlag(ModifierKeys.Control), m.HasFlag(ModifierKeys.Shift), m.HasFlag(ModifierKeys.Alt)) is not { } g
            || Commands.Find(g)?.Id != "look") return false;
        LookList.SelectedItem = LookList.Items.Cast<ListBoxItem>().First(i => (string)i.Tag == Look.Next.Id);
        return true;
    }

    // finishing, skipping or closing it any other way (Alt+F4) all count: the welcome never comes back
    protected override void OnClosing(System.ComponentModel.CancelEventArgs e)
    {
        MarkDone();
        base.OnClosing(e);
    }

    static void MarkDone()
    {
        if (Settings.Current.Onboarded) return;
        Settings.Current.Onboarded = true;
        Settings.Current.Save();
    }

    void Finish()
    {
        if (_closing) return;
        _closing = true;
        MarkDone();
        var g = (TransformGroup)CardBox.RenderTransform;
        var shrink = new DoubleAnimation(0.96, Ms(160)) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseIn } };
        ((ScaleTransform)g.Children[0]).BeginAnimation(ScaleTransform.ScaleXProperty, shrink);
        ((ScaleTransform)g.Children[0]).BeginAnimation(ScaleTransform.ScaleYProperty, shrink);
        Backdrop.BeginAnimation(OpacityProperty, new DoubleAnimation(0, Ms(180)));
        var fade = new DoubleAnimation(0, Ms(170));
        fade.Completed += (_, _) => Close();
        CardBox.BeginAnimation(OpacityProperty, fade);
    }

    // ---------- choices, applied live ----------

    void Apply()
    {
        Settings.Current.Save();
        _changed();
    }

    void OnTheme(object sender, SelectionChangedEventArgs e)
    {
        if (!_ready || Theme.SelectedItem is not KeyValuePair<string, ThemeDef> t) return;
        Settings.Current.Theme = t.Key;
        Apply();
        // near-black brand marks follow the text colour: redraw them for the new theme
        ((ListCollectionView)Engine.ItemsSource).Refresh();
        PanelGroups.ItemsSource = SharedUi.PanelGroups();
    }

    void OnLook(object sender, SelectionChangedEventArgs e)
    {
        if (!_ready || LookList.SelectedItem is not ListBoxItem { Tag: string id }) return;
        Settings.Current.Look = id;
        Apply();
    }

    void OnLayout(object sender, SelectionChangedEventArgs e)
    {
        if (!_ready) return;
        Settings.Current.SetLayout(Layout.SelectedIndex);
        Apply();
    }

    void OnEngine(object sender, SelectionChangedEventArgs e)
    {
        if (!_ready || Engine.SelectedItem is not EngineDef d) return;
        Settings.Current.Engine = d.Name;
        Apply();
    }

    void OnPanelToggle(object sender, RoutedEventArgs e) => SharedUi.TogglePanel(sender, _changed);

    // for the smoke test: jump to a step without clicking
    internal void GoTo(int step) => ShowStep(step);
}
