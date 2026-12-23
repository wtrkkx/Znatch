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
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using System.Windows.Shell;
using static ZnatchSetup.Program;
using Path = System.Windows.Shapes.Path;

namespace ZnatchSetup;

// The picture on top is the progress bar. It's a page: right of the white line it's faded and covered with ads, left of it
// clean and in full colour, with Znatch's logo in the middle. The line crosses it as the files go in, and goes back when
// Znatch is removed. Under it: a few words on the left, switches and the button on the right.
sealed class SetupWindow : Window
{
    public enum Modes { Install, Update, Uninstall }

    static readonly Brush Ink = Solid(0xF5, 0xF5, 0xF5), Muted = Solid(0xA8, 0xA8, 0xA8), Panel = Solid(0x14, 0x14, 0x14);
    static Brush Solid(byte r, byte g, byte b) { var x = new SolidColorBrush(Color.FromRgb(r, g, b)); x.Freeze(); return x; }
    static readonly FontFamily Display = new("Segoe UI Variable Display, Segoe UI"), TextFace = new("Segoe UI Variable Text, Segoe UI"), Icons = new("Segoe Fluent Icons, Segoe MDL2 Assets");

    const double W = 800, Picture = 344, Rest = 0.68; // at rest the line leaves the logo clear and shows what Znatch takes away

    readonly Modes _mode;
    readonly string _pass, _log;
    readonly RectangleGeometry _clean = new(new Rect(0, 0, 0, Picture));
    readonly Rectangle _line = new() { Width = 2, Height = Picture, Fill = Brushes.White, HorizontalAlignment = HorizontalAlignment.Left };
    readonly TranslateTransform _at = new();
    readonly ScaleTransform _pop = new(1, 1);
    // the four places under the picture: words, a quiet line below them, switches, the buttons
    readonly StackPanel _say = new(), _where = new() { VerticalAlignment = VerticalAlignment.Bottom, Orientation = Orientation.Horizontal }, _opts = new();
    readonly Grid _go = new() { VerticalAlignment = VerticalAlignment.Bottom };
    readonly Button _close, _min;
    readonly bool _still = !SystemParameters.ClientAreaAnimation;
    Engine.Install? _have;
    TextBlock? _percent, _status;
    double _shown, _goal = Rest, _pace = 3.2; // where the line is, where it's heading, how fast it follows
    TimeSpan _last;
    bool _busy, _counting, _desktop, _default, _removing;

    public int Code { get; private set; } = 2; // closed without installing

