using System.Text.RegularExpressions;

namespace Znatch;

// Link lockers ("complete tasks to continue", "claim reward"): Znatch doesn't skip them, it keeps you safe on them.
// On such a page pop-ups nobody clicked for and pop-ups to ad sites are blocked, notification prompts are refused,
// and a program or archive it hands you asks first. The clipboard guard works on every page (fake captchas).
public static class Lockers
{
    // shortcut: the big locker networks by name plus the text they show; a new one is caught by its text
    static readonly string[] Hosts =
    [
        "linkvertise.com", "linkvertise.net", "link-target.net", "link-center.net", "link-hub.net", "link-to.net", "direct-link.net",
        "file-link.net", "up-to-down.net", "lootlabs.gg", "loot-link.com", "loot-links.com", "lootlinks.co", "lootdest.org", "lootdest.info",
        "lootdest.com", "links-loot.com", "lootbag.com", "work.ink", "workink.net", "sub2unlock.com", "sub2unlock.net", "sub2unlock.io",
        "sub2get.com", "sub4unlock.com", "boost.ink", "bst.gg", "booo.st", "mboost.me", "rekonise.com", "social-unlock.com",
        "socialwolvez.com", "letsboost.net", "unlocknow.net", "adfoc.us", "ouo.io", "ouo.press", "shrinkme.io", "exe.io", "cuty.io",
    ];

    public static bool IsLockerHost(string host) =>
        Hosts.Any(h => host.Equals(h, StringComparison.OrdinalIgnoreCase) || host.EndsWith("." + h, StringComparison.OrdinalIgnoreCase));

    static readonly Regex Text = new(
        @"complete (the |all |these )?(tasks?|steps?|offers?|actions?)( below)? to (continue|unlock|get|access|proceed)|" +
        @"unlock (the |your |this )?(link|content|reward|file|download)|claim (your )?reward|" +
        @"(ukończ|wykonaj|zrób) (wszystkie )?(zadania|kroki)|odblokuj (link|treść|plik|nagrodę)|odbierz nagrodę",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    public static bool Looks(string pageText) => Text.IsMatch(pageText);

    // programs, scripts, disk images and archives: what malware from such pages comes as
    static readonly HashSet<string> RiskyExt = new(StringComparer.OrdinalIgnoreCase)
    {
        ".exe", ".msi", ".scr", ".bat", ".cmd", ".ps1", ".vbs", ".vbe", ".js", ".jse", ".wsf", ".hta", ".lnk", ".jar", ".com", ".pif",
        ".appx", ".msix", ".iso", ".img", ".vhd", ".vhdx", ".zip", ".rar", ".7z",
    };

    public static bool Risky(string file) => RiskyExt.Contains(System.IO.Path.GetExtension(file));

    // fake "I'm not a robot": the page copies a command and tells you to press Win+R, Ctrl+V. A page's own copy
    // (clipboard API, execCommand, setData) that looks like a system command is held back and Znatch asks you.
    // shortcut: covers the usual kits; a page that digs out an untouched Clipboard from another frame gets past it
    public const string ClipScript = """
        (()=>{const bad=/\b(powershell|pwsh|mshta|rundll32|regsvr32|bitsadmin|wscript|cscript|msiexec)\b|\bcmd(\.exe)?\s+\/[ck]\b|\biex\b|invoke-(expression|webrequest|restmethod)|frombase64string|\bcertutil\b.*-urlcache|\bcurl\b[^\n]*\|\s*(sh|bash|iex)\b|start-process/i;
        const warn=s=>{try{window.chrome.webview.postMessage({clip:String(s).slice(0,1500)})}catch(e){}};
        if(window.Clipboard){const P=Clipboard.prototype,wt=P.writeText,w=P.write;
        if(wt)P.writeText=function(t){if(bad.test(String(t))){warn(t);return Promise.resolve()}return wt.call(this,t)};
        if(w)P.write=async function(items){for(const it of items||[]){if(it&&it.types&&it.types.includes('text/plain')){const s=await(await it.getType('text/plain')).text();if(bad.test(s)){warn(s);return}}}return w.call(this,items)};}
        const ex=Document.prototype.execCommand;Document.prototype.execCommand=function(c,...a){if(String(c).toLowerCase()==='copy'){const parts=[String(getSelection())];for(const el of document.querySelectorAll('textarea,input')){try{if(el.selectionEnd>el.selectionStart)parts.push(el.value.substring(el.selectionStart,el.selectionEnd))}catch(e){}}const s=parts.find(p=>bad.test(p));if(s){warn(s);return false}}return ex.call(this,c,...a)};
        const sd=DataTransfer.prototype.setData;DataTransfer.prototype.setData=function(f,s){if(bad.test(String(s))){warn(s);return}return sd.call(this,f,s)};})();
        """;
}
