using System.IO;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Windows;
using Microsoft.Web.WebView2.Core;

namespace Znatch;

// Command line for a running Znatch, through a named pipe only this Windows user can open:
//   Znatch.exe --cli tabs                 list the tabs
//   Znatch.exe --cli open https://…       open a page
//   Znatch.exe --cli shot C:\x\page.png   screenshot of the page on screen
public static class Cli
{
    public static string Pipe => $"Znatch-cli-{Environment.UserName}-{System.Diagnostics.Process.GetCurrentProcess().SessionId}";

    [DllImport("kernel32.dll")] static extern bool AttachConsole(int pid);

    // client side: returns the exit code (0 ok, 1 error, 2 Znatch isn't running)
    public static int Run(string[] args)
    {
        AttachConsole(-1); // print into the terminal that started us
        try
        {
            using var pipe = new NamedPipeClientStream(".", Pipe, PipeDirection.InOut, PipeOptions.CurrentUserOnly); // only a Znatch of this user
            pipe.Connect(2000);
            var w = new StreamWriter(pipe, leaveOpen: true) { AutoFlush = true }; // the pipe closes once, at the end
            var r = new StreamReader(pipe, leaveOpen: true);
            w.WriteLine(string.Join(" ", args));
            var reply = r.ReadToEnd();
            Console.WriteLine(reply.TrimEnd());
            return reply.StartsWith("błąd") ? 1 : 0;
        }
        catch (TimeoutException)
        {
            Console.WriteLine("Znatch nie jest uruchomiony.");
            return 2;
        }
    }

    // only this user may connect (the default pipe ACL lets everyone read)
    public static NamedPipeServerStream Listen()
    {
        var sec = new PipeSecurity();
        sec.AddAccessRule(new PipeAccessRule(WindowsIdentity.GetCurrent().User!, PipeAccessRights.FullControl, AccessControlType.Allow));
        return NamedPipeServerStreamAcl.Create(Pipe, PipeDirection.InOut, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous, 0, 0, sec);
    }
}

public partial class MainWindow
{
    // ---------- CLI server: one connection at a time, idle on a pipe (no polling) ----------

    async void ServeCli()
    {
        while (IsLoaded)
        {
            try
            {
                using var pipe = Cli.Listen();
                await pipe.WaitForConnectionAsync();
                var r = new StreamReader(pipe, leaveOpen: true);
                var w = new StreamWriter(pipe, leaveOpen: true) { AutoFlush = true };
                var line = (await r.ReadLineAsync())?.Trim() ?? "";
                string reply;
                try { reply = await CliCommand(line); }
                catch (Exception ex) when (ex is not OutOfMemoryException) { reply = "błąd: " + ex.Message; }
                await w.WriteAsync(reply);
            }
            // the other side went away, or another Znatch holds the pipe: try again a moment later
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { await Task.Delay(500); }
        }
    }

    async Task<string> CliCommand(string line)
    {
        var (cmd, arg) = line.IndexOf(' ') is var i and > 0 ? (line[..i], line[(i + 1)..].Trim()) : (line, "");
        switch (cmd)
        {
            case "tabs":
                return string.Join("\n", _tabs.Where(t => !t.Private && !t.Closing).Select(t =>
                    $"{(t == _active ? "*" : " ")} {t.Id}  {SpaceById(t.Space)?.Name,-12} {t.Title}  {t.Url}"));
            case "open":
                if (!Uri.TryCreate(arg, UriKind.Absolute, out var u) || u.Scheme is not ("http" or "https")) return "błąd: podaj adres http(s)";
                Open(u.AbsoluteUri);
                Activate();
                return "otwarto";
            case "shot":
                if (_active?.View?.CoreWebView2 is not { } c || _active.Private) return "błąd: na ekranie nie ma zwykłej strony";
                if (!Path.IsPathFullyQualified(arg) || !arg.EndsWith(".png", StringComparison.OrdinalIgnoreCase)) return "błąd: podaj pełną ścieżkę pliku .png";
                await using (var f = File.Create(arg)) await c.CapturePreviewAsync(CoreWebView2CapturePreviewImageFormat.Png, f);
                return "zapisano " + arg;
        }
        return "błąd: znane polecenia to tabs, open <adres>, shot <plik.png>";
    }

