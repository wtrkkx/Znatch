using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Text.RegularExpressions;

namespace Znatch;

// Network-level blocking by domain, like Search's content rules. Two kinds, switched separately:
// ads (EasyList) and trackers (EasyPrivacy), from "||domain^" rules, cached and refreshed weekly,
// plus Znatch's own list below (ad networks, session recorders, error reporting and device telemetry
// that EasyList leaves to DNS blockers), a few ad-script file names, and generic cosmetic rules.
// shortcut: no full filter engine (no $options, no site-specific ## rules); upgrade if ads slip through.
public static partial class AdBlock
{
    public enum Kind { None, Ad, Tracker }

    static readonly string AdCache = Path.Combine(Store.Dir, "adblock-ads.txt");
    static readonly string TrackerCache = Path.Combine(Store.Dir, "adblock-trackers.txt");
    const string AdList = "https://easylist.to/easylist/easylist.txt";
    const string TrackerList = "https://easylist.to/easylist/easyprivacy.txt";

    // Znatch's own rules: Assets/znatch-filters.txt (uBlock Origin / AdGuard syntax), built into the app.
    // They work offline before the first download and cover what EasyList leaves to DNS blockers.
    public sealed record OwnRules(HashSet<string> Ads, HashSet<string> Trackers, HashSet<string> Never, HashSet<string> Scripts, string Css);

    static readonly OwnRules Own = ReadOwn();

    static OwnRules ReadOwn()
    {
        var res = System.Windows.Application.GetResourceStream(new Uri("pack://application:,,,/Assets/znatch-filters.txt"));
        using var r = new StreamReader(res.Stream);
        return ParseOwn(r.ReadToEnd().Split('\n'));
    }

    // "||d^" goes to the current section ("! [ads]" or "! [trackers]"), "@@||d^" is never blocked,
    // "/name.js$script" blocks a script by file name, "##selector" hides elements; other lines are comments
    public static OwnRules ParseOwn(IEnumerable<string> lines)
    {
        HashSet<string> ads = [], trackers = [], never = [], scripts = new(StringComparer.OrdinalIgnoreCase);
        var css = new List<string>();
        var section = ads;
        foreach (var raw in lines)
        {
            var l = raw.Trim();
            if (l == "! [ads]") section = ads;
            else if (l == "! [trackers]") section = trackers;
            else if (l.StartsWith("@@||") && l.EndsWith('^')) never.Add(l[4..^1].ToLowerInvariant());
            else if (l.StartsWith("||") && l.EndsWith('^')) section.Add(l[2..^1].ToLowerInvariant());
            else if (l.StartsWith('/') && l.EndsWith("$script")) scripts.Add(l[1..^7]);
            else if (l.StartsWith("##") && l.Length > 2) css.Add(l[2..]);
        }
        return new(ads, trackers, never, scripts, css.Count == 0 ? "" : string.Join(",", css) + "{display:none!important}");
    }

    public static bool IsAdScript(Uri u) => Own.Scripts.Contains(Path.GetFileName(u.AbsolutePath));

    // the generic hiding rules as one style sheet that also covers elements added later; inserted before the
    // page's own scripts, removed for a site you allow
    public static string CosmeticCss => Own.Css;

    public static readonly string CosmeticScript =
        "(()=>{const css=" + System.Text.Json.JsonSerializer.Serialize(Own.Css) + ";" +
        "try{const s=new CSSStyleSheet();s.replaceSync(css);document.adoptedStyleSheets=[...document.adoptedStyleSheets,s]}catch(_){}" +
        // a page that replaces adoptedStyleSheets drops the sheet: a plain <style> covers it from DOMContentLoaded on
        "document.addEventListener('DOMContentLoaded',()=>{const st=document.createElement('style');st.textContent=css;" +
        "(document.head||document.documentElement).appendChild(st)},{once:true})})()";

    [GeneratedRegex(@"^\|\|([a-z0-9][a-z0-9.-]*\.[a-z]{2,})\^(\$third-party)?$")]
    private static partial Regex Rule();

    static volatile HashSet<string> _ads = [.. Own.Ads], _trackers = [.. Own.Trackers];
    public static int Count => _ads.Count + _trackers.Count;
    public static int AdCount => _ads.Count;
    public static int TrackerCount => _trackers.Count;

    public static bool Loaded { get; private set; }

