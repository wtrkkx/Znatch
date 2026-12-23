namespace Znatch;

// One customization switch: shown in Settings → Dostosuj and on the welcome screen.
public sealed class CustomOption(string group, string label, string note, Func<Settings, bool> get, Action<Settings, bool> set)
{
    public string Group { get; } = group;
    public string Label { get; } = label;
    public string Note { get; } = note;
    // a glyph per switch (Segoe Fluent Icons), so the list reads at a glance
    public string Glyph => Glyphs.GetValueOrDefault(Label, "");

    static readonly Dictionary<string, string> Glyphs = new()
    {
        ["Tryb oszczędzania RAM"] = "", ["Zakładki w pasku bocznym"] = "", ["Tylko ikony"] = "", ["Przestrzenie"] = "",
        ["Tryb kompaktowy"] = "", ["Logo znatch."] = "", ["Przycisk położenia kart"] = "", ["Wiersz „Nowa karta”"] = "",
        ["Pasek paneli bocznych"] = "", ["Schowany / pływający pasek kart"] = "", ["Zegar"] = "", ["Ostatnio odwiedzane"] = "",
        ["Logo"] = "", ["Przyciski Prywatnie i Przez Tor"] = "", ["Skróty"] = "", ["Odpowiedzi AI w nakładce"] = "",
        ["Przycisk „Zapytaj AI” nad zaznaczonym tekstem"] = "", ["Zakładki"] = "",
    };
    public bool On
    {
        get => get(Settings.Current);
        set => set(Settings.Current, value);
    }
}

// Full customization, like Firefox's "Customize": every piece of Znatch's chrome can be switched off.
public static class Customize
{
    public static readonly List<CustomOption> Options =
    [
        new("Pamięć", "Tryb oszczędzania RAM", "Karty w tle zasypiają po 10 s, zwalniają pamięć po 2 min; obudzone zostają najwyżej 2", s => s.RamSaver, (s, v) => s.RamSaver = v),
        new("Pasek kart", "Zakładki w pasku bocznym", "Przeciągnij kartę na tę sekcję, by dodać zakładkę", s => s.ShowSidebarMarks, (s, v) => s.ShowSidebarMarks = v),
        new("Pasek kart", "Tylko ikony", "Karty po lewej jako same ikony; poszerza się, gdy piszesz adres", s => s.IconsOnly, (s, v) => s.IconsOnly = v),
        new("Pasek kart", "Przestrzenie", "Ikony przestrzeni i „+” (przesuń dwoma palcami po kartach, by przełączyć)", s => s.ShowSpaces, (s, v) => s.ShowSpaces = v),
        new("Pasek kart", "Tryb kompaktowy", "Niższe karty i wiersze", s => s.Compact, (s, v) => s.Compact = v),
        new("Pasek kart", "Logo znatch.", "Na górze paska kart", s => s.ShowBrand, (s, v) => s.ShowBrand = v),
        new("Pasek kart", "Przycisk położenia kart", "Karty u góry albo po lewej jednym kliknięciem", s => s.ShowLayoutButton, (s, v) => s.ShowLayoutButton = v),
        new("Pasek kart", "Wiersz „Nowa karta”", "Pod listą kart (Ctrl+T działa zawsze)", s => s.ShowNewTabRow, (s, v) => s.ShowNewTabRow = v),
        new("Pasek kart", "Pasek paneli bocznych", "AI, komunikatory i muzyka przy prawej krawędzi", s => s.RailVisible, (s, v) => s.RailVisible = v),
        new("Pasek kart", "Schowany / pływający pasek kart", "Po lewej wysuwa się nad stronę przy krawędzi; u góry wraca, gdy piszesz adres (Ctrl+Shift+B)", s => s.Folded, (s, v) => s.Folded = v),
        new("Ekran startowy", "Zegar", "Godzina i data nad polem wyszukiwania", s => s.StartShowClock, (s, v) => s.StartShowClock = v),
        new("Ekran startowy", "Ostatnio odwiedzane", "Kilka stron, na których byłeś niedawno", s => s.StartShowRecent, (s, v) => s.StartShowRecent = v),
        new("Ekran startowy", "Logo", "Nad polem wyszukiwania", s => s.StartShowLogo, (s, v) => s.StartShowLogo = v),
        new("Ekran startowy", "Przyciski Prywatnie i Przez Tor", "Pod polem wyszukiwania", s => s.StartShowModes, (s, v) => s.StartShowModes = v),
        new("Ekran startowy", "Przełącznik wyglądu A / C", "W prawym dolnym rogu, z klawiszem, który robi to samo", s => s.StartShowLook, (s, v) => s.StartShowLook = v),
        new("Ekran startowy", "Skróty", "Strony, które otwierasz najczęściej", s => s.StartShowTopSites, (s, v) => s.StartShowTopSites = v),
        new("Strony", "Odpowiedzi AI w nakładce", "Karta jak Siri w rogu okna; wyłączone = w panelu bocznym", s => s.AskOverlay, (s, v) => s.AskOverlay = v),
        new("Strony", "Przycisk „Zapytaj AI” nad zaznaczonym tekstem", "Pyta AI, którego używasz najczęściej (Ctrl+Shift+E)", s => s.AskBubble, (s, v) => s.AskBubble = v),
        new("Ekran startowy", "Zakładki", "Twoje zakładki, także przeniesione z innej przeglądarki", s => s.StartShowBookmarks, (s, v) => s.StartShowBookmarks = v),
    ];
}
