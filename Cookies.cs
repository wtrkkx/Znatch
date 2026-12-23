using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Text.Json;
using Microsoft.Web.WebView2.Core;

namespace Znatch;

// Cookie windows. Where Znatch knows the window's own "reject" button it presses it, so the site gets a real "no";
// it never presses "accept". Every other one is hidden, by the EasyList Cookie List (refreshed weekly) or by what it says,
// and scrolling, which such windows often lock, comes back. No answer means no consent.
// shortcut: only plain hiding rules are used (no :has-text and the like, no network rules); upgrade if many windows slip through.
public static class Cookies
{
    const string List = "https://secure.fanboy.co.nz/fanboy-cookiemonster.txt";
    static readonly string Cache = Path.Combine(Store.Dir, "adblock-cookies.txt");

    // Generic selectors as one text (a line each), the ones for single sites, and the sites where one must not be used
    public sealed record Rules(string Generic, Dictionary<string, List<string>> Sites, Dictionary<string, HashSet<string>> Not, int Count);

    // windows by the makers many sites share: known without any download; also what tells that a page is locked by one
    static readonly string[] Known =
    [
        "#onetrust-consent-sdk", "#CybotCookiebotDialog", "#CybotCookiebotDialogBodyUnderlay", "#didomi-host", "#usercentrics-root", "#usercentrics-cmp-ui",
        ".qc-cmp2-container", ".fc-consent-root", "div[id^=\"sp_message_container_\"]", "#truste-consent-track", ".truste_overlay", ".truste_box_overlay",
        "#iubenda-cs-banner", ".cky-consent-container", ".cky-overlay", ".cmplz-cookiebanner", "#BorlabsCookieBox", ".osano-cm-dialog", "#cookiefirst-root",
        "#cookiescript_injected", "#cookiescript_injected_wrapper", "#hs-eu-cookie-confirmation", "#tarteaucitronAlertBig", "#shopify-pc__banner", ".cc-window.cc-banner",
        "#cc-main", "#klaro .cookie-notice", "#axeptio_overlay", "#termly-code-snippet-support", "ytd-consent-bump-v2-lightbox", "#cmpbox", "#cmpbox2", "#ccc-overlay", "#cookie-law-info-bar",
    ];

    // their "reject all" / "only necessary" buttons. Nothing that could accept belongs here.
    static readonly string[] Reject =
    [
        "#onetrust-reject-all-handler", "#CybotCookiebotDialogBodyButtonDecline", "#didomi-notice-disagree-button", ".didomi-continue-without-agreeing",
        ".fc-cta-do-not-consent", "#truste-consent-required", ".iubenda-cs-reject-btn", ".cky-btn-reject", ".cmplz-btn.cmplz-deny", "[data-cookie-refuse]",
        ".osano-cm-denyAll", "[data-cookiefirst-action=\"reject\"]", "#cookiescript_reject", "#hs-eu-decline-button", "#tarteaucitronAllDenied2",
        "#shopify-pc__banner__btn-decline", "#cc-main [data-role=\"necessary\"]", "#klaro .cn-decline", ".cc-window .cc-deny", "#cmpbntnotxt", "#cookie_action_close_header_reject",
    ];

    static volatile Rules _rules = Parse([]);
    static readonly ConcurrentDictionary<string, string> _scripts = []; // finished scripts of the sites with rules of their own
    public static int Count => _rules.Count;
    public static bool Loaded { get; private set; }

