using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Web.WebView2.Core;

namespace Znatch;

// "Only in Opera / Chrome" pages: Znatch is the same engine, so it just introduces itself as that browser on the
// site (user agent, client-hint brands and Sec-CH-UA headers, through the DevTools override; Opera's window.opr too)
public static class BrowserMask
{
    public const string Chrome = "chrome", Opera = "opera";
    public static string Name(string mask) => mask == Opera ? "Opera GX" : "Chrome";

    // shortcut: a phrase list (Polish + English) catches the usual "wrong browser" pages; one that checks silently
    // needs the tab menu's "Udawaj przeglądarkę". Only Chrome is automatic: an "Opera only" page is nearly always a
    // promotion paid per real Opera user, so pretending to be Opera stays your own choice in the menu
    static readonly Regex ChromeGate = new(
        @"(only|best)\b[^.!\n]{0,20}\b(works?|available|supported)\b[^.!\n]{0,15}\b(google )?chrome\b|" +
        @"requires? (the )?(google )?chrome|please (use|switch to|open (it|this|the page) in) (google )?chrome|" +
        @"(your )?browser (is )?(not|isn't|is not) supported|unsupported browser|browser not supported|upgrade to a supported browser|" +
        @"tylko w (przeglądarce )?(google )?chrome|użyj (przeglądarki )?(google )?chrome|" +
        @"przeglądarka (nie jest|nie) obsługiwana|nieobsługiwana przeglądarka|twoja przeglądarka nie jest wspierana",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    // which browser a page's text asks for, if it turns this one away
    public static string? Gate(string text) => ChromeGate.IsMatch(text) ? Chrome : null;

    // stored for a site you set back to Znatch itself: it stays as it is, the page isn't checked again
    public const string Itself = "znatch";

    // the page's own text, as the gate check reads it
    public const string TextScript = "(document.body&&document.body.innerText||'').slice(0,6000)";

    // Opera pages check window.opr as well as the user agent
    public const string OprScript = "if(navigator.userAgent.indexOf(' OPR/')>0&&!window.opr)window.opr={addons:{}};";

    internal static (string Ua, object Meta) Identity(string mask, string engineVersion)
    {
        var major = engineVersion.Split('.')[0];
        var op = (int.Parse(major) - 15).ToString(); // Opera's own number runs 15 behind its Chromium
        var ua = $"Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/{major}.0.0.0 Safari/537.36"
                 + (mask == Opera ? $" OPR/{op}.0.0.0" : "");
        var lead = mask == Opera ? ("Opera GX", op) : ("Google Chrome", major);
        object[] Brands(bool full) =>
        [
            new { brand = "Not_A Brand", version = full ? "24.0.0.0" : "24" },
            new { brand = "Chromium", version = full ? engineVersion : major },
            new { brand = lead.Item1, version = full ? (mask == Opera ? $"{op}.0.0.0" : engineVersion) : lead.Item2 },
        ];
        var meta = new
        {
            brands = Brands(false), fullVersionList = Brands(true), fullVersion = engineVersion,
            platform = "Windows", platformVersion = "15.0.0", architecture = "x86", bitness = "64", model = "", mobile = false,
        };
        return (ua, meta);
    }

    // null = Znatch as itself (the engine's own Edge identity)
    public static async Task Apply(CoreWebView2 core, string? mask)
    {
        try
        {
            var json = mask == null
                ? JsonSerializer.Serialize(new { userAgent = "" }) // an empty override ends it
                : Identity(mask, core.Environment.BrowserVersionString) is var (ua, meta)
                    ? JsonSerializer.Serialize(new { userAgent = ua, userAgentMetadata = meta }) : "";
            await core.CallDevToolsProtocolMethodAsync("Emulation.setUserAgentOverride", json);
        }
        catch (Exception ex) when (ex is COMException or InvalidOperationException or ArgumentException) { } // tab closed meanwhile
    }
}
