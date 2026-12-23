using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Effects;
using Microsoft.Web.WebView2.Core;

namespace Znatch;

// One download as the panel shows it. The operation dies with its tab's WebView, so every value is copied out
// when it changes and the panel never reads the operation itself.
public sealed class Dl : INotifyPropertyChanged
{
    readonly CoreWebView2DownloadOperation _op;
    public event PropertyChangedEventHandler? PropertyChanged;
    public string File { get; private set; } = "";
    public string Name => Path.GetFileName(File);
    public string Status { get; private set; } = "";
    public double Progress { get; private set; }
    public bool Running { get; private set; } = true;
    public bool Done { get; private set; }

    internal Tab? Owner { get; }
    public Dl(CoreWebView2DownloadOperation op, Tab? owner)
    {
        _op = op;
        Owner = owner;
        Update();
        op.BytesReceivedChanged += (_, _) => Update();
        op.StateChanged += (_, _) => Update();
    }

    void Update()
    {
        try
        {
            File = _op.ResultFilePath;
            long got = _op.BytesReceived, total = (long)(_op.TotalBytesToReceive ?? 0);
            Running = _op.State == CoreWebView2DownloadState.InProgress;
            Done = _op.State == CoreWebView2DownloadState.Completed;
            Progress = Done ? 1 : total > 0 ? (double)got / total : 0;
            Status = _op.State switch
            {
                CoreWebView2DownloadState.Completed => "Gotowe · " + Size(Math.Max(got, total)),
                CoreWebView2DownloadState.Interrupted => _op.InterruptReason == CoreWebView2DownloadInterruptReason.UserCanceled ? "Anulowano" : "Nie udało się pobrać",
                _ => total > 0 ? $"{Size(got)} z {Size(total)}" : Size(got),
            };
        }
        catch (Exception ex) when (ex is COMException or InvalidOperationException) { Running = false; } // its tab went away
        foreach (var p in new[] { nameof(File), nameof(Name), nameof(Status), nameof(Progress), nameof(Running), nameof(Done) })
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(p));
    }

    public void Cancel() { try { _op.Cancel(); } catch (Exception ex) when (ex is COMException or InvalidOperationException) { } }

    public static string Size(long b) => b switch
    {
        < 1024 => $"{b} B",
        < 1024 * 1024 => $"{b / 1024.0:0.#} KB",
        < 1024L * 1024 * 1024 => $"{b / 1048576.0:0.#} MB",
        _ => $"{b / 1073741824.0:0.##} GB",
    };
}

public partial class MainWindow
{
    // Znatch's own downloads card instead of Edge's grey flyout (newest on top, this session's)
    readonly ObservableCollection<Dl> _dls = [];
    Popup? _dlPop;
    StackPanel? _dlList;

    bool Downloading(Tab t) => _dls.Any(d => d.Owner == t && d.Running);

    // you closed a tab that is still downloading: the download needs its page, so the page stays, hidden and silent, until it ends
    void KeepForDownload(Tab t)
    {
        var v = t.View!;
        t.View = null; // the tab itself is gone
        v.Visibility = Visibility.Collapsed;
        try { v.CoreWebView2.IsMuted = true; v.CoreWebView2.Navigate("about:blank"); }
        catch (Exception ex) when (ex is COMException or InvalidOperationException) { }
        void Ended(object? s, PropertyChangedEventArgs e)
        {
            if (Downloading(t)) return;
            foreach (var d in _dls.Where(d => d.Owner == t)) d.PropertyChanged -= Ended;
            Dispatcher.InvokeAsync(() => { Host.Children.Remove(v); v.Dispose(); }); // not from inside its own event
        }
        foreach (var d in _dls.Where(d => d.Owner == t && d.Running)) d.PropertyChanged += Ended;
    }

    void AddDownload(CoreWebView2DownloadStartingEventArgs e, Tab? owner = null)
    {
        e.Handled = true; // no Edge flyout
        _dls.Insert(0, new Dl(e.DownloadOperation, owner));
        if (_dls.Count > 30 && _dls.LastOrDefault(d => !d.Running) is { } oldest) _dls.Remove(oldest);
        ShowDownloads(true);
    }

