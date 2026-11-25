using System.Diagnostics;
using System.IO;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Znatch.Agents;

// a picture for ZntchAI: the bytes as sent (PNG or JPEG) and its type
public sealed record Picture(byte[] Data, string Mime);

// Pictures you give ZntchAI: at most 1568 px on the long side (what the model sees anyway), at most 5 MB,
// PNG when that stays small (screenshots), JPEG otherwise (photos).
public static class Pictures
{
    public const int MaxSide = 1568, MaxBytes = 5 * 1024 * 1024, MaxCount = 5;
    public static readonly string[] Extensions = [".png", ".jpg", ".jpeg", ".gif", ".webp", ".bmp"];

    // any picture Windows can't read (a codec missing, a broken file, too big) is simply not added
    public static Picture? FromFile(string path)
    {
        try
        {
            if (!Extensions.Contains(Path.GetExtension(path).ToLowerInvariant()) || new FileInfo(path).Length > 60_000_000) return null;
            using var f = File.OpenRead(path);
            var frame = BitmapDecoder.Create(f, BitmapCreateOptions.None, BitmapCacheOption.None).Frames[0]; // decoded while scaling, not in full
            return Scale(frame);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException) { return null; }
    }

    public static Picture? From(BitmapSource src)
    {
        try { return Scale(src); }
        catch (Exception ex) when (ex is not OutOfMemoryException) { return null; }
    }

    static Picture? Scale(BitmapSource src)
    {
        double scale = Math.Min(1, MaxSide / (double)Math.Max(src.PixelWidth, src.PixelHeight));
        BitmapSource img = scale < 1 ? new TransformedBitmap(src, new ScaleTransform(scale, scale)) : src;
        var png = Encode(new PngBitmapEncoder(), img);
        if (png.Length <= 1_500_000) return new Picture(png, "image/png");
        var flat = Flat(img);
        foreach (var q in new[] { 88, 75, 60 })
        {
            var jpg = Encode(new JpegBitmapEncoder { QualityLevel = q }, flat);
            if ((jpg.Length + 2) / 3 * 4 <= MaxBytes) return new Picture(jpg, "image/jpeg"); // the limit counts the base64 that is sent
        }
        return null;
    }

    // JPEG has no transparency: what's see-through goes on white, not black
    static BitmapSource Flat(BitmapSource img)
    {
        var v = new DrawingVisual();
        using (var dc = v.RenderOpen())
        {
            dc.DrawRectangle(Brushes.White, null, new System.Windows.Rect(0, 0, img.PixelWidth, img.PixelHeight));
            dc.DrawImage(img, new System.Windows.Rect(0, 0, img.PixelWidth, img.PixelHeight));
        }
        var rt = new RenderTargetBitmap(img.PixelWidth, img.PixelHeight, 96, 96, PixelFormats.Pbgra32);
        rt.Render(v);
        return new FormatConvertedBitmap(rt, PixelFormats.Bgr24, null, 0);
    }

    // a small preview for the chat and its history (a few KB, not the picture itself)
    public static string Thumb(Picture p)
    {
        return Convert.ToBase64String(Encode(new JpegBitmapEncoder { QualityLevel = 70 }, Flat(Load(p.Data, 160))));
    }

    public static BitmapSource Load(byte[] data, int width)
    {
        var b = new BitmapImage();
        b.BeginInit();
        b.StreamSource = new MemoryStream(data);
        b.DecodePixelWidth = width;
        b.CacheOption = BitmapCacheOption.OnLoad;
        b.EndInit();
        b.Freeze();
        return b;
    }

    static byte[] Encode(BitmapEncoder e, BitmapSource img)
    {
        e.Frames.Add(BitmapFrame.Create(img));
        using var ms = new MemoryStream();
        e.Save(ms);
        return ms.ToArray();
    }

    [Conditional("DEBUG")]
    public static void SelfCheck()
    {
        var big = BitmapSource.Create(4000, 1000, 96, 96, PixelFormats.Bgr24, null, new byte[4000 * 3 * 1000], 4000 * 3);
        var p = From(big)!;
        var back = Load(p.Data, 0);
        Debug.Assert(back.PixelWidth == MaxSide && p.Data.Length <= MaxBytes, "a big picture is scaled to 1568 px");
    }
}
