using System.Diagnostics;

namespace Znatch;

// "Zapytaj …": selected text, a link, an image or the whole page goes to the AI you use most,
// opened in its side panel with the question already typed.
public static class Ai
{
    // where a new chat starts (others start at their panel address). The question is then typed in and sent by
    // Znatch, the same way on every site: some sites send a ?q= question on their own and some only fill it in.
    static readonly Dictionary<string, string> NewChat = new()
    {
        ["Claude"] = "https://claude.ai/new",
        ["Gemini"] = "https://gemini.google.com/app",
        ["Le Chat"] = "https://chat.mistral.ai/chat",
    };

    public static string NewChatUrl(PanelDef p) => NewChat.GetValueOrDefault(p.Name) ?? p.Url;

    const int MaxQuote = 3000; // long selections are cut

    // Types the question into the site's message box and sends it, like a person would: waits for the box
    // (sites load in stages), inserts the text so the site's editor notices (React textareas and contenteditable
    // editors alike), then presses the send button next to the box, or Enter when there is none.
    // Returns what it did; a signed-out site has no box and is left at its sign-in page.
    const string SendTemplate = """
    (async (text) => {
      const sleep = ms => new Promise(r => setTimeout(r, ms));
      const shown = el => el && el.getClientRects().length > 0 && !el.disabled && el.getAttribute('aria-disabled') !== 'true';
      const editor = () => [...document.querySelectorAll('textarea, [contenteditable="true"], [contenteditable=""], div[role="textbox"]')]
        .filter(shown).sort((a, b) => b.getBoundingClientRect().width - a.getBoundingClientRect().width)[0];
      let ed = null;
      for (let i = 0; i < 80 && !(ed = editor()); i++) await sleep(250);
      if (!ed) return 'no-editor';
      ed.focus();
      if (ed.tagName === 'TEXTAREA') {
        Object.getOwnPropertyDescriptor(HTMLTextAreaElement.prototype, 'value').set.call(ed, text);
        ed.dispatchEvent(new Event('input', { bubbles: true }));
      } else {
        const sel = getSelection(); const range = document.createRange();
        range.selectNodeContents(ed); sel.removeAllRanges(); sel.addRange(range);
        if (!document.execCommand('insertText', false, text) || !ed.innerText.trim()) {
          ed.textContent = text;
          ed.dispatchEvent(new InputEvent('input', { bubbles: true, data: text, inputType: 'insertText' }));
        }
      }
      // the send button: one labelled "send" (whole words), or the submit button of the box's own form;
      // looked for next to the box first, the whole page only on the last try
      const form = ed.closest('form');
      const ups = [1, 2, 3, 4, 5, 6].map(n => { let p = ed; for (let i = 0; i < n && p; i++) p = p.parentElement; return p; });
      const label = b => [b.getAttribute('aria-label'), b.dataset.testid, b.title, b.id].join(' ');
      const isSend = b => /(^|[\s_-])(send|submit|wyślij|prześlij)([\s_-]|$)/i.test(label(b))
        || (form && b.tagName === 'BUTTON' && b.getAttribute('type') !== 'button' && b.closest('form') === form);
      const sendButton = wide => {
        for (const scope of [form, ...ups, wide ? document : null].filter(Boolean)) {
          const b = [...scope.querySelectorAll('button, [role="button"]')].filter(shown).find(isSend);
          if (b) return b;
        }
        return null;
      };
      for (let i = 0; i < 8; i++) { const b = sendButton(i === 7); if (b) { b.click(); return 'sent'; } await sleep(150); }
      for (const type of ['keydown', 'keypress', 'keyup'])
        ed.dispatchEvent(new KeyboardEvent(type, { key: 'Enter', code: 'Enter', keyCode: 13, which: 13, bubbles: true, cancelable: true }));
      return 'enter';
    })(__TEXT__)
    """;

    public static string SendScript(string prompt) => SendTemplate.Replace("__TEXT__", System.Text.Json.JsonSerializer.Serialize(prompt));

    // runs it as a user action (sites accept typing from one) and waits for its answer: sent, enter or no-editor
    public static async Task<string?> SendAsync(Microsoft.Web.WebView2.Core.CoreWebView2 core, string prompt)
    {
        try
        {
            var json = await core.CallDevToolsProtocolMethodAsync("Runtime.evaluate", System.Text.Json.JsonSerializer.Serialize(
                new { expression = SendScript(prompt), awaitPromise = true, returnByValue = true, userGesture = true }));
            using var d = System.Text.Json.JsonDocument.Parse(json);
            return d.RootElement.GetProperty("result").TryGetProperty("value", out var v) && v.ValueKind == System.Text.Json.JsonValueKind.String ? v.GetString() : null;
        }
        // ArgumentException: how WebView2 reports a page that went elsewhere meanwhile (a sign-in redirect); uncaught, it closed Znatch
        catch (Exception ex) when (ex is System.Runtime.InteropServices.COMException or InvalidOperationException or ArgumentException
                                   or System.Text.Json.JsonException or KeyNotFoundException) { return null; } // page gone meanwhile
    }

