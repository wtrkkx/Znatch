using System.Collections.Specialized;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
using System.Windows.Shapes;

namespace Znatch.Agents;

// ZntchAI, Siri style: a small see-through orb in the browser's lower-right corner. Click it and it opens into a
// glass pill to type in; the answer rises above it on a see-through card. Esc folds it back. Empty space around
// it lets clicks through to the page. It sleeps (no animation) while Znatch is minimized or in the background.
public sealed class ZntchOrb : Window, IAskSurface
{
    const double W = 440, H = 620, OrbSize = 52, Margin_ = 18;
    static ZntchOrb? _open;

    readonly MainWindow _main;
    readonly RotateTransform _spin = new() { CenterX = 0.5, CenterY = 0.5 }, _spin2 = new() { CenterX = 0.5, CenterY = 0.5 };
    readonly ScaleTransform _breath = new(1, 1);
    readonly ZMark _mark = new() { Width = 26, Height = 26 };
    readonly ZntchLogo _logo = new() { Width = 30, Height = 30 };
    readonly Ellipse _disc;
    readonly Grid _orb = new() { Width = OrbSize, Height = OrbSize, Cursor = Cursors.Hand };
    readonly Border _pill, _card;
    readonly TextBox _input = new();
    readonly StackPanel _answer = new(), _askBox = new() { Visibility = Visibility.Collapsed, Margin = new Thickness(0, 10, 0, 0) };
    readonly TextBlock _askText = new() { TextWrapping = TextWrapping.Wrap, FontSize = 13.5, Margin = new Thickness(0, 0, 0, 10) };
    readonly Button _always, _stop;
    readonly ScrollViewer _scroll;
    TaskCompletionSource<int>? _ask;
    bool _expanded, _paused = true;

    public static ZntchOrb? Current => _open;

    public static void ShowFor(MainWindow main)
    {
        if (_open != null) return;
        _open = new ZntchOrb(main);
        _open.Show();
    }

    public static void CloseOrb() => _open?.Close();

