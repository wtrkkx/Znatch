using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Znatch;

// Small JSON files in %LOCALAPPDATA%\Znatch. Writes are atomic so a crash can't corrupt them.
public static class Store
{
    // ZNATCH_DATA points tests at a throwaway profile
    public static readonly string Dir = Environment.GetEnvironmentVariable("ZNATCH_DATA") ?? Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Znatch");

    public static T Load<T>(string name, T fallback)
    {
        var p = Path.Combine(Dir, name);
        try { return JsonSerializer.Deserialize<T>(File.ReadAllText(p)) ?? fallback; }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException) { return fallback; }
        catch (JsonException) { File.Move(p, p + ".bak", true); return fallback; } // keep the broken file, start clean
    }

    public static void Save<T>(string name, T value)
    {
        Directory.CreateDirectory(Dir);
        var p = Path.Combine(Dir, name);
        File.WriteAllText(p + ".tmp", JsonSerializer.Serialize(value));
        File.Move(p + ".tmp", p, true);
    }
}

// A search engine: picked from the start screen's dropdown list, like Firefox's search engine menu.
public record EngineDef(string Name, string Prefix, string Icon, bool Private, string Note = "")
{
    [JsonIgnore] public System.Windows.Media.ImageSource? Logo => Logos.For(Icon);
    [JsonIgnore] public string Group => Private ? "Prywatne" : "Popularne";
}

// A side panel (Opera GX style): any site docked next to the page. Custom ones get the site's favicon once visited.
public record PanelDef(string Name, string Url, string Mono, string Group, string Icon = "")
{
    [JsonIgnore] public System.Windows.Media.ImageSource? Logo =>
        Logos.For(Icon)
        ?? (Uri.TryCreate(Url, UriKind.Absolute, out var u) ? Logos.Site(u.Host.StartsWith("www.") ? u.Host[4..] : u.Host) : null);
}

// A space: its own set of tabs. Fresh = its own browser profile (separate logins and cookies).
// Theme: the space's own theme (null = the global one); Color: its colour in the space bar (null = accent)
// An MCP server for ZntchAI: a command to start (stdio) or a URL (streamable HTTP). Its token, if any, is in
// Credential Manager; TokenEnv names the variable a local server reads it from (a URL sends it as Bearer).
public record McpServer(string Name, string Command = "", string Url = "", string TokenEnv = "", bool Enabled = true, string[]? Tools = null);

public record CustomTheme(string Id, string Name, string Bg, string Accent);

public record SpaceDef(string Id, string Name, string Glyph, bool Fresh, string? Theme = null, string? Color = null, string? Profile = null)
{
    // the engine profile (logins, cookies): null = the shared one; a fresh space has its own; Profile = another space's
    [JsonIgnore] public string? ProfileName => Profile ?? (Fresh ? "space-" + Id : null);
    [JsonIgnore] public bool Incognito => Id == IncognitoId;
    public const string IncognitoId = "incognito";
}

public sealed class Settings
{
    public bool TopTabs { get; set; }
    public string Look { get; set; } = "a"; // the window's look: classic, a or c (Looks.cs)
    public bool Folded { get; set; }
    public string Theme { get; set; } = "system"; // key of App.Themes
    public string Engine { get; set; } = "DuckDuckGo";
    public bool AdBlock { get; set; } = true;
    public HashSet<string> AdBlockOff { get; set; } = [];
    // anti-tracking: tracker lists, tracking tags stripped from links, "do not track / sell" signals
    public bool AntiTracking { get; set; } = true;
    public HashSet<string> TrackingOff { get; set; } = [];
    // cookie windows are refused or hidden (Cookies.cs)
    public bool HideCookies { get; set; } = true;
    public HashSet<string> CookiesOff { get; set; } = [];
    // "your browser isn't supported" pages: Znatch introduces itself as Chrome there by itself
    public bool AutoMask { get; set; } = true;
    public Dictionary<string, string> SiteMasks { get; set; } = []; // site → chrome / opera / znatch (BrowserMask)

    // Chrome extensions: the engine's id → the folder Znatch unpacked it into
    public Dictionary<string, string> ExtensionFolders { get; set; } = [];
    public HashSet<string> AwakeHosts { get; set; } = [];
    public Dictionary<string, List<string>> Hidden { get; set; } = [];

