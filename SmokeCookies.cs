#if DEBUG
using System.IO;
using System.Net;
using System.Text;
using System.Text.Json;
using System.Windows;
using Microsoft.Web.WebView2.Core;

namespace Znatch;

// --smoke-looks cookies: Znatch against cookie windows on pages served right here
// --smoke-looks cookies-a / -b / -c: real sites, the same page with it off and on, pictures of both
public partial class MainWindow
{
    static readonly Dictionary<string, string[]> CookieSites = new()
    {
        ["a"] = ["https://www.onet.pl/", "https://www.wp.pl/", "https://allegro.pl/", "https://www.google.com/", "https://www.youtube.com/"],
        ["b"] = ["https://www.theguardian.com/international", "https://stackoverflow.com/questions", "https://www.spiegel.de/", "https://www.lemonde.fr/", "https://www.x-kom.pl/"],
        ["c"] = ["https://www.cookiebot.com/en/", "https://www.didomi.io/", "https://usercentrics.com/", "https://www.reddit.com/", "https://www.mediaexpert.pl/"],
    };

    async Task CookieCheck(string part, Action<string, bool> Check, Action<string> Note)
    {
        await Cookies.LoadAsync();
        Check($"the cookie list is loaded ({Cookies.Count} rules)", Cookies.Count > 5000);
        if (part.Length > 0) { await CookieSitesCheck(part, Check, Note); return; }

        const string filler = "<div style='height:3000px'>treść strony</div>";
        var pages = new Dictionary<string, string>
        {
            // a known maker's window: locks scrolling, tells which button was pressed and how often
            ["/onetrust"] = "<body style='overflow:hidden'><div id='onetrust-consent-sdk'><div style='position:fixed;inset:0;background:#fff'>Cookies?" +
                            "<button id='onetrust-accept-btn-handler' onclick=\"say('accept')\">Accept</button><button id='onetrust-reject-all-handler' onclick=\"say('reject')\">Reject</button></div></div>" +
                            "<script>window.said=[];function say(x){said.push(x)}</script>" + filler,
            // the same without a reject button: hidden, accept never pressed
            ["/noreject"] = "<html style='overflow:hidden'><body><div id='onetrust-consent-sdk'><button id='onetrust-accept-btn-handler' onclick=\"said.push('accept')\">Accept</button></div><script>window.said=[]</script>" + filler,
            // known only from the downloaded list, added late, by a page that throws other people's styles away
            ["/late"] = "<body><script>setTimeout(()=>{document.adoptedStyleSheets=[];const d=document.createElement('div');d.className='cookie-policy-layer';d.textContent='cookies';document.body.append(d)},700)</script>" + filler,
            // the site's own window, names no list knows, over a blurred page behind an empty cover
            ["/own"] = Own("<button onclick=\"said.push('yes')\">Zgadzam się</button><button onclick=\"said.push('no');document.getElementById('x1').remove()\"><span>Nie zgadzam się</span></button>"),
            // the same that offers only a yes and settings: hidden, nothing pressed
            ["/ownyes"] = Own("<button onclick=\"said.push('yes')\">Przejdź do serwisu</button><button onclick=\"said.push('settings')\">Ustawienia zaawansowane</button>"),
            // accept or subscribe: a choice that stays yours
            ["/pay"] = Own("<button onclick=\"said.push('yes')\">Akceptuję</button><button onclick=\"said.push('pay')\">Wykup abonament</button>"),
            // a window with a "no" about something else
            ["/other"] = Own("<button onclick=\"said.push('no')\">Nie zgadzam się</button>").Replace("plików cookies", "regulaminu"),
            // nothing about cookies: must stay as it is
            ["/plain"] = "<body style='overflow:hidden'><button id='accept'>Akceptuj regulamin</button><div class='dialog'>okno</div>" + filler,
        };
        static string Own(string buttons) => "<html style='overflow:hidden'><body><script>window.said=[]</script><div id='x1' style='position:fixed;left:10%;right:10%;bottom:0;height:60%;background:#fff;z-index:99'>" +
            "<p>Dbamy o Twoją prywatność. Używamy plików cookies i prosimy o zgodę na ich zapis na Twoim urządzeniu.</p>" + buttons + "</div><div id='x2' style='position:fixed;inset:0;background:#0008;z-index:9'></div>" +
            "<div id='x3' style='filter:blur(4px)'><div style='height:3000px'>treść strony</div></div>";
        var http = new HttpListener();
        int port = 41000 + Environment.ProcessId % 20000;
        http.Prefixes.Add($"http://localhost:{port}/");
        http.Start();
        _ = Task.Run(async () =>
        {
            while (http.IsListening)
            {
                try
                {
                    var c = await http.GetContextAsync();
                    var body = Encoding.UTF8.GetBytes("<!doctype html><meta charset=utf-8><title>t</title>" + pages.GetValueOrDefault(c.Request.Url!.AbsolutePath, "nic"));
                    c.Response.ContentType = "text/html; charset=utf-8";
                    await c.Response.OutputStream.WriteAsync(body);
                    c.Response.Close();
                }
                catch (Exception ex) when (ex is HttpListenerException or ObjectDisposedException) { }
            }
        });
        var at = $"http://localhost:{port}";
        async Task<string> Js(Tab t, string js) => await t.View!.CoreWebView2.ExecuteScriptAsync(js);
        async Task<Tab> Page(string path, bool priv = false)
        {
            var t = Open(at + path, priv: priv);
            await Until(() => t.View?.CoreWebView2 != null && !t.Loading && t.Url.Contains(path), 15000);
            await Task.Delay(2200);
            return t;
        }
        const string show = "getComputedStyle(document.querySelector('#onetrust-consent-sdk')).display";
        const string scroll = "(scrollTo(0,500),scrollY)";

        var ot = await Page("/onetrust");
        Check($"a known cookie window gets \"reject\", once ({await Js(ot, "said.join()")})", await Js(ot, "said.join()") == "\"reject\"");
        Check("and it's hidden", await Js(ot, show) == "\"none\"");
        Check($"the page scrolls again ({await Js(ot, scroll)})", await Js(ot, scroll) == "500");
        ot.View!.CoreWebView2.Reload(); await Task.Delay(3000);
        Check($"it isn't answered again on the next load ({await Js(ot, "said.join()")})", await Js(ot, "said.join()") == "\"\"" && await Js(ot, show) == "\"none\"");

        var nr = await Page("/noreject");
        Check($"without a reject button nothing is pressed, the window is hidden, the page scrolls ({await Js(nr, "said.join()")}, {await Js(nr, scroll)})",
              await Js(nr, "said.join()") == "\"\"" && await Js(nr, show) == "\"none\"" && await Js(nr, scroll) == "500");
        var late = await Page("/late");
        Check("a window from the list that comes late is hidden, even when the page drops other styles", await Js(late, "getComputedStyle(document.querySelector('.cookie-policy-layer')).display") == "\"none\"");
        const string left = "[said.join(),...['x1','x2'].map(i=>{const e=document.getElementById(i);return e?getComputedStyle(e).display:'-'}),getComputedStyle(document.getElementById('x3')).filter,getComputedStyle(document.documentElement).overflowY].join('|')";
        foreach (var (path, want, what) in new[]
        {
            ("/own", "no|-|none|none|auto", "a site's own cookie window gets its \"no\", the cover, blur and lock go"),
            ("/ownyes", "|none|none|none|auto", "one with only a yes is hidden, nothing pressed"),
            ("/pay", "|block|block|blur(4px)|hidden", "accept or subscribe stays for the user"),
            ("/other", "|block|block|blur(4px)|hidden", "a window about something else is left alone"),
        })
        {
            var own = await Page(path);
            await Task.Delay(1200);
            var got = JsonSerializer.Deserialize<string>(await Js(own, left));
            Check($"{what} ({got})", got == want);
        }
        var plain = await Page("/plain");
        Check("a page without a cookie window is left alone", await Js(plain, "getComputedStyle(document.body).overflowY+getComputedStyle(document.querySelector('.dialog')).display") == "\"hiddenblock\"");
        var priv = await Page("/noreject", true);
        Check("private tabs too", await Js(priv, show) == "\"none\"");

        // the switches: this site, everywhere
        Activate(nr); await Task.Delay(300);
        OpenShield(); await Task.Delay(300);
        Check("the shield card has the switch, on", SiteCookies.IsChecked == true && AllCookies.IsChecked == true);
        ShieldPop.IsOpen = false;
        S.CookiesOff.Add("localhost");
        nr.View!.CoreWebView2.Reload(); await Task.Delay(2500);
        Check("switched off for the site: the window is back", await Js(nr, show) == "\"block\"");
        S.CookiesOff.Clear(); S.HideCookies = false;
        nr.View!.CoreWebView2.Reload(); await Task.Delay(2500);
        Check("switched off everywhere: the window is back", await Js(nr, show) == "\"block\"");
        S.HideCookies = true;
        Activate(nr); OpenShield(); await Task.Delay(300);
        SiteCookies.IsChecked = false; OnShieldSwitch(SiteCookies, new RoutedEventArgs());
        Check("the shield's switch is saved for the site", S.CookiesOff.Contains("localhost"));
        SiteCookies.IsChecked = true; OnShieldSwitch(SiteCookies, new RoutedEventArgs());
        ShieldPop.IsOpen = false;
        await Task.Delay(2500);
        Check("and back on", !S.CookiesOff.Contains("localhost") && await Js(nr, show) == "\"none\"");

        var ms = await Js(plain, "(()=>{const s=performance.now();" + Cookies.Script("example.com").Replace("window!==top", "false") + ";document.body.offsetHeight;return performance.now()-s})()");
        Check($"the rules cost a page little ({ms} ms, {Cookies.Script("example.com").Length / 1024} kB)", double.TryParse(ms, System.Globalization.CultureInfo.InvariantCulture, out var took) && took < 80);
        http.Stop();
    }

