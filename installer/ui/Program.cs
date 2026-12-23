using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Windows;

namespace ZnatchSetup;

static class Program
{
    public static string T(string pl, string en) => CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "pl" ? pl : en;

    [STAThread]
    static int Main(string[] args)
    {
        bool Has(string a) => args.Contains(a, StringComparer.OrdinalIgnoreCase);
        var log = Path.Combine(Path.GetTempPath(), Engine.Name + "-instalacja.log");

        if (!Engine.HasPayload && !Has("--copy"))
        {
            // the uninstaller sits in the folder it removes: a copy of it does the work
            var copy = Path.Combine(Path.GetTempPath(), Engine.Name + "-Odinstaluj.exe");
            try { File.Copy(Assembly.GetExecutingAssembly().Location, copy, true); }
            catch (IOException) { return 0; } // it's open already
            using var p = Process.Start(new ProcessStartInfo(copy, "--copy") { UseShellExecute = true });
            return 0;
        }

        using var one = new Mutex(true, "Local\\" + Engine.Name + "-Setup", out var first);
        if (!first) return 5;

        // no window at all, for scripts: everything goes straight to the inner installer
        var pass = string.Join(" ", args.Where(a => !a.Equals("/SILENT", StringComparison.OrdinalIgnoreCase) && !a.Equals("/VERYSILENT", StringComparison.OrdinalIgnoreCase))
                                        .Select(a => a.Contains(" ") ? $"\"{a}\"" : a));
        if (Has("/VERYSILENT")) return Engine.InstallAsync(pass, log).GetAwaiter().GetResult();

        var app = new Application { ShutdownMode = ShutdownMode.OnMainWindowClose };
        var mode = !Engine.HasPayload ? SetupWindow.Modes.Uninstall : Has("/SILENT") ? SetupWindow.Modes.Update : SetupWindow.Modes.Install;
        var w = new SetupWindow(mode, pass, log);
        app.Run(w);
        return w.Code;
    }
}
