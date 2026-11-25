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
public sealed class PopupWindow : FloatingCard
{
    CoreWebView2Deferral? _deferral;

    // sign-in services that open pop-ups; others are recognised by a pop-up size in window.open
    static readonly string[] AuthHosts =
    [
        "accounts.google.com", "appleid.apple.com", "login.microsoftonline.com", "login.live.com",
        "github.com", "www.facebook.com", "discord.com", "api.twitter.com", "x.com", "id.atlassian.com",
    ];

    public static bool IsPopup(CoreWebView2NewWindowRequestedEventArgs e)
    {
        var f = e.WindowFeatures;
        if (f.HasSize || f.HasPosition) return true; // window.open(url, name, "width=…,height=…")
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
    public PopupWindow(Window owner, Task<CoreWebView2Environment> env, CoreWebView2NewWindowRequestedEventArgs req,
                       string? profile = null, bool inPrivate = false)
        : base(owner, W(req), H(req), "\uE72E")
    {
        SetHeader("Logowanie…", req.Uri);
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
                core.NewWindowRequested += (_, n) => n.Handled = true;   // no pop-ups from the pop-up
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

    void Finish()
    {
        _deferral?.Complete();
        _deferral = null;
    }
}
