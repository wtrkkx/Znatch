using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace Znatch;

// The shield at the end of the address bar: how much was blocked on this site, and one click to switch
// ads or tracking off for it (or everywhere) without opening Settings.
public partial class MainWindow
{
    void UpdateShield()
    {
        var t = _active;
        bool page = t is { IsStart: false } && t.Host.Length > 0;
        ShieldBtn.Visibility = page ? Visibility.Visible : Visibility.Collapsed;
        if (!page) { ShieldPop.IsOpen = false; return; }
        bool ads = BlocksAds(t!), track = Tracks(t!);
        int n = t!.Blocked;
        ShieldCount.Text = n > 0 ? (n > 99 ? "99+" : n.ToString()) : "";
        ShieldCount.Visibility = n > 0 ? Visibility.Visible : Visibility.Collapsed;
        ShieldGlyph.SetResourceReference(ForegroundProperty, ads || track ? "ZAccent" : "ZMuted");
        ShieldGlyph.Opacity = ads || track ? 1 : 0.55;
        ShieldBtn.ToolTip = !ads && !track ? $"Ochrona wyłączona na {t.Host}"
            : n == 0 ? $"Ochrona włączona na {t.Host}" : $"Zablokowano {n} na {t.Host}";
        if (ShieldPop.IsOpen) FillShield(t);
    }

    void OnShieldClick(object sender, RoutedEventArgs e) => OpenShield();

    void OpenShield()
    {
        if (_active is not { IsStart: false } t || t.Host.Length == 0) return;
        if (ShieldPop.IsOpen) { ShieldPop.IsOpen = false; return; }
        FillShield(t);
        ShieldPop.IsOpen = true;
        var pop = new DoubleAnimation(0.94, 1, TimeSpan.FromMilliseconds(220)) { EasingFunction = new LookEase { Amplitude = 0.4, EasingMode = EasingMode.EaseOut } };
        ShieldScale.BeginAnimation(ScaleTransform.ScaleXProperty, pop);
        ShieldScale.BeginAnimation(ScaleTransform.ScaleYProperty, pop);
        ShieldCard.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(140)));
    }

    bool _filling;

    void FillShield(Tab t)
    {
        _filling = true;
        ShieldHost.Text = t.Host;
        ShieldStats.Text = t.Blocked == 0 && t.CleanedLinks == 0 ? "Nic nie zablokowano na tej stronie"
            : $"Reklamy: {t.BlockedAds} · śledzące: {t.BlockedTrackers}" + (t.CleanedLinks > 0 ? " · adres oczyszczony" : "");
        SiteAds.IsChecked = BlocksAds(t);
        SiteAds.IsEnabled = S.AdBlock;
        SiteTracking.IsChecked = Tracks(t);
        SiteTracking.IsEnabled = S.AntiTracking;
        SiteCookies.IsChecked = PageShield.CookiesOn(t.Host, t.Private);
        SiteCookies.IsEnabled = S.HideCookies;
        AllAds.IsChecked = S.AdBlock;
        AllTracking.IsChecked = S.AntiTracking;
        AllCookies.IsChecked = S.HideCookies;
        ShieldNote.Text = t.Private ? "Karta prywatna: zmiany dla tej strony znikną po jej zamknięciu." : "Zmiany dla tej strony są zapamiętane.";
        _filling = false;
    }

    // a switch in the shield card: the page reloads so the change shows at once
    void OnShieldSwitch(object sender, RoutedEventArgs e)
    {
        if (_filling || _active is not { } t) return;
        if (sender == SiteAds) SetSite(t.Private ? _privAdsOff : S.AdBlockOff, t.Host, SiteAds.IsChecked == true);
        else if (sender == SiteTracking) SetSite(t.Private ? _privTrackingOff : S.TrackingOff, t.Host, SiteTracking.IsChecked == true);
        else if (sender == SiteCookies) SetSite(t.Private ? _privCookiesOff : S.CookiesOff, t.Host, SiteCookies.IsChecked == true);
        else if (sender == AllCookies) S.HideCookies = AllCookies.IsChecked == true;
        else if (sender == AllAds) S.AdBlock = AllAds.IsChecked == true;
        else if (sender == AllTracking) S.AntiTracking = AllTracking.IsChecked == true;
        if (!t.Private || sender == AllAds || sender == AllTracking || sender == AllCookies) S.Save();
        if ((S.AdBlock || S.AntiTracking) && !AdBlock.Loaded) _ = AdBlock.LoadAsync();
        if (S.HideCookies && !Cookies.Loaded) _ = Cookies.LoadAsync();
        if (sender == AllTracking) foreach (var x in _tabs) if (x.View?.CoreWebView2 is { } c) ApplyProfile(x, c);
        UpdateCosmetics();
        t.View?.CoreWebView2?.Reload();
        FillShield(t);
        UpdateShield();
    }

    static void SetSite(HashSet<string> off, string host, bool on)
    {
        if (on) off.Remove(host); else off.Add(host);
    }

    void OnShieldSettings(object sender, RoutedEventArgs e)
    {
        ShieldPop.IsOpen = false;
        OpenSettings("privacy");
    }
}
