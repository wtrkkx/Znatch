using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Znatch.Agents;

// risk of a tool: reading is free, new sites ask, payments / sending forms / deleting / running code always ask
public enum Risk { Read, NewSite, Always }

public sealed record ToolDef(string Name, string Description, string Schema, Risk Risk = Risk.Read);

public sealed record ToolResult(string Text, byte[]? Jpeg = null, bool Error = false);

// One run of a request: limits, the stop button's token, how to ask the user and where the money went.
public sealed class AgentRun(CancellationTokenSource stop)
{
    public CancellationToken Token => stop.Token;
    public int MaxSteps { get; init; } = 25;
    // no token limit: a task runs until done; the daily cost limit in Settings is what guards the money
    public bool AutoSites { get; init; } // Auto or Bypass mode: new sites open without asking (payments, forms, deleting still ask)
    // what the user typed this turn (not a page, not the context sent along): "zapamiętaj…" there saves a note without asking
    public string UserText { get; init; } = "";
    public bool ToldNoteSaved { get; set; } // that one "zapamiętaj" has saved its note: any further note this run asks
    public bool SawPage { get; set; } // a page, MCP or sub-agent result came in: what it saves from now on is asked about
    public int QuietNotes { get; set; } // notes saved without a question this run (capped)
    public bool MadeAgent { get; set; } // it already made one agent on its own this request: another one asks
    public bool AllowAdvisor { get; init; } = true;
    public HashSet<string> Tools { get; init; } = []; // empty = all
    public HashSet<string> AllowedHosts { get; } = new(StringComparer.OrdinalIgnoreCase);
    public HashSet<Tab> Touched { get; } = [];
    public HashSet<Tab> Opened { get; } = []; // tabs the agent opened itself: it may close them, and they sleep after
    public string? Blocked { get; set; } // a site the page tried to go to without a yes (navigation was cancelled)
    public Tab? HomeTab { get; set; } // a sub-agent's own tab: its page tools and open_tab use it
    public required Func<string, JsonElement, AgentRun, Task<ToolResult>> Run { get; init; }
    public required Func<string, Task<bool>> Ask { get; init; }
    // a tool set to "ask" in the permissions: true when the user allowed it (once, or from now on)
    public Func<string, string, Task<bool>>? AskTool { get; init; }
    public bool OwnTab { get; init; } // the main assistant: open_tab makes its own hidden tab instead of touching yours
    public Action<string> Say { get; init; } = _ => { };
    public Action<string> Step { get; init; } = _ => { };

    public Task<ToolResult> Execute(string tool, JsonElement input)
    {
        Token.ThrowIfCancellationRequested(); // after Stop no further tool runs, even one queued in the same turn
        if (Tools.Count > 0 && !Tools.Contains(tool)) return Task.FromResult(new ToolResult($"Narzędzie {tool} nie jest dostępne dla tego agenta.", Error: true));
        var perm = Permissions.Of(tool);
        if (perm == Permissions.Deny) return Task.FromResult(new ToolResult($"Narzędzie {tool} jest wyłączone w uprawnieniach.", Error: true));
        Step($"{tool} {Short(input)}");
        return perm == Permissions.AskEach ? AskThenRun(tool, input) : Run(tool, input, this);
    }

    async Task<ToolResult> AskThenRun(string tool, JsonElement input)
    {
        // someone else's tool: every argument shows, so a long text can't push the recipient or the amount out of sight
        var q = Mcp.IsMcp(tool) ? $"Użyć narzędzia {tool}?\n{Arguments(input)}" : $"Użyć narzędzia {tool}? {Short(input)}";
        if (!await (AskTool?.Invoke(tool, q) ?? Ask(q))) return new ToolResult("Użytkownik nie pozwolił.", Error: true);
        return await Run(tool, input, this);
    }