    // what is still on screen and talks about cookies: a fixed box with such words and a button
    const string CookieSeen = """
        (()=>{const re=/cookie|ciastecz|zgod|consent|datenschutz|einwillig|traceur|prywatno/i;
        const roots=[document];for(const e of document.querySelectorAll('*'))if(e.shadowRoot)roots.push(e.shadowRoot);
        const hit=[];
        for(const r of roots)for(const e of r.querySelectorAll('div,section,aside,dialog,form,iframe')){
          const s=getComputedStyle(e);if(!/fixed|sticky|absolute/.test(s.position)&&e.tagName!=='DIALOG')continue;
          const b=e.getBoundingClientRect();if(b.width<200||b.height<50||b.top>=innerHeight||b.bottom<=0||s.visibility==='hidden'||s.opacity==='0')continue;
          const t=e.tagName==='IFRAME'?(e.id+' '+e.title+' '+e.src):e.innerText||'';
          if(re.test(t.slice(0,1500))&&(e.tagName==='IFRAME'||e.querySelector('button,a,[role=button]')))hit.push(e.tagName+'#'+e.id+'.'+String(e.className).slice(0,50));
        }
        const o=[document.documentElement,document.body].map(e=>getComputedStyle(e).overflowY).join('/');
        scrollTo(0,400);const y=scrollY;scrollTo(0,0);
        return JSON.stringify({hit:hit.slice(0,4),text:document.body.innerText.length,scroll:y,overflow:o,url:location.href.slice(0,90)})})()
        """;

