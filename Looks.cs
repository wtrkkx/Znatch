namespace Znatch;

// The four looks of the window: the classic one and three redesigns to compare (F8, or Settings → Wygląd).
// A look is only measurements and a few switches; the layouts (left, floating, top, icons only, split, panels)
// are the same code for all of them. Colours that differ are set in App.ApplyTheme.
public sealed record Look(string Id, string Name)
{
    public bool Toolbar { get; init; } // the address, back, forward and reload in a row above the page
    public bool Edge { get; init; }    // no gaps or corners: hairlines between the parts, the page fills the rest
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
        new("b", "B · Na styk")
        {
            Toolbar = true, Edge = true, Band = 36, TopStrip = 36, CapTop = 0, Gap = 0, Side = 0, Page = 0, Panel = 0, Split = 6,
            TabH = 28, TabR = 0, TopTabH = 36, TopTabR = 0, TopPad = 0, Narrow = 46, Min = 184, Max = 240, BrandX = 11, Field = 0, Button = 4,
        },
        new("c", "C · Karty")
        {
            Cards = true, Side = 8, Page = 15, Panel = 15, Split = 10,
            TabH = 36, TabR = 10, TopTabH = 34, TopTabR = 10, Narrow = 62, Min = 212, BrandX = 20, Field = 10, Button = 10,
        },
    ];

    public static Look Current => All.FirstOrDefault(l => l.Id == Settings.Current.Look) ?? All[0];
    public static Look Next => All[(Array.IndexOf(All, Current) + 1) % All.Length];
}
