using System.Diagnostics;

namespace Znatch;

// Space: the space it belongs to; null = every space (imported bookmarks, older ones)
public record Bookmark(string Title, string Url, string? Space = null);

// Znatch's own bookmarks: dragged from a tab into the sidebar, added from a tab's menu or brought over from
// another browser. Each space has its own, plus the shared ones. Stored in bookmarks.json next to the settings.
public static class Bookmarks
{
    static List<Bookmark> _items = Store.Load<List<Bookmark>>("bookmarks.json", []);

    public static event Action? Changed;

    public static IReadOnlyList<Bookmark> All => _items;

    public static IEnumerable<Bookmark> ForSpace(string space) => _items.Where(b => b.Space == null || b.Space == space);

    public static bool Contains(string url, string? space = null) =>
        _items.Any(b => b.Url == url && (space == null || b.Space == null || b.Space == space));

    // returns how many were new (the same address in the same space is skipped)
    public static int Add(IEnumerable<Bookmark> items)
    {
        int added = 0;
        foreach (var b in items)
        {
            if (!(b.Url.StartsWith("http://") || b.Url.StartsWith("https://")) || _items.Any(x => x.Url == b.Url && (x.Space == b.Space || x.Space == null))) continue;
            _items.Add(b with { Title = b.Title.Length > 0 ? b.Title : b.Url });
            added++;
        }
        if (added > 0) Save();
        return added;
    }

    // space null: from everywhere; otherwise only that space's copy and the shared one
    public static void Remove(string url, string? space = null)
    {
        if (_items.RemoveAll(b => b.Url == url && (space == null || b.Space == null || b.Space == space)) > 0) Save();
    }

    // a removed space's bookmarks go to the space that took its tabs
    public static void MoveSpace(string from, string to)
    {
        bool any = false;
        for (int i = 0; i < _items.Count; i++)
            if (_items[i].Space == from) { _items[i] = _items[i] with { Space = to }; any = true; }
        if (any) Save();
    }

    static void Save()
    {
        Store.Save("bookmarks.json", _items);
        Changed?.Invoke();
    }

    [Conditional("DEBUG")]
    public static void SelfCheck()
    {
        var a = new Bookmark("A", "https://a.test/", "s1");
        Debug.Assert(a with { Space = null } != a, "space is part of a bookmark");
    }
}
