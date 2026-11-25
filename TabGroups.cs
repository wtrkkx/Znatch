using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Windows.Media;

namespace Znatch;

// A tab group: a name and a colour over a run of tabs, collapsible (like Chrome's and Phi's).
// Stored in the session, belongs to one space.
public sealed class TabGroup : INotifyPropertyChanged
{
    public static readonly string[] Colors = ["#4F86F7", "#E5484D", "#F5B83D", "#30A46C", "#E93D82", "#8E4EC6", "#12A594", "#F76B15", "#8E9AAF"];

    string _name = "Grupa", _color = Colors[0];
    bool _collapsed;

    public string Id { get; set; } = Guid.NewGuid().ToString("N")[..8];
    public string Space { get; set; } = "main";
    public string Name { get => _name; set => Set(ref _name, value); }
    public string Color { get => _color; set { if (Set(ref _color, value)) On(nameof(Brush)); } }
    public bool Collapsed { get => _collapsed; set => Set(ref _collapsed, value); }

    [System.Text.Json.Serialization.JsonIgnore]
    public Brush Brush
    {
        get
        {
            try { var b = new SolidColorBrush((System.Windows.Media.Color)ColorConverter.ConvertFromString(_color)); b.Freeze(); return b; }
            catch (FormatException) { return Brushes.Gray; }
        }
    }

    public event PropertyChangedEventHandler? PropertyChanged;
    void On(string n) => PropertyChanged?.Invoke(this, new(n));
    bool Set<T>(ref T f, T v, [CallerMemberName] string n = "")
    {
        if (EqualityComparer<T>.Default.Equals(f, v)) return false;
        f = v; On(n); return true;
    }
}

// the grouping key of an ungrouped tab: one per tab, so ungrouped tabs keep their own place and get no header
public sealed class Solo;
