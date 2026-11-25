using System.Diagnostics;
using System.IO;
using System.Text.Json;
using Microsoft.Data.Sqlite;

namespace Znatch;

public record BrowserSource(string Name, bool Firefox, string ProfileDir);

// Brings bookmarks and history over from other browsers on this computer. Both are plain,
// unencrypted files of the user's own profile; nothing is written back and passwords are never touched.
// Browsers keep their databases locked while running, so they are read from a temporary copy.
public static class BrowserImport
{
    // ZNATCH_IMPORT_ROOT points tests at fake profiles instead of the real AppData folders
    static string Local => Environment.GetEnvironmentVariable("ZNATCH_IMPORT_ROOT")
        ?? Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
    static string Roaming => Environment.GetEnvironmentVariable("ZNATCH_IMPORT_ROOT")
        ?? Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);

    // the "User Data" folder: profiles live in Default and Profile 1, Profile 2…
    static readonly (string Name, Func<string> Dir)[] Chromium =
    [
        ("Google Chrome", () => Path.Combine(Local, @"Google\Chrome\User Data")),
        ("Microsoft Edge", () => Path.Combine(Local, @"Microsoft\Edge\User Data")),
        ("Brave", () => Path.Combine(Local, @"BraveSoftware\Brave-Browser\User Data")),
        ("Vivaldi", () => Path.Combine(Local, @"Vivaldi\User Data")),
    ];

    // Opera keeps its profile in the folder itself or in Default, depending on the version
    static readonly (string Name, Func<string> Dir)[] Opera =
    [
        ("Opera", () => Path.Combine(Roaming, @"Opera Software\Opera Stable")),
        ("Opera GX", () => Path.Combine(Roaming, @"Opera Software\Opera GX Stable")),
    ];

    static readonly (string Name, Func<string> Dir)[] Gecko =
    [
        ("Firefox", () => Path.Combine(Roaming, @"Mozilla\Firefox\Profiles")),
        ("Waterfox", () => Path.Combine(Roaming, @"Waterfox\Profiles")),
    ];

    static bool IsChromiumProfile(string d) =>
        File.Exists(Path.Combine(d, "History")) || File.Exists(Path.Combine(d, "Bookmarks"));

    static DateTime LastUsed(string d, params string[] files) =>
        files.Select(f => Path.Combine(d, f)).Where(File.Exists).Select(File.GetLastWriteTimeUtc)
            .DefaultIfEmpty(DateTime.MinValue).Max();

    public static List<BrowserSource> Detect()
    {
        var found = new List<BrowserSource>();
        foreach (var (name, dir) in Chromium)
        {
            var root = dir();
            if (!Directory.Exists(root)) continue;
            // the profile that was used last
            var profile = Directory.GetDirectories(root)
                .Where(p => Path.GetFileName(p) is var n && (n == "Default" || n.StartsWith("Profile ")))
                .Where(IsChromiumProfile)
                .OrderByDescending(p => LastUsed(p, "History", "Bookmarks"))
                .FirstOrDefault();
            if (profile != null) found.Add(new(name, false, profile));
        }
        foreach (var (name, dir) in Opera)
        {
            var d = dir();
            if (!IsChromiumProfile(d) && IsChromiumProfile(Path.Combine(d, "Default"))) d = Path.Combine(d, "Default");
            if (IsChromiumProfile(d)) found.Add(new(name, false, d));
        }
        foreach (var (name, dir) in Gecko)
        {
            var root = dir();
            if (!Directory.Exists(root)) continue;
            var profile = Directory.GetDirectories(root)
                .Where(p => File.Exists(Path.Combine(p, "places.sqlite")))
                .OrderByDescending(p => File.GetLastWriteTimeUtc(Path.Combine(p, "places.sqlite")))
                .FirstOrDefault();
            if (profile != null) found.Add(new(name, true, profile));
        }
        return found;
    }

    public record Result(int Bookmarks, int History, string? Error);
    public record Data(List<Bookmark> Bookmarks, List<Visit> History, string? Error);

    // reading is slow file and database work: safe on a background thread (touches no shared state)
    public static Data Read(BrowserSource s) => s.Firefox ? ReadGecko(s.ProfileDir) : ReadChromium(s.ProfileDir);

    // merging into Znatch's own lists: on the UI thread, which owns them
    public static Result Apply(Data data) =>
        new(Znatch.Bookmarks.Add(data.Bookmarks), Znatch.History.Merge(data.History), data.Error);

    public static bool Expected(Exception ex) =>
        ex is IOException or SqliteException or JsonException or UnauthorizedAccessException
            or InvalidOperationException or ArgumentException or OverflowException or FormatException;

    // read off the UI thread, merge on it; a locked, missing or corrupt profile becomes an error message
    public static async Task<Result> ImportAsync(BrowserSource s)
    {
        try { return Apply(await Task.Run(() => Read(s))); }
        catch (Exception ex) when (Expected(ex)) { return new(0, 0, ex.Message); }
    }

    const int MaxHistory = 3000;

    // a broken timestamp in someone's database must not stop the whole import
    static DateTime When(Func<DateTime> convert)
    {
        try { return convert(); }
        catch (ArgumentOutOfRangeException) { return DateTime.Now.AddDays(-30); }
    }

    static int Count(SqliteDataReader r, int i) => r.IsDBNull(i) ? 1 : (int)Math.Clamp(r.GetInt64(i), 1, int.MaxValue);

    static Data ReadChromium(string dir)
    {
        var marks = new List<Bookmark>();
        var file = Path.Combine(dir, "Bookmarks");
        if (File.Exists(file))
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(file));
            if (doc.RootElement.TryGetProperty("roots", out var roots) && roots.ValueKind == JsonValueKind.Object)
                foreach (var root in roots.EnumerateObject())
                    if (root.Value.ValueKind == JsonValueKind.Object) Walk(root.Value, marks);
        }
        var visits = new List<Visit>();
        string? error = null;
        if (File.Exists(Path.Combine(dir, "History")))
            try
            {
                WithCopy(Path.Combine(dir, "History"), db =>
                {
                    visits.Clear(); // a retried copy starts over
                    using var cmd = db.CreateCommand();
                    cmd.CommandText = $"SELECT url, title, visit_count, last_visit_time FROM urls WHERE hidden = 0 ORDER BY last_visit_time DESC LIMIT {MaxHistory}";
                    using var r = cmd.ExecuteReader();
                    while (r.Read())
                    {
                        if (r.IsDBNull(0)) continue;
                        // Chromium time: microseconds since 1601-01-01 (the Windows file-time epoch)
                        long t = r.IsDBNull(3) ? 0 : r.GetInt64(3);
                        var when = t > 0 ? When(() => DateTime.FromFileTimeUtc(checked(t * 10)).ToLocalTime()) : DateTime.Now.AddDays(-30);
                        AddVisit(visits, r.GetString(0), r.IsDBNull(1) ? "" : r.GetString(1), Count(r, 2), when);
                    }
                });
            }
            // bookmarks already read are kept; only the history is reported as failed
            catch (Exception ex) when (Expected(ex)) { visits.Clear(); error = ex.Message; }
        return new(marks, visits, error);
    }

    static void Walk(JsonElement node, List<Bookmark> into)
    {
        if (node.ValueKind != JsonValueKind.Object) return;
        if (node.TryGetProperty("type", out var type) && type.ValueKind == JsonValueKind.String && type.GetString() == "url"
            && node.TryGetProperty("url", out var url) && url.ValueKind == JsonValueKind.String)
            into.Add(new(node.TryGetProperty("name", out var n) && n.ValueKind == JsonValueKind.String ? n.GetString() ?? "" : "", url.GetString() ?? ""));
        if (node.TryGetProperty("children", out var kids) && kids.ValueKind == JsonValueKind.Array)
            foreach (var k in kids.EnumerateArray()) Walk(k, into);
    }

    static Data ReadGecko(string dir)
    {
        var marks = new List<Bookmark>();
        var visits = new List<Visit>();
        WithCopy(Path.Combine(dir, "places.sqlite"), db =>
        {
            marks.Clear(); visits.Clear(); // a retried copy starts over
            using (var cmd = db.CreateCommand())
            {
                cmd.CommandText = "SELECT b.title, p.url FROM moz_bookmarks b JOIN moz_places p ON p.id = b.fk WHERE b.type = 1";
                using var r = cmd.ExecuteReader();
                while (r.Read())
                    if (!r.IsDBNull(1)) marks.Add(new(r.IsDBNull(0) ? "" : r.GetString(0), r.GetString(1)));
            }
            using (var cmd = db.CreateCommand())
            {
                cmd.CommandText = $"SELECT url, title, visit_count, last_visit_date FROM moz_places WHERE visit_count > 0 AND hidden = 0 ORDER BY last_visit_date DESC LIMIT {MaxHistory}";
                using var r = cmd.ExecuteReader();
                while (r.Read())
                {
                    if (r.IsDBNull(0)) continue;
                    // Gecko time: microseconds since 1970
                    long t = r.IsDBNull(3) ? 0 : r.GetInt64(3);
                    var when = t > 0 ? When(() => DateTimeOffset.FromUnixTimeMilliseconds(t / 1000).LocalDateTime) : DateTime.Now.AddDays(-30);
                    AddVisit(visits, r.GetString(0), r.IsDBNull(1) ? "" : r.GetString(1), Count(r, 2), when);
                }
            }
        });
        return new(marks, visits, null);
    }

    static void AddVisit(List<Visit> into, string url, string title, int count, DateTime when)
    {
        if (url.StartsWith("http://") || url.StartsWith("https://"))
            into.Add(new(url, title.Length > 0 ? title : url, Math.Max(1, count), when));
    }

    // Reads a browser database from a private copy: the original may be locked by the running browser
    // and must never be modified. The -wal file is copied too, so the latest visits are included.
    // A copy taken while the browser writes can come out torn, so it is retried a couple of times.
    static void WithCopy(string path, Action<SqliteConnection> read)
    {
        for (int attempt = 1; ; attempt++)
        {
            var tmp = Path.Combine(Path.GetTempPath(), "znatch-import-" + Guid.NewGuid().ToString("N"));
            try
            {
                CopyShared(path, tmp);
                if (File.Exists(path + "-wal")) CopyShared(path + "-wal", tmp + "-wal");
                using var db = new SqliteConnection($"Data Source={tmp};Pooling=False");
                db.Open();
                read(db);
                return;
            }
            catch (SqliteException) when (attempt < 3) { }
            finally
            {
                foreach (var f in new[] { tmp, tmp + "-wal", tmp + "-shm", tmp + "-journal" })
                    try { File.Delete(f); } catch (IOException) { } // temp copy, left for the OS to clean if busy
            }
        }
    }

    // SQLite's lock bytes sit at 1 GiB; a running browser holds a Windows lock on them, so reading
    // a database bigger than that fails right there. SQLite never stores data in them: copy zeros.
    const long LockStart = 0x40000000, LockLength = 512;

    static void CopyShared(string from, string to)
    {
        using var src = new FileStream(from, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using var dst = File.Create(to);
        if (src.Length <= LockStart) { src.CopyTo(dst); return; }
        CopyBytes(src, dst, LockStart);
        dst.Write(new byte[LockLength]);
        src.Position = LockStart + LockLength;
        src.CopyTo(dst);
    }

    static void CopyBytes(Stream src, Stream dst, long count)
    {
        var buf = new byte[81920];
        while (count > 0)
        {
            int n = src.Read(buf, 0, (int)Math.Min(buf.Length, count));
            if (n == 0) break;
            dst.Write(buf, 0, n);
            count -= n;
        }
    }

    [Conditional("DEBUG")]
    public static void SelfCheck()
    {
        var marks = new List<Bookmark>();
        using var doc = JsonDocument.Parse("""{"type":"folder","children":[{"type":"url","name":"A","url":"https://a.test/"},{"type":"folder","children":[{"type":"url","name":"B","url":"https://b.test/"}]},{"type":"url","name":5,"url":null}]}""");
        Walk(doc.RootElement, marks);
        Debug.Assert(marks.Count == 2 && marks[1].Url == "https://b.test/", "bookmark tree walk");
        Debug.Assert(When(() => DateTime.FromFileTimeUtc(-5)) < DateTime.Now, "broken timestamp falls back");
    }
}
