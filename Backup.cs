using System.Diagnostics;
using System.IO;

namespace Znatch;

// Before a new version first touches your data, a copy of it is kept (settings, spaces, bookmarks, session,
// history). Settings → Kopia ustawień can bring one back. The last 5 copies stay.
public static class Backup
{
    static readonly string[] Files = ["settings.json", "bookmarks.json", "session.json", "history.json", "asystent-pamiec.md", "zadania.json"];
    static bool _restored; // this start brought a copy back: its older version isn't an update
    public static string Dir => Path.Combine(Store.Dir, "kopie");
    public static string Version => typeof(Backup).Assembly.GetName().Version?.ToString(3) ?? "0";

    public sealed record Copy(string Folder, string Name, DateTime At);

    // at start: a version different from the one that last ran → copy what that version left behind
    public static void BeforeUpdate()
    {
        var s = Settings.Current;
        if (s.LastVersion == Version) return;
        if (s.LastVersion.Length > 0 && !_restored) Make($"przed {Version} (z {s.LastVersion})");
        s.LastVersion = Version;
        s.Save();
    }

    public static string? Make(string label, bool prune = true)
    {
        var present = Files.Where(f => File.Exists(Path.Combine(Store.Dir, f))).ToList();
        if (present.Count == 0) return null;
        var folder = Path.Combine(Dir, $"{DateTime.Now:yyyy-MM-dd_HHmmss_fff}");
        Directory.CreateDirectory(folder);
        foreach (var f in present)
        {
            try { File.Copy(Path.Combine(Store.Dir, f), Path.Combine(folder, f), true); }
            catch (IOException) { } // history.db may be open; the rest still counts
        }
        File.WriteAllText(Path.Combine(folder, "opis.txt"), label);
        if (prune) foreach (var old in List().Skip(5)) Directory.Delete(old.Folder, true);
        return folder;
    }

    public static List<Copy> List() => !Directory.Exists(Dir) ? [] :
        [.. Directory.EnumerateDirectories(Dir)
            .Select(d => new Copy(d, File.Exists(Path.Combine(d, "opis.txt")) ? File.ReadAllText(Path.Combine(d, "opis.txt")) : Path.GetFileName(d), Directory.GetCreationTime(d)))
            .OrderByDescending(c => c.At)];

    static string Pending => Path.Combine(Store.Dir, "przywroc.txt");

    // asks for a copy to come back on the next start: this run would write its session and settings over it
    public static void Restore(Copy c) => File.WriteAllText(Pending, c.Folder);

    // first thing at start, before anything reads the files
    public static void ApplyPending()
    {
        if (!File.Exists(Pending)) return;
        var folder = File.ReadAllText(Pending).Trim();
        File.Delete(Pending);
        if (!Directory.Exists(folder) || Path.GetDirectoryName(Path.GetFullPath(folder)) != Path.GetFullPath(Dir)) return;
        Make("przed przywróceniem kopii", prune: false); // a way back from the way back (the copy being restored stays)
        foreach (var f in Directory.EnumerateFiles(folder).Where(f => Files.Contains(Path.GetFileName(f))))
            File.Copy(f, Path.Combine(Store.Dir, Path.GetFileName(f)), true);
        _restored = true;
    }

    [Conditional("DEBUG")]
    public static void SelfCheck() => Debug.Assert(Version.Count(ch => ch == '.') == 2, "version is x.y.z");
}
