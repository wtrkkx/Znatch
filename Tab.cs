using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Windows.Media;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;

namespace Znatch;

public sealed class Tab : INotifyPropertyChanged
{
    string _url = "", _title = "";
    WebView2? _view;
    ImageSource? _icon;
    bool _pinned, _shown;

    public string Url
    {
        get => _url;
        set { if (Set(ref _url, value)) { On(nameof(Host)); On(nameof(Letter)); On(nameof(IsStart)); } }
    }
    public string Title { get => _title; set => Set(ref _title, value); }
    public bool Pinned { get => _pinned; set => Set(ref _pinned, value); }
    public bool Private { get; init; }
    // which space the tab lives in; new tabs go to the one you're in
    public static string CurrentSpace { get; set; } = "main";
    public string Space { get; set; } = CurrentSpace;
    // routed through a running Tor (separate engine, nothing kept); always private
    public bool Tor { get; init; }
    // a new tab that hasn't gone anywhere yet: shows the start screen, costs no WebView
    public bool IsStart => _url.Length == 0;

    // on screen (active tab, or the other half of split view)
    public bool IsShown { get => _shown; set => Set(ref _shown, value); }

    bool _loading, _closing;
    // page is loading: the glyph gets a spinner (feedback well under 400 ms)
    public bool Loading { get => _loading; set => Set(ref _loading, value); }
    // closed, playing its exit animation; no longer part of the session
    public bool Closing { get => _closing; set => Set(ref _closing, value); }

    // null = asleep: restored or discarded tab that costs no RAM until clicked
    public WebView2? View { get => _view; set { Set(ref _view, value); On(nameof(Asleep)); } }
    public bool Asleep => _view == null;

    public ImageSource? Icon { get => _icon; set { Set(ref _icon, value); On(nameof(HasIcon)); } }
    public System.Windows.Media.Imaging.BitmapSource? RawIcon { get; set; } // as the site sent it; Icon is the themed copy
    public bool HasIcon => _icon != null;

    public string Host =>
        Uri.TryCreate(_url, UriKind.Absolute, out var u) && u.Host.Length > 0
            ? (u.Host.StartsWith("www.") ? u.Host[4..] : u.Host) : "";
    public string Letter => Host.Length > 0 ? char.ToUpperInvariant(Host[0]).ToString() : "•";

    // a page's window.open waiting for this tab's WebView2 to exist
    public (CoreWebView2NewWindowRequestedEventArgs Req, CoreWebView2Deferral Deferral)? Pending { get; set; }

    public string NavHost { get; set; } = ""; // host of the top-level navigation in progress
    public bool Picking { get; set; } // Ctrl+Shift+H picker running: only then may the page report a hidden element
    public bool Capturing { get; set; } // screenshot overlay running: only then may the page report an area
    public DateTime PickingAt { get; set; } // when the hide picker started (its permission expires)
    public DateTime LastPeek { get; set; } // previews a page asks for are limited to one a second
    public string? DarkScript { get; set; } // id of the injected "dark site" script, replaced when the list changes

    // Ctrl held: the number that Ctrl+1…9 jumps to, shown over the tab
    string? _badge;
    public string? Badge { get => _badge; set { if (Set(ref _badge, value)) On(nameof(HasBadge)); } }
    public bool HasBadge => _badge != null;

    // tabs on the left as icons only: every tab draws like a pinned tile
    public bool Tiny => Settings.Current.IconsOnly && !Settings.Current.TopTabs;
    public void Relayout() => On(nameof(Tiny));
    int _ads, _trackers;
    public int BlockedAds { get => _ads; set { if (Set(ref _ads, value)) On(nameof(Blocked)); } }
    public int BlockedTrackers { get => _trackers; set { if (Set(ref _trackers, value)) On(nameof(Blocked)); } }
    public int Blocked => _ads + _trackers;
    public int CleanedLinks { get; set; } // addresses that lost their tracking tags on this page
    public string? CleanedTo { get; set; } // the cleaned address being loaded now
    public DateTime LastActive { get; set; } = DateTime.Now;
    public bool Suspended { get; set; }

    public event PropertyChangedEventHandler? PropertyChanged;
    void On(string n) => PropertyChanged?.Invoke(this, new(n));
    bool Set<T>(ref T f, T v, [CallerMemberName] string n = "")
    {
        if (EqualityComparer<T>.Default.Equals(f, v)) return false;
        f = v;
        On(n);
        return true;
    }
}

public record SavedTab(string Url, string Title, bool Pinned = false, string Space = "main");
// Split: old single split partner (0.5 and before); Panes: every page on screen, in order
public record Session(List<SavedTab> Tabs, int Active, int Split = -1, List<int>? Panes = null);
public record Suggestion(string Title, string Sub, Tab? Tab, string? Url);
