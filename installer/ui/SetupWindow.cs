using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;
using System.Windows.Shell;
using static ZnatchSetup.Program;
using Path = System.Windows.Shapes.Path;

namespace ZnatchSetup;

// One black window. On the left the logo, on the right a few words and a button. The logo is the progress bar:
// the mirrored Z draws itself as the files go in, and takes itself back when Znatch is removed.
sealed class SetupWindow : Window
{
    public enum Modes { Install, Update, Uninstall }

    static readonly Brush Ink = Solid(0xFF, 0xFF, 0xFF), Muted = Solid(0xA3, 0xA3, 0xA3), Field = Solid(0x17, 0x17, 0x17), Edge = Solid(0x33, 0x33, 0x33), Black = Solid(0, 0, 0);
    static Brush Solid(byte r, byte g, byte b) { var x = new SolidColorBrush(Color.FromRgb(r, g, b)); x.Freeze(); return x; }
    static readonly FontFamily Display = new("Segoe UI Variable Display, Segoe UI"), TextFace = new("Segoe UI Variable Text, Segoe UI"), Icons = new("Segoe Fluent Icons, Segoe MDL2 Assets");

    // the logo's own line; its length in the 64-unit drawing (dashes count in line widths)
    const double Line = 7;
    static readonly double Len = (36 + Math.Sqrt(36 * 36 + 38 * 38) + 36) / Line;

    readonly Modes _mode;
    readonly string _pass, _log;
    readonly Path _z = new() { Data = Geometry.Parse("M50,13 H14 L50,51 H14"), Stroke = Ink, StrokeThickness = Line, StrokeDashArray = [Len, Len + 1], StrokeDashOffset = Len };
    readonly ScaleTransform _pop = new(1, 1, 32, 32);
    readonly StackPanel _page = new() { VerticalAlignment = VerticalAlignment.Center };
    readonly Button _close, _min;
    readonly bool _still = !SystemParameters.ClientAreaAnimation;
    Engine.Install? _have;
    TextBlock? _percent, _status;
    double _shown, _goal = 1, _pace = 5; // how much of the Z is drawn, where it's heading, how fast it follows
    TimeSpan _last;
    bool _busy, _desktop, _removing;

    public int Code { get; private set; } = 2; // closed without installing