    public SetupWindow(Modes mode, string pass, string log)
    {
        (_mode, _pass, _log) = (mode, pass, log);
        _have = Engine.Current();
        Title = mode == Modes.Uninstall ? T("Odinstaluj Znatch", "Uninstall Znatch") : T("Instalator Znatch", "Znatch Setup");
        (Width, Height) = (W, 560);
        WindowStyle = WindowStyle.None;
        ResizeMode = ResizeMode.CanMinimize;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        Background = Panel; Foreground = Ink; FontFamily = TextFace; FontSize = 14;
        UseLayoutRounding = true;
        TextOptions.SetTextFormattingMode(this, TextFormattingMode.Display);
        // Windows gives it the shadow and rounded corners of a normal window
        WindowChrome.SetWindowChrome(this, new WindowChrome { CaptionHeight = 0, GlassFrameThickness = new Thickness(0, 0, 0, 1), ResizeBorderThickness = new Thickness(0), CornerRadius = new CornerRadius(0), UseAeroCaptionButtons = false });

        if (mode == Modes.Uninstall) _shown = _goal = 1;
        else if (mode == Modes.Update || _still) _shown = _goal = mode == Modes.Update ? 0 : Rest;

        _close = Corner("\uE711", T("Zamknij", "Close"), Close);
        _min = Corner("\uE921", T("Minimalizuj", "Minimise"), () => WindowState = WindowState.Minimized);
        var corner = new Border
        {
            Background = new SolidColorBrush(Color.FromArgb(0xA6, 0x14, 0x14, 0x14)), CornerRadius = new CornerRadius(10), Margin = new Thickness(0, 8, 8, 0),
            HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Top,
            Child = new StackPanel { Orientation = Orientation.Horizontal, Children = { _min, _close } },
        };

        _line.RenderTransform = _at;
        var clean = new Grid { Clip = _clean, Children = { Photo(false), Logo() } };
        var picture = new Grid { Height = Picture, ClipToBounds = true, Children = { Photo(true), Ads(), clean, _line, corner } };
        DockPanel.SetDock(picture, Dock.Top);

        var left = new Grid { Margin = new Thickness(0, 0, 40, 0), Children = { _say, _where } };
        var right = new Grid { Children = { _opts, _go } };
        Grid.SetColumn(right, 1);
        var panel = new Grid { Margin = new Thickness(24), Children = { left, right } };
        panel.ColumnDefinitions.Add(new ColumnDefinition());
        panel.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(272) });
        Content = new DockPanel { Background = Panel, Children = { picture, panel } };
        Place();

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
        var size = $"{new FileInfo(System.Reflection.Assembly.GetExecutingAssembly().Location).Length / 1048576.0:0} MB";
        Show(_have == null ? T("Zainstaluj Znatch", "Install Znatch") : update ? T("Zaktualizuj Znatch", "Update Znatch") : again ? T("Znatch jest już zainstalowany", "Znatch is already installed") : T("Masz nowszego Znatch", "You have a newer Znatch"),
             _have == null ? T($"Strony bez reklam i śledzenia. Wersja {Engine.Mine}, {size}. Zgoda administratora niepotrzebna", $"Pages without ads and tracking. Version {Engine.Mine}, {size}. No administrator rights needed")
             : update ? T($"Z wersji {_have.Version} do {Engine.Mine}. Karty, historia i ustawienia zostaną", $"From version {_have.Version} to {Engine.Mine}. Your tabs, history and settings stay")
             : again ? T($"Wersja {Engine.Mine}. Ponowna instalacja naprawi pliki i skróty, a karty i ustawienia zostaną", $"Version {Engine.Mine}. Installing again repairs the files and shortcuts, your tabs and settings stay")
             : T($"Zainstalowana jest wersja {_have.Version}, a ten plik ma {Engine.Mine}", $"Version {_have.Version} is installed, this file has {Engine.Mine}"),
             where: Engine.HasWebView2() ? Where(_have?.Dir ?? Engine.NewDir) : Link(T("Brakuje Microsoft Edge WebView2. Pobierz go od Microsoftu", "Microsoft Edge WebView2 is missing. Get it from Microsoft"), () => Engine.Open("https://developer.microsoft.com/microsoft-edge/webview2/")),
             opts: _have != null ? [] : [Switch(T("Skrót na pulpicie", "Desktop shortcut"), _desktop, on => _desktop = on), Switch(T("Domyślna przeglądarka", "Default browser"), _default, on => _default = on)],
             go: [Primary(update ? T("Zaktualizuj", "Update") : again ? T("Zainstaluj ponownie", "Install again") : _have != null ? T($"Wróć do {Engine.Mine}", $"Go back to {Engine.Mine}") : T("Zainstaluj", "Install"), () => _ = InstallAsync())]);
    }

    void Progress(string title, string status)
    {
        Show(title, status);
        _status = (TextBlock)_say.Children[1];
        _percent = null;
        if (_removing) return; // the uninstaller doesn't say how far it is
        _percent = new TextBlock { FontFamily = Display, FontSize = 40, FontWeight = FontWeights.SemiBold, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 0, 0, -6), Text = "0%" };
        System.Windows.Documents.Typography.SetNumeralAlignment(_percent, FontNumeralAlignment.Tabular);
        _go.Children.Add(_percent);
    }

    void Done()
    {
        bool web = Engine.HasWebView2();
        void Defaults() => Engine.Open("ms-settings:defaultapps?" + (_have?.AllUsers == true ? "registeredAppMachine" : "registeredAppUser") + "=Znatch");
        Show(T("Znatch jest gotowy", "Znatch is ready"),
             !web ? T("Zanim go otworzysz, zainstaluj Microsoft Edge WebView2", "Install Microsoft Edge WebView2 before you open it")
             : _default ? T("W oknie Windows, które się otworzyło, kliknij „Ustaw domyślne”", "Click “Set default” in the Windows settings that just opened")
             : T($"Wersja {Engine.Mine}. Znajdziesz go w menu Start{(_desktop ? " i na pulpicie" : "")}", $"Version {Engine.Mine}. It's in the Start menu{(_desktop ? " and on the desktop" : "")}"),
             where: _default ? null : Small(T("Ustaw jako domyślną", "Make it the default"), Defaults),
             go: [Primary(T("Otwórz Znatch", "Open Znatch"), () => { if (_have != null) Engine.Open(_have.Exe); Close(); }), Quiet(T("Zamknij", "Close"), Close)]);
        if (_default) Defaults();
    }

    void Failed(string why, Action again)
    {
        _goal = _removing ? 1 : Rest;
        Show(T("Nie udało się", "That didn't work"), why,
             where: _have != null && !_removing && !Engine.IsRunning(_have) ? Small(T("Otwórz Znatch", "Open Znatch"), () => { Engine.Open(_have.Exe); Close(); })
                    : File.Exists(_log) && !_removing ? Small(T("Pokaż dziennik", "Show the log"), () => Engine.Open(_log)) : null,
             go: [Primary(T("Spróbuj ponownie", "Try again"), again)]);
    }

    void AskToRemove()
    {
        if (_have == null) { Show(T("Nie ma czego usuwać", "Nothing to remove"), T("Znatch nie jest zainstalowany", "Znatch isn't installed"), go: [Primary(T("Zamknij", "Close"), Close)]); return; }
        Show(T("Usunąć Znatch?", "Remove Znatch?"),
             T("Karty, historia, zakładki i ustawienia zostaną na komputerze. Wrócą, gdy zainstalujesz go ponownie", "Your tabs, history, bookmarks and settings stay on this computer. They come back if you install it again"),
             where: Where(_have.Dir), go: [Primary(T("Usuń", "Remove"), () => _ = RemoveAsync()), Quiet(T("Zostaw", "Keep it"), Close)]);
    }

    // ---------- the work ----------

    async Task InstallAsync()
    {
        Busy(true);
        _counting = false;
        (_goal, _pace) = (0, 9); // the ads flood the page, then the files push them out
        Progress(_have == null ? T("Instaluję", "Installing") : T("Aktualizuję", "Updating"), Engine.IsRunning(_have) ? T("Zamykam Znatch i zapisuję karty", "Closing Znatch and saving your tabs") : T("Przygotowuję pliki", "Getting the files ready"));
        try
        {
            if (!await Engine.CloseAsync(_mode == Modes.Update ? null : _have)) // an update waits for Znatch itself (/ZNATCHPID)
            {
                Busy(false);
                Failed(T("Znatch nadal jest otwarty. Zamknij go i spróbuj jeszcze raz.", "Znatch is still open. Close it and try again."), () => _ = InstallAsync());
                return;
            }
            await Task.Delay(_still || _shown < 0.01 ? 0 : 450);
            (_goal, _counting) = (0.04, true);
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
        (_goal, _pace) = (0.12, 1.4);
        Progress(T("Usuwam Znatch", "Removing Znatch"), T("To potrwa chwilę", "This takes a moment"));
        bool gone = false, closed = false;
        try { closed = await Engine.CloseAsync(_have); gone = closed && await Engine.UninstallAsync(_have!); }
        catch (Exception ex) when (ex is IOException or System.ComponentModel.Win32Exception) { }
        Busy(false);
        if (!gone)
        {
            _pace = 5;
            Failed(closed ? T("Część plików jest zajęta przez inny program.", "Another program is using some of the files.")
                          : T("Znatch nadal jest otwarty. Zamknij go i spróbuj jeszcze raz.", "Znatch is still open. Close it and try again."), () => _ = RemoveAsync());
            return;
        }
        (_goal, _pace) = (0, 6);
        Code = 0;
        Show(T("Znatch usunięty", "Znatch is gone"), T("Karty, historia i ustawienia czekają, gdyby wrócił", "Your tabs, history and settings are here if it comes back"),
             where: Directory.Exists(Engine.DataDir) ? Small(T("Pokaż folder", "Show the folder"), () => Engine.Open(Engine.DataDir)) : null, go: [Primary(T("Zamknij", "Close"), Close)]);
    }

    void Busy(bool on)
    {
        _busy = on;
        _close.IsEnabled = !on;
        TaskbarItemInfo = on && !_removing ? new TaskbarItemInfo { ProgressState = TaskbarItemProgressState.Normal } : null;
    }

    async Task Finish()
    {
        if (_status != null) _status.Text = T("Gotowe", "Done");
        (_goal, _pace) = (1, 7);
        for (int i = 0; i < 60 && _shown < 0.999; i++) await Task.Delay(30);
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
        Place();
        if (_busy && _counting && _percent != null) _percent.Text = $"{Math.Round(_shown * 100)}%";
        if (TaskbarItemInfo != null) TaskbarItemInfo.ProgressValue = _shown;
    }

    void Place()
    {
        _clean.Rect = new Rect(0, 0, W * _shown, Picture);
        _at.X = W * _shown - 1;
        _line.Opacity = _shown is <= 0.001 or >= 0.999 ? 0 : 1;
    }

    // ---------- the picture ----------

    static Image Photo(bool faded)
    {
        var bmp = new BitmapImage();
        bmp.BeginInit();
        bmp.StreamSource = System.Reflection.Assembly.GetExecutingAssembly().GetManifestResourceStream("scena");
        bmp.CacheOption = BitmapCacheOption.OnLoad;
        bmp.EndInit();
        BitmapSource src = bmp;
        if (faded)
        {
            // most of the colour gone and a little lighter, as if behind milky glass
            src = new FormatConvertedBitmap(bmp, PixelFormats.Bgr32, null, 0);
            int w = src.PixelWidth, h = src.PixelHeight;
            var px = new byte[w * h * 4];
            src.CopyPixels(px, w * 4, 0);
            for (int i = 0; i < px.Length; i += 4)
            {
                double grey = px[i] * 0.11 + px[i + 1] * 0.59 + px[i + 2] * 0.3;
                for (int c = 0; c < 3; c++) px[i + c] = (byte)(52 + 0.68 * (grey + (px[i + c] - grey) * 0.28));
            }
            src = BitmapSource.Create(w, h, 96, 96, PixelFormats.Bgr32, null, px, w * 4);
        }
        src.Freeze();
        var img = new Image { Source = src, Stretch = Stretch.UniformToFill };
        RenderOptions.SetBitmapScalingMode(img, BitmapScalingMode.HighQuality);
        return img;
    }

    // the app's icon: the mirrored Z with round ends and corners on its dark tile
    FrameworkElement Logo()
    {
        var z = new Path { Data = Geometry.Parse("M50,13 H14 L50,51 H14"), Stroke = Brushes.White, StrokeThickness = 6.4, StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round, StrokeLineJoin = PenLineJoin.Round };
        var tile = new Border
        {
            Width = 128, Height = 128, CornerRadius = new CornerRadius(32), Background = Solid(0x0E, 0x0E, 0x10), RenderTransform = _pop, RenderTransformOrigin = new Point(0.5, 0.5),
            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
            Child = new Viewbox { Width = 88, Height = 88, Child = new Canvas { Width = 64, Height = 64, Children = { z } } },
        };
        AutomationProperties.SetName(tile, "Znatch");
        return tile;
    }

    // what a page looks like without Znatch: made-up ads, drawn here so they stay sharp and speak the user's language
    static UIElement Ads()
    {
        string X(string pl, string en) => System.Security.SecurityElement.Escape(T(pl, en));
        string tag = $"<Border HorizontalAlignment='Left' VerticalAlignment='Top' Background='#99000000' CornerRadius='4' Padding='5,1' Margin='8'><TextBlock Text='{X("Reklama", "Ad")}' FontSize='10' Foreground='White' /></Border>";
        var ads = (UIElement)XamlReader.Parse($$"""
            <Canvas xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation" TextElement.FontFamily="Segoe UI Variable Display, Segoe UI" TextElement.FontWeight="Bold">
              <Border Canvas.Left="24" Canvas.Top="20" Width="484" Height="60" Background="#F2C230" CornerRadius="6">
                <Grid>{{tag}}
                  <TextBlock Text="{{X("Tylko dziś: rowery za pół ceny", "Today only: bikes at half price")}}" FontSize="17" Foreground="#241B00" VerticalAlignment="Center" Margin="70,0,0,2" />
                  <Border Background="#241B00" CornerRadius="5" HorizontalAlignment="Right" VerticalAlignment="Center" Margin="12" Padding="14,7"><TextBlock Text="{{X("Kup teraz", "Buy now")}}" FontSize="13" Foreground="#F2C230" /></Border>
                </Grid>
              </Border>
              <Border Canvas.Left="24" Canvas.Top="196" Width="212" Height="124" Background="#20242C" CornerRadius="6">
                <Grid>{{tag}}
                  <Ellipse Width="44" Height="44" Fill="#E8E8E8" />
                  <Path Data="M0,0 L14,8 L0,16 Z" Fill="#20242C" HorizontalAlignment="Center" VerticalAlignment="Center" Margin="4,0,0,0" />
                  <TextBlock Text="{{X("Pomiń za 28 s", "Skip in 28 s")}}" FontSize="12" Foreground="White" HorizontalAlignment="Right" VerticalAlignment="Bottom" Margin="10,10,10,14" />
                  <Rectangle Height="4" VerticalAlignment="Bottom" Fill="#4A4F59" Margin="6,0,6,5" />
                  <Rectangle Height="4" Width="46" HorizontalAlignment="Left" VerticalAlignment="Bottom" Fill="#F2C230" Margin="6,0,6,5" />
                </Grid>
              </Border>
              <Border Canvas.Left="268" Canvas.Top="100" Width="264" Height="148" Background="#FAFAFA" CornerRadius="8">
                <Grid>{{tag}}
                  <TextBlock Text="×" FontSize="18" Foreground="#8A8A8A" HorizontalAlignment="Right" VerticalAlignment="Top" Margin="0,2,12,0" />
                  <StackPanel VerticalAlignment="Center" Margin="0,16,0,0">
                    <TextBlock Text="{{X("Wygrałeś telefon", "You won a phone")}}" FontSize="21" Foreground="#161616" HorizontalAlignment="Center" />
                    <TextBlock Text="{{X("Jesteś milionowym gościem", "You're visitor number one million")}}" FontSize="12.5" FontWeight="Normal" Foreground="#5A5A5A" HorizontalAlignment="Center" Margin="0,2,0,12" />
                    <Border Background="#1F9D55" CornerRadius="6" HorizontalAlignment="Center" Padding="22,8"><TextBlock Text="{{X("Odbierz nagrodę", "Claim your prize")}}" FontSize="13.5" Foreground="White" /></Border>
                  </StackPanel>
                </Grid>
              </Border>
              <Border Canvas.Left="568" Canvas.Top="60" Width="208" Height="188" Background="#D9402F" CornerRadius="8">
                <Grid>{{tag}}
                  <StackPanel VerticalAlignment="Center" Margin="0,16,0,0">
                    <TextBlock Text="−70%" FontSize="50" Foreground="White" HorizontalAlignment="Center" LineHeight="54" />
                    <TextBlock Text="{{X("Zostały 3 minuty", "3 minutes left")}}" FontSize="13" FontWeight="SemiBold" Foreground="#FFE0DB" HorizontalAlignment="Center" Margin="0,0,0,12" />
                    <Border Background="White" CornerRadius="6" HorizontalAlignment="Center" Padding="20,8"><TextBlock Text="{{X("Zobacz okazje", "See the deals")}}" FontSize="13.5" Foreground="#B32A1B" /></Border>
                  </StackPanel>
                </Grid>
              </Border>
              <Border Canvas.Left="268" Canvas.Top="268" Width="508" Height="52" Background="#2563C9" CornerRadius="6">
                <Grid>{{tag}}
                  <TextBlock Text="{{X("Wolny komputer? Przyspiesz go teraz", "Slow computer? Speed it up now")}}" FontSize="15" Foreground="White" VerticalAlignment="Center" Margin="70,0,0,2" />
                  <Border Background="White" CornerRadius="5" HorizontalAlignment="Right" VerticalAlignment="Center" Margin="10" Padding="18,7"><TextBlock Text="{{X("Pobierz", "Download")}}" FontSize="13" Foreground="#1B4FA6" /></Border>
                </Grid>
              </Border>
            </Canvas>
            """);
        return new Scenery { Child = ads, IsHitTestVisible = false };
    }

    // painted, not real: a screen reader must not read the ads out as buttons and offers
    sealed class Scenery : Decorator
    {
        protected override System.Windows.Automation.Peers.AutomationPeer OnCreateAutomationPeer() => new Silent(this);
        sealed class Silent(FrameworkElement of) : System.Windows.Automation.Peers.FrameworkElementAutomationPeer(of)
        {
            protected override List<System.Windows.Automation.Peers.AutomationPeer>? GetChildrenCore() => null;
            protected override bool IsControlElementCore() => false;
            protected override bool IsContentElementCore() => false;
        }
    }

    // ---------- pieces ----------

    void Show(string title, string text, UIElement? where = null, UIElement[]? opts = null, Button[]? go = null)
    {
        foreach (var p in new Panel[] { _say, _where, _opts, _go }) p.Children.Clear();
        _go.ColumnDefinitions.Clear();
        _say.Children.Add(new TextBlock { Text = title, FontFamily = Display, FontSize = 26, FontWeight = FontWeights.SemiBold, LineHeight = 32, TextWrapping = TextWrapping.Wrap });
        _say.Children.Add(new TextBlock { Text = text, Foreground = Muted, LineHeight = 20, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 8, 0, 0) });
        if (where != null) _where.Children.Add(where);
        foreach (var o in opts ?? []) _opts.Children.Add(o);
        // the main button takes the room that's left, the quiet one stands before it
        if (go != null)
            for (int i = go.Length - 1; i >= 0; i--)
            {
                _go.ColumnDefinitions.Add(new ColumnDefinition { Width = i == 0 ? new GridLength(1, GridUnitType.Star) : GridLength.Auto });
                Grid.SetColumn(go[i], _go.ColumnDefinitions.Count - 1);
                if (i > 0) go[i].Margin = new Thickness(0, 0, 8, 0);
                _go.Children.Add(go[i]);
            }
        if (!_still)
            foreach (var p in new Panel[] { _say, _where, _opts, _go })
                p.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(180)));
        if (go?.FirstOrDefault() is { } main) Dispatcher.BeginInvoke(new Action(() => main.Focus()), System.Windows.Threading.DispatcherPriority.Input);
    }

    static TextBlock Where(string dir) => new() { Text = dir.TrimEnd('\\'), ToolTip = dir, Foreground = Muted, FontSize = 13, MaxWidth = 440, TextTrimming = TextTrimming.CharacterEllipsis };

    static Button Primary(string text, Action click) => Make(text, click, "#F5F5F5", "#141414", "#FFFFFF", 40, "SemiBold", true);
    static Button Quiet(string text, Action click) => Make(text, click, "#2A2A2A", "#F5F5F5", "#363636", 40, "SemiBold", false);
    static Button Small(string text, Action click) => Make(text, click, "#2A2A2A", "#F5F5F5", "#363636", 36, "Normal", false);

    static Button Make(string text, Action click, string back, string ink, string over, int height, string weight, bool main)
    {
        var b = new Button { Content = text, IsDefault = main, Height = height, Cursor = Cursors.Hand, FocusVisualStyle = null, Template = Look($$"""
            <ControlTemplate TargetType="Button" xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation" xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml">
              <Grid RenderTransformOrigin="0.5,0.5" x:Name="G">
                <Border x:Name="F" CornerRadius="13" BorderBrush="#FFFFFF" BorderThickness="1.5" Margin="-3" Opacity="0" />
                <Border x:Name="B" CornerRadius="10" Background="{{back}}" Padding="16,0">
                  <TextBlock Text="{TemplateBinding Content}" Foreground="{{ink}}" FontSize="14" FontWeight="{{weight}}" HorizontalAlignment="Center" VerticalAlignment="Center" />
                </Border>
              </Grid>
              <ControlTemplate.Triggers>
                <Trigger Property="IsMouseOver" Value="True"><Setter TargetName="B" Property="Background" Value="{{over}}" /></Trigger>
                <Trigger Property="IsPressed" Value="True"><Setter TargetName="G" Property="RenderTransform"><Setter.Value><ScaleTransform ScaleX="0.98" ScaleY="0.98" /></Setter.Value></Setter></Trigger>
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

    // a row with a switch; the whole row is the target
    static CheckBox Switch(string text, bool on, Action<bool> set)
    {
        var c = new CheckBox { Content = text, IsChecked = on, Height = 44, Cursor = Cursors.Hand, FocusVisualStyle = null, Margin = new Thickness(0, 0, 0, 8), Template = Look("""
            <ControlTemplate TargetType="CheckBox" xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation" xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml">
              <Grid>
                <Border x:Name="F" CornerRadius="13" BorderBrush="#FFFFFF" BorderThickness="1.5" Margin="-3" Opacity="0" />
                <Border x:Name="R" CornerRadius="10" Background="#202020" />
                <TextBlock Text="{TemplateBinding Content}" Foreground="#F5F5F5" FontSize="14" Margin="12,0,64,0" VerticalAlignment="Center" />
                <Border x:Name="T" Width="42" Height="26" CornerRadius="13" Background="#4D4D4D" HorizontalAlignment="Right" Margin="0,0,12,0">
                  <Ellipse x:Name="K" Width="20" Height="20" Fill="#FFFFFF" HorizontalAlignment="Left" Margin="3,0,0,0"><Ellipse.RenderTransform><TranslateTransform x:Name="M" /></Ellipse.RenderTransform></Ellipse>
                </Border>
              </Grid>
              <ControlTemplate.Triggers>
                <Trigger Property="IsMouseOver" Value="True"><Setter TargetName="R" Property="Background" Value="#282828" /></Trigger>
                <Trigger Property="IsChecked" Value="True">
                  <Setter TargetName="T" Property="Background" Value="#F5F5F5" /><Setter TargetName="K" Property="Fill" Value="#141414" />
                  <Trigger.EnterActions><BeginStoryboard><Storyboard><DoubleAnimation Storyboard.TargetName="M" Storyboard.TargetProperty="X" To="16" Duration="0:0:0.14" /></Storyboard></BeginStoryboard></Trigger.EnterActions>
                  <Trigger.ExitActions><BeginStoryboard><Storyboard><DoubleAnimation Storyboard.TargetName="M" Storyboard.TargetProperty="X" To="0" Duration="0:0:0.14" /></Storyboard></BeginStoryboard></Trigger.ExitActions>
                </Trigger>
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
        return new TextBlock(l) { TextWrapping = TextWrapping.Wrap, FontSize = 13, MaxWidth = 440 };
    }

    static Button Corner(string glyph, string name, Action click)
    {
        var b = new Button { Content = glyph, ToolTip = name, IsTabStop = false, Template = Look("""
            <ControlTemplate TargetType="Button" xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation" xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml">
              <Border x:Name="B" Width="40" Height="32" CornerRadius="10" Background="Transparent">
                <TextBlock x:Name="T" Text="{TemplateBinding Content}" FontFamily="Segoe Fluent Icons, Segoe MDL2 Assets" FontSize="11" Foreground="#F5F5F5" HorizontalAlignment="Center" VerticalAlignment="Center" />
              </Border>
              <ControlTemplate.Triggers>
                <Trigger Property="IsMouseOver" Value="True"><Setter TargetName="B" Property="Background" Value="#33FFFFFF" /></Trigger>
                <Trigger Property="IsEnabled" Value="False"><Setter TargetName="T" Property="Opacity" Value="0.4" /></Trigger>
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