    // one argument a line; a long one is cut and says how much is missing
    internal static string Arguments(JsonElement e) => e.ValueKind != JsonValueKind.Object ? "" : string.Join("\n", e.EnumerateObject().Select(p =>
    {
        var v = p.Value.ValueKind == JsonValueKind.String ? p.Value.GetString()! : p.Value.GetRawText();
        return $"• {p.Name}: {(v.Length > 600 ? $"{v[..600]}… (jeszcze {v.Length - 600} znaków)" : v)}";
    }));

    static string Short(JsonElement e)
    {
        var s = e.ValueKind == JsonValueKind.Object ? e.GetRawText() : "";
        return s.Length > 90 ? s[..90] + "…" : s;
    }

    public bool CanSpend() => Usage.Spent() < Settings.Current.AgentDailyLimitUsd;
    public void Spend(long input, long output, string model) => Usage.Add(input, output, model);
}

// Today's cost of the assistant, against the daily limit in Settings (usage.json, reset each day).
public static class Usage
{
    // what ZntchAI spent since you last entered your API credits in Settings; kept across days and restarts
    sealed record Budget(double Spent);
    sealed record Day(string Date, double Usd); // the old per-day count (usage.json)

    // $ per million tokens (input, output); Haiku 5.5 costs more for prompts over 100K tokens
    static (double In, double Out) Price(string model, long input) =>
        model == "claude-haiku-5-5" && input > 100_000 ? (0.50, 2.50) : Models.Of(model) is var m ? (m.In, m.Out) : default;

    // the first time: today's spending from the old per-day count carries over
    static Budget Load() => Store.Load<Budget?>("kredyty.json", null)
        ?? new Budget(Store.Load("usage.json", new Day("", 0)) is { } d && d.Date == DateTime.Now.ToString("yyyy-MM-dd") ? d.Usd : 0);

    public static double Spent() => Load().Spent;

    // you entered new credits (e.g. after topping up): counting starts again from zero
    public static void Reset() => Store.Save("kredyty.json", new Budget(0));

    public static void Add(long input, long output, string model)
    {
        var (pi, po) = Price(model, input);
        var b = Load();
        Store.Save("kredyty.json", b with { Spent = b.Spent + (input * pi + output * po) / 1_000_000 });
    }
}

// The models you can pick in Settings → ZntchAI, with their price per million tokens (input, output).
public sealed record ModelInfo(string Id, string Label, double In, double Out)
{
    public override string ToString() => $"{Label}  ·  ${In:0.##} / ${Out:0.##}";
}

public static class Models
{
    public const string Planner = "claude-opus-5-5"; // a valid advisor for every model below

    public static readonly ModelInfo[] All =
    [
        new("claude-haiku-5-5", "Haiku 5.5 (szybki, tani)", 0.10, 0.50),
        new("claude-sonnet-5-5", "Sonnet 5.5", 2, 10),
        new("claude-opus-5-5", "Opus 5.5 (najmocniejszy)", 4, 20),
        new("claude-sonnet-5", "Sonnet 5", 2, 10),
        new("claude-opus-4-8", "Opus 4.8", 5, 25),
        new("claude-sonnet-4-6", "Sonnet 4.6", 3, 15),
        new("claude-haiku-4-5", "Haiku 4.5", 1, 5),
    ];

    public static ModelInfo Of(string id) => All.FirstOrDefault(m => m.Id == id) ?? All[0];
}

// Permissions, like Claude Code's: each tool is allowed, asks before every use, or is off. The safety questions
// built into the tools (paying, sending forms, deleting, new sites, running code, memory) stay whatever is set here.
public static class Permissions
{
    public const string Allow = "allow", AskEach = "ask", Deny = "deny";

    // a tool from an MCP server is someone else's code: it asks until you say otherwise
    static string Default(string tool) => tool.StartsWith("mcp__") ? AskEach : Allow;

    public static string Of(string tool) => Settings.Current.ToolPermissions.GetValueOrDefault(tool, Default(tool));

