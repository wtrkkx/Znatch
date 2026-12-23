using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using Microsoft.Win32;

namespace ZnatchSetup;

// What happens behind the window. The files, shortcuts and registry entries are still put in place by Inno Setup
// (Znatch.iss), run invisibly: it replaces and removes them reliably. This starts it and hears how far it is.
static class Engine
{
#if TESTINSTALL
    public const string Name = "ZnatchTest", AppId = "{B4E5B0E2-6C1F-4E7A-9F3D-2A7C0E9D1FEE}_is1"; // a test never touches the real Znatch
#else
    public const string Name = "Znatch", AppId = "{B4E5B0E2-6C1F-4E7A-9F3D-2A7C0E9D1F11}_is1";
#endif
    const string UninstallKey = @"Software\Microsoft\Windows\CurrentVersion\Uninstall\" + AppId;

    public static readonly Version Mine = Trim(Assembly.GetExecutingAssembly().GetName().Version);
    public static bool HasPayload => Assembly.GetExecutingAssembly().GetManifestResourceNames().Contains("payload");
    public static string DataDir => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Znatch");

    // where Znatch.iss puts a new install
    public static string NewDir => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", Name);

    static Version Trim(Version v) => new(v.Major, v.Minor, Math.Max(0, v.Build));

    public sealed class Install
    {
        public string Dir = "";
        public Version Version = new(0, 0, 0);
        public bool AllUsers;
        public string Exe => Path.Combine(Dir, "Znatch.exe");
    }

    // the Znatch that's on this computer now, if any
    public static Install? Current()
    {
        foreach (var all in new[] { false, true })
        {
            using var root = RegistryKey.OpenBaseKey(all ? RegistryHive.LocalMachine : RegistryHive.CurrentUser, RegistryView.Registry64);
            using var k = root.OpenSubKey(UninstallKey);
            if (k?.GetValue("InstallLocation") is not string { Length: > 0 } dir || !File.Exists(Path.Combine(dir, "Znatch.exe"))) continue;
            return new Install { Dir = dir, AllUsers = all, Version = Version.TryParse(k.GetValue("DisplayVersion") as string, out var v) ? Trim(v) : new Version(0, 0, 0) };
        }
        return null;
    }

    // Znatch draws pages with Microsoft's WebView2: Windows 11 has it, an older Windows 10 may not
    public static bool HasWebView2()
    {
        const string client = @"Microsoft\EdgeUpdate\Clients\{F3017226-FE2A-4295-8BDF-00C3A9A7E4C5}";
        return new[] { @"HKEY_LOCAL_MACHINE\SOFTWARE\WOW6432Node\" + client, @"HKEY_CURRENT_USER\Software\" + client }
            .Any(k => Registry.GetValue(k, "pv", null) is string { Length: > 0 } v && v != "0.0.0.0");
    }

    static Process[] Running(Install at) => Process.GetProcessesByName("Znatch").Where(p =>
    {
        try { return string.Equals(p.MainModule?.FileName, at.Exe, StringComparison.OrdinalIgnoreCase); }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException) { return false; } // ended meanwhile, or not ours
    }).ToArray();

    public static bool IsRunning(Install? at) => at != null && Running(at).Length > 0;

    // asks Znatch to close, as its own × does, so it saves the open tabs; never kills it
    public static async Task<bool> CloseAsync(Install? at)
    {
        if (at == null) return true;
        foreach (var p in Running(at)) p.CloseMainWindow();
        for (int i = 0; i < 80 && IsRunning(at); i++) await Task.Delay(250);
        return !IsRunning(at);
    }

    // unpacks the inner installer into a folder of its own, runs it unseen and returns its exit code (0 = installed)
    public static async Task<int> InstallAsync(string arguments, string log)
    {
        var dir = Path.Combine(Path.GetTempPath(), "Znatch-Setup-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var exe = Path.Combine(dir, "Znatch-core.exe");
            using (var from = Assembly.GetExecutingAssembly().GetManifestResourceStream("payload")!)
            using (var to = File.Create(exe)) await from.CopyToAsync(to, 1 << 20);
            return await RunAsync(exe, $"/VERYSILENT /SUPPRESSMSGBOXES /NORESTART /LOG=\"{log}\" {arguments}");
        }
        finally
        {
            try { Directory.Delete(dir, true); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { } // an antivirus still reads it: Windows clears Temp
        }
    }

    public static async Task<bool> UninstallAsync(Install at)
    {
        await RunAsync(Path.Combine(at.Dir, "unins000.exe"), "/VERYSILENT /SUPPRESSMSGBOXES /NORESTART");
        for (int i = 0; i < 120 && Current() != null; i++) await Task.Delay(250); // it goes on in a copy of itself
        return Current() == null;
    }

    static Task<int> RunAsync(string exe, string arguments) => Task.Run(() =>
    {
        using var p = Process.Start(new ProcessStartInfo(exe, arguments) { UseShellExecute = true })!;
        p.WaitForExit();
        return p.ExitCode;
    });

    public static void Open(string what)
    {
        try { Process.Start(new ProcessStartInfo(what) { UseShellExecute = true })?.Dispose(); }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or FileNotFoundException) { }
    }
}
