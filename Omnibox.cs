using System.Diagnostics;
using System.Text.RegularExpressions;

namespace Znatch;

// One field for addresses and searches. Nothing is sent until Enter.
// Postel's law: accept every reasonable way people type or paste an address; when unsure, search.
public static partial class Omnibox
{
    static readonly string[] BareSchemes = ["about:", "edge:", "mailto:", "view-source:", "data:", "javascript:"];

    [GeneratedRegex(@"^\d{1,3}(\.\d{1,3}){3}(:\d+)?([/?#].*)?$")]
    private static partial Regex Ip();

    [GeneratedRegex(@"^localhost(?=$|[:/?#])", RegexOptions.IgnoreCase)]
    private static partial Regex Localhost();

    [GeneratedRegex(@"^[a-z]:[\\/]", RegexOptions.IgnoreCase)]
    private static partial Regex DrivePath();

    // Site shortcuts: "yt kot" searches YouTube for "kot" in one step. No single letters that are Polish words
    // (w, a, i, z, o, u): "w co zagrać" must stay a normal search.
    public static readonly (string Key, string Name, string Prefix)[] Sites =
    [
        ("yt", "YouTube", "https://www.youtube.com/results?search_query="),
        ("wiki", "Wikipedia", "https://pl.wikipedia.org/w/index.php?search="),
        ("wen", "Wikipedia (EN)", "https://en.wikipedia.org/w/index.php?search="),
        ("gh", "GitHub", "https://github.com/search?q="),
        ("r", "Reddit", "https://www.reddit.com/search/?q="),
        ("al", "Allegro", "https://allegro.pl/listing?string="),
        ("maps", "Mapy Google", "https://www.google.com/maps/search/"),
        ("img", "Obrazy Google", "https://www.google.com/search?tbm=isch&q="),
        ("x", "X", "https://x.com/search?q="),
        ("tt", "TikTok", "https://www.tiktok.com/search?q="),
        ("sp", "Spotify", "https://open.spotify.com/search/"),
        ("tr", "Tłumacz Google", "https://translate.google.com/?sl=auto&tl=pl&text="),
        ("g", "Google", "https://www.google.com/search?q="),
        ("ddg", "DuckDuckGo", "https://duckduckgo.com/?q="),
    ];

    public static (string Name, string Query, string Url)? Site(string input)
    {
        var s = input.Trim();
        int sp = s.IndexOf(' ');
        if (sp <= 0) return null;
        var key = s[..sp].ToLowerInvariant();
        var q = s[(sp + 1)..].Trim();
        foreach (var (k, name, prefix) in Sites)
            if (k == key && q.Length > 0) return (name, q, prefix + Uri.EscapeDataString(q));
        return null;
    }

    public static string? Resolve(string input, string? search = null)
    {
        // pasted text: collapse line breaks and stray quotes/angle brackets around a link
        var s = Regex.Replace(input, @"\s*[\r\n]+\s*", "").Trim().Trim('"', '\'', '<', '>').Trim();
        if (s.Length == 0) return null;
        if (s.StartsWith('?')) return s.Length > 1 ? SearchFor(s[1..].Trim(), search) : null; // "?word" always searches
        if (Site(s) is { } site) return site.Url;
        if (s.Contains("://"))
        {
            var i = s.IndexOf("://");
            return s[..i].ToLowerInvariant() + s[i..]; // HTTPS://x → https://x
        }
        foreach (var b in BareSchemes)
            if (s.StartsWith(b, StringComparison.OrdinalIgnoreCase)) return b + s[b.Length..];
        if (DrivePath().IsMatch(s) || s.StartsWith(@"\\")) // C:\a.html, \\server\x; anything else that looks like one is searched
            return Uri.TryCreate(s, UriKind.Absolute, out var file) ? file.AbsoluteUri : SearchFor(s, search);
        if (!s.Contains(' '))
        {
            if (Localhost().IsMatch(s) || Ip().IsMatch(s)) return "http://" + s;
            // a domain ends in a word (example.com); 3.14, 1.5kg or 2.0 are things to search for
            var host = s.Split('/', '?', '#', ':')[0];
            if (host.Contains('@')) return SearchFor(s, search); // an e-mail address isn't a page
            if (s.Contains('.') && !s.EndsWith('.') && !s.StartsWith('.') && char.IsLetter(host.Split('.')[^1].FirstOrDefault()))
                return "https://" + s;
        }
        return SearchFor(s, search);
    }

    public static string SearchFor(string q, string? search = null) =>
        (search ?? Settings.Current.SearchPrefix) + Uri.EscapeDataString(q);

    [Conditional("DEBUG")]
    public static void SelfCheck()
    {
        const string S = "https://s/?q=";
        void Is(string input, string? want) => Debug.Assert(Resolve(input, S) == want, $"Omnibox: '{input}' → '{Resolve(input, S)}', want '{want}'");
        Is("  ", null);
        Is("example.com", "https://example.com");
        Is("https://a.b/c", "https://a.b/c");
        Is("HTTPS://a.b/C", "https://a.b/C");
        Is("localhost:3000", "http://localhost:3000");
        Is("192.168.1.1", "http://192.168.1.1");
        Is("10.0.0.2:8080/x", "http://10.0.0.2:8080/x");
        Is("localhost", "http://localhost");
        Is("localhosting", S + "localhosting");
        Is("jan@example.com", S + "jan%40example.com");
        Is("youtube.com/@kanal", "https://youtube.com/@kanal");
        Is("hello world", S + "hello%20world");
        Is("wpf", S + "wpf");
        Is("v1.", S + "v1.");
        Is(".net", S + ".net");
        Is("?example.com", S + "example.com");
        Is("\"https://a.b\"\r\n", "https://a.b");
        Is("<https://a.b/x>", "https://a.b/x");
        Is("ABOUT:blank", "about:blank");
        Is(@"C:\Users\a.html", "file:///C:/Users/a.html");
        Is(@"\\", S + "%5C%5C");
        Is("3.14", S + "3.14");
        Is("1.5kg", S + "1.5kg");
        Is("readme.md", "https://readme.md");
        Is("yt kot w butach", "https://www.youtube.com/results?search_query=kot%20w%20butach");
        Is("YT kot", "https://www.youtube.com/results?search_query=kot");
        Is("w co zagrać", S + "w%20co%20zagra%C4%87"); // Polish "w" is a word, not a shortcut
        Is("yt", S + "yt");
        Is("yt ", S + "yt");
    }
}