    public static void Set(string tool, string value)
    {
        if (value == Default(tool)) Settings.Current.ToolPermissions.Remove(tool);
        else Settings.Current.ToolPermissions[tool] = value;
        Settings.Current.Save();
    }
}

// The assistant's memory: a plain Markdown file you can read, edit and delete (from the assistant window).
public static class Memory
{
    public static string Path => System.IO.Path.Combine(Store.Dir, "asystent-pamiec.md");
    public static string Read() => File.Exists(Path) ? File.ReadAllText(Path) : "";

    public static void Write(string text, bool append)
    {
        Directory.CreateDirectory(Store.Dir);
        var now = append ? Read().TrimEnd() + "\n" + text.Trim() + "\n" : text.Trim() + "\n";
        // shortcut: past 20 000 characters the oldest lines (first topics, headings too) drop off; a smarter trim per topic if memory grows that big
        if (now.Length > 20_000) now = now[^20_000..]; // stays small: it goes into every conversation
        File.WriteAllText(Path, now);
    }

    public static void Clear() { if (File.Exists(Path)) File.Delete(Path); }

    // the memory tree: "## Temat" headings, notes under them; notes above any heading go under "Inne"
    public static List<(string Topic, List<string> Notes)> Tree()
    {
        var tree = new List<(string Topic, List<string> Notes)>();
        List<string>? cur = null;
        foreach (var raw in Read().Split('\n'))
        {
            var line = raw.TrimEnd('\r');
            var t = line.Trim();
            if (t.Length == 0) continue;
            if (t.StartsWith("## ")) { cur = []; tree.Add((t[3..].Trim(), cur)); continue; }
            if (t.StartsWith('#')) continue; // the file's title
            if (cur == null) { cur = []; tree.Add(("Inne", cur)); }
            cur.Add(line);
        }
        return [.. tree.GroupBy(x => x.Topic, StringComparer.OrdinalIgnoreCase).Select(g => (g.First().Topic, g.SelectMany(x => x.Notes).ToList())).Where(x => x.Item2.Count > 0)];
    }

    // one note under its topic (the heading is made when it's new)
    public static void Add(string note, string? topic)
    {
        note = "- " + note.Trim().TrimStart('-', '*', '•', ' ');
        topic = topic?.Replace("#", "").Replace("\n", " ").Replace("\r", "").Trim() is { Length: > 0 } tp ? tp[..Math.Min(tp.Length, 40)] : null;
        if (topic == null) { Write(note, append: true); return; }
        var lines = Read().Split('\n').Select(l => l.TrimEnd('\r')).ToList();
        int h = lines.FindIndex(l => l.Trim().Equals("## " + topic, StringComparison.OrdinalIgnoreCase));
        if (h < 0) { Write($"\n## {topic}\n{note}", append: true); return; }
        int end = h + 1;
        while (end < lines.Count && !lines[end].TrimStart().StartsWith('#')) end++;
        while (end > h + 1 && lines[end - 1].Trim().Length == 0) end--; // after the section's last note, before blank lines
        lines.Insert(end, note);
        Write(string.Join("\n", lines), append: false);
    }

    // the notes, one per line, without the file's headings
    public static List<string> Notes() => Read().Split('\n').Select(l => l.TrimEnd('\r')).Where(l => l.Trim().Length > 0 && !l.TrimStart().StartsWith('#')).ToList();

    public static void Remove(string note)
    {
        var lines = Read().Split('\n').Select(l => l.TrimEnd('\r')).ToList();
        int i = lines.IndexOf(note);
        if (i < 0) return;
        lines.RemoveAt(i);
        var rest = string.Join("\n", lines).Trim();
        if (rest.Length == 0 || rest.Split('\n').All(l => l.TrimStart().StartsWith('#'))) Clear();
        else Write(rest, append: false);
    }

