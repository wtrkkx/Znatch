using System.IO;

namespace Znatch;

public record Visit(string Url, string Title, int Count, DateTime Last);

// Local only; feeds address completion and Ctrl+H. Never leaves the machine.
public static class History
{
    const int Max = 5000;
    static List<Visit> _items = Store.Load<List<Visit>>("history.json", []);
    static bool _dirty;

    // visit: a real navigation counts; a title change only refreshes title and recency
    public static void Add(string url, string title, bool visit = true)
    {
        if (!url.StartsWith("http")) return;
        int i = _items.FindIndex(v => v.Url == url);
        var count = i < 0 ? 1 : _items[i].Count + (visit ? 1 : 0);
        if (i >= 0) _items.RemoveAt(i);
        _items.Insert(0, new Visit(url, title, count, DateTime.Now));
        if (_items.Count > Max) _items.RemoveRange(Max, _items.Count - Max);
        _dirty = true;
    }

    // visits brought over from another browser: an address already known keeps the higher count
    // and the later date; the newest visits stay first; returns how many addresses were new
    public static int Merge(IEnumerable<Visit> visits)
    {
        var byUrl = _items.ToDictionary(v => v.Url);
        int added = 0;
        foreach (var v in visits)
        {
            if (byUrl.TryGetValue(v.Url, out var have))
                byUrl[v.Url] = have with { Count = Math.Max(have.Count, v.Count), Last = have.Last > v.Last ? have.Last : v.Last };
            else { byUrl[v.Url] = v; added++; }
        }
        _items = [.. byUrl.Values.OrderByDescending(v => v.Last).Take(Max)];
        _dirty = true;
        Flush();
        return added;
    }

    public static IEnumerable<Visit> Recent(string q, int max = 15) =>
        _items.Where(v => q.Length == 0 || Hit(v, q)).Take(max);

    // prefix hits on the address first ("you" → youtube.com), then by frecency: what you open often
    // and recently comes first (frequency of use), a visit's weight halving every week
    public static IEnumerable<Visit> Match(string q, int max = 6) => q.Length == 0 ? [] :
        _items.Where(v => Hit(v, q))
              .OrderByDescending(v => Bare(v.Url).StartsWith(q, StringComparison.OrdinalIgnoreCase))
              .ThenByDescending(Frecency)
              .Take(max);

    public static double Frecency(Visit v) => v.Count * Math.Pow(0.5, (DateTime.Now - v.Last).TotalDays / 7);

    static bool Hit(Visit v, string q) =>
        Bare(v.Url).StartsWith(q, StringComparison.OrdinalIgnoreCase) ||
        v.Title.Contains(q, StringComparison.OrdinalIgnoreCase) ||
        v.Url.Contains(q, StringComparison.OrdinalIgnoreCase);

    static string Bare(string url)
    {
        var s = url[(url.IndexOf("://") + 3)..];
        return s.StartsWith("www.") ? s[4..] : s;
    }

    public static void Flush()
    {
        if (!_dirty) return;
        Store.Save("history.json", _items);
        _dirty = false;
    }

    public static bool Knows(string url) => _items.Any(v => v.Url == url);

    // takes visits out for good: from the file at once, and from the copies made before updates
    // (bringing one back would bring them back too); returns the addresses that went
    public static HashSet<string> Remove(Func<Visit, bool> which)
    {
        var gone = _items.Where(which).Select(v => v.Url).ToHashSet();
        if (gone.Count > 0)
        {
            _items.RemoveAll(v => gone.Contains(v.Url));
            _dirty = true;
            Flush();
        }
        foreach (var copy in Backup.List())
        {
            var file = Path.Combine(copy.Folder, "history.json");
            try
            {
                var old = Store.Load<List<Visit>>(file, []);
                if (old.RemoveAll(v => gone.Contains(v.Url) || which(v)) > 0) Store.Save(file, old);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { } // a copy that can't be read now
        }
        return gone;
    }
}