    public static async Task LoadAsync()
    {
        Loaded = true;
        try
        {
            bool fresh = File.Exists(AdCache) && File.Exists(TrackerCache);
            if (fresh)
            {
                _ads = [.. Own.Ads, .. await File.ReadAllLinesAsync(AdCache)];
                _trackers = [.. Own.Trackers, .. await File.ReadAllLinesAsync(TrackerCache)];
                if (File.GetLastWriteTime(AdCache) > DateTime.Now.AddDays(-7)) return;
            }
            var (ads, trackers) = await Task.Run(async () =>
            {
                using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(30) };
                var a = new HashSet<string>(Own.Ads);
                a.UnionWith(Parse((await http.GetStringAsync(AdList)).Split('\n')));
                var t = new HashSet<string>(Own.Trackers);
                t.UnionWith(Parse((await http.GetStringAsync(TrackerList)).Split('\n')));
                Directory.CreateDirectory(Store.Dir);
                await Write(AdCache, a);
                await Write(TrackerCache, t);
                return (a, t);
            });
            _ads = ads;
            _trackers = trackers;
            try { File.Delete(Path.Combine(Store.Dir, "adblock-domains.txt")); } catch (IOException) { } // the old combined list
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or IOException)
        {
            // offline or list server down: keep what we have, try again next start
        }
    }

    static async Task Write(string file, IEnumerable<string> lines)
    {
        await File.WriteAllLinesAsync(file + ".tmp", lines);
        File.Move(file + ".tmp", file, true);
    }

    public static IEnumerable<string> Parse(IEnumerable<string> lines) =>
        lines.Select(l => Rule().Match(l.Trim())).Where(m => m.Success).Select(m => m.Groups[1].Value);

    // "a.b.ads.com" is listed if "ads.com" is; a domain on both lists counts as an ad
    public static Kind Classify(string host)
    {
        HashSet<string> ads = _ads, trackers = _trackers;
        for (var h = host; ;)
        {
            if (Own.Never.Contains(h)) return Kind.None;
            if (ads.Contains(h)) return Kind.Ad;
            if (trackers.Contains(h)) return Kind.Tracker;
            int i = h.IndexOf('.');
            if (i < 0) return Kind.None;
            h = h[(i + 1)..];
        }
    }

    public static bool Blocks(string host) => Classify(host) != Kind.None;

    [Conditional("DEBUG")]
    public static void SelfCheck()
    {
        var got = Parse(["||ads.example.com^", "||x.com^$third-party", "@@||ok.com^", "||a.com/path", "##.ad", "||b.com^$script"]).ToList();
        Debug.Assert(got.SequenceEqual(["ads.example.com", "x.com"]));
        Debug.Assert(Classify("stats.g.doubleclick.net") == Kind.Ad);
        Debug.Assert(Classify("www.google-analytics.com") == Kind.Tracker);
        Debug.Assert(!Blocks("example.com"));
        Debug.Assert(!Blocks("net"));
        Debug.Assert(Classify("api.ad.xiaomi.com") == Kind.Ad && Classify("data.mistat.india.xiaomi.com") == Kind.Tracker, "phone telemetry");
        Debug.Assert(!Blocks("www.xiaomi.com") && !Blocks("www.facebook.com") && !Blocks("www.tiktok.com") && !Blocks("www.yahoo.com"), "the sites themselves stay");
        Debug.Assert(!Blocks("accounts.google.com") && !Blocks("www.paypal.com"), "sign-in and payment never blocked");
        Debug.Assert(IsAdScript(new Uri("https://x.org/js/widget/ads.js")) && !IsAdScript(new Uri("https://x.org/js/loads.js")), "ad scripts by file name");
        var own = ParseOwn(["! [ads]", "||Ads.Example^", "! [trackers]", "||t.example^", "@@||ok.example^", "/bait.js$script", "##.x", "##.y", "! uwaga"]);
        Debug.Assert(own.Ads.SetEquals(["ads.example"]) && own.Trackers.SetEquals(["t.example"]) && own.Never.SetEquals(["ok.example"])
                     && own.Scripts.Contains("BAIT.js") && own.Css == ".x,.y{display:none!important}", "the rules file is read");
        Debug.Assert(Own.Ads.Count > 40 && Own.Trackers.Count > 60 && Own.Css.Length > 100, "Znatch's own rules are built in");
    }
}

// Anti-tracking beyond blocking: links lose their tracking tags, and sites are told not to track or sell.
public static class Privacy
{
    // click and campaign IDs that identify you across sites; nothing a page needs to work
    static readonly HashSet<string> TrackingParams = new(StringComparer.OrdinalIgnoreCase)
    {
        "fbclid", "gclid", "gclsrc", "dclid", "gbraid", "wbraid", "msclkid", "mc_eid", "mc_cid", "igshid", "igsh",
        "yclid", "_hsenc", "_hsmi", "mkt_tok", "oly_anon_id", "oly_enc_id", "vero_id", "rb_clickid", "s_cid",
        "twclid", "ttclid", "li_fat_id", "epik", "srsltid", "_ga", "_gl", "ref_src",
    };

    static bool IsTracking(string name) => name.StartsWith("utm_", StringComparison.OrdinalIgnoreCase) || TrackingParams.Contains(name);

    // the address without its tracking parameters, or null when there is nothing to remove
    public static string? Clean(string url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var u) || u.Scheme is not ("http" or "https") || u.Query.Length < 2) return null;
        var parts = u.Query[1..].Split('&');
        var keep = parts.Where(p => p.Length > 0 && !IsTracking(Uri.UnescapeDataString(p.Split('=')[0]))).ToList();
        if (keep.Count == parts.Count(p => p.Length > 0)) return null;
        var b = new UriBuilder(u) { Query = string.Join('&', keep) };
        var clean = b.Uri.AbsoluteUri;
        return keep.Count == 0 ? clean.Replace("?#", "#").TrimEnd('?') : clean;
    }

    // tells pages "do not sell or share" (Global Privacy Control), alongside the Sec-GPC header
    public const string GpcScript =
        "try{Object.defineProperty(Navigator.prototype,'globalPrivacyControl',{get:()=>true,configurable:true})}catch(_){}";

    [Conditional("DEBUG")]
    public static void SelfCheck()
    {
        Debug.Assert(Clean("https://a.pl/x?utm_source=fb&id=5&fbclid=abc") == "https://a.pl/x?id=5", "tracking tags removed, the rest kept");
        Debug.Assert(Clean("https://a.pl/x?utm_source=fb") == "https://a.pl/x", "no empty ? left");
        Debug.Assert(Clean("https://a.pl/x?id=5") == null, "nothing to clean");
        Debug.Assert(Clean("https://a.pl/x?gclid=1#top") == "https://a.pl/x#top", "fragment kept");
        Debug.Assert(Clean("about:blank") == null);
    }
}
