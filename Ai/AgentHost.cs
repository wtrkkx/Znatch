using System.Collections.Specialized;
using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Effects;

namespace Znatch.Agents;

// The ZntchAI chat, Zen style: a floating glass card at the browser's right edge (or a free window), with the
// whole conversation, its steps, the agents at work, history, memory and settings. The orb shares the same
// conversation (ZntchBrain). Built only when the assistant is on.
public sealed class AgentHost : Window, IAskSurface
{
    static AgentHost? _open;
    readonly MainWindow _main;
    readonly StackPanel _list = new() { Margin = new Thickness(14, 4, 14, 8) };
    readonly TextBox _input = new() { AcceptsReturn = false, MinHeight = 38, Padding = new Thickness(12, 9, 12, 9), TextWrapping = TextWrapping.Wrap, MaxHeight = 140, BorderThickness = new Thickness(0) };
    readonly Button _stop, _send, _always;
    readonly Border _askCard;
    readonly TextBlock _askText = new() { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 10) };
    readonly ScrollViewer _scroll;
    readonly StackPanel _agents = new() { Margin = new Thickness(14, 0, 14, 4) };
    readonly TextBlock _cost = new() { FontSize = 11, Opacity = 0.55, VerticalAlignment = VerticalAlignment.Center };
    readonly ZMark _mark = new() { Width = 20, Height = 20, Margin = new Thickness(0, 0, 8, 0), Visibility = Visibility.Collapsed };
    readonly ZntchLogo _logo = new() { Width = 22, Height = 22, Margin = new Thickness(0, 0, 8, 0) };
    TaskCompletionSource<int>? _ask;
    bool _docked = true;

    public static bool Running => ZntchBrain.Running;
    public static bool IsOpen => _open != null;

    // opens the chat, or brings it to the front (never closes it)
    public static void ShowPanel(MainWindow main)
    {
        if (_open == null) Toggle(main);
        else _open.Activate();
    }

    public static void Toggle(MainWindow main)
    {
        if (_open != null) { _open.Close(); return; }
        _open = new AgentHost(main);
        _open.Show();
    }

    public static void StopAll() => ZntchBrain.Stop();

    public static void RunScheduled(MainWindow main, Schedule.Job job)
    {
        ZntchBrain.Attach(main);
        if (ZntchBrain.Running) return; // busy: the job isn't stamped, so it runs on a later tick
        if (_open == null && ZntchOrb.Current == null) Toggle(main); // someone has to be able to ask
        Schedule.Started(job.Id);
        _ = ZntchBrain.Send(job.Prompt, job.Agent);
    }

    AgentHost(MainWindow main)
    {
        _main = main;
        ZntchBrain.Attach(main);
        Owner = main;
        Title = $"{ZntchBrain.Name} — Znatch";
        Width = 400;
        ShowInTaskbar = false;
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = null;
        ResizeMode = ResizeMode.NoResize;
        FontFamily = ChatRender.Text;

        Button Icon(string glyph, string tip, Action click)
        {
            var b = new Button { Content = glyph, ToolTip = tip, Width = 30, Height = 30, FontSize = 13 };
            b.SetResourceReference(StyleProperty, "Ghost");
            b.SetResourceReference(FontFamilyProperty, "Icons");
            b.Click += (_, _) => click();
            System.Windows.Automation.AutomationProperties.SetName(b, tip);
            return b;
        }

        // compact header: thinking mark, name, tools
        var name = new TextBlock { Text = ZntchBrain.Name, FontFamily = ChatRender.Display, FontSize = 16, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center };
        name.SetResourceReference(TextBlock.ForegroundProperty, "ZText");
        var tools = new StackPanel { Orientation = Orientation.Horizontal };
        Button? hist = null, mem = null;
        tools.Children.Add(Icon("", "Nowa rozmowa", ZntchBrain.NewChat));
        tools.Children.Add(hist = Icon("", "Poprzednie rozmowy", () => ShowHistory(hist!)));
        tools.Children.Add(Icon("", "Agenci: Twoi i wbudowani, nowy agent", () => ZntchConfig.ShowAgents(this)));
        tools.Children.Add(mem = Icon("", "Pamięć (plik Markdown: czytaj, edytuj, usuń)", () => ShowMemory(mem!)));
        tools.Children.Add(Icon("", "Ustawienia ZntchAI: model, uprawnienia", () => _main.OpenAiSettings()));
        tools.Children.Add(Icon("", "Panel obok przeglądarki / osobne okno", () => { _docked = !_docked; Dock(); }));
        tools.Children.Add(Icon("", "Zamknij", Close));
        DockPanel.SetDock(tools, System.Windows.Controls.Dock.Right);
        var head = new DockPanel { Margin = new Thickness(14, 10, 8, 6), Background = Brushes.Transparent };
        head.Children.Add(tools);
        head.Children.Add(_logo);
        head.Children.Add(_mark);
        head.Children.Add(name);
        head.MouseLeftButtonDown += (_, e) => { if (!_docked && e.ButtonState == MouseButtonState.Pressed) DragMove(); };

        _scroll = new ScrollViewer { Content = _list, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };

        _askCard = new Border { CornerRadius = new CornerRadius(14), Padding = new Thickness(12), Margin = new Thickness(12, 6, 12, 0), Visibility = Visibility.Collapsed, BorderThickness = new Thickness(1.2) };
        _askCard.SetResourceReference(Border.BackgroundProperty, "ZCard");
        _askCard.BorderBrush = ZMark.Gradient();
        _askText.SetResourceReference(TextBlock.ForegroundProperty, "ZText");
        var askButtons = new WrapPanel { HorizontalAlignment = HorizontalAlignment.Right };
        askButtons.Children.Add(ChatRender.Pill("Nie", "Nie pozwalaj", () => Answer(0)));
        _always = ChatRender.Pill("Zawsze pozwalaj", "To narzędzie od teraz bez pytania (Ustawienia → ZntchAI → Uprawnienia)", () => Answer(2));
        askButtons.Children.Add(_always);
        askButtons.Children.Add(ChatRender.Pill("Pozwól", "Tylko tym razem", () => Answer(1)));
        var askTitle = new TextBlock { Text = $"{ZntchBrain.Name} pyta o zgodę", FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 0, 0, 4) };
        askTitle.SetResourceReference(TextBlock.ForegroundProperty, "ZAccent");
        _askCard.Child = new StackPanel { Children = { askTitle, _askText, askButtons } };

        _send = ChatRender.Pill("Wyślij", "Wyślij (Enter)", () => Send());
        _stop = ChatRender.Pill("Stop", "Zatrzymaj od razu (Esc)", ZntchBrain.Stop);
        _stop.Visibility = Visibility.Collapsed;
        _stop.Foreground = Brushes.White;
        _stop.Background = new SolidColorBrush(Color.FromRgb(0xE5, 0x48, 0x4D));
        _input.KeyDown += (_, e) => { if (e.Key == Key.Enter && Keyboard.Modifiers == ModifierKeys.None) { e.Handled = true; Send(); } };
        _input.Background = Brushes.Transparent;
        _input.SetResourceReference(TextBox.ForegroundProperty, "ZText");
        _input.SetResourceReference(TextBox.CaretBrushProperty, "ZText");
        System.Windows.Automation.AutomationProperties.SetName(_input, $"Napisz do {ZntchBrain.Name}");
        var right = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        right.Children.Add(_stop);
        right.Children.Add(_send);
        DockPanel.SetDock(right, System.Windows.Controls.Dock.Right);
        var inputRow = new DockPanel();
        inputRow.Children.Add(right);
        inputRow.Children.Add(_input);
        var inputBox = new Border { CornerRadius = new CornerRadius(18), Margin = new Thickness(12, 8, 12, 6), Padding = new Thickness(2, 2, 4, 2), Child = inputRow, BorderThickness = new Thickness(1) };
        inputBox.SetResourceReference(Border.BackgroundProperty, "ZCard");
        inputBox.SetResourceReference(Border.BorderBrushProperty, "ZStroke");
        var foot = new DockPanel { Margin = new Thickness(18, 0, 14, 10) };
        _cost.SetResourceReference(TextBlock.ForegroundProperty, "ZText");
        foot.Children.Add(_cost);

        // the card itself: glass, rounded, a thin gradient line on top, a soft shadow
        var accent = new Border { Height = 2, CornerRadius = new CornerRadius(1), Margin = new Thickness(18, 0, 18, 0), Background = ZMark.Gradient(), Opacity = 0.9 };
        var inner = new DockPanel();
        foreach (var (el, dock) in new (UIElement, System.Windows.Controls.Dock)[] { (accent, System.Windows.Controls.Dock.Top), (head, System.Windows.Controls.Dock.Top), (_agents, System.Windows.Controls.Dock.Top), (foot, System.Windows.Controls.Dock.Bottom), (inputBox, System.Windows.Controls.Dock.Bottom), (_askCard, System.Windows.Controls.Dock.Bottom) })
        {
            DockPanel.SetDock(el, dock);
            inner.Children.Add(el);
        }
        inner.Children.Add(_scroll);
        _card = new Border
        {
            CornerRadius = new CornerRadius(18), Margin = new Thickness(10), Child = inner, BorderThickness = new Thickness(1),
            Background = Tint(),
            Effect = new DropShadowEffect { BlurRadius = 22, ShadowDepth = 4, Opacity = 0.35, RenderingBias = RenderingBias.Performance },
        };
        _card.SetResourceReference(Border.BorderBrushProperty, "ZStroke");
        Content = _card;

        KeyDown += (_, e) => { if (e.Key == Key.Escape && Running) { ZntchBrain.Stop(); e.Handled = true; } };
        main.LocationChanged += Follow;
        main.SizeChanged += Follow;
        main.StateChanged += Follow;
        ZntchBrain.Lines.CollectionChanged += OnLines;
        ZntchBrain.Changed += OnChanged;
        SubAgents.Active.CollectionChanged += OnAgentsChanged;
        ZntchBrain.Surfaces.Insert(0, this); // while it's open, questions come here
        Closed += (_, _) =>
        {
            main.LocationChanged -= Follow;
            main.SizeChanged -= Follow;
            main.StateChanged -= Follow;
            ZntchBrain.Lines.CollectionChanged -= OnLines;
            ZntchBrain.Changed -= OnChanged;
            SubAgents.Active.CollectionChanged -= OnAgentsChanged;
            foreach (var v in SubAgents.Active) v.PropertyChanged -= OnAgentProp;
            MainWindow.ThemeChanged -= Repaint;
            ZntchBrain.Surfaces.Remove(this);
            Answer(0);
            MainWindow.CloseAgent = ZntchOrb.Current != null ? ZntchOrb.CloseOrb : null;
            _open = null;
        };
        Loaded += (_, _) =>
        {
            Dock();
            _input.Focus();
            Render();
            OnChanged();
            foreach (var v in SubAgents.Active) v.PropertyChanged += OnAgentProp; // agents already at work show at once
            RenderAgents();
        };
        MainWindow.ThemeChanged += Repaint;
        MainWindow.CloseAgent = () => { Close(); ZntchOrb.CloseOrb(); };
        if (!Settings.Current.AgentSeen)
        {
            Settings.Current.AgentSeen = true;
            Settings.Current.Save();
        }
    }

    Border _card = null!;

    Brush Tint() => TryFindResource("ZSurface") is SolidColorBrush s ? new SolidColorBrush(Color.FromArgb(0xEA, s.Color.R, s.Color.G, s.Color.B)) : new SolidColorBrush(Color.FromArgb(0xEA, 20, 20, 24));

    void Repaint() => _card.Background = Tint(); // the theme changed: new glass

    void Send()
    {
        var text = _input.Text.Trim();
        if (text.Length == 0 || ZntchBrain.Running) return;
        _input.Clear();
        _ = ZntchBrain.Send(text);
    }

    void Follow(object? sender, EventArgs e) { if (_docked) Dock(); }

    // docked: a floating card over the browser's right edge, as tall as the page area
    void Dock()
    {
        if (!_docked) { ResizeMode = ResizeMode.CanResizeWithGrip; return; }
        if (_main.WindowState == WindowState.Minimized) return;
        ResizeMode = ResizeMode.NoResize;
        var tl = _main.PointToScreen(new Point(0, 0));
        var dpi = VisualTreeHelper.GetDpi(_main);
        Left = tl.X / dpi.DpiScaleX + _main.ActualWidth - Width - 4;
        Top = tl.Y / dpi.DpiScaleY + 40;
        Height = Math.Max(320, _main.ActualHeight - 48);
    }

    void OnChanged() => Dispatcher.InvokeAsync(() =>
    {
        bool running = ZntchBrain.Running;
        _stop.Visibility = running ? Visibility.Visible : Visibility.Collapsed;
        _send.IsEnabled = !running;
        _cost.Text = ZntchBrain.CostText;
        if (running)
        {
            _logo.Visibility = Visibility.Collapsed; // thinking: the Z draws itself instead
            _mark.Visibility = Visibility.Visible;
            _mark.Start();
        }
        else if (_mark.Thinking)
        {
            _mark.Done(); // pops with its ring, then the logo comes back
            Dispatcher.InvokeAsync(async () => { await Task.Delay(900); if (!ZntchBrain.Running) { _mark.Visibility = Visibility.Collapsed; _logo.Visibility = Visibility.Visible; } });
        }
    });

    void OnLines(object? sender, NotifyCollectionChangedEventArgs e) => Dispatcher.InvokeAsync(() =>
    {
        if (e.Action == NotifyCollectionChangedAction.Add && e.NewItems != null)
            foreach (ChatLine l in e.NewItems)
            {
                var el = ChatRender.Line(l);
                _list.Children.Add(el);
                Motion.Enter(el);
            }
        else Render();
        _scroll.ScrollToEnd();
    });

    void Render()
    {
        _list.Children.Clear();
        if (ZntchBrain.Lines.Count == 0) _list.Children.Add(ChatRender.Line(new ChatLine(ZntchBrain.Name, ZntchBrain.Greeting), display: true));
        foreach (var l in ZntchBrain.Lines) _list.Children.Add(ChatRender.Line(l));
        _scroll.ScrollToEnd();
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
        _askCard.Visibility = Visibility.Visible;
        Motion.Enter(_askCard);
        Activate();
        System.Media.SystemSounds.Asterisk.Play();
        return _ask.Task;
    }

    public void CancelAsk() => Dispatcher.InvokeAsync(() => Answer(0));

    void Answer(int a)
    {
        _askCard.Visibility = Visibility.Collapsed;
        _ask?.TrySetResult(a);
        _ask = null;
    }

    // ---------- agents at work, each with its own stop ----------

    void OnAgentsChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        foreach (SubAgentView v in e.NewItems ?? Array.Empty<SubAgentView>()) v.PropertyChanged += OnAgentProp;
        foreach (SubAgentView v in e.OldItems ?? Array.Empty<SubAgentView>()) v.PropertyChanged -= OnAgentProp;
        Dispatcher.InvokeAsync(RenderAgents);
    }

    void OnAgentProp(object? sender, System.ComponentModel.PropertyChangedEventArgs e) => Dispatcher.InvokeAsync(RenderAgents);

    void RenderAgents()
    {
        _agents.Children.Clear();
        foreach (var v in SubAgents.Active.ToList())
        {
            var row = new DockPanel { Margin = new Thickness(0, 2, 0, 2) };
            var stop = ChatRender.Pill("Stop", $"Zatrzymaj agenta {v.Name}", () => v.Stop.Cancel());
            stop.IsEnabled = v.State is "pracuje" or "w kolejce";
            DockPanel.SetDock(stop, System.Windows.Controls.Dock.Right);
            row.Children.Add(stop);
            var t = new TextBlock
            {
                Text = $"{v.Name} · {v.State}" + (v.LastStep.Length > 0 ? $" · {v.LastStep}" : ""),
                FontSize = 12, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center, ToolTip = v.Task,
            };
            t.SetResourceReference(TextBlock.ForegroundProperty, "ZText");
            row.Children.Add(t);
            _agents.Children.Add(row);
        }
    }

    // ---------- history and memory ----------

    void ShowHistory(FrameworkElement at)
    {
        var m = new ContextMenu { PlacementTarget = at };
        var all = ZntchBrain.History();
        if (all.Count == 0) m.Items.Add(new MenuItem { Header = "Brak zapisanych rozmów", IsEnabled = false });
        foreach (var c in all.Take(30))
        {
            var mi = new MenuItem { Header = $"{c.At:d MMM HH:mm} · {c.Title}" };
            mi.Click += (_, _) => ZntchBrain.Load(c);
            m.Items.Add(mi);
        }
        if (all.Count > 0)
        {
            m.Items.Add(new Separator());
            var del = new MenuItem { Header = "Usuń całą historię rozmów" };
            del.Click += (_, _) => ZntchBrain.ClearHistory();
            m.Items.Add(del);
        }
        m.IsOpen = true;
    }

    void ShowMemory(FrameworkElement at)
    {
        var m = new ContextMenu { PlacementTarget = at };
        var open = new MenuItem { Header = "Otwórz i edytuj (Notatnik)" };
        open.Click += (_, _) =>
        {
            if (!System.IO.File.Exists(Memory.Path)) Memory.Write("# Pamięć ZntchAI\n", append: false);
            Process.Start(new ProcessStartInfo("notepad.exe", $"\"{Memory.Path}\"") { UseShellExecute = false });
        };
        var clear = new MenuItem { Header = "Usuń pamięć" };
        clear.Click += (_, _) => { Memory.Clear(); ZntchBrain.ForgetLoop(); };
        m.Items.Add(open);
        m.Items.Add(clear);
        m.IsOpen = true;
    }
}
