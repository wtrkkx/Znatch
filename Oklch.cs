using System.Diagnostics;
using System.Windows;
using System.Windows.Media;

namespace Znatch;

// OKLCH (Björn Ottosson's OKLab in polar form): lightness steps look even to the eye and keep hue,
// unlike RGB mixing. Used to derive every theme shade from its background.
public readonly record struct Oklch(double L, double C, double H)
{
    public static Oklch From(Color c)
    {
        double r = Lin(c.R / 255.0), g = Lin(c.G / 255.0), b = Lin(c.B / 255.0);
        double l = Math.Cbrt(0.4122214708 * r + 0.5363325363 * g + 0.0514459929 * b);
        double m = Math.Cbrt(0.2119034982 * r + 0.6806995451 * g + 0.1073969566 * b);
        double s = Math.Cbrt(0.0883024619 * r + 0.2817188376 * g + 0.6299787005 * b);
        double L = 0.2104542553 * l + 0.7936177850 * m - 0.0040720468 * s;
        double A = 1.9779984951 * l - 2.4285922050 * m + 0.4505937099 * s;
        double B = 0.0259040371 * l + 0.7827717662 * m - 0.8086757660 * s;
        double h = Math.Atan2(B, A) * 180 / Math.PI;
        return new(L, Math.Sqrt(A * A + B * B), h < 0 ? h + 360 : h);
    }

    // out-of-gamut colours keep L and H and lose chroma until they fit (no hue shift, no clipping)
    public Color ToColor(double alpha = 1)
    {
        double lo = 0, hi = C, c = C;
        if (!InGamut(L, c, H)) { for (int i = 0; i < 20; i++) { c = (lo + hi) / 2; if (InGamut(L, c, H)) lo = c; else hi = c; } c = lo; }
        var (r, g, b) = Rgb(L, c, H);
        return Color.FromArgb(Byte(alpha), Byte(Gam(r)), Byte(Gam(g)), Byte(Gam(b)));
    }

    static (double, double, double) Rgb(double L, double C, double H)
    {
        double A = C * Math.Cos(H * Math.PI / 180), B = C * Math.Sin(H * Math.PI / 180);
        double l = Math.Pow(L + 0.3963377774 * A + 0.2158037573 * B, 3);
        double m = Math.Pow(L - 0.1055613458 * A - 0.0638541728 * B, 3);
        double s = Math.Pow(L - 0.0894841775 * A - 1.2914855480 * B, 3);
        return (4.0767416621 * l - 3.3077115913 * m + 0.2309699292 * s,
                -1.2684380046 * l + 2.6097574011 * m - 0.3413193965 * s,
                -0.0041960863 * l - 0.7034186147 * m + 1.7076147010 * s);
    }

    static bool InGamut(double L, double C, double H)
    {
        var (r, g, b) = Rgb(L, C, H);
        const double e = 1e-4;
        return r >= -e && r <= 1 + e && g >= -e && g <= 1 + e && b >= -e && b <= 1 + e;
    }

    static double Lin(double c) => c <= 0.04045 ? c / 12.92 : Math.Pow((c + 0.055) / 1.055, 2.4);
    static double Gam(double c) => c <= 0.0031308 ? 12.92 * c : 1.055 * Math.Pow(c, 1 / 2.4) - 0.055;
    static byte Byte(double v) => (byte)Math.Round(Math.Clamp(v, 0, 1) * 255);

    // WCAG contrast, to pick readable text on a colour
    public static double Contrast(Color a, Color b)
    {
        static double Y(Color c) => 0.2126 * Lin(c.R / 255.0) + 0.7152 * Lin(c.G / 255.0) + 0.0722 * Lin(c.B / 255.0);
        double ya = Y(a), yb = Y(b);
        return (Math.Max(ya, yb) + 0.05) / (Math.Min(ya, yb) + 0.05);
    }

    [Conditional("DEBUG")]
    public static void SelfCheck()
    {
        foreach (var c in new[] { Colors.White, Colors.Black, Color.FromRgb(0x3B, 0xA7, 0xFF), Color.FromRgb(0xFF, 0x5F, 0x3D), Color.FromRgb(0x07, 0x0D, 0x14) })
        {
            var back = From(c).ToColor();
            Debug.Assert(Math.Abs(back.R - c.R) <= 1 && Math.Abs(back.G - c.G) <= 1 && Math.Abs(back.B - c.B) <= 1, $"OKLCH roundtrip {c}");
        }
        Debug.Assert(Math.Abs(From(Colors.White).L - 1) < 1e-3 && From(Colors.Black).L < 1e-3);
        Debug.Assert(new Oklch(0.7, 0.4, 150).ToColor().A == 255); // far out of gamut still yields a colour
        Debug.Assert(Math.Abs(Contrast(Colors.White, Colors.Black) - 21) < 0.01);
    }
}
