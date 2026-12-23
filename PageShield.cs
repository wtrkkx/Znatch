using System.Runtime.InteropServices;
using Microsoft.Web.WebView2.Core;

namespace Znatch;

// One shield for every page Znatch shows: tabs, link previews (peek), sign-in pop-ups, side panels and the
// AI card. Listed ads and trackers fail to load (as with uBlock), ad boxes are hidden, tracking tags come off
// links, and sites are told not to track or sell (DNT, GPC). The per-site switches belong to the browser.
public static class PageShield
{
    // set by the browser window: are ads / trackers blocked on this site (bare host)? second argument: a private page
    public static Func<string, bool, bool> AdsOn = (_, _) => Settings.Current.AdBlock;
    public static Func<string, bool, bool> TrackOn = (_, _) => Settings.Current.AntiTracking;

    public static Func<string, bool, bool> CookiesOn = (_, _) => Settings.Current.HideCookies;

    public static string Bare(string host) => host.StartsWith("www.", StringComparison.OrdinalIgnoreCase) ? host[4..] : host;
    public static string HostOf(string? url) => Uri.TryCreate(url, UriKind.Absolute, out var u) ? Bare(u.Host) : "";

    // one request of a page: None lets it through. navHost = the page's own address being loaded
    public static AdBlock.Kind Judge(Uri u, CoreWebView2WebResourceContext ctx, string pageHost, string navHost, bool ads, bool track)
    {
        var kind = AdBlock.Classify(u.Host);
        // ad scripts by file name (ads.js, pagead.js…), on any site where ads are blocked
        if (kind == AdBlock.Kind.None) return ads && ctx == CoreWebView2WebResourceContext.Script && AdBlock.IsAdScript(u) ? AdBlock.Kind.Ad : AdBlock.Kind.None;
        if (kind == AdBlock.Kind.Ad ? !ads : !track) return AdBlock.Kind.None;
        if (u.Host == navHost || AdBlock.Blocks(pageHost)) return AdBlock.Kind.None; // the page itself, or a listed site visited on purpose
        return kind;
    }

    // "do not track" and Global Privacy Control ("do not sell or share") on every request
    public static void Mark(CoreWebView2WebResourceRequestedEventArgs e)
    {
        try { e.Request.Headers.SetHeader("Sec-GPC", "1"); e.Request.Headers.SetHeader("DNT", "1"); }
        catch (Exception ex) when (ex is COMException or ArgumentException) { }
    }

    // a blocked request fails for the page, as with a real ad blocker: a redirect to a non-web address is a
    // network error for fetch, XHR, scripts and images (a 403 would still count as an answer). A frame gets an
    // empty 403 page instead of an error page.
    public static CoreWebView2WebResourceResponse Blocked(CoreWebView2Environment env, CoreWebView2WebResourceContext kind) =>
        kind == CoreWebView2WebResourceContext.Document
            ? env.CreateWebResourceResponse(null, 403, "Blocked", "")
            : env.CreateWebResourceResponse(null, 307, "Blocked", "Location: about:blank#zn-blocked");

    // sites where ads are allowed; the argument: a private page
    public static Func<bool, IEnumerable<string>> AdsOffSites = _ => Settings.Current.AdBlockOff;

    // the ad-hiding script one engine page has now
    public sealed class AdStyles { public string Key = ""; public Task<string>? Id; }

    // in a frame, the site you are on decides
    const string AtSite = """
        const up=location.ancestorOrigins,at=(up?.length?new URL(up[up.length-1]).hostname:location.hostname).replace(/^www\./,'');
        """;

    // The generic ad-hiding styles and YouTube's own part, kept up to date. The script itself knows the sites where
    // ads are allowed: taking it away when such a site starts to load is too late for that load.
    public static async Task Cosmetic(CoreWebView2 c, bool priv, AdStyles s)
    {
        var off = System.Text.Json.JsonSerializer.Serialize(AdsOffSites(priv).Order(StringComparer.Ordinal));
        var key = Settings.Current.AdBlock ? off : "";
        if (key == s.Key) return;
        var old = s.Id;
        s.Key = key;
        try
        {
            s.Id = key == "" ? null : c.AddScriptToExecuteOnDocumentCreatedAsync(
                "(()=>{try{" + AtSite + "if(" + off + ".includes(at))return}catch(_){}\n" + AdBlock.CosmeticScript + ";\n" + YouTube.Script + ";\n})()");
            if (old != null) c.RemoveScriptToExecuteOnDocumentCreated(await old);
            if (s.Id != null) await s.Id;
        }
        catch (Exception ex) when (ex is COMException or InvalidOperationException) { } // closed meanwhile
    }

    // everything above for a page outside the tabs; call it before the first navigation
    public static async Task Attach(CoreWebView2 core, CoreWebView2Environment env, bool priv = false)
    {
        string nav = "";
        var styles = new AdStyles();
        Cookies.Attach(core, priv);
        core.AddWebResourceRequestedFilter("*", CoreWebView2WebResourceContext.All, CoreWebView2WebResourceRequestSourceKinds.All);
        core.WebResourceRequested += (_, e) =>
        {
            var page = HostOf(core.Source);
            bool ads = AdsOn(page, priv), track = TrackOn(page, priv);
            if (track) Mark(e);
            if ((!ads && !track) || !Uri.TryCreate(e.Request.Uri, UriKind.Absolute, out var u)) return;
            if (Judge(u, e.ResourceContext, page, nav, ads, track) != AdBlock.Kind.None) e.Response = Blocked(env, e.ResourceContext);
        };
        core.NavigationStarting += async (_, e) =>
        {
            if (Uri.TryCreate(e.Uri, UriKind.Absolute, out var u)) nav = u.Host;
            if (e.IsRedirected) return;
            var host = HostOf(e.Uri);
            // tracking tags (utm_*, fbclid, gclid…) come off before the page sees them
            if (TrackOn(host, priv) && Privacy.Clean(e.Uri) is { } clean)
            {
                e.Cancel = true;
                _ = System.Windows.Application.Current.Dispatcher.InvokeAsync(() => { try { core.Navigate(clean); } catch (ArgumentException) { } });
                return;
            }
            await Cosmetic(core, priv, styles);
        };
        try { if (Settings.Current.AntiTracking) await core.AddScriptToExecuteOnDocumentCreatedAsync(Privacy.GpcScript); }
        catch (Exception ex) when (ex is COMException or InvalidOperationException) { }
        await Cosmetic(core, priv, styles);
    }
}
