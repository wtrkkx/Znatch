using System.ComponentModel;
using System.Diagnostics;
using System.Windows.Input;

namespace Znatch;

// One keyboard command. Its keys are the defaults until you change them in Settings → Skróty.
public sealed class Command(string id, string group, string label, params string[] defaults) : INotifyPropertyChanged
{
    public string Id { get; } = id;
    public string Group { get; } = group;
    public string Label { get; } = label;
    public string[] Defaults { get; } = defaults;

    public List<string> Keys => Settings.Current.Keys.TryGetValue(Id, out var k) ? k : [.. Defaults];
    public string KeysText => _recording ? "Naciśnij skrót…" : Keys.Count == 0 ? "brak" : string.Join(",  ", Keys);
    public bool Custom => Settings.Current.Keys.ContainsKey(Id);

    bool _recording;
    public bool Recording { get => _recording; set { _recording = value; Changed(); } }

    public void Changed()
    {
        PropertyChanged?.Invoke(this, new(nameof(KeysText)));
        PropertyChanged?.Invoke(this, new(nameof(Custom)));
        PropertyChanged?.Invoke(this, new(nameof(Recording)));
    }

    public event PropertyChangedEventHandler? PropertyChanged;
}

// Every remappable command, like Search's Settings → Shortcuts. Gestures read "Ctrl+Shift+Alt+Key".
public static class Commands
{
    public static readonly List<Command> All =
    [
        new("address", "Nawigacja", "Pasek adresu", "Ctrl+L", "F6", "Alt+D"),
        new("back", "Nawigacja", "Wstecz", "Ctrl+["),
        new("forward", "Nawigacja", "Dalej", "Ctrl+]"),
        new("history", "Nawigacja", "Szukaj w historii", "Ctrl+H"),
        new("tab-history", "Nawigacja", "Historia tej karty", "Ctrl+Shift+Y"),
        new("clear-history", "Nawigacja", "Wyczyść historię", "Ctrl+Shift+Delete"),
        new("downloads", "Nawigacja", "Pobrane", "Ctrl+J", "Ctrl+Shift+J"),
        new("paste-go", "Nawigacja", "Wklej i otwórz", "Ctrl+Shift+V"),
        new("copy-url", "Nawigacja", "Kopiuj adres", "Ctrl+Shift+C"),
        new("hard-reload", "Nawigacja", "Odśwież bez pamięci podręcznej", "Ctrl+Alt+R"),

        new("new-tab", "Karty", "Nowa karta", "Ctrl+T", "Ctrl+N"),
        new("private", "Karty", "Karta prywatna", "Ctrl+Shift+N"),
        new("tor", "Karty", "Karta Tor", "Ctrl+Shift+O"),
        new("private-space", "Karty", "Przestrzeń prywatna", "Ctrl+Shift+Alt+N"),
        new("close", "Karty", "Zamknij kartę", "Ctrl+W"),
        new("reopen", "Karty", "Przywróć zamkniętą kartę", "Ctrl+Shift+T"),
        new("duplicate", "Karty", "Duplikuj kartę"),
        new("bookmark", "Karty", "Dodaj stronę do zakładek", "Ctrl+D"),
        new("find-tab", "Karty", "Przejdź do karty", "Ctrl+K"),
        new("next-tab", "Karty", "Następna karta", "Ctrl+Tab", "Ctrl+PgDn", "Ctrl+Shift+]"),
        new("prev-tab", "Karty", "Poprzednia karta", "Ctrl+Shift+Tab", "Ctrl+PgUp", "Ctrl+Shift+["),
        new("move-left", "Karty", "Przesuń kartę w lewo", "Ctrl+Shift+PgUp"),
        new("move-right", "Karty", "Przesuń kartę w prawo", "Ctrl+Shift+PgDn"),
        new("next-space", "Karty", "Następna przestrzeń", "Ctrl+Alt+→"),
        new("prev-space", "Karty", "Poprzednia przestrzeń", "Ctrl+Alt+←"),

        new("layout", "Widok", "Karty u góry / po lewej", "Ctrl+Shift+S"),
        new("fold", "Widok", "Schowaj pasek kart", "Ctrl+Shift+B"),
        new("sidebar", "Widok", "Same loga na pasku po lewej", "Ctrl+Shift+L"),
        new("panel", "Widok", "Panel boczny", "Ctrl+Shift+A"),
        new("split", "Widok", "Podziel widok", "Ctrl+Alt+N"),
        new("split-next", "Widok", "Następna strona w podziale", "Ctrl+Alt+]"),
        new("split-prev", "Widok", "Poprzednia strona w podziale", "Ctrl+Alt+["),
        new("look", "Widok", "Zmień wygląd (A albo C)", "F8"),
        new("fullscreen", "Widok", "Pełny ekran", "F11"),
        new("settings", "Widok", "Ustawienia", "Ctrl+,"),

        new("ask", "Strona", "Zapytaj AI o zaznaczenie lub stronę", "Ctrl+Shift+E"),
        new("assistant", "Strona", "ZntchAI (gdy włączony)", "Ctrl+Shift+G"),
        new("shield", "Strona", "Ochrona tej strony (reklamy, śledzenie)", "Ctrl+Shift+K"),
        new("reader", "Strona", "Tryb czytania", "Ctrl+Shift+R"),
        new("dark", "Strona", "Ciemny tryb dla tej strony", "Ctrl+Shift+D"),
        new("capture", "Strona", "Zrzut ekranu strony", "Ctrl+Shift+X"),
        new("pip", "Strona", "Wideo w okienku", "Ctrl+Shift+P"),
        new("hide", "Strona", "Ukryj element", "Ctrl+Shift+H"),
        new("hidden", "Strona", "Pokaż ukryte elementy", "Ctrl+Shift+U"),
        new("undo-hide", "Strona", "Cofnij ukrycie (zaraz po nim)", "Ctrl+Z"),
    ];