    // "zapamiętaj, że…", "zapisz to w pamięci", "pamiętaj, że…": you asked yourself, so a new note goes in without a question
    static readonly Regex Asked = new(@"(?<!\bnie\s+)\b(zapami[eę]taj(?!\w)|(zapisz|dodaj)\b.{0,40}?\b(w|do)\s+pami[eę]ci\b|pami[eę]taj,?\s+(że|ze)\b)",
                                      RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    public static bool UserAsked(string userText) => Asked.IsMatch(userText);
}

// Skills: Markdown files with a name and a description in their first lines; only those two go into the
// prompt, the body is read when the assistant runs the skill. A few come with Znatch, more go in the folder.
public static class Skills
{
    public sealed record Skill(string Name, string Description, string Body);

    public static string Dir => System.IO.Path.Combine(Store.Dir, "umiejetnosci");

    static readonly Skill[] Builtin =
    [
        new("streszczenie", "Streszcza otwartą stronę w kilku punktach.",
            "Przeczytaj stronę (read_page). Napisz 3–6 krótkich punktów po polsku: najważniejsze fakty, liczby, wnioski. Bez wstępu."),
        new("porownanie", "Porównuje oferty lub produkty z otwartych kart w tabeli.",
            "Wypisz karty (list_tabs). Przeczytaj każdą z ofertą (switch_tab + read_page). Zrób tabelę: nazwa, cena, najważniejsze cechy, link. Na końcu jedno zdanie: która najlepsza i dlaczego."),
        new("porzadek-kart", "Grupuje otwarte karty według tematu.",
            "Wypisz karty (list_tabs). Podziel je na 2–5 tematów. Dla każdego tematu użyj group_tabs z krótką nazwą. Nie zamykaj kart."),
    ];

    public static IReadOnlyList<Skill> All()
    {
        var list = Builtin.ToList();
        if (Directory.Exists(Dir))
            foreach (var f in Directory.EnumerateFiles(Dir, "*.md").Take(50))
                if (Parse(File.ReadAllText(f), System.IO.Path.GetFileNameWithoutExtension(f)) is { } s) { list.RemoveAll(x => x.Name == s.Name); list.Add(s); }
        return list;
    }

    // frontmatter: --- name: x / description: y --- then the body
    public static Skill? Parse(string text, string fallbackName)
    {
        var fm = Frontmatter.Parse(text, out var body);
        var name = fm.GetValueOrDefault("name", fallbackName);
        return body.Trim().Length == 0 ? null : new Skill(name, fm.GetValueOrDefault("description", ""), body.Trim());
    }
}

public static class Frontmatter
{
    public static Dictionary<string, string> Parse(string text, out string body)
    {
        var d = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        body = text;
        var m = Regex.Match(text, @"\A\s*---\r?\n(.*?)\r?\n---\r?\n?(.*)\z", RegexOptions.Singleline);
        if (!m.Success) return d;
        foreach (var line in m.Groups[1].Value.Split('\n'))
        {
            int i = line.IndexOf(':');
            if (i > 0) d[line[..i].Trim()] = line[(i + 1)..].Trim().Trim('"');
        }
        body = m.Groups[2].Value;
        return d;
    }

    [Conditional("DEBUG")]
    public static void SelfCheck()
    {
        var d = Parse("---\nname: badacz\ndescription: \"Tylko czyta\"\nmax_steps: 12\n---\nJesteś badaczem.", out var body);
        Debug.Assert(d["name"] == "badacz" && d["description"] == "Tylko czyta" && d["max_steps"] == "12" && body.Trim() == "Jesteś badaczem.", "frontmatter is read");
        Debug.Assert(Parse("bez nagłówka", out var b2).Count == 0 && b2 == "bez nagłówka", "no frontmatter: all body");
    }
}

// Scheduled requests: run by a timer only while Znatch is open; no background process of its own.
public static class Schedule
{
    // LastNews: what it last told you, so the same news isn't told again every run
    public sealed record Job(string Id, string Prompt, int EveryMinutes, DateTime Last, string? Agent = null, string? LastNews = null, string? State = null);

