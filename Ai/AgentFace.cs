using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;

namespace Znatch.Agents;

// The assistant's face: the picture you gave it (a circle), or the Znatch Z with its stars.
public static class AgentFace
{
    public static string File => System.IO.Path.Combine(Store.Dir, "agent-avatar.png");

    public static BitmapSource? Picture()
    {
        if (!Settings.Current.AgentHasPicture || !System.IO.File.Exists(File)) return null;
        try
        {
            var b = new BitmapImage();
            b.BeginInit();
            b.CacheOption = BitmapCacheOption.OnLoad; // the file can be replaced while shown
            b.CreateOptions = BitmapCreateOptions.IgnoreImageCache;
            b.UriSource = new Uri(File);
            b.EndInit();
            b.Freeze();
            return b;
        }
        catch (Exception ex) when (ex is IOException or NotSupportedException or UnauthorizedAccessException) { return null; }
    }

    public static FrameworkElement Make(double size, BitmapSource? picture = null)
    {
        picture ??= Picture();
        if (picture == null) return new ZntchLogo { Width = size, Height = size };
        return new Ellipse { Width = size, Height = size, Fill = new ImageBrush(picture) { Stretch = Stretch.UniformToFill } };
    }

    // a picture you chose: cut to a centered square, 160 px, saved as PNG in the data folder
    public static BitmapSource? Load(string path)
    {
        try
        {
            var src = new BitmapImage();
            src.BeginInit();
            src.CacheOption = BitmapCacheOption.OnLoad;
            src.UriSource = new Uri(path);
            src.DecodePixelWidth = 480; // a phone photo shouldn't sit in memory at full size
            src.EndInit();
            int side = Math.Min(src.PixelWidth, src.PixelHeight);
            var square = new CroppedBitmap(src, new Int32Rect((src.PixelWidth - side) / 2, (src.PixelHeight - side) / 2, side, side));
            var small = new TransformedBitmap(square, new ScaleTransform(160.0 / side, 160.0 / side));
            small.Freeze();
            return small;
        }
        catch (Exception ex) when (ex is IOException or NotSupportedException or UnauthorizedAccessException or ArgumentException or InvalidOperationException) { return null; }
    }

    public static bool Save(BitmapSource picture)
    {
        try
        {
            Directory.CreateDirectory(Store.Dir);
            var enc = new PngBitmapEncoder();
            enc.Frames.Add(BitmapFrame.Create(picture));
            using (var f = System.IO.File.Create(File)) enc.Save(f);
            Settings.Current.AgentHasPicture = true;
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return false; }
    }

    public static string? Pick(Window? owner)
    {
        var d = new Microsoft.Win32.OpenFileDialog { Title = "Zdjęcie profilowe", Filter = "Obrazy|*.png;*.jpg;*.jpeg;*.webp;*.bmp;*.gif" };
        return d.ShowDialog(owner) == true ? d.FileName : null;
    }
}
