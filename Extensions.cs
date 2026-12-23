using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Net.Http;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Znatch;

// What Znatch needs to know about an extension, read from its manifest.json
public record ExtInfo(string Name, string Version, string? Popup, string? Options, string[] Permissions, string? Icon);

// Chrome extensions from the Chrome Web Store. WebView2 runs unpacked Manifest V3 extensions but has no store,
// so Znatch downloads the store's package (a .crx: a signed zip) straight from Google, unpacks it into its own
// folder and hands the folder to the engine. Nothing is installed without your confirmation.
public static partial class Extensions
{
    public static string Dir => Path.Combine(Store.Dir, "extensions");

    // chromewebstore.google.com/detail/<name>/<id> (and the old chrome.google.com/webstore address)
    [GeneratedRegex(@"^https://(?:chromewebstore\.google\.com/detail/|chrome\.google\.com/webstore/detail/)(?:[^/?#]+/)?([a-p]{32})(?:[/?#]|$)")]
    private static partial Regex StorePage();

    public static string? StoreId(string url) => StorePage().Match(url) is { Success: true } m ? m.Groups[1].Value : null;

    // downloads and unpacks; returns the folder (replacing an older copy of the same extension)
    public static async Task<string> DownloadAsync(string id, string chromeVersion)
    {
        var url = $"https://clients2.google.com/service/update2/crx?response=redirect&prodversion={Uri.EscapeDataString(chromeVersion)}"
                + $"&acceptformat=crx2,crx3&x=id%3D{id}%26uc";
        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(60) };
        var crx = await http.GetByteArrayAsync(url);
        int start = ZipStart(crx);
        var folder = Path.Combine(Dir, id);
        var fresh = folder + ".new";
        if (Directory.Exists(fresh)) Directory.Delete(fresh, true);
        using (var zip = new ZipArchive(new MemoryStream(crx, start, crx.Length - start), ZipArchiveMode.Read))
            zip.ExtractToDirectory(fresh); // refuses entries that point outside the folder
        if (!File.Exists(Path.Combine(fresh, "manifest.json"))) { Directory.Delete(fresh, true); throw new InvalidDataException("Paczka bez manifest.json"); }
        if (Directory.Exists(folder)) Directory.Delete(folder, true);
        Directory.Move(fresh, folder);
        return folder;
    }

    // A .crx is "Cr24", a version, then a header (signatures), then the zip
    public static int ZipStart(byte[] crx)
    {
        if (crx.Length < 16 || crx[0] != 'C' || crx[1] != 'r' || crx[2] != '2' || crx[3] != '4')
            throw new InvalidDataException("To nie jest paczka rozszerzenia (.crx)");
        uint version = BitConverter.ToUInt32(crx, 4);
        long start = version switch
        {
            3 => 12L + BitConverter.ToUInt32(crx, 8),
            2 => 16L + BitConverter.ToUInt32(crx, 8) + BitConverter.ToUInt32(crx, 12),
            _ => throw new InvalidDataException($"Nieznana wersja paczki: {version}"),
        };
        if (start >= crx.Length) throw new InvalidDataException("Uszkodzona paczka rozszerzenia");
        return (int)start;
    }

    // An extension from a file you picked (.zip, or a .crx saved from somewhere): unpacked into a staging folder
    // next to the others, the manifest's own folder picked out (zips often wrap everything in one folder).
    // Nothing is installed here: the caller asks you first, then moves it to its place.
    public static (string Staging, ExtInfo Info) Unpack(string file)
    {
        var bytes = File.ReadAllBytes(file);
        int start = bytes.Length > 4 && bytes[0] == 'C' && bytes[1] == 'r' && bytes[2] == '2' && bytes[3] == '4' ? ZipStart(bytes) : 0;
        Directory.CreateDirectory(Dir);
        var staging = Path.Combine(Dir, "plik.new-" + Guid.NewGuid().ToString("N")[..8]);
        var tmp = staging + ".zip";
        try
        {
            using (var zip = new ZipArchive(new MemoryStream(bytes, start, bytes.Length - start), ZipArchiveMode.Read))
            {
                // a zip bomb doesn't get to fill the disk
                if (zip.Entries.Sum(e => e.Length) > 300L * 1024 * 1024) throw new InvalidDataException("Archiwum po rozpakowaniu ma ponad 300 MB");
                zip.ExtractToDirectory(tmp); // refuses entries that point outside the folder
            }
            var manifest = Directory.GetFiles(tmp, "manifest.json", SearchOption.AllDirectories)
                               .OrderBy(p => p.Count(ch => ch == Path.DirectorySeparatorChar)).FirstOrDefault()
                           ?? throw new InvalidDataException("W archiwum nie ma manifest.json: to nie jest rozszerzenie Chrome");
            Directory.Move(Path.GetDirectoryName(manifest)!, staging);
        }
        finally { if (Directory.Exists(tmp)) Directory.Delete(tmp, true); }
        try { return (staging, Read(staging)); }
        catch { Directory.Delete(staging, true); throw; }
    }

    // where an extension from a file lives: one folder per file name, so a newer zip of it replaces the old one
    public static string FileFolder(string file)
    {
        var n = Regex.Replace(Path.GetFileNameWithoutExtension(file), @"[^\w.-]+", "_").Trim('.', '_');
        return Path.Combine(Dir, "plik-" + (n.Length > 0 ? n : "rozszerzenie"));
    }

    // znatch://extensions (and the edge:// and chrome:// names people know): Znatch's own extensions card
    public static bool IsPage(string url) =>
        Regex.IsMatch(url.Trim(), @"^(znatch|edge|chrome)://extensions/?$", RegexOptions.IgnoreCase);

    public static ExtInfo Read(string folder)
    {
        using var doc = JsonDocument.Parse(File.ReadAllText(Path.Combine(folder, "manifest.json")));
        var m = doc.RootElement;
        string? S(JsonElement e, string name) => e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
        JsonElement O(string name) => m.TryGetProperty(name, out var v) ? v : default;

        var name = Localize(folder, m, S(m, "name") ?? "Rozszerzenie");
        var popup = S(O("action"), "default_popup") ?? S(O("browser_action"), "default_popup") ?? S(O("page_action"), "default_popup");
        var options = S(m, "options_page") ?? S(O("options_ui"), "page");
        var perms = new List<string>();
        foreach (var key in new[] { "permissions", "host_permissions", "optional_host_permissions" })
            if (m.TryGetProperty(key, out var arr) && arr.ValueKind == JsonValueKind.Array)
                perms.AddRange(arr.EnumerateArray().Where(x => x.ValueKind == JsonValueKind.String).Select(x => x.GetString()!));
        // scripts it puts on pages by itself: the same access, said in another place
        if (m.TryGetProperty("content_scripts", out var scripts) && scripts.ValueKind == JsonValueKind.Array)
            foreach (var cs in scripts.EnumerateArray())
                if (cs.ValueKind == JsonValueKind.Object && cs.TryGetProperty("matches", out var where) && where.ValueKind == JsonValueKind.Array)
                    perms.AddRange(where.EnumerateArray().Where(x => x.ValueKind == JsonValueKind.String).Select(x => x.GetString()!));
        string? icon = null;
        if (m.TryGetProperty("icons", out var icons) && icons.ValueKind == JsonValueKind.Object)
            icon = icons.EnumerateObject().Where(p => p.Value.ValueKind == JsonValueKind.String)
                .OrderByDescending(p => int.TryParse(p.Name, out var n) ? n : 0).Select(p => p.Value.GetString()).FirstOrDefault();
        return new(name, S(m, "version") ?? "", popup, options, [.. perms.Distinct()], icon == null ? null : Path.Combine(folder, icon.TrimStart('/')));
    }

    // "__MSG_appName__" names live in _locales/<lang>/messages.json
    static string Localize(string folder, JsonElement m, string value)
    {
        var match = Regex.Match(value, "^__MSG_(.+)__$");
        if (!match.Success) return value;
        var key = match.Groups[1].Value;
        var def = m.TryGetProperty("default_locale", out var d) ? d.GetString() : null;
        foreach (var lang in new[] { "pl", def, "en", "en_US" }.Where(x => x != null).Distinct())
        {
            var file = Path.Combine(folder, "_locales", lang!, "messages.json");
            if (!File.Exists(file)) continue;
            try
            {
                using var msgs = JsonDocument.Parse(File.ReadAllText(file));
                foreach (var p in msgs.RootElement.EnumerateObject())
                    if (string.Equals(p.Name, key, StringComparison.OrdinalIgnoreCase) && p.Value.TryGetProperty("message", out var text))
                        return text.GetString() ?? value;
            }
            catch (JsonException) { }
        }
        return value;
    }

    // what the permissions mean, in plain words (storage, alarms and the like need no warning)
    public static List<string> Explain(string[] perms)
    {
        var said = new List<string>();
        void Say(string s) { if (!said.Contains(s)) said.Add(s); }
        foreach (var p in perms)
        {
            if (p is "<all_urls>" or "*://*/*" or "http://*/*" or "https://*/*") Say("czytać i zmieniać dane na wszystkich stronach");
            else if (p.Contains("://")) Say("czytać i zmieniać dane na: " + p.Replace("*://", "").Replace("/*", ""));
            else switch (p)
            {
                case "tabs" or "webNavigation": Say("widzieć Twoje karty i odwiedzane strony"); break;
                case "history": Say("czytać i zmieniać historię"); break;
                case "cookies": Say("czytać ciasteczka stron"); break;
                case "downloads": Say("zarządzać pobranymi plikami"); break;
                case "clipboardRead": Say("czytać schowek"); break;
                case "bookmarks": Say("czytać i zmieniać zakładki"); break;
                case "webRequest" or "declarativeNetRequest" or "declarativeNetRequestWithHostAccess": Say("blokować lub zmieniać ruch sieciowy"); break;
                case "scripting": Say("uruchamiać skrypty na stronach"); break;
                case "debugger": Say("podglądać i sterować każdą stroną"); break;
                case "proxy": Say("kierować Twoje połączenia przez inny serwer"); break;
                case "management": Say("włączać i wyłączać inne rozszerzenia"); break;
                case "nativeMessaging": Say("łączyć się z programami na komputerze"); break;
            }
        }
        return said;
    }

    [Conditional("DEBUG")]
    public static void SelfCheck()
    {
        Debug.Assert(StoreId("https://chromewebstore.google.com/detail/ublock-origin-lite/ddkjiahejlhfcafbddmgiahcphecmpfh") == "ddkjiahejlhfcafbddmgiahcphecmpfh");
        Debug.Assert(StoreId("https://chromewebstore.google.com/detail/ddkjiahejlhfcafbddmgiahcphecmpfh?hl=pl") == "ddkjiahejlhfcafbddmgiahcphecmpfh");
        Debug.Assert(StoreId("https://chromewebstore.google.com/category/extensions") == null);
        var crx3 = new byte[] { (byte)'C', (byte)'r', (byte)'2', (byte)'4', 3, 0, 0, 0, 2, 0, 0, 0, 9, 9, (byte)'P', (byte)'K' };
        Debug.Assert(ZipStart(crx3) == 14, "zip starts after the crx3 header");
        var dir = Directory.CreateTempSubdirectory("znatch-ext").FullName;
        File.WriteAllText(Path.Combine(dir, "manifest.json"), """{"name":"x","version":"1","content_scripts":[{"matches":["<all_urls>"],"js":["a.js"]}]}""");
        Debug.Assert(Explain(Read(dir).Permissions).Count == 1 && Explain(["debugger", "proxy"]).Count == 2, "an extension that only injects scripts still says it reads every page");
        Directory.Delete(dir, true);
        Debug.Assert(Explain(["<all_urls>", "storage", "tabs"]).Count == 2, "storage needs no warning");
    }
}
