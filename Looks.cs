using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace Znatch;

// The looks of the window: the classic one and two redesigns to compare (F8 flips between those, or Settings → Wygląd).
// A look is only measurements and a few switches; the layouts (left, floating, top, icons only, split, panels)
// are the same code for all of them. Colours that differ are set in App.ApplyTheme.
public sealed record Look(string Id, string Name)
{
    public bool Toolbar { get; init; } // the address, back, forward and reload in a row above the page
    public bool Cards { get; init; }   // the tab bar and the panel rail are cards of their own
    public bool Classic => Id == "classic";

    public double Band { get; init; } = 44;     // the top row: drag area and window buttons, when the tabs aren't up there
    public double TopStrip { get; init; } = 52; // the tab bar's height with tabs on top
    public double CapTop { get; init; } = 4;    // the window buttons' distance from the corner
    public double Gap { get; init; } = 10;      // around the page
    public double Side { get; init; } = 9;      // the tab list's side margin
    public double Page { get; init; } = 13;     // the page's corners; its card is 1 larger, the split ring 2
    public double Panel { get; init; } = 12;    // a side panel's corners
    public double Split { get; init; } = 8;     // the divider between split pages
    public double TabH { get; init; } = 38;
    public double TabR { get; init; } = 12;
    public double TopTabH { get; init; } = 34;
    public double TopTabR { get; init; } = 10;
    public double TopPad { get; init; } = 8;    // above and below the tabs on top
    public double Narrow { get; init; } = 64;   // icons only
    public double Min { get; init; } = 208;     // the tab bar takes a fifth of the window, within these limits
    public double Max { get; init; } = 280;
    public double BrandX { get; init; } = 19;
    public double Field { get; init; } = 12;    // the address field's corners
    public double Button { get; init; } = 9;    // icon buttons' corners

    public static readonly Look[] All =
    [
        new("classic", "Klasyczny"),
        new("a", "A · Pasek")
        {
            Toolbar = true, Band = 48, TopStrip = 46, CapTop = 6, Gap = 8, Side = 8, Page = 11, Panel = 11,
            TabH = 32, TabR = 8, TopTabH = 32, TopTabR = 8, TopPad = 6, Narrow = 62, Min = 200, Max = 260, BrandX = 20, Field = 8, Button = 8,
        },
        new("c", "C · Karty")
        {
            Cards = true, Side = 8, Page = 15, Panel = 15, Split = 10,
            TabH = 36, TabR = 10, TopTabH = 34, TopTabR = 10, Narrow = 62, Min = 212, BrandX = 20, Field = 10, Button = 10,
        },
    ];

    public static Look Current => All.FirstOrDefault(l => l.Id == Settings.Current.Look) ?? All[1]; // an unknown one (B was dropped) is A
    public static Look Next => Current.Id == "a" ? All[2] : All[1];
}

// How the parts outside the main window's frame (Settings, the welcome screen, chat, menus, cards) differ per look.
// Kept as application resources, so every window and popup follows a switch by itself.
public static class LookParts
{
    // Corners are named after their size in the classic look; the new looks need only these few.
    static readonly (int Classic, double New)[] Radii = [(8, 6), (9, 8), (10, 8), (11, 8), (12, 10), (14, 11), (15, 11), (16, 11), (18, 11), (19, 8), (20, 14), (22, 14)];

    public static void Fill(ResourceDictionary r, bool classic, Color text, Color accent, bool dark)
    {
        var none = Brushes.Transparent;
        foreach (var (was, now) in Radii) r["R" + was] = new CornerRadius(classic ? was : now);
        r["RRound"] = new CornerRadius(classic ? 16 : 8); // round buttons in the chat
        r["RSeg"] = new CornerRadius(classic ? 9 : 6);    // inside R11 with 2 px between
        r["RTile"] = new CornerRadius(classic ? 12 : 8);  // inside R15 with 3 px between
        r["WName"] = classic ? FontWeights.SemiBold : FontWeights.Normal; // section labels, names in rows, what's chosen
        r["NavPad"] = classic ? new Thickness(14, 10, 14, 10) : new Thickness(10, 7, 10, 7);

        // what's chosen: a lighter row. Not ZActive, which on a window's own ZSurface can't be told apart without the classic edge
        r["ZSel"] = classic ? r["ZActive"] : App.Solid(text, dark ? 0.10 : 0.08);
        r["ZSelEdge"] = classic ? r["ZEdge"] : none;
        r["ZPick"] = classic ? r["ZTint"] : r["ZSel"];           // the chosen search engine
        r["ZPop"] = classic ? r["ZSurface"] : r["ZCard"];        // Settings and the welcome screen: the page's own colour
        r["ZGroup"] = classic ? r["ZCard"] : r["ZField"];        // ZntchAI's cards in Settings
        r["GroupLine"] = new Thickness(classic ? 0 : 1);
        r["ZGlyph"] = classic ? r["ZAccent"] : r["ZMuted"];      // small icons in front of a label
        r["ZTile"] = classic ? r["ZField"] : none;               // and the tile under them
        r["ZTileEdge"] = classic ? r["ZEdge"] : none;
        r["ZAskEdge"] = classic ? r["ZAccent"] : r["ZStrokeStrong"]; // a question with answers to click (a request for permission stays in the accent)
        r["ZHoverEdge"] = classic ? r["ZAccent"] : r["ZStrokeStrong"];
        r["ZBadge"] = classic ? Badge() : r["ZHover"];           // an agent's glyph
        r["ZBadgeInk"] = classic ? Brushes.White : r["ZText"];
        r["ZGlass"] = classic ? Down(Color.FromArgb(0x5C, accent.R, accent.G, accent.B), Color.FromArgb(0x2E, accent.R, accent.G, accent.B)) : r["ZSel"];
        r["ZGlassEdge"] = classic ? Down(Color.FromArgb(0x99, 255, 255, 255), Color.FromArgb(0x55, accent.R, accent.G, accent.B)) : none;
    }

    static Brush Down(Color top, Color bottom)
    {
        var b = new LinearGradientBrush(top, bottom, 90);
        b.Freeze();
        return b;
    }

    static Brush Badge()
    {
        var b = new LinearGradientBrush(Color.FromRgb(0xB6, 0x7C, 0xFF), Color.FromRgb(0x7A, 0xA2, 0xFF), 45);
        b.Freeze();
        return b;
    }

    // for parts built in code: a corner / weight / brush that follows the look
    public static Border R(this Border b, object size)
    {
        b.SetResourceReference(Border.CornerRadiusProperty, "R" + size);
        return b;
    }

    public static TextBlock NameWeight(this TextBlock t)
    {
        t.SetResourceReference(TextBlock.FontWeightProperty, "WName");
        return t;
    }
}

// The classic look overshoots and settles back; the new ones glide in. A class, because a template's storyboard can't take a
// resource that changes. Still: no movement at all in the new looks (the theme tiles' growing under the pointer).
public sealed class LookEase : BackEase
{
    public static readonly DependencyProperty StillProperty =
        DependencyProperty.Register(nameof(Still), typeof(bool), typeof(LookEase));
    public bool Still { get => (bool)GetValue(StillProperty); set => SetValue(StillProperty, value); }

    protected override double EaseInCore(double t) => Look.Current.Classic ? base.EaseInCore(t) : Still ? 1 : t * t * t;
    protected override Freezable CreateInstanceCore() => new LookEase();
}
