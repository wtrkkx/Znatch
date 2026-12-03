using System.Runtime.InteropServices;
using Windows.UI.Notifications;

namespace Znatch;

// A real Windows notification (it stays in the notification centre), under Znatch's own name and icon: the app ID
// is the one on the installer's Start shortcut, which Windows needs to show an unpackaged app's notifications.
public static class WinToast
{
    const string AppId = "Znatch.Browser";

    internal static string Xml(string title, string body) =>
        $"<toast><visual><binding template=\"ToastGeneric\"><text>{Esc(title)}</text><text>{Esc(body)}</text></binding></visual></toast>";

    // the chat's Markdown as plain words: [nazwa](adres) → nazwa (adres), no ** or # left
    internal static string Plain(string md) =>
        System.Text.RegularExpressions.Regex.Replace(
            System.Text.RegularExpressions.Regex.Replace(md, @"\[([^\]\n]+)\]\((https?://[^)\s]+)\)", "$1 ($2)"),
            @"\*\*|__|^#+\s*|`", "", System.Text.RegularExpressions.RegexOptions.Multiline).Trim();

    static string Esc(string s) => System.Security.SecurityElement.Escape(s.Length > 300 ? s[..300] + "…" : s);

    public static void Show(string title, string body)
    {
        if (MainWindow.OnTestScreen) return; // a test run never pops anything on the person's screen
        try
        {
            var xml = new Windows.Data.Xml.Dom.XmlDocument();
            xml.LoadXml(Xml(title, body));
            ToastNotificationManager.CreateToastNotifier(AppId).Show(new ToastNotification(xml));
        }
        // notifications switched off for Znatch, or no Start shortcut (a build run from the project): the toast inside Znatch still shows
        catch (Exception ex) when (ex is COMException or ArgumentException or InvalidOperationException or UnauthorizedAccessException) { }
    }
}