    async Task CookieSitesCheck(string part, Action<string, bool> Check, Action<string> Note)
    {
        foreach (var url in CookieSites[part])
        {
            var name = new Uri(url).Host.Replace("www.", "");
            foreach (var on in new[] { false, true })
            {
                S.HideCookies = on;
                if (_active?.View?.CoreWebView2 is { } any) await any.Profile.ClearBrowsingDataAsync(CoreWebView2BrowsingDataKinds.AllSite);
                var t = Open(url);
                await Until(() => t.View?.CoreWebView2 != null && !t.Loading, 12000);
                await Task.Delay(3000);
                var c = t.View!.CoreWebView2;
                var seen = JsonSerializer.Deserialize<string>(await c.ExecuteScriptAsync(CookieSeen)) ?? "{}";
                using (var f = File.Create(Path.Combine(Store.Dir, $"{name}-{(on ? "on" : "off")}.png"))) await c.CapturePreviewAsync(CoreWebView2CapturePreviewImageFormat.Png, f);
                if (!on && name == "x-kom.pl") // what the shop itself does after the same click
                {
                    await c.ExecuteScriptAsync("[...document.querySelectorAll('button')].find(b=>/^Odrzucam/.test(b.innerText))?.click()");
                    await Task.Delay(1500);
                    using var g = File.Create(Path.Combine(Store.Dir, name + "-click.png")); await c.CapturePreviewAsync(CoreWebView2CapturePreviewImageFormat.Png, g);
                }
                Note($"INFO {name} {(on ? "ON " : "off")} {seen}");
                if (on)
                {
                    var d = JsonDocument.Parse(seen).RootElement;
                    if (name == "lemonde.fr") Check("lemonde.fr: accept or subscribe is left for the user", d.GetProperty("hit").GetArrayLength() > 0);
                    else Check($"{name}: no cookie window, the content is there, scrolling isn't locked", d.GetProperty("hit").GetArrayLength() == 0 && d.GetProperty("text").GetInt32() > 150 && !d.GetProperty("overflow").GetString()!.EndsWith("hidden"));
                }
                Close(t);
            }
        }
    }
}
#endif
