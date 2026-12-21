using System.ComponentModel;
using System.Windows;
using System.Windows.Media;

namespace Znatch;

// start screen: a most-visited tile
public record SiteTile(string Title, string Url, string Mono, ImageSource? Icon, string Page = "")
{
    public string Name => Page.Length > 0 ? Page : Title; // as a row: the page's title, its site at the right
    public string Place => MainWindow.HostOf(Url);
    public Visibility IconVisibility => Icon == null ? Visibility.Collapsed : Visibility.Visible;
    public Visibility NoIconVisibility => Icon == null ? Visibility.Visible : Visibility.Collapsed;
}

// side panel rail entry
public sealed class RailItem(PanelDef def) : INotifyPropertyChanged
{
    bool _active;
    ImageSource? _icon = def.Logo; // the real logo from the start; custom panels get their favicon once loaded

    public PanelDef Def { get; } = def;
    public bool Active { get => _active; set { _active = value; On(nameof(Active)); } }
    public ImageSource? Icon { get => _icon; set { _icon = value; On(nameof(Icon)); On(nameof(IconVisibility)); On(nameof(NoIconVisibility)); } }
    public Visibility IconVisibility => _icon == null ? Visibility.Collapsed : Visibility.Visible;
    public Visibility NoIconVisibility => _icon == null ? Visibility.Visible : Visibility.Collapsed; // letter only as a fallback

    public event PropertyChangedEventHandler? PropertyChanged;
    void On(string n) => PropertyChanged?.Invoke(this, new(n));
}