    public static async Task LoadAsync()
    {
        Loaded = true;
        try
        {
            if (File.Exists(Cache))
            {
                Use(await Task.Run(() => Parse(File.ReadLines(Cache))));
                if (File.GetLastWriteTime(Cache) > DateTime.Now.AddDays(-7)) return;
            }
            var got = await Task.Run(async () =>
            {
                using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(30) };
                var lines = (await http.GetStringAsync(List)).Split('\n').Select(l => l.Trim()).Where(l => l.Contains('#') && !l.StartsWith('!')).ToList();
                var rules = Parse(lines);
                if (rules.Count < 1000) return null; // an error page instead of the list
                Directory.CreateDirectory(Store.Dir);
                await File.WriteAllLinesAsync(Cache + ".tmp", lines);
                File.Move(Cache + ".tmp", Cache, true);
                return rules;
            });
            if (got != null) Use(got);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or IOException or UnauthorizedAccessException)
        {
            // offline or list server down: the shared makers still work, try again next start
        }
    }

    static void Use(Rules r) { _rules = r; _scripts.Clear(); }

    // "##sel" everywhere, "a.pl,b.pl##sel" there, "~a.pl##sel" everywhere but there, "a.pl#@#sel" not there
    public static Rules Parse(IEnumerable<string> lines)
    {
        var generic = new HashSet<string>(Known);
        Dictionary<string, List<string>> sites = [];
        Dictionary<string, HashSet<string>> not = [];
        int n = Known.Length;
        void Not(string site, string sel) { if (!not.TryGetValue(site, out var s)) not[site] = s = []; s.Add(sel); }
        foreach (var raw in lines)
        {
            var l = raw.Trim();
            if (l.StartsWith('!')) continue;
            int except = l.IndexOf("#@#", StringComparison.Ordinal), hide = l.IndexOf("##", StringComparison.Ordinal);
            int at = except >= 0 && (hide < 0 || except < hide) ? except : hide;
            if (at < 0) continue;
            var sel = l[(at + (at == except ? 3 : 2))..];
            if (!Plain(sel)) continue;
            var where = l[..at].ToLowerInvariant().Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            if (at == except)
            {
                if (where.Length == 0) generic.Remove(sel);
                foreach (var w in where) Not(w, sel);
                continue;
            }
            n++;
            foreach (var w in where.Where(w => w[0] == '~')) Not(w[1..], sel);
            var on = where.Where(w => w[0] != '~').ToList();
            if (on.Count == 0) generic.Add(sel);
            foreach (var w in on) { if (!sites.TryGetValue(w, out var s)) sites[w] = s = []; s.Add(sel); }
        }
        return new(string.Join('\n', generic), sites, not, n);
    }

    // The list comes from the internet and goes into a page as styles: a selector, and nothing that could end the rule,
    // swallow the ones after it, or hide the whole page
    static bool Plain(string s)
    {
        if (s.Length is 0 or > 400 || s.IndexOfAny(['{', '}', '\\', '<', ';', '@', '\n', '\r']) >= 0 || s.Contains("/*") || s[0] is '+' or '^') return false;
        if (s is "*" or "html" or "body" or ":root") return false;
        if (s.Contains(":-abp") || s.Contains(":has-text") || s.Contains(":style(") || s.Contains(":remove") || s.Contains(":upward") || s.Contains(":xpath") || s.Contains(":matches")) return false;
        return s.Count(c => c == '[') == s.Count(c => c == ']') && s.Count(c => c == '(') == s.Count(c => c == ')') && s.Count(c => c == '"') % 2 == 0 && s.Count(c => c == '\'') % 2 == 0;
    }

    // "www.google.co.uk" → itself, google.co.uk, co.uk, uk and, for rules written "google.*", each first word
    static IEnumerable<string> Names(string host)
    {
        for (var h = host; ;)
        {
            yield return h;
            int i = h.IndexOf('.');
            if (i < 0) yield break;
            yield return h[..i] + ".*";
            h = h[(i + 1)..];
        }
    }

    public static string Script(string host)
    {
        var r = _rules;
        var names = Names(host).ToList();
        var own = names.Where(r.Sites.ContainsKey).SelectMany(n => r.Sites[n]).ToHashSet();
        var not = names.Where(r.Not.ContainsKey).SelectMany(n => r.Not[n]).ToHashSet();
        if (own.Count == 0 && not.Count == 0) return _scripts.GetOrAdd("", _ => Build(r.Generic, []));
        if (_scripts.Count > 40) _scripts.Clear(); // each is ~300 kB
        return _scripts.GetOrAdd(host, _ => Build(not.Count == 0 ? r.Generic : string.Join('\n', r.Generic.Split('\n').Where(s => !not.Contains(s))), own.Where(s => !not.Contains(s))));
    }

    static string Build(string generic, IEnumerable<string> own) =>
        "(()=>{if(window!==top||document.contentType!=='text/html')return;" +
        $"const known={JsonSerializer.Serialize(string.Join(",", Known))},no={JsonSerializer.Serialize(string.Join(",", Reject))};" +
        $"const sel={JsonSerializer.Serialize(string.Join('\n', own.Prepend(generic)))};" + Page + "})()";

    const string Page = """
        // one rule per selector: a bad one drops out alone
        const sheet=new CSSStyleSheet();
        sheet.replaceSync(sel.split('\n').join('{display:none!important}\n')+'{display:none!important}');
        const put=()=>{if(!document.adoptedStyleSheets.includes(sheet))document.adoptedStyleSheets=[...document.adoptedStyleSheets,sheet]};
        put();
        // once per site and tab: a window that stays in the page after its answer must not be answered on every load
        let said=false;
        try{said=sessionStorage.getItem('zn-cookies')==='1'}catch(_){}
        // A window of the site's own making has names no list knows (onet, wp, allegro). It's told by what it is: something lying
        // on top of the page that speaks of cookies and asks with buttons.
        const about=/cookie|ciastecz|zaufan\S* partner|\bIAB\b|gdpr|\brodo\b/i,asks=/zgod|zgadza|akcept|accept|consent|odrzu|reject|einwillig|zustimm|consentement|consentim|consenso/i;
        // "accept or subscribe" is an offer to choose from, not only a cookie window: left alone
        const pays=/abonn|abonam|subscri|subskry|suscri|\bpur\b|bez reklam|ad-free/i;
        const nay=new RegExp('^('+[
          '(odrzuć|odrzucam|odmów|odmawiam)( wszystkie| wszystko)?( niewymagane| opcjonalne| zbędne| dodatkowe)?( pliki)?( cookies?| ciasteczka| zgody)?',
          'nie (zgadzam się|akceptuję|wyrażam zgody)( na wszystkie)?','((akceptuj|akceptuję|zezwól|zgadzam się|użyj|używaj) )?tylko( na)? (niezbędne|konieczne|wymagane)( pliki)?( cookies?| ciasteczka)?',
          '(reject|decline|refuse|deny)( all)?( optional| non-essential| additional| unnecessary)?( cookies)?','(i )?(do not|don.t) (accept|consent|agree)','continue without (accepting|agreeing)',
          '((accept|allow|use) )?(only )?(strictly )?(necessary|essential|required)( cookies)?( only)?',
          '(alle |alles )?(cookies )?ablehnen','nur (notwendige|erforderliche|essenzielle|technisch notwendige)( cookies)?( akzeptieren| zulassen| erlauben)?',
          '(tout )?refuser( tout)?( les cookies)?','continuer sans accepter','rechazar( todo| todas)?( las)?( cookies)?','rifiuta( tutto| tutti)?( i)?( cookie)?','continua senza accettare','(alles |alle )?(cookies )?(weigeren|afwijzen)'
        ].join('|')+')$','i');
        const spots=()=>[[.5,.5],[.5,.9],[.12,.9],[.88,.9],[.5,.1],[.5,.7]].map(([x,y])=>document.elementFromPoint(innerWidth*x,innerHeight*y)).filter(e=>e);
        const press=b=>b.querySelectorAll('button,[role="button"],a,input[type="button"],input[type="submit"]');
        const label=b=>(b.innerText||b.value||b.textContent||'').replace(/[\s\u00a0→>✕×]+/g,' ').trim();
        const box=()=>{
          for(const spot of spots()){
            let best=null;
            for(let e=spot;e&&e!==document.body&&e!==document.documentElement;e=e.parentElement){
              const s=getComputedStyle(e);
              if(s.position==='fixed'||(s.position==='absolute'&&+s.zIndex>=10)||e.matches('dialog,[role="dialog"],[role="alertdialog"],[aria-modal="true"]')){
                const t=e.innerText||'';
                if(t.length>40&&t.length<15000&&about.test(t)&&asks.test(t)&&!e.querySelector('main,article'))best=e;
              }
            }
            if(best){const all=[...press(best)];if(all.length&&!all.some(b=>pays.test(label(b))))return best}
          }
          return null;
        };
        // a known maker's window: its own reject button, or the one that says so, also while it's hidden
        const deny=()=>{
          const root=document.querySelector(known);
          const b=document.querySelector('#usercentrics-root')?.shadowRoot?.querySelector('[data-testid="uc-deny-all-button"]')||document.querySelector(no)||(root&&[...press(root)].find(x=>nay.test(label(x))));
          if(!b)return false;
          try{sessionStorage.setItem('zn-cookies','1')}catch(_){}
          tidy=n+10;
          b.click();
          return true;
        };
        const gone=e=>e.style.setProperty('display','none','important');
        let hid=false,asked=0,met=false,tidy=0; // tidy: how long to look for what a window left behind
        const clear=()=>{
          const b=box();
          if(b){
            const nayB=!said&&[...press(b)].find(x=>nay.test(label(x)));
            if(nayB){ // the site hears "no" and closes the window itself; if it doesn't, it's hidden below
              said=true;asked=n;hid=true;tidy=n+10;
              try{sessionStorage.setItem('zn-cookies','1')}catch(_){}
              nayB.click();return;
            }
            if(asked&&n-asked<4)return;
            if(!asked&&n<3)return; // it may still be drawing its buttons
            gone(b);hid=true;tidy=n+10;
          }
          if(!met&&document.querySelector(known)){met=true;tidy=n+10}
          if(n>=tidy)return;
          // what it left behind: an empty cover over the page, a blurred page
          for(const spot of spots())for(let e=spot;e&&e!==document.documentElement;e=e.parentElement){
            const s=getComputedStyle(e),r=e.getBoundingClientRect();
            if(s.filter.includes('blur'))e.style.setProperty('filter','none','important');
            if(e!==document.body&&s.position==='fixed'&&r.width>=innerWidth*.95&&r.height>=innerHeight*.95&&!(e.innerText||'').trim()&&!e.querySelector('img,video,canvas,iframe'))gone(e);
          }
        };
        const unlock=()=>{
          if(!hid&&!document.querySelector(known))return;
          const h=document.documentElement,b=document.body;
          if(!b||Math.max(h.scrollHeight,b.scrollHeight)<=innerHeight+40)return;
          h.classList.remove('sp-message-open');
          for(const e of [h,b]){
            const s=getComputedStyle(e);
            if(s.overflowY==='hidden'||s.overflowY==='clip')e.style.setProperty('overflow-y','auto','important');
            if(e===b&&s.position==='fixed')e.style.setProperty('position','static','important');
          }
        };
        let n=0,seen=0;
        const look=setInterval(()=>{
          put();
          // the button gets a moment to come alive before it's pressed
          if(!said&&(document.querySelector(no)||document.querySelector(known))&&++seen>1)said=deny();
          if(document.body)clear();
          if(n%2===0)unlock();
          if(++n>50)clearInterval(look);
        },300);
        """;

    // for any page Znatch shows; asked at every page, so the switches work from the next load on
    public static void Attach(CoreWebView2 core, bool priv) => core.ContentLoading += async (_, e) =>
    {
        if (e.IsErrorPage || !Uri.TryCreate(core.Source, UriKind.Absolute, out var u) || u.Scheme is not ("http" or "https")) return;
        if (!PageShield.CookiesOn(PageShield.Bare(u.Host), priv)) return;
        try { await core.ExecuteScriptAsync(Script(u.Host.ToLowerInvariant())); }
        catch (Exception ex) when (ex is COMException or InvalidOperationException) { } // closed meanwhile
    };

    [Conditional("DEBUG")]
    public static void SelfCheck()
    {
        var r = Parse(["! uwaga ##x", "##.okno", "a.pl,b.pl##.tu", "~c.pl##.wszedzie", "d.pl#@#.okno", "google.*##.g", "##.z{color:red}", "##.x:has-text(cookie)", "##[href=\"a", "##body", "||x.pl^"]);
        bool Has(string sel) => r.Generic.Split('\n').Contains(sel);
        Debug.Assert(Has(".okno") && Has(".wszedzie") && !Has(".tu") && !Has("body") && !r.Generic.Contains("color") && !r.Generic.Contains("has-text") && !r.Generic.Contains("[href=\"a"), "generic rules, unsafe ones left out");
        Debug.Assert(r.Sites["a.pl"].SequenceEqual([".tu"]) && r.Sites["b.pl"].Count == 1 && r.Not["c.pl"].Contains(".wszedzie") && r.Not["d.pl"].Contains(".okno"), "rules for one site and exceptions");
        Debug.Assert(Names("www.google.co.uk").Contains("google.*") && Names("www.a.pl").Contains("a.pl"), "a site's names");
        Debug.Assert(!Reject.Any(s => s.Contains("accept", StringComparison.OrdinalIgnoreCase) || s.Contains("allow", StringComparison.OrdinalIgnoreCase)), "Znatch never accepts");
    }
}
