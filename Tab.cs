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
    public bool Pinned
    {
        get => _pinned;
        set { if (value && !_pinned) PinUrl = _url; if (Set(ref _pinned, value) && !value) PinUrl = null; }
    }
    // the address a pinned tab was pinned at: it comes back there, and other sites open beside it
    public string? PinUrl { get; set; }

    // one site: "youtube.com", "www.youtube.com" and "m.youtube.com" are the same place
    public static bool SameSite(string a, string b)
    {
        if (!Uri.TryCreate(a, UriKind.Absolute, out var x) || !Uri.TryCreate(b, UriKind.Absolute, out var y)) return false;
        string h1 = x.Host.StartsWith("www.") ? x.Host[4..] : x.Host, h2 = y.Host.StartsWith("www.") ? y.Host[4..] : y.Host;
        return h1 == h2 || h1.EndsWith("." + h2) || h2.EndsWith("." + h1);
    }

    // where this tab may not go itself: a pinned tab stays on its site, anything else opens as a new tab
    public bool LeavesPin(string url) => _pinned && PinUrl is { Length: > 0 } pin && url.Length > 0 && !SameSite(pin, url);
    public bool Private { get; init; }
    public string Id { get; } = Guid.NewGuid().ToString("N")[..6]; // how the assistant names a tab
    // which space the tab lives in; new tabs go to the one you're in
    public static string CurrentSpace { get; set; } = "main";
    public string Space { get; set; } = CurrentSpace;
    // routed through a running Tor (separate engine, nothing kept); always private
    public bool Tor { get; init; }
    // a new tab that hasn't gone anywhere yet: shows the start screen, costs no WebView
    public bool IsStart => _url.Length == 0;

    // on screen (active tab, or the other half of split view)
    public bool IsShown { get => _shown; set { if (Set(ref _shown, value)) On(nameof(GroupFolded)); } }

    // tab group: the tabs of one group are listed together under its header
    TabGroup? _group;
    readonly Solo _solo = new();
    public TabGroup? Group
    {
        get => _group;
        set
        {
            if (_group == value) return;
            if (_group != null) _group.PropertyChanged -= OnGroupChanged;
            _group = value;
            if (_group != null) _group.PropertyChanged += OnGroupChanged;
            On(nameof(Group)); On(nameof(GroupKey)); On(nameof(InGroup)); On(nameof(GroupFolded));
        }
    }
    public object GroupKey => (object?)_group ?? _solo;
    public bool InGroup => _group != null;
    public bool GroupFolded => _group?.Collapsed == true && !_shown; // a folded group hides its tabs, never the one on screen
    void OnGroupChanged(object? s, PropertyChangedEventArgs e) { if (e.PropertyName == nameof(TabGroup.Collapsed)) On(nameof(GroupFolded)); }

    bool _loading, _closing;
    // page is loading: the glyph gets a spinner (feedback well under 400 ms)
    public bool Loading { get => _loading; set => Set(ref _loading, value); }
    // closed, playing its exit animation; no longer part of the session
    public bool Closing { get => _closing; set => Set(ref _closing, value); }

    // null = asleep: restored or discarded tab that costs no RAM until clicked
    public WebView2? View { get => _view; set { Set(ref _view, value); On(nameof(Asleep)); } }
    public bool Asleep => _view == null || _suspended; // released, or frozen in the background

    public ImageSource? Icon { get => _icon; set { Set(ref _icon, value); On(nameof(HasIcon)); } }
    public System.Windows.Media.Imaging.BitmapSource? RawIcon { get; set; } // as the site sent it; Icon is the themed copy
    public bool HasIcon => _icon != null;

    public string Host =>
        Uri.TryCreate(_url, UriKind.Absolute, out var u) && u.Host.Length > 0
            ? (u.Host.StartsWith("www.") ? u.Host[4..] : u.Host) : "";
    public string Letter => Host.Length > 0 ? char.ToUpperInvariant(Host[0]).ToString() : "•";

    // a page's window.open waiting for this tab's WebView2 to exist
    public (CoreWebView2NewWindowRequestedEventArgs Req, CoreWebView2Deferral Deferral)? Pending { get; set; }

    public bool ErrorPage { get; set; } // what it shows is the engine's error page (wrong address, no network): no history entry
    public bool HadPage { get; set; } // some page has loaded in it: a download doesn't close it
    public bool OnlyDownload { get; set; } // opened just for a file: closes by itself, Ctrl+Shift+T doesn't bring it back
    public string NavHost { get; set; } = ""; // host of the top-level navigation in progress
    public string? Mask { get; set; } // the browser this tab's engine says it is (BrowserMask), null = Znatch itself
    public DateTime LockerAt { get; set; } // last on a link locker ("complete tasks"): stricter rules for a while (Lockers)
    public DateTime LastClipWarn { get; set; } // one copy warning per 3 s: a page can't flood them
    public bool NotifyTold { get; set; } // "notification prompt refused" said once per tab
    public bool Picking { get; set; } // Ctrl+Shift+H picker running: only then may the page report a hidden element
    public bool Capturing { get; set; } // screenshot overlay running: only then may the page report an area
    public DateTime PickingAt { get; set; } // when the hide picker started (its permission expires)
    public DateTime LastPeek { get; set; } // previews a page asks for are limited to one a second
    public string? DarkScript { get; set; }
    public PageShield.AdStyles Styles { get; set; } = new(); // the ad-hiding script in this tab's engine page

    // Alt held: the number that Alt+1…9 jumps to, shown over the tab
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
    // where the page was scrolled to, kept when its WebView is released and put back when it wakes
    public double ScrollX { get; set; }
    public double ScrollY { get; set; }
    public bool RestoreScroll { get; set; }
    public bool Rewake { get; set; } // next load brings back a released page: not a new visit
    public string? Forgotten { get; set; } // its address was deleted from history while open (see Remember)
    bool _suspended, _agent;
    public bool Suspended { get => _suspended; set { if (Set(ref _suspended, value)) On(nameof(Asleep)); } }
    // the built-in agent is working in this tab (shown on the tab; the agent's stop button ends it)
    public bool AgentControlled { get => _agent; set => Set(ref _agent, value); }
    bool _hidden;
    public bool Hidden { get => _hidden; set => Set(ref _hidden, value); } // ZntchAI's own tab: works in the background, not in your tab list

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

public record SavedTab(string Url, string Title, bool Pinned = false, string Space = "main", double ScrollY = 0, string? Group = null);
// Split: old single split partner (0.5 and before); Panes: every page on screen, in order
public record Session(List<SavedTab> Tabs, int Active, int Split = -1, List<int>? Panes = null, List<TabGroup>? Groups = null);
public record Suggestion(string Title, string Sub, Tab? Tab, string? Url, bool Past = false);