    // ---------- kiosk: Znatch.exe --kiosk https://… : one page, full screen, no browser around it ----------

    public static string? KioskUrl
    {
        get
        {
            var a = Environment.GetCommandLineArgs();
            int i = Array.IndexOf(a, "--kiosk");
            return i >= 0 && i + 1 < a.Length && Uri.TryCreate(a[i + 1], UriKind.Absolute, out var u) && u.Scheme is "http" or "https" ? u.AbsoluteUri : null;
        }
    }

    bool Kiosk => _kiosk != null;
    string? _kiosk;

    void StartKiosk(string url)
    {
        _kiosk = url;
        _sleeper.Stop(); // the one page never sleeps, and nothing is saved
        Open(url);
        // after the window has finished showing: changing its chrome while it's being created crashes WPF
        Dispatcher.InvokeAsync(() => { _userFull = true; SetFullscreen(true); Topmost = true; }, System.Windows.Threading.DispatcherPriority.ContextIdle);
    }

    // ---------- tests run on the other monitor (--smoke, or ZNATCH_SCREEN=2): the main one stays yours ----------

    internal static bool OnTestScreen => Environment.GetCommandLineArgs().Contains("--smoke") || Environment.GetEnvironmentVariable("ZNATCH_SCREEN") == "2";

    [StructLayout(LayoutKind.Sequential)] struct MonRect { public int L, T, R, B; }
    [StructLayout(LayoutKind.Sequential)] struct MonInfo { public int Size; public MonRect Monitor, Work; public int Flags; }
    delegate bool MonEnum(IntPtr h, IntPtr dc, ref MonRect r, IntPtr data);
    [DllImport("user32.dll")] static extern bool EnumDisplayMonitors(IntPtr dc, IntPtr clip, MonEnum cb, IntPtr data);
    [DllImport("user32.dll")] static extern bool GetMonitorInfo(IntPtr h, ref MonInfo mi);
    [DllImport("user32.dll")] static extern IntPtr MonitorFromWindow(IntPtr hwnd, int flags);
    [DllImport("user32.dll")] static extern bool SetWindowPos(IntPtr h, IntPtr after, int x, int y, int cx, int cy, uint flags);

    // the work area of the first monitor that isn't the main one, in screen pixels
    static (int L, int T, int R, int B)? OtherMonitor()
    {
        (int, int, int, int)? found = null;
        EnumDisplayMonitors(IntPtr.Zero, IntPtr.Zero, (IntPtr h, IntPtr dc, ref MonRect r, IntPtr d) =>
        {
            var mi = new MonInfo { Size = Marshal.SizeOf<MonInfo>() };
            if (found == null && GetMonitorInfo(h, ref mi) && (mi.Flags & 1) == 0) found = (mi.Work.L, mi.Work.T, mi.Work.R, mi.Work.B);
            return true;
        }, IntPtr.Zero);
        return found;
    }

    // the whole monitor a window is on, in screen pixels (the kiosk test compares against it)
    internal static (int Width, int Height) MonitorSize(IntPtr hwnd)
    {
        var mi = new MonInfo { Size = Marshal.SizeOf<MonInfo>() };
        return GetMonitorInfo(MonitorFromWindow(hwnd, 2), ref mi) ? (mi.Monitor.R - mi.Monitor.L, mi.Monitor.B - mi.Monitor.T) : (0, 0);
    }

    // before the first paint: onto the other monitor, at most its size (no second monitor: stays where it is)
    void MoveToTestScreen()
    {
        if (!OnTestScreen || OtherMonitor() is not { } m) return;
        var hwnd = new System.Windows.Interop.WindowInteropHelper(this).Handle;
        int w = Math.Min(1280, m.R - m.L - 40), h = Math.Min(800, m.B - m.T - 40);
        SetWindowPos(hwnd, IntPtr.Zero, m.L + 20, m.T + 20, w, h, 0x0014); // SWP_NOZORDER | SWP_NOACTIVATE
    }
}