    public SetupWindow(Modes mode, string pass, string log)
    {
        (_mode, _pass, _log) = (mode, pass, log);
        _have = Engine.Current();
        Title = mode == Modes.Uninstall ? T("Odinstaluj Znatch", "Uninstall Znatch") : T("Instalator Znatch", "Znatch Setup");
        (Width, Height) = (720, 420);
        WindowStyle = WindowStyle.None;
        ResizeMode = ResizeMode.CanMinimize;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        Background = Black; Foreground = Ink; FontFamily = TextFace; FontSize = 14;
        UseLayoutRounding = true;
        TextOptions.SetTextFormattingMode(this, TextFormattingMode.Display);
        // Windows gives it the shadow and rounded corners of a normal window
        WindowChrome.SetWindowChrome(this, new WindowChrome { CaptionHeight = 0, GlassFrameThickness = new Thickness(0, 0, 0, 1), ResizeBorderThickness = new Thickness(0), CornerRadius = new CornerRadius(0), UseAeroCaptionButtons = false });

        var track = new Path { Data = _z.Data, Stroke = Solid(0x1C, 0x1C, 0x1C), StrokeThickness = Line };
        var logo = new Viewbox { Width = 232, Height = 232, Child = new Canvas { Width = 64, Height = 64, RenderTransform = _pop, Children = { track, _z } } };
        AutomationProperties.SetName(logo, "Znatch");

        _close = Corner("\uE711", T("Zamknij", "Close"), Close);
        _min = Corner("\uE921", T("Minimalizuj", "Minimise"), () => WindowState = WindowState.Minimized);
        var corner = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 8, 8, 0), Children = { _min, _close } };

        var root = new Grid { Background = Black };
        root.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(328) });
        root.ColumnDefinitions.Add(new ColumnDefinition());
        _page.Margin = new Thickness(0, 0, 40, 0);
        Grid.SetColumn(_page, 1);
        Grid.SetColumnSpan(corner, 2);
        root.Children.Add(logo);
        root.Children.Add(_page);
        root.Children.Add(corner);
        Content = root;

        MouseLeftButtonDown += (_, e) => { if (e.ButtonState == MouseButtonState.Pressed) DragMove(); };
        PreviewKeyDown += (_, e) => { if (e.Key == Key.Escape && !_busy) Close(); };
        Closing += (_, e) => e.Cancel = _busy; // half an installation helps nobody
        SourceInitialized += (_, _) => Prepare();
        CompositionTarget.Rendering += Draw;
        Loaded += (_, _) =>
        {
            if (mode == Modes.Update) _ = InstallAsync();
            else if (mode == Modes.Uninstall) AskToRemove();
            else Welcome();
        };
    }

    // ---------- the pages ----------

    void Welcome()
    {
        bool update = _have != null && _have.Version < Engine.Mine, again = _have != null && _have.Version == Engine.Mine;
        var items = new List<UIElement>
        {
            Head("Znatch"),
            Body(_have == null ? T("Mała, szybka i cicha przeglądarka.", "A small, fast, quiet browser.")
                : update ? T($"Masz wersję {_have.Version}. Karty, historia i ustawienia zostaną.", $"You have version {_have.Version}. Your tabs, history and settings stay.")
                : again ? T("Ta wersja jest już zainstalowana.", "This version is already installed.")
                : T($"Masz nowszą wersję: {_have.Version}.", $"You have a newer version: {_have.Version}.")),
        };
        if (!Engine.HasWebView2())
            items.Add(Link(T("Brakuje Microsoft Edge WebView2. Pobierz ze strony Microsoftu", "Microsoft Edge WebView2 is missing. Get it from Microsoft"),
                           () => Engine.Open("https://developer.microsoft.com/microsoft-edge/webview2/")));
        if (_have == null) items.Add(Check(T("Skrót na pulpicie", "Desktop shortcut"), _desktop, on => _desktop = on));
        items.Add(Buttons(Primary(update ? T("Zaktualizuj", "Update") : again ? T("Zainstaluj ponownie", "Install again") : _have != null ? T("Zainstaluj starszą", "Install the older one") : T("Zainstaluj", "Install"),
                                  () => _ = InstallAsync())));
        items.Add(Small(T($"Wersja {Engine.Mine}. Tylko dla Ciebie, bez praw administratora", $"Version {Engine.Mine}. Just for you, no administrator rights needed")));
        Show(items);
    }

    void Progress(string title, string status)
    {
        _percent = new TextBlock { FontFamily = Display, FontSize = 64, FontWeight = FontWeights.SemiBold, Text = "0%", Margin = new Thickness(-3, 0, 0, 4) };
        System.Windows.Documents.Typography.SetNumeralAlignment(_percent, FontNumeralAlignment.Tabular);
        if (_removing) _percent.Visibility = Visibility.Collapsed; // the uninstaller doesn't say how far it is
        _status = Body(status);
        Show([_removing ? Head(title) : _percent, _status]);
    }

    void Done()
    {
        bool web = Engine.HasWebView2();
        Show([
            Head(T("Gotowe", "Done")),
            Body(web ? T($"Znatch {Engine.Mine} jest zainstalowany.", $"Znatch {Engine.Mine} is installed.")
                     : T("Zanim go otworzysz, zainstaluj Microsoft Edge WebView2.", "Install Microsoft Edge WebView2 before you open it.")),
            Buttons(Primary(T("Otwórz Znatch", "Open Znatch"), () => { if (_have != null) Engine.Open(_have.Exe); Close(); }),
                    Quiet(T("Ustaw jako domyślną", "Make it the default"), () => Engine.Open("ms-settings:defaultapps?" + (_have?.AllUsers == true ? "registeredAppMachine" : "registeredAppUser") + "=Znatch"))),
        ]);
    }

    void Failed(string why, Action again)
    {
        var second = _have != null && !_removing && !Engine.IsRunning(_have) ? Quiet(T("Otwórz Znatch", "Open Znatch"), () => { Engine.Open(_have.Exe); Close(); })
                   : File.Exists(_log) && !_removing ? Quiet(T("Pokaż dziennik", "Show the log"), () => Engine.Open(_log)) : null;
        Show([Head(T("Nie udało się", "That didn't work")), Body(why), second == null ? Buttons(Primary(T("Spróbuj ponownie", "Try again"), again)) : Buttons(Primary(T("Spróbuj ponownie", "Try again"), again), second)]);
    }

    void AskToRemove()
    {
        if (_have == null) { Show([Head(T("Nie ma czego usuwać", "Nothing to remove")), Body(T("Znatch nie jest zainstalowany.", "Znatch isn't installed.")), Buttons(Primary(T("Zamknij", "Close"), Close))]); return; }
        Show([
            Head(T("Usunąć Znatch?", "Remove Znatch?")),
            Body(T("Karty, historia, zakładki i ustawienia zostaną na komputerze. Wrócą, gdy zainstalujesz Znatch ponownie.",
                   "Your tabs, history, bookmarks and settings stay on this computer. They come back if you install Znatch again.")),
            Buttons(Primary(T("Usuń", "Remove"), () => _ = RemoveAsync()), Quiet(T("Zostaw", "Keep it"), Close)),
        ]);
    }

    // ---------- the work ----------

    async Task InstallAsync()
    {
        Busy(true);
        (_goal, _pace) = (0, 9); // the logo empties, then fills with the files
        Progress("", Engine.IsRunning(_have) ? T("Zamykam Znatch i zapisuję karty", "Closing Znatch and saving your tabs") : T("Przygotowuję pliki", "Getting the files ready"));
        try
        {
            if (!await Engine.CloseAsync(_mode == Modes.Update ? null : _have)) // an update waits for Znatch itself (/ZNATCHPID)
            {
                Busy(false); _goal = 1;
                Failed(T("Znatch nadal jest otwarty. Zamknij go i spróbuj jeszcze raz.", "Znatch is still open. Close it and try again."), () => _ = InstallAsync());
                return;
            }
            await Task.Delay(_still ? 0 : 350);
            _goal = 0.04;
            var args = _pass + $" /ZNATCHWND={new WindowInteropHelper(this).Handle.ToInt64()}";
            if (_mode == Modes.Install) args += (_have?.AllUsers == true ? " /ALLUSERS" : " /CURRENTUSER") + (_have == null ? _desktop ? " /TASKS=desktopicon" : " /TASKS=" : "");
            Code = await Engine.InstallAsync(args, _log);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception) { Code = 1; }
        _have = Engine.Current();
        if (Code != 0 || _have == null)
        {
            Busy(false);
            Failed(T($"Pliki nie zostały zainstalowane (kod {Code}). Sprawdź miejsce na dysku i czy antywirus nie zatrzymał instalatora.",
                     $"The files were not installed (code {Code}). Check the free disk space and whether an antivirus stopped the installer."), () => _ = InstallAsync());
            return;
        }
        await Finish();
        if (_mode == Modes.Update) { await Task.Delay(700); Busy(false); Close(); return; } // Znatch opens by itself
        Busy(false);
        Done();
    }

    async Task RemoveAsync()
    {
        _removing = true;
        Busy(true);
        (_goal, _pace) = (0.12, 1.1);
        Progress(T("Usuwam Znatch", "Removing Znatch"), T("To potrwa chwilę", "This takes a moment"));
        bool gone = false, closed = false;
        try { closed = await Engine.CloseAsync(_have); gone = closed && await Engine.UninstallAsync(_have!); }
        catch (Exception ex) when (ex is IOException or System.ComponentModel.Win32Exception) { }
        Busy(false);
        if (!gone)
        {
            (_goal, _pace) = (1, 5);
            Failed(closed ? T("Część plików jest zajęta przez inny program.", "Another program is using some of the files.")
                          : T("Znatch nadal jest otwarty. Zamknij go i spróbuj jeszcze raz.", "Znatch is still open. Close it and try again."), () => _ = RemoveAsync());
            return;
        }
        (_goal, _pace) = (0, 6);
        Code = 0;
        Show([
            Head(T("Znatch usunięty", "Znatch is gone")),
            Body(T("Twoje karty, historia i ustawienia nadal są na tym komputerze.", "Your tabs, history and settings are still on this computer.")),
            Directory.Exists(Engine.DataDir) ? Buttons(Primary(T("Zamknij", "Close"), Close), Quiet(T("Pokaż folder", "Show the folder"), () => Engine.Open(Engine.DataDir))) : Buttons(Primary(T("Zamknij", "Close"), Close)),
        ]);
    }

    void Busy(bool on)
    {
        _busy = on;
        _close.Visibility = on ? Visibility.Collapsed : Visibility.Visible;
        TaskbarItemInfo = on && !_removing ? new TaskbarItemInfo { ProgressState = TaskbarItemProgressState.Normal } : null;
    }

    async Task Finish()
    {
        if (_status != null) _status.Text = T("Gotowe", "Done");
        (_goal, _pace) = (1, 7);
        for (int i = 0; i < 60 && _shown < 0.995; i++) await Task.Delay(30);
        if (_still) return;
        // the finished logo gives one small nudge
        var nudge = new DoubleAnimationUsingKeyFrames { KeyFrames = { new EasingDoubleKeyFrame(1.05, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(130)), new CubicEase()), new EasingDoubleKeyFrame(1, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(420)), new CubicEase()) } };
        _pop.BeginAnimation(ScaleTransform.ScaleXProperty, nudge);
        _pop.BeginAnimation(ScaleTransform.ScaleYProperty, nudge);
        await Task.Delay(260);
    }

    // every frame: the line glides towards where it should be, the number follows the line
    void Draw(object? sender, EventArgs e)
    {
        var now = ((RenderingEventArgs)e).RenderingTime;
        var dt = Math.Min(0.05, (now - _last).TotalSeconds);
        if (now == _last) return;
        _last = now;
        if (Math.Abs(_goal - _shown) < 0.0005) { if (_shown == _goal) return; _shown = _goal; }
        else _shown = _still ? _goal : _shown + (_goal - _shown) * (1 - Math.Exp(-_pace * dt));
        _z.StrokeDashOffset = Len * (1 - _shown);
        if (_busy && _percent != null) _percent.Text = $"{Math.Round(_shown * 100)}%";
        if (TaskbarItemInfo != null) TaskbarItemInfo.ProgressValue = _shown;
    }

    // ---------- pieces ----------

    void Show(IEnumerable<UIElement> items)
    {
        _page.Children.Clear();
        int i = 0;
        foreach (var el in items)
        {
            _page.Children.Add(el);
            if (_still) continue;
            var rise = new TranslateTransform(0, 10);
            el.RenderTransform = rise;
            el.Opacity = 0;
            var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
            var wait = TimeSpan.FromMilliseconds(45 * i++);
            el.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(260)) { BeginTime = wait, EasingFunction = ease });
            rise.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(10, 0, TimeSpan.FromMilliseconds(320)) { BeginTime = wait, EasingFunction = ease });
        }
        if (_page.Children.OfType<StackPanel>().SelectMany(p => p.Children.OfType<Button>()).FirstOrDefault(b => b.IsDefault) is { } main)
            Dispatcher.BeginInvoke(new Action(() => main.Focus()), System.Windows.Threading.DispatcherPriority.Input);
    }

    static TextBlock Head(string t) => new() { Text = t, FontFamily = Display, FontSize = 36, FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(-1, 0, 0, 8) };
    static TextBlock Body(string t) => new() { Text = t, Foreground = Muted, FontSize = 15, LineHeight = 22, TextWrapping = TextWrapping.Wrap };
    static TextBlock Small(string t) => new() { Text = t, Foreground = Muted, FontSize = 12, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 20, 0, 0) };

    static StackPanel Buttons(params Button[] all)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 28, 0, 0) };
        foreach (var b in all) row.Children.Add(b);
        return row;
    }

    static Button Primary(string text, Action click) => Make(text, click, "#FFFFFF", "#000000", "#E2E2E2", "#FFFFFF", true);
    static Button Quiet(string text, Action click) => Make(text, click, "#000000", "#FFFFFF", "#1C1C1C", "#333333", false);

    static Button Make(string text, Action click, string back, string ink, string over, string edge, bool main)
    {
        var b = new Button { Content = text, IsDefault = main, Cursor = Cursors.Hand, FocusVisualStyle = null, Margin = new Thickness(0, 0, 8, 0), Template = Look($$"""
            <ControlTemplate TargetType="Button" xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation" xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml">
              <Grid RenderTransformOrigin="0.5,0.5" x:Name="G">
                <Border x:Name="F" CornerRadius="12" BorderBrush="#FFFFFF" BorderThickness="1.5" Margin="-4" Opacity="0" />
                <Border x:Name="B" CornerRadius="9" Background="{{back}}" BorderBrush="{{edge}}" BorderThickness="1" Padding="20,10">
                  <TextBlock Text="{TemplateBinding Content}" Foreground="{{ink}}" FontSize="14" FontWeight="SemiBold" HorizontalAlignment="Center" />
                </Border>
              </Grid>
              <ControlTemplate.Triggers>
                <Trigger Property="IsMouseOver" Value="True"><Setter TargetName="B" Property="Background" Value="{{over}}" /></Trigger>
                <Trigger Property="IsPressed" Value="True"><Setter TargetName="G" Property="RenderTransform"><Setter.Value><ScaleTransform ScaleX="0.97" ScaleY="0.97" /></Setter.Value></Setter></Trigger>
              </ControlTemplate.Triggers>
            </ControlTemplate>
            """) };
        b.Click += (_, _) => click();
        Ring(b);
        return b;
    }

    // a ring for the keyboard only: a mouse click doesn't leave one behind
    static void Ring(Control c)
    {
        c.GotKeyboardFocus += (_, _) => { if (InputManager.Current.MostRecentInputDevice is KeyboardDevice && Keyboard.IsKeyDown(Key.Tab) && c.Template.FindName("F", c) is Border f) f.Opacity = 1; };
        c.LostKeyboardFocus += (_, _) => { if (c.Template.FindName("F", c) is Border f) f.Opacity = 0; };
    }

    static CheckBox Check(string text, bool on, Action<bool> set)
    {
        var c = new CheckBox { Content = text, IsChecked = on, Cursor = Cursors.Hand, FocusVisualStyle = null, HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 24, 0, 0), Template = Look("""
            <ControlTemplate TargetType="CheckBox" xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation" xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml">
              <StackPanel Orientation="Horizontal" Background="Transparent">
                <Grid Width="20" Height="20">
                  <Border x:Name="F" CornerRadius="8" BorderBrush="#FFFFFF" BorderThickness="1.5" Margin="-4" Opacity="0" />
                  <Border x:Name="B" CornerRadius="5" Background="#171717" BorderBrush="#5A5A5A" BorderThickness="1" />
                  <Path x:Name="V" Data="M5.5,10.5 L8.7,13.5 L14.5,7" Stroke="#000000" StrokeThickness="2" Opacity="0" />
                </Grid>
                <TextBlock Text="{TemplateBinding Content}" Foreground="#FFFFFF" FontSize="14" Margin="10,0,0,0" VerticalAlignment="Center" />
              </StackPanel>
              <ControlTemplate.Triggers>
                <Trigger Property="IsMouseOver" Value="True"><Setter TargetName="B" Property="BorderBrush" Value="#FFFFFF" /></Trigger>
                <Trigger Property="IsChecked" Value="True"><Setter TargetName="B" Property="Background" Value="#FFFFFF" /><Setter TargetName="B" Property="BorderBrush" Value="#FFFFFF" /><Setter TargetName="V" Property="Opacity" Value="1" /></Trigger>
              </ControlTemplate.Triggers>
            </ControlTemplate>
            """) };
        c.Checked += (_, _) => set(true);
        c.Unchecked += (_, _) => set(false);
        Ring(c);
        return c;
    }

    static TextBlock Link(string text, Action click)
    {
        var l = new System.Windows.Documents.Hyperlink(new System.Windows.Documents.Run(text)) { Foreground = Ink };
        l.Click += (_, _) => click();
        return new TextBlock(l) { TextWrapping = TextWrapping.Wrap, FontSize = 13, Margin = new Thickness(0, 12, 0, 0) };
    }

    static Button Corner(string glyph, string name, Action click)
    {
        var b = new Button { Content = glyph, ToolTip = name, IsTabStop = false, Template = Look("""
            <ControlTemplate TargetType="Button" xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation" xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml">
              <Border x:Name="B" Width="36" Height="32" CornerRadius="8" Background="Transparent">
                <TextBlock x:Name="T" Text="{TemplateBinding Content}" FontFamily="Segoe Fluent Icons, Segoe MDL2 Assets" FontSize="11" Foreground="#A3A3A3" HorizontalAlignment="Center" VerticalAlignment="Center" />
              </Border>
              <ControlTemplate.Triggers>
                <Trigger Property="IsMouseOver" Value="True"><Setter TargetName="B" Property="Background" Value="#1C1C1C" /><Setter TargetName="T" Property="Foreground" Value="#FFFFFF" /></Trigger>
              </ControlTemplate.Triggers>
            </ControlTemplate>
            """) };
        AutomationProperties.SetName(b, name);
        b.Click += (_, _) => click();
        return b;
    }

    static ControlTemplate Look(string xaml) => (ControlTemplate)XamlReader.Parse(xaml);

    // ---------- Windows ----------

    [DllImport("dwmapi.dll")] static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int value, int size);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern uint RegisterWindowMessage(string name);
    [DllImport("user32.dll")] static extern bool ChangeWindowMessageFilterEx(IntPtr hwnd, uint msg, uint action, IntPtr status);
    [DllImport("user32.dll")] static extern bool SetWindowPos(IntPtr h, IntPtr after, int x, int y, int w, int hh, uint flags);

    void Prepare()
    {
        var hwnd = new WindowInteropHelper(this).Handle;
        int round = 2, edge = 0x2E2E2E;
        DwmSetWindowAttribute(hwnd, 33, ref round, sizeof(int)); // rounded corners (Windows 11)
        DwmSetWindowAttribute(hwnd, 34, ref edge, sizeof(int));  // a quiet edge, so black doesn't melt into black
        if (Environment.GetEnvironmentVariable("ZNATCH_SCREEN") == "2" && System.Windows.Forms.Screen.AllScreens.FirstOrDefault(s => !s.Primary) is { } other) // tests stay off the main monitor
            SetWindowPos(hwnd, IntPtr.Zero, other.WorkingArea.Left + 60, other.WorkingArea.Top + 60, 0, 0, 0x0015);
        // the inner installer says how far it is (Znatch.iss, CurInstallProgressChanged)
        var progress = RegisterWindowMessage("ZnatchSetupProgress");
        ChangeWindowMessageFilterEx(hwnd, progress, 1, IntPtr.Zero); // also when it runs as administrator
        HwndSource.FromHwnd(hwnd)!.AddHook((IntPtr _, int msg, IntPtr done, IntPtr all, ref bool _) =>
        {
            if (msg == (int)progress && _busy && !_removing && all.ToInt64() > 0)
            {
                _goal = Math.Max(_goal, 0.04 + 0.94 * Math.Min(1, done.ToInt64() / (double)all.ToInt64()));
                _pace = 9;
                if (_status != null) _status.Text = _goal > 0.97 ? T("Kończę", "Finishing") : T("Kopiuję pliki", "Copying files");
            }
            return IntPtr.Zero;
        });
    }
}
