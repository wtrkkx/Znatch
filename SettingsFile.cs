using System.Diagnostics;
using System.IO;
using System.Text.Json;

namespace Znatch;

// Settings and bookmarks in one file you choose: a copy for later or for another computer.
// Folders of unpacked extensions and the space you were in stay out: they belong to this computer.
public static class SettingsFile
{
    public sealed record Pack(int Version, Settings Settings, List<Bookmark> Bookmarks);

    static readonly HashSet<string> Local = [nameof(Settings.ExtensionFolders), nameof(Settings.Space), nameof(Settings.McpServers)];

    public static void Export(string path) => File.WriteAllText(path, Text(Settings.Current, Bookmarks.All));

    // connectors stay out: their address or command can hold a key ("?api_key=…", "--token …")
    static string Text(Settings s, IEnumerable<Bookmark> marks)
    {
        var pack = JsonSerializer.SerializeToNode(new Pack(1, s, [.. marks]))!;
        foreach (var name in Local) pack["Settings"]!.AsObject().Remove(name);
        return pack.ToJsonString(new JsonSerializerOptions { WriteIndented = true });
    }

    // throws JsonException / IOException for a file that isn't a Znatch copy; nothing changes then
    public static void Import(string path)
    {
        var pack = JsonSerializer.Deserialize<Pack>(File.ReadAllText(path));
        if (pack?.Settings is not { } s || pack.Version != 1 || s.Spaces is not { Count: > 0 }) throw new JsonException("not a Znatch settings file");
        // spaces made here after the copy stay (their tabs, bookmarks and logins would be lost otherwise)
        s.Spaces.AddRange(Settings.Current.Spaces.Where(l => s.Spaces.All(x => x?.Id != l.Id)));
        s.Spaces.RemoveAll(x => x?.Id == null || x.Name == null || x.Glyph == null);
        foreach (var k in s.ToolPermissions.Keys.Where(k => k.StartsWith("mcp__")).ToList()) s.ToolPermissions.Remove(k); // connectors stay this computer's
        foreach (var (k, v) in Settings.Current.ToolPermissions.Where(p => p.Key.StartsWith("mcp__"))) s.ToolPermissions[k] = v;
        Apply(s, Settings.Current);
        Settings.Current.Save();
        Bookmarks.Add((pack.Bookmarks ?? []).Where(b => b?.Url != null && b.Title != null));
    }

    static void Apply(Settings from, Settings to)
    {
        foreach (var p in typeof(Settings).GetProperties().Where(p => p.CanWrite && p.CanRead && !Local.Contains(p.Name)))
            if (p.GetValue(from) is { } v) p.SetValue(to, v); // a null in the file keeps what's here
    }

    [Conditional("DEBUG")]
    public static void SelfCheck()
    {
        var a = new Settings { Theme = "ocean", Space = "x" };
        var b = new Settings { Theme = "czern", Space = "y" };
        Apply(a, b);
        Debug.Assert(b.Theme == "ocean" && b.Space == "y", "import takes the settings but keeps this computer's own");
        a.McpServers.Add(new("x", Url: "https://x/?api_key=tajne"));
        Debug.Assert(!Text(a, []).Contains("tajne") && Text(a, []).Contains("ocean"), "a connector's address (it can hold a key) isn't exported");
        a.Keys = null!;
        Apply(a, b);
        Debug.Assert(b.Keys != null, "a null in the file changes nothing");
    }
}