    // side panels: which built-ins are on the rail, plus the user's own sites
    public List<string> Panels { get; set; } = ["ChatGPT", "Claude", "Perplexity", "Discord", "WhatsApp", "Spotify"];
    public List<PanelDef> CustomPanels { get; set; } = [];
    public double PanelWidth { get; set; } = 420;
    public bool RailVisible { get; set; } = true;

    // Tor: SOCKS port of a running Tor (Tor Browser 9150, tor service 9050); 0 = find it
    public int TorPort { get; set; }

    // first run: the welcome screen shows once, then never again
    public bool Onboarded { get; set; }

    // full customization (like Firefox's "Customize"): every piece of chrome can be switched off
    public bool Compact { get; set; }
    public bool ShowBrand { get; set; } = true;
    public bool ShowLayoutButton { get; set; } = true;
    public bool ShowNewTabRow { get; set; } = true;
    public bool StartShowLogo { get; set; } = true;
    public bool StartShowModes { get; set; } = true;
    public bool StartShowLook { get; set; } = true; // the A / C switch in the corner
    public bool StartShowTopSites { get; set; } = true;
    public bool StartShowBookmarks { get; set; } = true;
    public bool StartShowClock { get; set; } = true;
    public bool StartShowRecent { get; set; } = true;
    public bool IconsOnly { get; set; } // tabs on the left as icons only
    public bool ShowSidebarMarks { get; set; } = true; // bookmarks section in the sidebar

    // the three layouts: 0 = sidebar on the left, 1 = floating sidebar (slides over the page from the left edge),
    // 2 = tabs on top. Stored as TopTabs + Folded, which Ctrl+Shift+S / Ctrl+Shift+B also switch.
    [JsonIgnore] public int LayoutIndex => TopTabs ? 2 : Folded ? 1 : 0;
    public void SetLayout(int i) { TopTabs = i == 2; Folded = i == 1; }

    // RAM saver: background tabs freeze after 10 s and are released after 2 min, at most 2 kept awake
    public bool RamSaver { get; set; }

    // the assistant (off by default: with it off, none of its code loads); its key is in Credential Manager
    public bool AiEnabled { get; set; }
    public string AgentName { get; set; } = "ZntchAI";
    public bool AgentIntroduced { get; set; } // its first conversation (it introduces itself) has been started: never again
    public string AgentOnboardingChat { get; set; } = ""; // the id of that first conversation: while it's the one open, it is getting to know you
    public string AgentStyle { get; set; } = ""; // how you want it to talk (your words, tone only)
    public bool AgentHasPicture { get; set; } // agent-avatar.png in the data folder; otherwise the Z mark
    public bool AgentPictureOwn { get; set; } // you chose that picture yourself: it doesn't redraw it without asking
    public string AgentModel { get; set; } = "claude-haiku-5-5"; // the model doing the steps
    public string AgentPlanner { get; set; } = "claude-opus-5-5"; // advisor for planning; "" = none
    public Dictionary<string, string> ToolPermissions { get; set; } = []; // tool → allow | ask | deny (missing: allow; MCP tools: ask)
    public List<McpServer> McpServers { get; set; } = [];
    public double StripWidth { get; set; } // tab sidebar width dragged by hand; 0 = automatic
    public double AgentDailyLimitUsd { get; set; } = 1.0; // your API credits in $: ZntchAI stops when it has spent them (the name is from when it was per day)
    public bool AgentSeen { get; set; }
    // Chrome DevTools Protocol on 127.0.0.1 (random port) for Playwright / MCP; off by default
    public bool CdpEnabled { get; set; }
    public bool UpdateCheck { get; set; } = true; // ask GitHub once a day for a newer Znatch (Updates.cs)
    public DateTime UpdateCheckedAt { get; set; }
    public string LastVersion { get; set; } = ""; // the version that ran last: a new one makes a backup first

    // "Zapytaj …": how often each AI was opened (the most used one gets asked), and the bubble on selected text
    public Dictionary<string, int> AiUses { get; set; } = [];
    public bool AskBubble { get; set; } = true;
    public bool AskOverlay { get; set; } = true; // answers in the Siri-style card; off = in the side panel

    // sites shown dark by Znatch (Ctrl+Shift+D), for sites without a dark mode of their own
    public HashSet<string> DarkSites { get; set; } = [];

