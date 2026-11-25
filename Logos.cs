using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Znatch;

// Real logos instead of letter tiles. Preferred: brand marks (Assets/brands.json, CC0 vectors from
// Simple Icons, fetched by installer/fetch-brands.ps1) — transparent, no box, drawn in the brand colour,
// or in the theme text colour for near-black marks so they show on any theme. Fallback: a site's favicon.
public static class Logos
{
    static readonly Dictionary<string, ImageSource?> _cache = [];
    static readonly Dictionary<string, ImageSource> _marks = [];
    static readonly string IconDir = Path.Combine(Store.Dir, "icons");

    record BrandRaw(string d, string hex);
    static readonly Dictionary<string, BrandRaw> _brands = LoadBrands();

    static Dictionary<string, BrandRaw> LoadBrands()
    {
        try
        {
            var info = Application.GetResourceStream(new Uri("pack://application:,,,/Assets/brands.json"));
            using var s = info.Stream;
            return JsonSerializer.Deserialize<Dictionary<string, BrandRaw>>(s,
                new JsonSerializerOptions { PropertyNameCaseInsensitive = true }) ?? [];
        }
        catch (Exception) { return []; } // no bundle: everything falls back to favicons
    }

    // the brand mark for a key, as a transparent vector. Near-black brands follow the theme text colour.
    public static ImageSource? Brand(string? key)
    {
        if (string.IsNullOrEmpty(key) || !_brands.TryGetValue(key, out var b)) return null;
        var brand = (Color)ColorConverter.ConvertFromString("#" + b.hex);
        // dark in every channel; a luminance test also caught pure brand reds (YouTube Music)
        bool nearBlack = Math.Max(brand.R, Math.Max(brand.G, brand.B)) < 0x50;
        var ck = nearBlack ? key + (App.Dark ? "#d" : "#l") : key; // theme-dependent only when it follows the text
        if (_marks.TryGetValue(ck, out var hit)) return hit;
        var color = nearBlack ? ((SolidColorBrush)Application.Current.Resources["ZText"]).Color : brand;
        ImageSource img;
        try
        {
            var brush = new SolidColorBrush(color); brush.Freeze();
            var drawing = new GeometryDrawing(brush, null, Geometry.Parse(b.d));
            img = new DrawingImage(drawing); img.Freeze();
        }
        catch (Exception) { return null; } // malformed path: fall back to the favicon
        return _marks[ck] = img;
    }

    // theme-dependent marks are rebuilt on the next request after a theme change
    public static void ForgetThemeMarks()
    {
        foreach (var k in _marks.Keys.Where(k => k.Contains('#')).ToList()) _marks.Remove(k);
    }

    // the brand mark when there is one, else the bundled favicon
    public static ImageSource? For(string? key) => Brand(key) ?? Bundled(key);

    public static ImageSource? Bundled(string? key)
    {
        if (string.IsNullOrEmpty(key)) return null;
        if (_cache.TryGetValue("b:" + key, out var hit)) return hit;
        ImageSource? img = null;
        try { img = Load(new Uri($"pack://application:,,,/Assets/logos/{key}.png")); }
        catch (IOException) { } // no bundled logo for this key
        return _cache["b:" + key] = img;
    }

    // favicon of a site you have visited (non-private tabs only), or null
    public static ImageSource? Site(string host)
    {
        if (host.Length == 0) return null;
        if (_cache.TryGetValue("s:" + host, out var hit) && hit != null) return hit;
        var file = SiteFile(host);
        ImageSource? img = null;
        try { if (File.Exists(file)) img = Load(new Uri(file)); }
        catch (Exception ex) when (ex is IOException or NotSupportedException or UnauthorizedAccessException) { } // broken cache file: the letter stays
        return _cache["s:" + host] = img;
    }

    public static void RememberSite(string host, BitmapSource icon)
    {
        if (host.Length == 0) return;
        try
        {
            Directory.CreateDirectory(IconDir);
            var enc = new PngBitmapEncoder();
            enc.Frames.Add(BitmapFrame.Create(icon));
            using var f = File.Create(SiteFile(host));
            enc.Save(f);
            _cache["s:" + host] = icon;
        }
        catch (IOException) { } // disk busy or full: just not cached this time
    }

    // host names only contain safe characters, but never trust them as a path
    static string SiteFile(string host) =>
        Path.Combine(IconDir, string.Concat(host.Select(c => char.IsLetterOrDigit(c) || c is '.' or '-' ? c : '_')) + ".png");

    static BitmapImage Load(Uri uri)
    {
        var b = new BitmapImage();
        b.BeginInit();
        b.CacheOption = BitmapCacheOption.OnLoad;
        b.DecodePixelWidth = 64;
        b.UriSource = uri;
        b.EndInit();
        b.Freeze();
        return b;
    }
}