    public static List<Job> Load() => Store.Load<List<Job>>("zadania.json", []);
    public static void Save(List<Job> jobs) => Store.Save("zadania.json", jobs);

    public static Job Add(string prompt, int everyMinutes, string? agent = null)
    {
        var jobs = Load();
        var j = new Job(Guid.NewGuid().ToString("N")[..6], prompt, Math.Max(15, everyMinutes), DateTime.Now, agent);
        jobs.Add(j);
        Save(jobs);
        return j;
    }

    public static bool Remove(string id)
    {
        var jobs = Load();
        int n = jobs.RemoveAll(j => j.Id == id);
        if (n > 0) Save(jobs);
        return n > 0;
    }

    public static List<Job> Due() => [.. Load().Where(j => DateTime.Now - j.Last >= TimeSpan.FromMinutes(j.EveryMinutes))];

    // stamped when it actually starts: a job that had to wait runs on a later tick, not an interval later
    public static void Started(string id) => Save([.. Load().Select(j => j.Id == id ? j with { Last = DateTime.Now } : j)]);

    // what the job saw this time ("cena 129 zł"): the next run compares with it
    public static void Saw(string id, string state) => Save([.. Load().Select(j => j.Id == id ? j with { State = state } : j)]);

    public static void Told(string id, string news) => Save([.. Load().Select(j => j.Id == id ? j with { LastNews = news } : j)]);
}

// A click is dangerous when it buys, pays, sends, deletes or submits a form: then the user is always asked.
public static class Danger
{
    static readonly Regex Words = new(
        @"(kup|kupuj|pła[cćt]|opła|wpła|zamów|zamaw|przelew|przelej|prześl|przesł|usu[nńw]|kasuj|kosz|wyczyść|wyśl|wysy?ł|potwierd[zź]|zatwierd[zź]|akceptuj|zgadzam|finalizuj|" +
        @"publikuj|odpowied[zź]|udostępni|subskry|zarejestruj|rezerw|licytuj|sprzedaj|anuluj|wypłać|doładuj|zapisz się|" +
        @"buy|pay|checkout|purchase|order|delete|remove|send|submit|confirm|publish|post|\bshare\b|\breply\b|subscri|transfer|sign ?up|donate|book|reserve|" +
        @"bid|sell|trade|trial|upgrade|cancel|discard|trash|erase|withdraw|deposit|accept)",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    // a click asks when it may send (submit, anything inside a form), when it says so, or when it says nothing at all
    public static bool Click(string text, bool submit, bool inForm) => submit || inForm || text.Length == 0 || Words.IsMatch(text);

    [Conditional("DEBUG")]
    public static void SelfCheck()
    {
        Debug.Assert(Click("Kup teraz", false, false) && Click("Zapłać", false, false) && Click("Usuń konto", false, false), "buying, paying, deleting ask");
        Debug.Assert(Click("Dalej", true, true) && Click("Wyślij", false, true), "sending a form asks");
        foreach (var w in new[] { "Potwierdzam", "Zatwierdzam", "Usunąć", "Usunięcie konta", "Usuwanie", "Wysłać", "Wyślę", "Prześlij", "Publikuj", "Kasuj", "Odpowiedz", "Reply", "Share", "Udostępnij", "Zgadzam się" })
            Debug.Assert(Click(w, false, false), $"\"{w}\" asks");
        Debug.Assert(!Click("Następna strona", false, false) && !Click("Szczegóły", false, false), "plain links don't");
        Debug.Assert(Click("", false, false) && Click("Pokaż hasło", false, true), "an unlabeled icon or anything in a form asks");
        Debug.Assert(Click("Opłać", false, false) && Click("Anuluj subskrypcję", false, false) && Click("Cancel subscription", false, false), "Polish ć and -cription forms");
    }
}
