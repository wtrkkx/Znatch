using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Text.RegularExpressions;

namespace Znatch;

// Network-level blocking by domain, like Search's content rules. Two kinds, switched separately:
// ads (EasyList) and trackers (EasyPrivacy), from "||domain^" rules, cached and refreshed weekly.
// shortcut: no cosmetic (##) or path rules; upgrade to a real filter engine if ads slip through.
public static partial class AdBlock
{
    public enum Kind { None, Ad, Tracker }

    static readonly string AdCache = Path.Combine(Store.Dir, "adblock-ads.txt");
    static readonly string TrackerCache = Path.Combine(Store.Dir, "adblock-trackers.txt");
    const string AdList = "https://easylist.to/easylist/easylist.txt";
    const string TrackerList = "https://easylist.to/easylist/easyprivacy.txt";

    // works offline before the first download
    static readonly string[] BuiltinAds =
    [
        "doubleclick.net", "googlesyndication.com", "googleadservices.com", "adservice.google.com", "amazon-adsystem.com",
        "adnxs.com", "taboola.com", "outbrain.com", "criteo.com", "criteo.net", "pubmatic.com", "rubiconproject.com",
        "openx.net", "ads-twitter.com", "adsrvr.org", "casalemedia.com", "smartadserver.com", "teads.tv", "media.net",
    ];
    static readonly string[] BuiltinTrackers =
    [
        "google-analytics.com", "googletagmanager.com", "googletagservices.com", "scorecardresearch.com", "quantserve.com",
        "hotjar.com", "moatads.com", "mixpanel.com", "segment.io", "fullstory.com", "clarity.ms", "connect.facebook.net",
    ];

    [GeneratedRegex(@"^\|\|([a-z0-9][a-z0-9.-]*\.[a-z]{2,})\^(\$third-party)?$")]
    private static partial Regex Rule();

    static volatile HashSet<string> _ads = [.. BuiltinAds], _trackers = [.. BuiltinTrackers];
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
                _ads = [.. BuiltinAds, .. await File.ReadAllLinesAsync(AdCache)];
                _trackers = [.. BuiltinTrackers, .. await File.ReadAllLinesAsync(TrackerCache)];
                if (File.GetLastWriteTime(AdCache) > DateTime.Now.AddDays(-7)) return;
            }
            var (ads, trackers) = await Task.Run(async () =>
            {
                using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(30) };
                var a = new HashSet<string>(BuiltinAds);
                a.UnionWith(Parse((await http.GetStringAsync(AdList)).Split('\n')));
                var t = new HashSet<string>(BuiltinTrackers);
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
