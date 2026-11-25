namespace Znatch;

public record Bookmark(string Title, string Url);

// Znatch's own bookmarks: added from a tab's menu or brought over from another browser.
// Shown on the start screen. Stored in bookmarks.json next to the other settings.
public static class Bookmarks
{
    static List<Bookmark> _items = Store.Load<List<Bookmark>>("bookmarks.json", []);

    public static IReadOnlyList<Bookmark> All => _items;

    public static bool Contains(string url) => _items.Any(b => b.Url == url);

    // returns how many were new (duplicates by address are skipped)
    public static int Add(IEnumerable<Bookmark> items)
    {
        int added = 0;
        foreach (var b in items)
        {
            if (!(b.Url.StartsWith("http://") || b.Url.StartsWith("https://")) || Contains(b.Url)) continue;
            _items.Add(b with { Title = b.Title.Length > 0 ? b.Title : b.Url });
            added++;
        }
        if (added > 0) Store.Save("bookmarks.json", _items);
        return added;
    }

    public static void Remove(string url)
    {
        if (_items.RemoveAll(b => b.Url == url) > 0) Store.Save("bookmarks.json", _items);
    }
}