    ZntchOrb(MainWindow main)
    {
        _main = main;
        ZntchBrain.Attach(main);
        Owner = main;
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = null; // empty space lets the page underneath take the clicks
        ShowInTaskbar = false;
        ShowActivated = false;
        ResizeMode = ResizeMode.NoResize;
        Width = W;
        Height = H;
        Title = ZntchBrain.Name;
        FontFamily = ChatRender.Text;

        // the orb: a turning Siri gradient, a soft glow behind it, a glassy highlight, breathing
        // the logo on a glass disc: the Znatch Z with Gemini-like sparkles, a soft turning glow behind
        var glow = new Ellipse { Width = OrbSize, Height = OrbSize, Fill = ZMark.Gradient(_spin), Effect = new BlurEffect { Radius = 16 }, Opacity = 0.4 };
        _disc = new Ellipse { Width = OrbSize - 6, Height = OrbSize - 6, Fill = Tint(), Stroke = ZMark.Gradient(_spin2), StrokeThickness = 1.3 };
        _orb.RenderTransform = _breath;
        _orb.RenderTransformOrigin = new Point(0.5, 0.5);
        _orb.Children.Add(glow);
        _orb.Children.Add(_disc);
        _orb.Children.Add(_logo);
        _orb.Children.Add(_mark);
        _mark.Visibility = Visibility.Collapsed;
        _orb.MouseLeftButtonUp += (_, _) => { if (_expanded) Fold(); else Unfold(); };
        _orb.ToolTip = $"{ZntchBrain.Name} ({Commands.KeyOf("assistant")})";
        System.Windows.Automation.AutomationProperties.SetName(_orb, ZntchBrain.Name);

        // the pill: glass, a thin turning gradient edge, the orb on its left
        _input.BorderThickness = new Thickness(0);
        _input.Background = Brushes.Transparent;
        _input.FontFamily = ChatRender.Display;
        _input.FontSize = 15;
        _input.VerticalContentAlignment = VerticalAlignment.Center;
        _input.Margin = new Thickness(10, 0, 6, 0);
        _input.SetResourceReference(ForegroundProperty, "ZText");
        _input.SetResourceReference(TextBox.CaretBrushProperty, "ZText");
        System.Windows.Automation.AutomationProperties.SetName(_input, $"Zapytaj {ZntchBrain.Name}");
        _input.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter && Keyboard.Modifiers == ModifierKeys.None) { e.Handled = true; Send(); }
        };
        var hint = new TextBlock { Text = $"Zapytaj {ZntchBrain.Name}…", IsHitTestVisible = false, FontFamily = ChatRender.Display, FontSize = 15, Opacity = 0.45, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(13, 0, 0, 0) };
        hint.SetResourceReference(TextBlock.ForegroundProperty, "ZText");
        _input.TextChanged += (_, _) => hint.Visibility = _input.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        _stop = ChatRender.Pill("Stop", "Zatrzymaj od razu (Esc)", ZntchBrain.Stop);
        _stop.Visibility = Visibility.Collapsed;
        _stop.Background = new SolidColorBrush(Color.FromRgb(0xE5, 0x48, 0x4D));
        _stop.Foreground = Brushes.White;
        var inputGrid = new Grid();
        inputGrid.Children.Add(_input);
        inputGrid.Children.Add(hint);
        var pillRow = new DockPanel { LastChildFill = true };
        DockPanel.SetDock(_orb, Dock.Left);
        DockPanel.SetDock(_stop, Dock.Right);
        pillRow.Children.Add(_orb);
        pillRow.Children.Add(_stop);
        pillRow.Children.Add(inputGrid);
        _pill = Glass(new CornerRadius(OrbSize / 2 + 6));
        _pill.Padding = new Thickness(5);
        _pill.Child = pillRow;
        _pill.HorizontalAlignment = HorizontalAlignment.Right;
        _pill.Width = OrbSize + 12;

        // the answer card
        var head = new DockPanel { Margin = new Thickness(0, 0, 0, 8) };
        var close = ChatRender.Pill("×", "Zwiń (Esc)", Fold);
        var chat = ChatRender.Pill("Otwórz czat", "Cała rozmowa w panelu", () => { Fold(); AgentHost.ShowPanel(_main); });
        var fresh = ChatRender.Pill("Nowa", "Nowa rozmowa", () => { ZntchBrain.NewChat(); Render(); });
        foreach (var b in new[] { close, chat, fresh }) DockPanel.SetDock(b, Dock.Right);
        head.Children.Add(close);
        head.Children.Add(chat);
        head.Children.Add(fresh);
        var name = new TextBlock { Text = ZntchBrain.Name, FontFamily = ChatRender.Display, FontSize = 15, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center };
        name.SetResourceReference(TextBlock.ForegroundProperty, "ZText");
        head.Children.Add(name);
        _askText.SetResourceReference(TextBlock.ForegroundProperty, "ZText");
        var askButtons = new WrapPanel();
        askButtons.Children.Add(ChatRender.Pill("Pozwól", "Tylko tym razem", () => Answer(1)));
        _always = ChatRender.Pill("Zawsze pozwalaj", "To narzędzie od teraz bez pytania (Ustawienia → ZntchAI → Uprawnienia)", () => Answer(2));
        askButtons.Children.Add(_always);
        askButtons.Children.Add(ChatRender.Pill("Nie", "Nie pozwalaj", () => Answer(0)));
        var askTitle = new TextBlock { Text = $"{ZntchBrain.Name} pyta o zgodę", FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 0, 0, 4) };
        askTitle.SetResourceReference(TextBlock.ForegroundProperty, "ZAccent");
        _askBox.Children.Add(askTitle);
        _askBox.Children.Add(_askText);
        _askBox.Children.Add(askButtons);
        var body = new StackPanel();
        body.Children.Add(_answer);
        body.Children.Add(_askBox);
        _scroll = new ScrollViewer { Content = body, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, MaxHeight = H - 150 };
        var cardStack = new DockPanel();
        DockPanel.SetDock(head, Dock.Top);
        cardStack.Children.Add(head);
        cardStack.Children.Add(_scroll);
        _card = Glass(new CornerRadius(22));
        _card.Padding = new Thickness(16, 12, 16, 14);
        _card.Margin = new Thickness(0, 0, 0, 10);
        _card.Child = cardStack;
        _card.Visibility = Visibility.Collapsed;

        var root = new StackPanel { VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(0, 0, 0, 0) };
        root.Children.Add(_card);
        root.Children.Add(_pill);
        Content = root;

        KeyDown += (_, e) =>
        {
            if (e.Key != Key.Escape) return;
            if (ZntchBrain.Running) ZntchBrain.Stop(); else Fold();
            e.Handled = true;
        };
        ZntchBrain.Lines.CollectionChanged += OnLines;
        ZntchBrain.Changed += OnChanged;
        ZntchBrain.Surfaces.Add(this);
        main.LocationChanged += Follow;
        main.SizeChanged += Follow;
        main.StateChanged += Follow;
        Application.Current.Activated += Wake; // the app as a whole: the orb, the chat or the browser in front
        Application.Current.Deactivated += Sleep;
        MainWindow.ThemeChanged += Repaint;
        Closed += (_, _) =>
        {
            ZntchBrain.Lines.CollectionChanged -= OnLines;
            ZntchBrain.Changed -= OnChanged;
            ZntchBrain.Surfaces.Remove(this);
            main.LocationChanged -= Follow;
            main.SizeChanged -= Follow;
            main.StateChanged -= Follow;
            Application.Current.Activated -= Wake;
            Application.Current.Deactivated -= Sleep;
            MainWindow.ThemeChanged -= Repaint;
            Answer(0);
            _open = null;
        };
        Loaded += (_, _) => { Follow(null, EventArgs.Empty); Animate(true); };
    }

    // glass: the theme's surface at ~80 %, a hairline gradient edge, a soft shadow
    Brush Tint() => TryFindResource("ZSurface") is SolidColorBrush s ? new SolidColorBrush(Color.FromArgb(0xD0, s.Color.R, s.Color.G, s.Color.B)) : new SolidColorBrush(Color.FromArgb(0xD0, 20, 20, 24));

    void Repaint() { _pill.Background = Tint(); _card.Background = Tint(); _disc.Fill = Tint(); }

    Border Glass(CornerRadius r)
    {
        var b = new Border
        {
            CornerRadius = r, Background = Tint(),
            BorderThickness = new Thickness(1.2), BorderBrush = ZMark.Gradient(_spin),
            Effect = new DropShadowEffect { BlurRadius = 24, ShadowDepth = 6, Opacity = 0.35, Color = Colors.Black, RenderingBias = RenderingBias.Performance },
        };
        return b;
    }

    // ---------- open, fold, follow the browser ----------

    internal void Unfold()
    {
        _expanded = true;
        var w = new DoubleAnimation(_pill.ActualWidth, W - 2, TimeSpan.FromMilliseconds(420)) { EasingFunction = Motion.Glide };
        _pill.BeginAnimation(WidthProperty, w);
        Render();
        Activate();
        _input.Focus();
    }

    internal void Fold()
    {
        if (_ask != null) return; // a question is waiting: it stays in front of you
        _expanded = false;
        _card.Visibility = Visibility.Collapsed;
        _pill.BeginAnimation(WidthProperty, new DoubleAnimation(_pill.ActualWidth, OrbSize + 12, TimeSpan.FromMilliseconds(360)) { EasingFunction = Motion.Glide });
        if (ZntchBrain.Running) return; // still working: the answer comes back when you open it again
        _main.Activate();
    }

    void Follow(object? sender, EventArgs e)
    {
        if (_main.WindowState == WindowState.Minimized) { Hide(); Animate(false); return; }
        if (!IsVisible) { Show(); Animate(true); }
        var tl = _main.PointToScreen(new Point(0, 0));
        var dpi = VisualTreeHelper.GetDpi(_main);
        Height = Math.Max(OrbSize + 40, Math.Min(H, _main.ActualHeight - 2 * Margin_)); // never above the browser's top
        _scroll.MaxHeight = Math.Max(80, Height - 150);
        Left = tl.X / dpi.DpiScaleX + _main.ActualWidth - W - Margin_;
        Top = tl.Y / dpi.DpiScaleY + _main.ActualHeight - Height - Margin_;
    }

    void Wake(object? sender, EventArgs e) => Animate(true);
    void Sleep(object? sender, EventArgs e) => Animate(false);

    // the orb only moves while you can see it working (no animation = no CPU or GPU in the background)
    void Animate(bool on)
    {
        if (on == !_paused && on) return;
        _paused = !on;
        if (on)
        {
            _spin.BeginAnimation(RotateTransform.AngleProperty, new DoubleAnimation(0, 360, TimeSpan.FromSeconds(9)) { RepeatBehavior = RepeatBehavior.Forever });
            _spin2.BeginAnimation(RotateTransform.AngleProperty, new DoubleAnimation(360, 0, TimeSpan.FromSeconds(13)) { RepeatBehavior = RepeatBehavior.Forever });
            var b = new DoubleAnimation(1, 1.06, TimeSpan.FromSeconds(2.4)) { AutoReverse = true, RepeatBehavior = RepeatBehavior.Forever, EasingFunction = new SineEase { EasingMode = EasingMode.EaseInOut } };
            _breath.BeginAnimation(ScaleTransform.ScaleXProperty, b);
            _breath.BeginAnimation(ScaleTransform.ScaleYProperty, b);
            _mark.Resume();
            _logo.Twinkle(true);
        }
        else
        {
            _spin.BeginAnimation(RotateTransform.AngleProperty, null);
            _spin2.BeginAnimation(RotateTransform.AngleProperty, null);
            _breath.BeginAnimation(ScaleTransform.ScaleXProperty, null);
            _breath.BeginAnimation(ScaleTransform.ScaleYProperty, null);
            _mark.Pause();
            _logo.Twinkle(false);
        }
    }

    internal bool Animating => !_paused; // for the smoke test

    // ---------- conversation ----------

    void Send()
    {
        var text = _input.Text.Trim();
        if (text.Length == 0 || ZntchBrain.Running) return;
        _input.Clear();
        _ = ZntchBrain.Send(text);
    }

    void OnChanged() => Dispatcher.InvokeAsync(() =>
    {
        bool running = ZntchBrain.Running;
        _stop.Visibility = running ? Visibility.Visible : Visibility.Collapsed;
        if (running)
        {
            _logo.Visibility = Visibility.Collapsed; // thinking: the Z draws itself instead
            _mark.Visibility = Visibility.Visible;
            _mark.Start();
            if (_paused) _mark.Pause();
            if (!_expanded && !AgentHost.IsOpen) Unfold(); // started from the chat: the chat shows it
        }
        else if (_mark.Thinking)
        {
            _mark.Done();
            Dispatcher.InvokeAsync(async () => { await Task.Delay(900); if (!ZntchBrain.Running) { _mark.Visibility = Visibility.Collapsed; _logo.Visibility = Visibility.Visible; } });
        }
    });

    void OnLines(object? sender, NotifyCollectionChangedEventArgs e) => Dispatcher.InvokeAsync(() =>
    {
        if (e.Action == NotifyCollectionChangedAction.Add && e.NewItems != null && _card.Visibility == Visibility.Visible)
        {
            foreach (ChatLine l in e.NewItems) Append(l, animate: true);
            _scroll.ScrollToEnd();
        }
        else Render();
    });

    // the card holds the current exchange: your last question and what came after
    void Render()
    {
        _answer.Children.Clear();
        var lines = ZntchBrain.Lines.ToList();
        int from = lines.FindLastIndex(l => l.Mine);
        if (from < 0) { _card.Visibility = Visibility.Collapsed; return; }
        foreach (var l in lines.Skip(from)) Append(l, animate: false);
        if (_expanded && _card.Visibility != Visibility.Visible)
        {
            _card.Visibility = Visibility.Visible;
            Motion.Enter(_card, from: 14);
        }
        _scroll.ScrollToEnd();
    }

    void Append(ChatLine l, bool animate)
    {
        var el = ChatRender.Line(l, display: !l.Mine && !l.IsStep && !l.IsPage);
        _answer.Children.Add(el);
        if (animate) Motion.Enter(el);
        if (_expanded && _card.Visibility != Visibility.Visible) { _card.Visibility = Visibility.Visible; Motion.Enter(_card, from: 14); }
    }

    // ---------- questions ----------

    public bool CanAsk => IsVisible;

    public Task<int> Ask(string question, bool offerAlways, CancellationToken stop)
    {
        _ask?.TrySetResult(0);
        _ask = new TaskCompletionSource<int>();
        stop.Register(() => Dispatcher.InvokeAsync(() => Answer(0)));
        _askText.Text = question;
        _always.Visibility = offerAlways ? Visibility.Visible : Visibility.Collapsed;
        if (!_expanded) Unfold();
        _card.Visibility = Visibility.Visible;
        _askBox.Visibility = Visibility.Visible;
        Motion.Enter(_askBox);
        _scroll.ScrollToEnd();
        System.Media.SystemSounds.Asterisk.Play();
        return _ask.Task;
    }

    public void CancelAsk() => Dispatcher.InvokeAsync(() => Answer(0));

    void Answer(int a)
    {
        _askBox.Visibility = Visibility.Collapsed;
        _ask?.TrySetResult(a);
        _ask = null;
    }
}