    // your own keys for commands (Settings → Skróty); a command not listed here uses its defaults
    public Dictionary<string, List<string>> Keys { get; set; } = [];

    // spaces (Search / Arc style); the first one can't be removed
    public List<SpaceDef> Spaces { get; set; } = [new("main", "Główna", "\uE80F", false)];
    public string Space { get; set; } = "main";
    public bool ShowSpaces { get; set; } = true;
    public List<CustomTheme> CustomThemes { get; set; } = []; // your own themes: background and accent
    public Dictionary<string, string> SpaceRules { get; set; } = []; // site → space it always opens in

    public static readonly Settings Current = Store.Load("settings.json", new Settings());
    public void Save() => Store.Save("settings.json", this);

    // like Firefox / Waterfox: general engines and privacy-first ones
    public static readonly List<EngineDef> Engines =
    [
        new("DuckDuckGo", "https://duckduckgo.com/?q=", "duckduckgo", true, "bez śledzenia"),
        new("Google", "https://www.google.com/search?q=", "google", false),
        new("Bing", "https://www.bing.com/search?q=", "bing", false),
        new("Ecosia", "https://www.ecosia.org/search?q=", "ecosia", false),
        new("Wikipedia (PL)", "https://pl.wikipedia.org/w/index.php?search=", "wikipedia", false),
        new("Brave Search", "https://search.brave.com/search?q=", "brave", true, "własny indeks"),
        new("Startpage", "https://www.startpage.com/do/search?q=", "startpage", true, "wyniki Google bez śledzenia"),
        new("Qwant", "https://www.qwant.com/?q=", "qwant", true, "europejska"),
        new("Mojeek", "https://www.mojeek.com/search?q=", "mojeek", true, "niezależny indeks"),
        new("MetaGer", "https://metager.org/meta/meta.ger3?eingabe=", "metager", true, "niemiecka, non-profit"),
        new("Swisscows", "https://swisscows.com/en/web?query=", "swisscows", true, "szwajcarska"),
    ];

    // used for searches in Tor tabs: DuckDuckGo's onion service
    public const string TorSearch = "https://duckduckgogg42xjoc72x3sjasowoarfbgcmvfimaftt6twagswzczad.onion/?q=";

    public static EngineDef EngineByName(string name) => Engines.FirstOrDefault(e => e.Name == name) ?? Engines[0];

    [JsonIgnore] public string SearchPrefix => EngineByName(Engine).Prefix;

    public static readonly List<PanelDef> BuiltinPanels =
    [
        new("ChatGPT", "https://chatgpt.com/", "C", "AI", "chatgpt"),
        new("Claude", "https://claude.ai/", "Cl", "AI", "claude"),
        new("Gemini", "https://gemini.google.com/", "Ge", "AI", "gemini"),
        new("Perplexity", "https://www.perplexity.ai/", "P", "AI", "perplexity"),
        new("Copilot", "https://copilot.microsoft.com/", "Co", "AI", "copilot"),
        new("Grok", "https://grok.com/", "Gr", "AI", "grok"),
        new("DeepSeek", "https://chat.deepseek.com/", "DS", "AI", "deepseek"),
        new("Le Chat", "https://chat.mistral.ai/chat", "LC", "AI", "mistral"),
        new("Discord", "https://discord.com/app", "Di", "Komunikatory", "discord"),
        new("WhatsApp", "https://web.whatsapp.com/", "Wa", "Komunikatory", "whatsapp"),
        new("Messenger", "https://www.messenger.com/", "Me", "Komunikatory", "messenger"),
        new("Telegram", "https://web.telegram.org/", "T", "Komunikatory", "telegram"),
        new("Spotify", "https://open.spotify.com/", "Sp", "Muzyka", "spotify"),
        new("YouTube Music", "https://music.youtube.com/", "YT", "Muzyka", "youtubemusic"),
        new("Apple Music", "https://music.apple.com/", "AM", "Muzyka", "applemusic"),
        new("Twitch", "https://www.twitch.tv/", "Tw", "Wideo", "twitch"),
    ];

    [JsonIgnore]
    public IEnumerable<PanelDef> ActivePanels =>
        BuiltinPanels.Where(p => Panels.Contains(p.Name)).Concat(CustomPanels);
}