    // the AI you open most; ties (and a fresh install) go to the first AI on your rail, then ChatGPT
    public static PanelDef Favorite
    {
        get
        {
            var s = Settings.Current;
            var ais = s.ActivePanels.Where(p => p.Group == "AI").ToList();
            if (ais.Count == 0) ais = [.. Settings.BuiltinPanels.Where(p => p.Group == "AI")];
            return ais.OrderByDescending(p => s.AiUses.GetValueOrDefault(p.Name)).First();
        }
    }

    // You count as signed in when the service's own session cookie is in your browser profile.
    // Only the cookie's name is looked at, on this computer; nothing is read out or sent anywhere.
    static readonly (string Name, string Url, string[] Cookies)[] Logins =
    [
        ("ChatGPT", "https://chatgpt.com", ["__Secure-next-auth.session-token", "__Secure-next-auth.session-token.0"]),
        ("Claude", "https://claude.ai", ["sessionKey"]),
        ("Perplexity", "https://www.perplexity.ai", ["__Secure-next-auth.session-token"]),
        ("Gemini", "https://gemini.google.com", ["__Secure-1PSID", "SID"]),
        // shortcut: Copilot is recognised by the Microsoft account cookie on bing.com; refine if Copilot moves it
        ("Copilot", "https://www.bing.com", ["_U"]),
        ("Grok", "https://grok.com", ["sso", "sso-rw"]),
    ];

    // shortcut: DeepSeek and Le Chat keep their sign-in in page storage, not a cookie Znatch can check by name;
    // they count when you have them on your side-panel rail
    static readonly string[] OnRailCounts = ["DeepSeek", "Le Chat"];

    // the AIs you're signed into, the one you use most first
    public static async Task<List<PanelDef>> SignedIn(Func<string, Task<IEnumerable<string>>> cookieNames)
    {
        var found = new List<PanelDef>();
        foreach (var (name, url, cookies) in Logins)
        {
            IEnumerable<string> have;
            try { have = await cookieNames(url); }
            catch (Exception ex) when (ex is System.Runtime.InteropServices.COMException or InvalidOperationException or ArgumentException) { continue; }
            if (have.Any(cookies.Contains)) found.Add(Settings.BuiltinPanels.First(p => p.Name == name));
        }
        found.AddRange(Settings.Current.ActivePanels.Where(p => OnRailCounts.Contains(p.Name)));
        return [.. found.OrderByDescending(p => Settings.Current.AiUses.GetValueOrDefault(p.Name))];
    }

    public static void Count(PanelDef p)
    {
        if (p.Group != "AI") return;
        var uses = Settings.Current.AiUses;
        uses[p.Name] = uses.GetValueOrDefault(p.Name) + 1;
    }

    public static string AboutText(string text, string host)
    {
        text = text.Trim();
        if (text.Length > MaxQuote) text = text[..MaxQuote] + "…";
        return host.Length > 0 ? $"Wyjaśnij ten fragment ze strony {host}:\n\n„{text}”" : $"Wyjaśnij:\n\n„{text}”";
    }

    public static string AboutPage(string url) => $"Streść najważniejsze rzeczy z tej strony: {url}";
    public static string AboutLink(string url) => $"Co jest pod tym linkiem i czy warto go otworzyć? {url}";
    public static string AboutImage(string url) => $"Opisz ten obraz: {url}";

    // what the question is about, for a header: the quoted fragment, or the question itself
    public static string Topic(string prompt)
    {
        var m = System.Text.RegularExpressions.Regex.Match(prompt, "„(.+)”", System.Text.RegularExpressions.RegexOptions.Singleline);
        return Snippet(m.Success ? m.Groups[1].Value : prompt);
    }

    // a short quote for the button, so you see what will be asked
    public static string Snippet(string text)
    {
        var one = string.Join(' ', text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        return one.Length > 28 ? one[..28].TrimEnd() + "…" : one;
    }

    [Conditional("DEBUG")]
    public static void SelfCheck()
    {
        var claude = Settings.BuiltinPanels.First(p => p.Name == "Claude");
        Debug.Assert(NewChatUrl(claude) == "https://claude.ai/new", "a new chat each time");
        Debug.Assert(Topic(AboutText("kot w butach", "a.pl")) == "kot w butach" && Topic("Co to jest?") == "Co to jest?", "header shows the fragment");
        Debug.Assert(SendScript("x").TrimEnd().EndsWith("(\"x\")") && !SendScript("a\"b").Contains("a\"b"), "the question goes in as a JSON string");
        Debug.Assert(AboutText(new string('x', 5000), "a.pl").Length < MaxQuote + 100, "long selections are cut");
        Debug.Assert(Snippet("  jeden\n dwa  ") == "jeden dwa", "snippet is one line");
        var jar = new Dictionary<string, string[]> { ["https://claude.ai"] = ["sessionKey", "x"], ["https://chatgpt.com"] = ["other"] };
        var signed = SignedIn(u => Task.FromResult<IEnumerable<string>>(jar.GetValueOrDefault(u) ?? [])).GetAwaiter().GetResult();
        Debug.Assert(signed.Any(x => x.Name == "Claude") && signed.All(x => x.Name != "ChatGPT"), "signed in where the session cookie is");
    }
}