    public static Command? ById(string id) => All.FirstOrDefault(c => c.Id == id);

    public static Command? Find(string gesture) =>
        All.FirstOrDefault(c => c.Keys.Any(k => string.Equals(k, gesture, StringComparison.OrdinalIgnoreCase)));

    // null for a lone modifier
    public static string? Gesture(Key key, bool ctrl, bool shift, bool alt)
    {
        if (key is Key.LeftCtrl or Key.RightCtrl or Key.LeftShift or Key.RightShift or Key.LeftAlt or Key.RightAlt
            or Key.LWin or Key.RWin or Key.System or Key.None or Key.ImeProcessed or Key.DeadCharProcessed) return null;
        return (ctrl ? "Ctrl+" : "") + (shift ? "Shift+" : "") + (alt ? "Alt+" : "") + Name(key);
    }

    static string Name(Key k) => k switch
    {
        >= Key.D0 and <= Key.D9 => ((int)(k - Key.D0)).ToString(),
        >= Key.NumPad0 and <= Key.NumPad9 => "Num" + (int)(k - Key.NumPad0),
        Key.OemComma => ",",
        Key.OemPeriod => ".",
        Key.OemOpenBrackets => "[",
        Key.OemCloseBrackets => "]",
        Key.OemMinus => "-",
        Key.OemPlus => "=",
        Key.OemQuestion => "/",
        Key.OemSemicolon => ";",
        Key.OemQuotes => "'",
        Key.OemPipe => "\\",
        Key.OemTilde => "`",
        Key.PageUp => "PgUp",
        Key.PageDown => "PgDn",
        Key.Left => "←",
        Key.Right => "→",
        Key.Up => "↑",
        Key.Down => "↓",
        Key.Return => "Enter",
        Key.Back => "Backspace",
        _ => k.ToString(),
    };

    // plain letters would break typing: a shortcut needs Ctrl or Alt, or is a function key
    public static bool Valid(string gesture) =>
        gesture.StartsWith("Ctrl+") || gesture.Contains("Alt+") ||
        System.Text.RegularExpressions.Regex.IsMatch(gesture, @"(^|\+)F([1-9]|1[0-9]|2[0-4])$");

    // gives the gesture to this command; whichever had it loses it (returned, to tell the user)
    public static Command? Assign(Command c, string gesture)
    {
        var s = Settings.Current;
        var owner = All.FirstOrDefault(o => o != c && o.Keys.Contains(gesture, StringComparer.OrdinalIgnoreCase));
        if (owner != null)
        {
            s.Keys[owner.Id] = [.. owner.Keys.Where(k => !string.Equals(k, gesture, StringComparison.OrdinalIgnoreCase))];
            owner.Changed();
        }
        s.Keys[c.Id] = [gesture];
        c.Changed();
        return owner;
    }

    // back to the defaults; a default that another command took meanwhile is taken back from it
    public static void Reset(Command c)
    {
        var s = Settings.Current;
        s.Keys.Remove(c.Id);
        foreach (var g in c.Defaults)
            foreach (var o in All.Where(o => o != c && o.Keys.Contains(g, StringComparer.OrdinalIgnoreCase)).ToList())
            {
                s.Keys[o.Id] = [.. o.Keys.Where(k => !string.Equals(k, g, StringComparison.OrdinalIgnoreCase))];
                o.Changed();
            }
        c.Changed();
    }

    // the real keyboard (AltGr on Polish keyboards arrives as Ctrl+Alt, so it is told apart by the right Alt)
    [System.Runtime.InteropServices.DllImport("user32.dll")] static extern short GetAsyncKeyState(int vk);
    public static bool Down(int vk) => (GetAsyncKeyState(vk) & 0x8000) != 0;

    // first key of a command, for menus and hints
    public static string KeyOf(string id) => ById(id)?.Keys.FirstOrDefault() ?? "";

    [Conditional("DEBUG")]
    public static void SelfCheck()
    {
        Debug.Assert(All.Select(c => c.Id).Distinct().Count() == All.Count, "command ids are unique");
        var defaults = All.SelectMany(c => c.Defaults).ToList();
        Debug.Assert(defaults.Distinct(StringComparer.OrdinalIgnoreCase).Count() == defaults.Count, "no default gesture is used twice");
        Debug.Assert(Gesture(Key.H, true, true, false) == "Ctrl+Shift+H" && Gesture(Key.OemComma, true, false, false) == "Ctrl+,");
        Debug.Assert(Gesture(Key.LeftCtrl, true, false, false) == null, "a lone modifier is no gesture");
        Debug.Assert(Valid("Ctrl+K") && Valid("Alt+D") && Valid("F11") && !Valid("K") && !Valid("Shift+K"), "plain keys can't be shortcuts");
    }
}
