using System.Diagnostics;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Znatch;

// Multiply blending for favicons on light themes. WPF has no blend modes, so the icon itself is converted:
// white becomes transparent in proportion to how light each pixel is ("colour to alpha").
// Composited over a light surface this matches mix-blend-mode: multiply, so white icon
// backgrounds melt into the tab instead of showing as white squares.
public static class Favicons
{
    public static BitmapSource Multiply(BitmapSource src)
    {
        var f = new FormatConvertedBitmap(src, PixelFormats.Bgra32, null, 0);
        int w = f.PixelWidth, h = f.PixelHeight, stride = w * 4;
        var px = new byte[stride * h];
        f.CopyPixels(px, stride, 0);
        for (int i = 0; i < px.Length; i += 4)
        {
            double b = px[i] / 255.0, g = px[i + 1] / 255.0, r = px[i + 2] / 255.0, a = px[i + 3] / 255.0;
            double na = Math.Max(1 - r, Math.Max(1 - g, 1 - b)); // how far from white
            if (na <= 0) { px[i + 3] = 0; continue; }
            px[i] = Byte((b - (1 - na)) / na);
            px[i + 1] = Byte((g - (1 - na)) / na);
            px[i + 2] = Byte((r - (1 - na)) / na);
            px[i + 3] = Byte(na * a);
        }
        var o = BitmapSource.Create(w, h, 96, 96, PixelFormats.Bgra32, null, px, stride);
        o.Freeze();
        return o;
    }

    static byte Byte(double v) => (byte)Math.Round(Math.Clamp(v, 0, 1) * 255);

    [Conditional("DEBUG")]
    public static void SelfCheck()
    {
        // white, black, mid grey (all opaque)
        byte[] src = [255, 255, 255, 255, 0, 0, 0, 255, 128, 128, 128, 255];
        var o = Multiply(BitmapSource.Create(3, 1, 96, 96, PixelFormats.Bgra32, null, src, 12));
        var px = new byte[12];
        o.CopyPixels(px, 12, 0);
        Debug.Assert(px[3] == 0, "white → transparent");
        Debug.Assert(px[4] == 0 && px[7] == 255, "black stays opaque black");
        Debug.Assert(px[8] == 0 && Math.Abs(px[11] - 127) <= 1, "grey → half-transparent black");
    }
}
