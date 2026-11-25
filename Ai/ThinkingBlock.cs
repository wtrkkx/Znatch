using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;

namespace Znatch.Agents;

// Steps as Claude Code shows them: one line "Myślę… 12 s · 8 kroków" with the drawing Z while it works,
// the steps in words underneath when you open it; folded to "Gotowe w 34 s" afterwards.
public sealed class ThinkingBlock : Border
{
    readonly ZMark _mark = new() { Width = 16, Height = 16, Margin = new Thickness(0, 0, 8, 0) };
    readonly TextBlock _title = new() { FontFamily = ChatRender.Display, FontSize = 13.5, VerticalAlignment = VerticalAlignment.Center };
    readonly TextBlock _chevron = new() { Text = "\uE76C", FontSize = 9, Opacity = 0.6, Margin = new Thickness(8, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
    readonly StackPanel _steps = new() { Margin = new Thickness(24, 4, 0, 2), Visibility = Visibility.Collapsed };
    readonly DispatcherTimer _tick = new() { Interval = TimeSpan.FromMilliseconds(400) };
    readonly DateTime _from;
    int _count, _dots;
    bool _open;

    public bool Live { get; private set; }

    public ThinkingBlock(DateTime from, bool live)
    {
        _from = from;
        Live = live;
        Margin = new Thickness(0, 4, 0, 6);
        _chevron.SetResourceReference(TextBlock.FontFamilyProperty, "Icons");
        foreach (var t in new[] { _title, _chevron }) t.SetResourceReference(TextBlock.ForegroundProperty, "ZText");
        var head = new StackPanel { Orientation = Orientation.Horizontal, Background = Brushes.Transparent, Cursor = Cursors.Hand };
        head.Children.Add(_mark);
        head.Children.Add(_title);
        head.Children.Add(_chevron);
        head.MouseLeftButtonUp += (_, _) => Toggle();
        System.Windows.Automation.AutomationProperties.SetName(head, "Kroki ZntchAI (kliknij, by zobaczyć)");
        Child = new StackPanel { Children = { head, _steps } };
        _tick.Tick += (_, _) => Paint();
        if (live) { _mark.Start(); _tick.Start(); }
        else _mark.Visibility = Visibility.Collapsed;
        Paint();
    }

    public void Add(ChatLine step)
    {
        _count++;
        var el = ChatRender.Line(step);
        _steps.Children.Add(el);
        if (_open) Motion.Enter(el);
        Paint();
    }

    public void Finish(DateTime end)
    {
        if (!Live) return;
        Live = false;
        _tick.Stop();
        _mark.Stop();
        _mark.Visibility = Visibility.Collapsed;
        _ended = end;
        Paint();
    }

    DateTime? _ended;

    void Toggle()
    {
        _open = !_open;
        _steps.Visibility = _open ? Visibility.Visible : Visibility.Collapsed;
        if (_open) Motion.Enter(_steps, from: 4);
        Paint();
    }

    // "Myślę…" with dots that walk, the seconds, the steps so far; or how long it took
    void Paint()
    {
        var secs = (int)((_ended ?? DateTime.Now) - _from).TotalSeconds;
        var steps = _count == 0 ? "" : $" · {_count} {(_count == 1 ? "krok" : _count < 5 ? "kroki" : "kroków")}";
        if (Live)
        {
            _dots = (_dots + 1) % 4;
            _title.Text = "Myślę" + new string('.', _dots).PadRight(3) + $"  {secs} s{steps}";
            _title.Opacity = 0.9;
        }
        else
        {
            // a block rebuilt from history has no end time: no seconds rather than a wrong "0 s"
            _title.Text = (_ended is null ? "Gotowe" : _count == 0 ? $"Myślałem {secs} s" : $"Gotowe w {secs} s") + steps;
            _title.Opacity = 0.6;
        }
        _chevron.Text = _open ? "\uE70D" : "\uE76C";
        _chevron.Visibility = _count > 0 ? Visibility.Visible : Visibility.Hidden;
    }

    // seen or not: the drawing Z and the clock only run while visible
    public void Pause(bool on)
    {
        if (!Live) return;
        if (on) { _mark.Pause(); _tick.Stop(); } else { _mark.Resume(); _tick.Start(); }
    }
}