    internal void ShowDownloads(bool open)
    {
        if (_dlPop == null) BuildDownloads();
        if (!open) { _dlPop!.IsOpen = false; return; }
        RenderDownloads();
        _dlPop!.HorizontalOffset = Math.Max(0, Host.ActualWidth - 372);
        _dlPop.IsOpen = true;
    }

    void BuildDownloads()
    {
        var title = new TextBlock { Text = "Pobrane", FontSize = 15, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(6, 0, 0, 0) };
        Button Round(string glyph, string tip, Action click)
        {
            var b = new Button { Content = glyph, ToolTip = tip, Style = (Style)FindResource("Close"), FontSize = 13 };
            Named(b, tip);
            b.Click += (_, _) => click();
            return b;
        }
        var head = new DockPanel { Margin = new Thickness(0, 0, 0, 6) };
        var close = Round("", "Zamknij", () => ShowDownloads(false));
        var folder = Round("", "Otwórz folder pobranych", () => Reveal(_dls.FirstOrDefault()?.File, Core?.Profile.DefaultDownloadFolderPath));
        DockPanel.SetDock(close, Dock.Right);
        DockPanel.SetDock(folder, Dock.Right);
        head.Children.Add(close);
        head.Children.Add(folder);
        head.Children.Add(title);

        _dlList = new StackPanel();
        var scroll = new ScrollViewer { Content = _dlList, MaxHeight = 420, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        var stack = new DockPanel();
        DockPanel.SetDock(head, Dock.Top);
        stack.Children.Add(head);
        stack.Children.Add(scroll);

        var card = new Border
        {
            Width = 352, Padding = new Thickness(8, 8, 8, 10), Margin = new Thickness(10, 6, 10, 16),
            BorderThickness = new Thickness(1), Child = stack,
            Effect = new DropShadowEffect { BlurRadius = 24, ShadowDepth = 5, Direction = 270, Opacity = 0.35 },
        }.R(16);
        card.SetResourceReference(Border.BackgroundProperty, "ZSurface");
        card.SetResourceReference(Border.BorderBrushProperty, "ZEdge");
        card.SetResourceReference(TextElement.ForegroundProperty, "ZText");
        card.SetValue(TextElement.FontFamilyProperty, new FontFamily("Segoe UI Variable Text, Segoe UI"));
        card.SetValue(TextElement.FontSizeProperty, 13.0);
        _dlPop = new Popup
        {
            PlacementTarget = Host, Placement = PlacementMode.Relative, VerticalOffset = 4, AllowsTransparency = true,
            // StaysOpen=false would shut it at once: a click in the page (its own window) never reaches WPF.
            // So it closes itself: when Znatch loses focus or moves, and a while after the downloads end.
            StaysOpen = true, PopupAnimation = PopupAnimation.Fade, Child = card,
        };
        _dlPop.KeyDown += (_, e) => { if (e.Key == Key.Escape) ShowDownloads(false); };
        _dls.CollectionChanged += (_, _) => { if (_dlPop.IsOpen) RenderDownloads(); };
        Deactivated += (_, _) => ShowDownloads(false);
        LocationChanged += (_, _) => ShowDownloads(false);
        SizeChanged += (_, _) => ShowDownloads(false);
        var hide = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(5) };
        hide.Tick += (_, _) =>
        {
            if (card.IsMouseOver || _dls.Any(d => d.Running)) return; // reading it, or still downloading: stays
            hide.Stop();
            ShowDownloads(false);
        };
        _dlPop.Opened += (_, _) => hide.Start();
        _dlPop.Closed += (_, _) => hide.Stop();
    }

    void RenderDownloads()
    {
        _dlList!.Children.Clear();
        if (_dls.Count == 0)
        {
            var none = new TextBlock { Text = "Nic jeszcze nie pobrano.", Margin = new Thickness(8, 6, 8, 8) };
            none.SetResourceReference(TextBlock.ForegroundProperty, "ZMuted");
            _dlList.Children.Add(none);
            return;
        }
        foreach (var d in _dls) _dlList.Children.Add(DownloadRow(d));
    }

