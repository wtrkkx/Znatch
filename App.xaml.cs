using System.Windows;
using System.Windows.Media;
using Microsoft.Web.WebView2.Core;
using Microsoft.Win32;

namespace Znatch;

public record ThemeDef(string Name, Color Bg, Color Accent, bool Light, bool Custom = false)
{
    // the theme tile shows the accent as it is used: flat
    public Brush Swatch => new SolidColorBrush(Accent);
    // Miller: the theme picker shows three small chunks instead of one grid of 15
    public string Group => Custom ? "Własne" : Name == "Jak w systemie" ? "Automatyczny" : Light ? "Jasne" : "Ciemne";
}

public partial class App : Application
{
    // Same theme family as Snatch: a background and one flat accent.
    // "system" follows Windows (Czerń / Biel).
    public static readonly Dictionary<string, ThemeDef> Themes = new()
    {
        ["system"] = new("Jak w systemie", Rgb(0x000000), Rgb(0xFFFFFF), false),
        ["czern"] = new("Czerń", Rgb(0x000000), Rgb(0xFFFFFF), false),
        ["ocean"] = new("Ocean", Rgb(0x070D14), Rgb(0x3BA7FF), false),
        ["neon"] = new("Neon", Rgb(0x0A0A0A), Rgb(0xFF2E88), false),
        ["ogien"] = new("Ogień", Rgb(0x110B09), Rgb(0xFF5F3D), false),
        ["las"] = new("Las", Rgb(0x08100C), Rgb(0x2FD98A), false),
        ["zloto"] = new("Złoto", Rgb(0x100E08), Rgb(0xF5C542), false),
        ["amoled"] = new("AMOLED", Rgb(0x000000), Rgb(0x7CF0FF), false),
        ["wisnia"] = new("Wiśnia", Rgb(0x12070A), Rgb(0xFF3B5C), false),
        ["mieta"] = new("Mięta", Rgb(0x06110F), Rgb(0x3EE6B8), false),
        ["limonka"] = new("Limonka", Rgb(0x0B1006), Rgb(0xA3E635), false),
        ["stal"] = new("Stal", Rgb(0x0B0F14), Rgb(0x94A3B8), false),
        ["koral"] = new("Koral", Rgb(0x140B09), Rgb(0xFF7F6E), false),
        ["lod"] = new("Lód", Rgb(0xEEF1F8), Rgb(0x4F6BFF), true),
        ["biel"] = new("Biel", Rgb(0xF4F4F5), Rgb(0x111111), true),
    };

    public static bool Dark { get; private set; } = true;
    public static Color CardColor { get; private set; } = Colors.Black;

    public static CoreWebView2PreferredColorScheme Scheme =>
        Settings.Current.Theme == "system" ? CoreWebView2PreferredColorScheme.Auto
        : Dark ? CoreWebView2PreferredColorScheme.Dark : CoreWebView2PreferredColorScheme.Light;

