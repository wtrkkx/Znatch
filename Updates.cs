using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text.Json;

namespace Znatch;

// New versions come from Znatch's own GitHub page (Releases). Once a day it asks for the newest one; nothing is
// downloaded or installed until you press the button in Settings. The installer must come from that page over https and
// match the SHA-256 GitHub lists for it.
// shortcut: hash and file come from the same place, so this catches a broken download, not a stolen GitHub account;
// sign the installer when Znatch gets a certificate.
public static class Updates
{
    public const string Repo = "wtrkkx/Znatch", Page = "https://github.com/" + Repo;
    const long MaxSize = 400L << 20;

    public sealed record Release(Version Version, string Url, string Sha256, long Size)
    {
        public string File => $"Znatch-Setup-{Version}.exe";
    }

    public static Release? Found { get; private set; } // newer than this one, not installed yet
    public static event Action? Changed;

    // only the copy put here by the installer updates itself: not a build from the project, not a test run
    public static bool Installed => !MainWindow.OnTestScreen && File.Exists(Path.Combine(AppContext.BaseDirectory, "unins000.exe"));

    static readonly HttpClient Http = Make();
    static HttpClient Make()
    {
        var c = new HttpClient { Timeout = TimeSpan.FromMinutes(15) };
        c.DefaultRequestHeaders.UserAgent.ParseAdd("Znatch"); // GitHub refuses requests without one
        return c;
    }

    // GitHub's answer → the installer in it, or null when it isn't exactly what our releases look like
    public static Release? Parse(string json)
    {
        try
        {
            using var d = JsonDocument.Parse(json);
            var r = d.RootElement;
            if (r.GetProperty("draft").GetBoolean() || r.GetProperty("prerelease").GetBoolean()) return null;
            if (r.GetProperty("tag_name").GetString() is not { } tag || !tag.StartsWith('v') || !Version.TryParse(tag[1..], out var v)
                || v.Build < 0 || v.Revision >= 0 || "v" + v != tag) return null; // vX.Y.Z
            var name = $"Znatch-Setup-{v}.exe";
            foreach (var a in r.GetProperty("assets").EnumerateArray())
            {
                if (a.GetProperty("name").GetString() != name) continue;
                var url = a.GetProperty("browser_download_url").GetString();
                var sum = a.GetProperty("digest").GetString();
                var size = a.GetProperty("size").GetInt64();
                if (url != $"{Page}/releases/download/{tag}/{name}" || size is <= 0 or > MaxSize) return null;
                if (sum?.StartsWith("sha256:") != true || sum.Length != 71 || !sum[7..].All(char.IsAsciiHexDigit)) return null;
                return new Release(v, url, sum[7..].ToLowerInvariant(), size);
            }
            return null;
        }
        catch (Exception ex) when (ex is JsonException or KeyNotFoundException or InvalidOperationException or FormatException) { return null; }
    }

    public static bool Newer(Release r) => Version.TryParse(Backup.Version, out var mine) && r.Version > mine;