    FrameworkElement DownloadRow(Dl d)
    {
        var visible = new BooleanToVisibilityConverter();
        var icon = new TextBlock { Text = "", FontFamily = (FontFamily)FindResource("Icons"), FontSize = 18, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(4, 0, 12, 0) };
        icon.SetResourceReference(TextBlock.ForegroundProperty, "ZAccent");
        var name = new TextBlock { TextTrimming = TextTrimming.CharacterEllipsis }.NameWeight();
        name.SetBinding(TextBlock.TextProperty, new Binding(nameof(Dl.Name)) { Source = d });
        name.SetBinding(ToolTipProperty, new Binding(nameof(Dl.File)) { Source = d });
        var status = new TextBlock { FontSize = 11.5, Margin = new Thickness(0, 2, 0, 0) };
        status.SetResourceReference(TextBlock.ForegroundProperty, "ZMuted");
        status.SetBinding(TextBlock.TextProperty, new Binding(nameof(Dl.Status)) { Source = d });
        var bar = new ProgressBar { Height = 3, Maximum = 1, Margin = new Thickness(0, 5, 0, 0), BorderThickness = new Thickness(0) };
        bar.SetResourceReference(ForegroundProperty, "ZAccent");
        bar.SetResourceReference(BackgroundProperty, "ZStroke");
        bar.SetBinding(System.Windows.Controls.Primitives.RangeBase.ValueProperty, new Binding(nameof(Dl.Progress)) { Source = d, Mode = BindingMode.OneWay });
        bar.SetBinding(VisibilityProperty, new Binding(nameof(Dl.Running)) { Source = d, Converter = visible });
        var texts = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        texts.Children.Add(name);
        texts.Children.Add(status);
        texts.Children.Add(bar);

        var cancel = new Button { Content = "", ToolTip = "Anuluj", Style = (Style)FindResource("Close"), FontSize = 10 };
        Named(cancel, "Anuluj pobieranie");
        cancel.Click += (_, _) => d.Cancel();
        cancel.SetBinding(VisibilityProperty, new Binding(nameof(Dl.Running)) { Source = d, Converter = visible });
        var show = new Button { Content = "", ToolTip = "Pokaż w folderze", Style = (Style)FindResource("Close"), FontSize = 12 };
        Named(show, "Pokaż w folderze");
        show.Click += (_, _) => Reveal(d.File, null);
        show.SetBinding(VisibilityProperty, new Binding(nameof(Dl.Done)) { Source = d, Converter = visible });

        var row = new DockPanel { Margin = new Thickness(2) };
        DockPanel.SetDock(icon, Dock.Left);
        DockPanel.SetDock(cancel, Dock.Right);
        DockPanel.SetDock(show, Dock.Right);
        row.Children.Add(icon);
        row.Children.Add(cancel);
        row.Children.Add(show);
        row.Children.Add(texts);
        var tile = new Border { Padding = new Thickness(6, 7, 2, 7), Background = Brushes.Transparent, Child = row, Cursor = Cursors.Hand }.R(10);
        tile.MouseEnter += (_, _) => tile.SetResourceReference(Border.BackgroundProperty, "ZHover");
        tile.MouseLeave += (_, _) => tile.Background = Brushes.Transparent;
        // a finished file opens with its own program, as in any browser
        tile.MouseLeftButtonUp += (_, e) =>
        {
            if (!d.Done || e.OriginalSource is DependencyObject o && FindParent<Button>(o) != null) return;
            try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(d.File) { UseShellExecute = true }); }
            catch (System.ComponentModel.Win32Exception ex) when (ex.NativeErrorCode == 1223) { } // you said no to Windows' question
            catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or FileNotFoundException) { ShowToast("", "Nie ma już tego pliku", shake: true); }
        };
        return tile;
    }

    // the file selected in Explorer, or the folder when the file is gone
    static void Reveal(string? file, string? folder)
    {
        try
        {
            if (file is { Length: > 0 } && System.IO.File.Exists(file))
                System.Diagnostics.Process.Start("explorer.exe", $"/select,\"{file}\"");
            else if ((file is { Length: > 0 } ? Path.GetDirectoryName(file) : folder) is { Length: > 0 } dir && Directory.Exists(dir))
                System.Diagnostics.Process.Start("explorer.exe", $"\"{dir}\"");
        }
        catch (System.ComponentModel.Win32Exception) { }
    }

    static void Named(UIElement e, string name) => System.Windows.Automation.AutomationProperties.SetName(e, name);

    static T? FindParent<T>(DependencyObject o) where T : DependencyObject
    {
        for (var p = o; p != null; p = VisualTreeHelper.GetParent(p)) if (p is T t) return t;
        return null;
    }
}
