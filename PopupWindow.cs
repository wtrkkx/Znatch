using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;

namespace Znatch;

// A page's own pop-up, e.g. "Continue with Google" or "Sign in with Apple", shown like Search's page preview:
// a floating card over the dimmed browser instead of a new tab. It stays attached to the page that opened it
// (window.opener), so the sign-in result reaches that page; a tab or a plain navigation would cut that link and
// the site reports a failed login. It closes itself when the site is done; Esc or × closes it too.
// A page that turns out to be more than a sign-in (Gmail after the login) moves to a tab: Ctrl+Enter or the button.
public sealed class PopupWindow : FloatingCard
{
    readonly Action<string>? _openInTab;
    static MainWindow? Main => Application.Current.MainWindow as MainWindow;
    CoreWebView2Deferral? _deferral;

    // sign-in services that open pop-ups; others are recognised by a pop-up size in window.open
    static readonly string[] AuthHosts =
    [
        "accounts.google.com", "appleid.apple.com", "login.microsoftonline.com", "login.live.com",
        "github.com", "www.facebook.com", "discord.com", "api.twitter.com", "x.com", "id.atlassian.com",
    ];

    // sizedOnly: for a page whose other new windows become real tabs that keep window.opener. There an address alone
    // says nothing: an ordinary link to accounts.google.com ("Zaloguj się" on Gmail's page) is just a new tab
    public static bool IsPopup(CoreWebView2NewWindowRequestedEventArgs e, bool sizedOnly = false)
    {
        var f = e.WindowFeatures;
        if (f.HasSize || f.HasPosition) return true; // window.open(url, name, "width=…,height=…")
        if (sizedOnly) return false;
        if (!Uri.TryCreate(e.Uri, UriKind.Absolute, out var u) || !AuthHosts.Contains(u.Host, StringComparer.OrdinalIgnoreCase)) return false;
        var path = u.AbsolutePath;
        return u.Host.StartsWith("accounts.") || u.Host.StartsWith("appleid.") || u.Host.StartsWith("login.")
               || path.Contains("oauth", StringComparison.OrdinalIgnoreCase) || path.Contains("signin", StringComparison.OrdinalIgnoreCase)
               || path.Contains("login", StringComparison.OrdinalIgnoreCase) || path.Contains("authorize", StringComparison.OrdinalIgnoreCase);
    }

    internal CoreWebView2? Core => View.CoreWebView2; // for the smoke test

    static double W(CoreWebView2NewWindowRequestedEventArgs r) => r.WindowFeatures.HasSize ? Math.Clamp(r.WindowFeatures.Width + 20, 400, 900) : 520;
    static double H(CoreWebView2NewWindowRequestedEventArgs r) => r.WindowFeatures.HasSize ? Math.Clamp(r.WindowFeatures.Height + 70, 460, 900) : 680;

    // the pop-up must live in the opener's environment and profile (WebView2 refuses anything else):
    // profile = a "fresh" space's own profile, inPrivate = a private tab's throwaway one
    // openInTab: how the opener makes a tab (its own space, private, Tor); null = an ordinary new tab
    public PopupWindow(Window owner, Task<CoreWebView2Environment> env, CoreWebView2NewWindowRequestedEventArgs req,
                       string? profile = null, bool inPrivate = false, Action<string>? openInTab = null)
        : base(owner, W(req), H(req), "\uE72E")
    {
        _openInTab = openInTab;
        SetHeader("Logowanie…", req.Uri);
        AddAction("Otwórz w karcie", "Ctrl+Enter", KeepAsTab);
        PreviewKeyDown += (_, k) =>
        {
            if (IsKeepKey(k)) { KeepAsTab(); k.Handled = true; }
            else if (!k.Handled && Main?.CardKey(this, k) == true) k.Handled = true;
        };
        _deferral = req.GetDeferral();
        req.Handled = true;

        Loaded += async (_, _) =>
        {
            try
            {
                var e = await env;
                if (profile == null && !inPrivate) await View.EnsureCoreWebView2Async(e);
                else
                {
                    var o = e.CreateCoreWebView2ControllerOptions();
                    if (inPrivate) o.IsInPrivateModeEnabled = true;
                    if (profile != null) o.ProfileName = profile;
                    await View.EnsureCoreWebView2Async(e, o);
                }
                if (IsClosing) return;
                PageReady();
                var core = View.CoreWebView2;
                Follow(core, "Logowanie…");
                core.WindowCloseRequested += (_, _) => CloseAnimated(); // the site finished signing in
                core.NewWindowRequested += (_, n) =>
                {
                    if (!n.IsUserInitiated) { n.Handled = true; return; } // nothing opens by itself
                    if (IsPopup(n, sizedOnly: true)) { new PopupWindow(this, env, n, profile, inPrivate, openInTab).Show(); return; } // "Continue with Google" in a site's own login
                    n.Handled = true;
                    LinkToTab(core, n.Uri);
                };
                await PageShield.Attach(core, e, inPrivate); // the same protection as the tab it came from
                if (IsClosing) return;
                req.NewWindow = core;
            }
            catch (Exception) { Close(); return; } // the opener went away meanwhile
            Finish();
            View.Focus();
        };
        Closed += (_, _) => Finish();
    }

    static bool IsWeb(string? url) => Uri.TryCreate(url, UriKind.Absolute, out var u) && u.Scheme is "http" or "https";

    void ToTab(string url)
    {
        if (_openInTab != null) _openInTab(url); else Main?.OpenTab(url);
    }

    // a link to a new tab (in a mail, say): the tab shows at once and the card steps aside, unless a sign-in is
    // still going on here (the page behind waits for it): then the tab waits behind the card
    async void LinkToTab(CoreWebView2 core, string url)
    {
        if (!IsWeb(url)) return;
        bool signingIn = Uri.TryCreate(core.Source, UriKind.Absolute, out var here) && AuthHosts.Contains(here.Host, StringComparer.OrdinalIgnoreCase);
        try { signingIn |= await core.ExecuteScriptAsync("!!window.opener") == "true"; }
        catch (Exception ex) when (ex is System.Runtime.InteropServices.COMException or InvalidOperationException or ObjectDisposedException) { } // closed meanwhile
        if (!signingIn && !IsClosing) Close();
        ToTab(url);
    }

    internal void KeepAsTab()
    {
        if (View.CoreWebView2?.Source is not { } url || !IsWeb(url)) return; // nothing loaded yet
        Close();
        ToTab(url);
    }

    void Finish()
    {
        _deferral?.Complete();
        _deferral = null;
    }
}