    // matches the AppUserModelID of the installer's shortcuts (installer/Znatch.iss)
    const string AppId = "Znatch.Browser";
    [System.Runtime.InteropServices.DllImport("shell32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
    static extern int SetCurrentProcessExplicitAppUserModelID(string id);

    // starts a new Znatch that waits for this one to end, then ends this one
    public static void Restart()
    {
        System.Diagnostics.Process.Start(Environment.ProcessPath!, $"--after {Environment.ProcessId}");
        Current.Shutdown();
    }

    static Mutex? _one; // held while this Znatch runs

    // Started twice at once (three files opened together, an impatient second click): the pipe isn't there yet, so both
    // would run on one profile and the later save would wipe the other's tabs and bookmarks. The first takes the lock,
    // the next ones hand it their links as soon as it listens. false = handed over, this one can end.
    static bool AloneOrSent()
    {
        try { _one = new Mutex(false, @"Local\" + Cli.Pipe); }
        catch (UnauthorizedAccessException) { } // taken by a Znatch started as admin
        for (int i = 0; i < 60; i++) // 15 s: longer than any start; then better a second window than none
        {
            try { if (_one?.WaitOne(0) == true) return true; }
            catch (AbandonedMutexException) { return true; } // the last one crashed: it's ours
            if (Cli.TrySend(Znatch.MainWindow.UrlArgs().ToList())) return false;
            Thread.Sleep(250);
        }
        return true;
    }

    protected override void OnStartup(StartupEventArgs e)
    {
        // "Znatch.exe --cli …" talks to the running Znatch and ends; no window
        var args = Environment.GetCommandLineArgs();
        if (Array.IndexOf(args, "--cli") is var ci and > 0) Environment.Exit(Cli.Run(args[(ci + 1)..]));
        // started as admin by Settings' "Ustaw jako domyślną": register for the whole PC and end, no window
        if (args.Contains("--register-browser")) Environment.Exit(SettingsWindow.RegisterForAll());
        // as the default browser: a clicked link goes to the Znatch that's already open, no second window
        // started again while one runs (Start, taskbar, a link): it goes to that one. Two on one profile clash (cdp.json, WebView2).
        // A restart (--after) waits for the old one instead.
        if (!args.Contains("--smoke") && !args.Contains("--kiosk") && !args.Contains("--after") && Cli.TrySend(Znatch.MainWindow.UrlArgs().ToList())) Environment.Exit(0);
        // a restart: the previous Znatch first finishes writing its files
        if (Array.IndexOf(args, "--after") is var ai and > 0 && ai + 1 < args.Length && int.TryParse(args[ai + 1], out var pid))
            try { System.Diagnostics.Process.GetProcessById(pid).WaitForExit(15000); } catch (ArgumentException) { }
        if (!args.Contains("--smoke") && !args.Contains("--kiosk") && !AloneOrSent()) Environment.Exit(0);
        Backup.ApplyPending(); // a copy chosen in Settings comes back before anything reads the files
        SetCurrentProcessExplicitAppUserModelID(AppId); // before any window: the taskbar takes the icon from our shortcut
        Omnibox.SelfCheck();
        AdBlock.SelfCheck();
        Cookies.SelfCheck();
        Oklch.SelfCheck();
        Favicons.SelfCheck();
        BrowserImport.SelfCheck();
        Ai.SelfCheck();
        Privacy.SelfCheck();
        Bookmarks.SelfCheck();
        Znatch.Agents.LinkPreview.SelfCheck();
        Znatch.Agents.Mcp.SelfCheck();
        Znatch.Agents.McpAuth.SelfCheck();
        Znatch.Agents.Pictures.SelfCheck();
        SettingsFile.SelfCheck();
        Secrets.SelfCheck();
        Znatch.Agents.Danger.SelfCheck();
        Znatch.Agents.Frontmatter.SelfCheck();
        Extensions.SelfCheck();
        Commands.SelfCheck();
        Backup.SelfCheck();
        Cli.SelfCheck();
        Updates.SelfCheck();
        Znatch.Agents.SubAgents.SelfCheck();
        // a hover or press animation that can't find its target must not close the browser with all its tabs:
        // log it and skip the animation. Every other error still surfaces.
        DispatcherUnhandledException += (_, ev) =>
        {
            if (ev.Exception is not InvalidOperationException ex || ex.StackTrace?.Contains("Media.Animation.Storyboard") != true) return;
            try { System.IO.File.AppendAllText(System.IO.Path.Combine(Store.Dir, "errors.log"), $"{DateTime.Now:s} {ex}\n"); }
            catch (System.IO.IOException) { }
            ev.Handled = true;
        };
        var s = Settings.Current; // theme names from 0.1.0
        s.Theme = s.Theme switch { "Dark" => "czern", "Light" => "biel", "System" => "system", var k => k };
        if (s.AgentName == "Asystent") s.AgentName = "ZntchAI"; // the assistant's new name (0.9.2)
        AddCustomThemes();
        ApplyTheme();
        Backup.BeforeUpdate(); // a new version: keep a copy of what the old one left
        base.OnStartup(e);
    }

    // unknown keys (e.g. settings from an older version) follow the system
    public static ThemeDef Resolve(string key) =>
        key != "system" && Themes.TryGetValue(key, out var t) ? t : Themes[SystemDark() ? "czern" : "biel"];

    // Every shade is derived in OKLCH from the theme's background, so surfaces keep its hue and
    // lightness steps look even. Dark mode depth: the higher a surface sits, the lighter it is.
    static string? _applied;

    // the space you're in can have its own theme; null = the one from Settings
    public static string? ThemeOverride { get; set; }
    public static string EffectiveTheme => ThemeOverride is { } o && Themes.ContainsKey(o) ? o : Settings.Current.Theme;

    // returns false (and touches nothing) when the effective theme is already applied: replacing the theme
    // restyles every control, which made the whole UI jump on any unrelated settings change
    // your own themes (Settings → Wygląd → „+”) join the built-in ones under keys "own-<id>"
    public static void AddCustomThemes()
    {
        foreach (var k in Themes.Keys.Where(k => k.StartsWith("own-")).ToList()) Themes.Remove(k);
        foreach (var t in Settings.Current.CustomThemes)
            if (ParseColor(t.Bg) is { } bg && ParseColor(t.Accent) is { } accent)
                Themes["own-" + t.Id] = new ThemeDef(t.Name, bg, accent, Luminance(bg) > 0.5, Custom: true);
    }

    public static Color? ParseColor(string hex)
    {
        try { return (Color)ColorConverter.ConvertFromString(hex.StartsWith('#') ? hex : "#" + hex); }
        catch (FormatException) { return null; }
    }

    public static double Luminance(Color c) => (0.2126 * c.R + 0.7152 * c.G + 0.0722 * c.B) / 255;

    public static bool ApplyTheme()
    {
        var name = EffectiveTheme;
        var look = Look.Current;
        var key = look.Id + "|" + name + (name == "system" || !Themes.ContainsKey(name) ? "|" + SystemDark() : "");
        if (key == _applied) return false;
        _applied = key;
        var t = Resolve(name);
        Dark = !t.Light;
        // Fluent controls (combo, menus) follow. Only on a change: it rebuilds every window's template, and until the next
        // layout pass a window's content hangs in the air
        var mode = Dark ? ThemeMode.Dark : ThemeMode.Light;
        if (Current.ThemeMode != mode) Current.ThemeMode = mode;
        var r = Current.Resources;
        var bg = Oklch.From(t.Bg);
        // steps start from at least L 0.14: near black, OKLab L is ~cubic in light, so tiny steps from 0 vanish
        Oklch Up(double dl) => bg with { L = Math.Clamp(Math.Max(bg.L, 0.14) + dl, 0, 1) };

        Oklch text = Dark ? new(0.96, Math.Min(bg.C, 0.01), bg.H) : new(0.23, Math.Clamp(bg.C * 3, 0.015, 0.04), bg.H);
        Oklch muted = text with { L = Dark ? 0.76 : 0.46 };
        var textC = text.ToColor();

        // elevation ladder: bg < card < field < active < popup
        var card = Dark ? Up(0.045) : new Oklch(1, 0, 0);
        CardColor = card.ToColor();
        r["ZBg"] = Solid(t.Bg);
        r["ZCard"] = Solid(CardColor);
        r["ZField"] = Solid((Dark ? Up(0.06) : Up(0.03)).ToColor());
        r["ZActive"] = Solid((Dark ? Up(0.12) : new Oklch(1, 0, 0)).ToColor());
        r["ZSurface"] = Solid((Dark ? Up(0.11) : new Oklch(1, 0, 0)).ToColor());
        r["ZText"] = Solid(textC);
        r["ZMuted"] = Solid(muted.ToColor());

        // alpha borders and overlays: tinted by the text colour, so they sit right on any surface
        r["ZHover"] = Solid(textC, Dark ? 0.07 : 0.06);
        r["ZStroke"] = Solid(textC, Dark ? 0.10 : 0.12);
        r["ZStrokeStrong"] = Solid(textC, Dark ? 0.22 : 0.24);
        // raised edge: a lit top rim in dark mode, a plain hairline in light mode
        // (the classic look; the others draw one flat hairline)
        r["ZEdge"] = look.Classic ? Rim(textC, Dark) : Solid(textC, Dark ? 0.09 : 0.12);

        // what a look colours its own way
        r["ZChrome"] = Solid(t.Bg);
        r["ZPage"] = Solid(CardColor);
        r["AddrBg"] = r["ZField"];
        r["TabTile"] = r[look.Classic ? "ZField" : "ZHover"];
        // the tab on screen: in a light theme it is white, which C's white card would swallow
        r["TabOn"] = look.Cards && !Dark ? Solid(textC, 0.09) : r["ZActive"];
        r["TabInk"] = look.Classic ? r["ZText"] : r["ZMuted"]; // titles of tabs not on screen
        r["HeadFont"] = new FontFamily(look.Classic ? "Gabriola, Segoe Script, Segoe UI" : "Segoe UI Variable Display, Segoe UI");
        r["HeadWeight"] = look.Classic ? FontWeights.Normal : FontWeights.Medium;
        (r["HeadXL"], r["HeadL"], r["HeadM"], r["HeadS"]) = look.Classic ? (40.0, 32.0, 24.0, 22.0) : (28.0, 20.0, 13.0, 14.0);

        r["ZAccent"] = Solid(t.Accent);
        r["ZTint"] = Solid(t.Accent, Dark ? 0.22 : 0.16);
        r["ZRed"] = Solid(Color.FromRgb(0xE8, 0x11, 0x23));
        // whichever of near-black / white reads better on the accent (WCAG contrast)
        var ink = Color.FromRgb(0x0A, 0x0A, 0x0A);
        r["ZOnAccent"] = Solid(Oklch.Contrast(ink, t.Accent) >= Oklch.Contrast(Colors.White, t.Accent) ? ink : Colors.White);
        // Fluent control radii, if its templates pick them up dynamically
        r["ControlCornerRadius"] = new CornerRadius(look.Classic ? 10 : 8);
        r["OverlayCornerRadius"] = new CornerRadius(look.Classic ? 14 : 11);
        LookParts.Fill(r, look.Classic, textC, t.Accent, Dark);
        return true;
    }

    // One light source, from above: raised surfaces get a lit top edge and a shaded bottom edge
    // (solid drawing). Dark mode: white rim + black shade. Light mode: soft hairline + darker bottom.
    static Brush Rim(Color text, bool dark)
    {
        var b = new LinearGradientBrush { StartPoint = new Point(0, 0), EndPoint = new Point(0, 1) };
        b.GradientStops.Add(new GradientStop(dark ? Color.FromArgb(46, 255, 255, 255) : Color.FromArgb(22, text.R, text.G, text.B), 0));
        b.GradientStops.Add(new GradientStop(Color.FromArgb((byte)(dark ? 20 : 26), text.R, text.G, text.B), 0.35));
        b.GradientStops.Add(new GradientStop(Color.FromArgb((byte)(dark ? 15 : 30), text.R, text.G, text.B), 0.85));
        b.GradientStops.Add(new GradientStop(dark ? Color.FromArgb(110, 0, 0, 0) : Color.FromArgb(52, text.R, text.G, text.B), 1));
        b.Freeze();
        return b;
    }

    static bool SystemDark() =>
        Registry.GetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize",
                          "AppsUseLightTheme", 1) is int v && v == 0;

    static Color Rgb(int hex) => Color.FromRgb((byte)(hex >> 16), (byte)(hex >> 8), (byte)hex);

    internal static SolidColorBrush Solid(Color c, double alpha = 1)
    {
        var b = new SolidColorBrush(Color.FromArgb((byte)Math.Round(alpha * 255), c.R, c.G, c.B));
        b.Freeze();
        return b;
    }
}