    // what the check found, in words for Settings
    public static async Task<string> CheckAsync()
    {
        Settings.Current.UpdateCheckedAt = DateTime.Now;
        Settings.Current.Save();
        try
        {
            using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(20));
            using var res = await Http.GetAsync($"https://api.github.com/repos/{Repo}/releases/latest", limit.Token);
            if (!res.IsSuccessStatusCode) return $"GitHub nie odpowiedział jak trzeba ({(int)res.StatusCode}). Spróbuj później.";
            if (Parse(await res.Content.ReadAsStringAsync(limit.Token)) is not { } r) return "Nie rozpoznaję wydania na GitHubie, nic nie zmieniam.";
            Found = Newer(r) ? r : null;
            Changed?.Invoke();
            return Found == null ? "Masz najnowszą wersję." : $"Jest nowa wersja: {r.Version}.";
        }
        catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException or IOException) { return "Nie udało się połączyć z GitHubem."; }
    }

    // once a day, quietly
    public static async Task DailyAsync()
    {
        if (!Settings.Current.UpdateCheck || !Installed || DateTime.Now - Settings.Current.UpdateCheckedAt is { TotalHours: >= 0 and < 20 }) return;
        await CheckAsync();
    }

    // downloads the installer and checks it; null = it isn't the file GitHub listed (and it's gone from the disk)
    public static async Task<string?> DownloadAsync(Release r, Action<double> progress)
    {
        var dir = Path.Combine(Store.Dir, "aktualizacja");
        if (Directory.Exists(dir)) Directory.Delete(dir, true); // leftovers of the previous one
        Directory.CreateDirectory(dir);
        var path = Path.Combine(dir, r.File);
        using (var res = await Http.GetAsync(r.Url, HttpCompletionOption.ResponseHeadersRead))
        {
            res.EnsureSuccessStatusCode();
            await using var from = await res.Content.ReadAsStreamAsync();
            await using var to = File.Create(path);
            var buf = new byte[1 << 17];
            long done = 0;
            for (int n; (n = await from.ReadAsync(buf)) > 0;)
            {
                if ((done += n) > r.Size) break; // longer than listed: the check below refuses it
                await to.WriteAsync(buf.AsMemory(0, n));
                progress((double)done / r.Size);
            }
        }
        if (await Matches(path, r.Sha256)) return path;
        File.Delete(path);
        return null;
    }

    internal static async Task<bool> Matches(string path, string sha256)
    {
        await using var f = File.OpenRead(path);
        return Convert.ToHexStringLower(await SHA256.HashDataAsync(f)) == sha256;
    }

    // the installer waits for this Znatch to end, replaces it and starts the new one (Znatch.iss: /ZNATCHPID)
    public static bool Install(string path)
    {
        bool mine = AppContext.BaseDirectory.StartsWith(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), StringComparison.OrdinalIgnoreCase);
        try
        {
            using var p = Process.Start(new ProcessStartInfo(path, $"/SILENT /SUPPRESSMSGBOXES /NORESTART {(mine ? "/CURRENTUSER" : "/ALLUSERS")} /ZNATCHPID={Environment.ProcessId}") { UseShellExecute = true });
            return p != null;
        }
        catch (System.ComponentModel.Win32Exception) { return false; } // the admin prompt was declined, or an antivirus holds the file
    }

    [Conditional("DEBUG")]
    public static void SelfCheck()
    {
        static string Json(string tag = "v9.1.2", string? url = null, string sum = "sha256:" + "ab12cd34ab12cd34ab12cd34ab12cd34ab12cd34ab12cd34ab12cd34ab12cd34", string pre = "false") =>
            $$"""{"tag_name":"{{tag}}","draft":false,"prerelease":{{pre}},"assets":[{"name":"inne.txt"},{"name":"Znatch-Setup-9.1.2.exe","size":1000,"digest":"{{sum}}","browser_download_url":"{{url ?? Page + "/releases/download/v9.1.2/Znatch-Setup-9.1.2.exe"}}"}]}""";
        Debug.Assert(Parse(Json()) is { Size: 1000 } ok && ok.Version == new Version(9, 1, 2) && Newer(ok), "our release is recognised and newer");
        Debug.Assert(!Newer(new Release(new Version(0, 1, 0), "", "", 1)) && !Newer(new Release(Version.Parse(Backup.Version), "", "", 1)), "older or the same isn't an update");
        Debug.Assert(new Version(0, 12, 0) > new Version(0, 9, 32), "0.12 is newer than 0.9.32");
        Debug.Assert(Parse(Json(url: "https://evil.example/Znatch-Setup-9.1.2.exe")) == null && Parse(Json(url: "http://github.com/wtrkkx/Znatch/releases/download/v9.1.2/Znatch-Setup-9.1.2.exe")) == null, "only from our page, over https");
        Debug.Assert(Parse(Json(sum: "")) == null && Parse(Json(sum: "sha256:zz")) == null && Parse(Json(tag: "v9.1")) == null && Parse(Json(tag: "v9.1.3")) == null && Parse(Json(pre: "true")) == null, "no hash, odd or test versions: refused");
        Debug.Assert(Parse("{}") == null && Parse("<html>") == null && Parse("[]") == null, "not a release: refused");
    }
}
