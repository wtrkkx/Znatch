using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
using System.Windows.Shapes;

namespace Znatch.Agents;

// ZntchAI thinking: the Znatch mark draws itself, a glowing head running along the stroke, in Siri colours,
// like SnatchVision's start (its logo draws in, then pops with a ring). Loops while thinking; Done() pops it.
// The mark is the mirrored Z of the logo: M50,13 H14 L50,51 H14 (never un-mirror it).
public sealed class ZMark : Grid
{
    const double Stroke = 7;
    static readonly Geometry Mark = Geometry.Parse("M50,13 H14 L50,51 H14");
    // path length in 64-space: 36 + √(36² + 38²) + 36 ≈ 124.35; WPF dashes count in stroke widths
    static readonly double Len = (36 + Math.Sqrt(36 * 36 + 38 * 38) + 36) / Stroke;

    readonly Path _fill, _head;
    readonly Ellipse _ring;
    readonly RotateTransform _spin = new() { CenterX = 0.5, CenterY = 0.5 };
    readonly ScaleTransform _pop = new(1, 1, 32, 32);
    Storyboard? _loop;

    // the theme's accent, a lighter and a deeper tone of it: everything ZntchAI draws follows the theme
    public static Color Accent => Application.Current?.TryFindResource("ZAccent") is SolidColorBrush b ? b.Color : Colors.White;

    static Color Mix(Color a, Color b, double t) => Color.FromRgb((byte)(a.R + (b.R - a.R) * t), (byte)(a.G + (b.G - a.G) * t), (byte)(a.B + (b.B - a.B) * t));

    public static LinearGradientBrush Gradient(RotateTransform? spin = null)
    {
        var a = Accent;
        var g = new LinearGradientBrush { StartPoint = new Point(0, 0), EndPoint = new Point(1, 1), RelativeTransform = spin };
        g.GradientStops.Add(new GradientStop(Mix(a, Colors.White, 0.45), 0));
        g.GradientStops.Add(new GradientStop(a, 0.5));
        g.GradientStops.Add(new GradientStop(Mix(a, Colors.Black, 0.25), 1));
        return g;
    }

    public ZMark()
    {
        var canvas = new Canvas { Width = 64, Height = 64, RenderTransform = _pop };
        var track = new Path { Data = Mark, Stroke = new SolidColorBrush(Color.FromArgb(28, 255, 255, 255)), StrokeThickness = Stroke, StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round, StrokeLineJoin = PenLineJoin.Round };
        _fill = new Path
        {
            Data = Mark, Stroke = Gradient(_spin), StrokeThickness = Stroke, StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round,
            StrokeLineJoin = PenLineJoin.Round, StrokeDashArray = [Len, Len + 1], StrokeDashOffset = Len,
            Effect = new DropShadowEffect { BlurRadius = 10, ShadowDepth = 0, Opacity = 0.7 },
        };
        _head = new Path
        {
            Data = new EllipseGeometry(new Point(50, 13), 3.4, 3.4), Fill = Brushes.White, Opacity = 0,
            Effect = new DropShadowEffect { BlurRadius = 14, ShadowDepth = 0, Opacity = 1 },
        };
        _ring = new Ellipse { Width = 64, Height = 64, Stroke = Gradient(), StrokeThickness = 1.4, Opacity = 0, RenderTransform = new ScaleTransform(0.55, 0.55, 32, 32) };
        canvas.Children.Add(_ring);
        canvas.Children.Add(track);
        canvas.Children.Add(_fill);
        canvas.Children.Add(_head);
        Children.Add(new Viewbox { Child = canvas });
        IsHitTestVisible = false;
    }

    // draw → hold → undraw, forever, the colours slowly turning
    public void Start()
    {
        Stop();
        // the theme's colours of the moment
        _fill.Stroke = Gradient(_spin);
        _ring.Stroke = Gradient();
        ((DropShadowEffect)_fill.Effect).Color = Accent;
        ((DropShadowEffect)_head.Effect).Color = Accent;
        var draw = TimeSpan.FromMilliseconds(780);
        var ease = new KeySpline(0.65, 0, 0.35, 1);
        var dash = new DoubleAnimationUsingKeyFrames();
        dash.KeyFrames.Add(new DiscreteDoubleKeyFrame(Len, KeyTime.FromTimeSpan(TimeSpan.Zero)));
        dash.KeyFrames.Add(new SplineDoubleKeyFrame(0, KeyTime.FromTimeSpan(draw), ease));
        dash.KeyFrames.Add(new DiscreteDoubleKeyFrame(0, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(1100))));
        dash.KeyFrames.Add(new SplineDoubleKeyFrame(-Len, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(1750)), ease));
        Storyboard.SetTarget(dash, _fill);
        Storyboard.SetTargetProperty(dash, new PropertyPath(Shape.StrokeDashOffsetProperty));

        // the head rides the stroke's end while it draws (same acceleration as the stroke), then fades
        var head = new PointAnimationUsingPath { PathGeometry = PathGeometry.CreateFromGeometry(Mark), Duration = draw, AccelerationRatio = 0.45, DecelerationRatio = 0.45 };
        Storyboard.SetTarget(head, _head);
        Storyboard.SetTargetProperty(head, new PropertyPath("Data.Center"));
        var headFade = new DoubleAnimationUsingKeyFrames();
        headFade.KeyFrames.Add(new DiscreteDoubleKeyFrame(1, KeyTime.FromTimeSpan(TimeSpan.Zero)));
        headFade.KeyFrames.Add(new LinearDoubleKeyFrame(1, KeyTime.FromTimeSpan(draw)));
        headFade.KeyFrames.Add(new LinearDoubleKeyFrame(0, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(1000))));
        Storyboard.SetTarget(headFade, _head);
        Storyboard.SetTargetProperty(headFade, new PropertyPath(OpacityProperty));

        _loop = new Storyboard { Duration = TimeSpan.FromMilliseconds(1900), RepeatBehavior = RepeatBehavior.Forever };
        _loop.Children.Add(dash);
        _loop.Children.Add(head);
        _loop.Children.Add(headFade);
        _loop.Begin(this, true);
        _spin.BeginAnimation(RotateTransform.AngleProperty, new DoubleAnimation(0, 360, TimeSpan.FromSeconds(4)) { RepeatBehavior = RepeatBehavior.Forever });
    }

    public void Stop()
    {
        _loop?.Stop(this);
        _loop = null;
        _spin.BeginAnimation(RotateTransform.AngleProperty, null);
    }

    public void Pause()
    {
        _loop?.Pause(this);
        _spin.BeginAnimation(RotateTransform.AngleProperty, null); // nothing ticks while nobody sees it
    }

    public void Resume()
    {
        if (_loop == null) return;
        _loop.Resume(this);
        _spin.BeginAnimation(RotateTransform.AngleProperty, new DoubleAnimation(0, 360, TimeSpan.FromSeconds(4)) { RepeatBehavior = RepeatBehavior.Forever });
    }

    // finished: the mark stands complete, pops (spring) and sends out a ring
    public void Done()
    {
        Stop();
        _fill.StrokeDashOffset = 0;
        _head.Opacity = 0;
        var pop = new DoubleAnimationUsingKeyFrames { Duration = TimeSpan.FromMilliseconds(650) };
        pop.KeyFrames.Add(new SplineDoubleKeyFrame(1.1, KeyTime.FromPercent(0.45), new KeySpline(0.3, 1.5, 0.5, 1)));
        pop.KeyFrames.Add(new SplineDoubleKeyFrame(1, KeyTime.FromPercent(1), new KeySpline(0.3, 0, 0.3, 1)));
        _pop.BeginAnimation(ScaleTransform.ScaleXProperty, pop);
        _pop.BeginAnimation(ScaleTransform.ScaleYProperty, pop);
        var ringScale = new DoubleAnimation(0.55, 1.7, TimeSpan.FromMilliseconds(900)) { EasingFunction = Motion.Glide };
        ((ScaleTransform)_ring.RenderTransform).BeginAnimation(ScaleTransform.ScaleXProperty, ringScale);
        ((ScaleTransform)_ring.RenderTransform).BeginAnimation(ScaleTransform.ScaleYProperty, ringScale);
        _ring.BeginAnimation(OpacityProperty, new DoubleAnimation(0.8, 0, TimeSpan.FromMilliseconds(900)));
    }

    public bool Thinking => _loop != null;
}

// ZntchAI's logo: the Znatch mark (the mirrored Z) with Gemini-style four-point sparkles, in the Siri gradient.
// Twinkle(true) makes the sparkles breathe; off, nothing animates.
public sealed class ZntchLogo : Grid
{
    // a curved four-point star, like Gemini's
    static readonly Geometry Star = Geometry.Parse("M0,-10 C0.9,-2.4 2.4,-0.9 10,0 C2.4,0.9 0.9,2.4 0,10 C-0.9,2.4 -2.4,0.9 -10,0 C-2.4,-0.9 -0.9,-2.4 0,-10 Z");
    readonly List<(Path Star, ScaleTransform Scale, double Seconds)> _stars = [];

    public ZntchLogo()
    {
        var canvas = new Canvas { Width = 64, Height = 64 };
        var z = new Path
        {
            Data = Geometry.Parse("M50,13 H14 L50,51 H14"), StrokeThickness = 7,
            StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round, StrokeLineJoin = PenLineJoin.Round,
            RenderTransform = new TranslateTransform(-4, 3),
        };
        z.SetResourceReference(Shape.StrokeProperty, "ZAccent"); // follows the theme
        canvas.Children.Add(z);
        foreach (var (x, y, size, secs) in new[] { (55.0, 9.0, 0.95, 1.7), (9.0, 55.0, 0.55, 2.3), (58.0, 34.0, 0.38, 1.3) })
        {
            var scale = new ScaleTransform(size, size);
            var star = new Path
            {
                Data = Star, RenderTransform = new TransformGroup { Children = { scale, new TranslateTransform(x, y) } },
                Effect = new DropShadowEffect { Color = ZMark.Accent, BlurRadius = 6, ShadowDepth = 0, Opacity = 0.6 },
            };
            star.SetResourceReference(Shape.FillProperty, "ZAccent");
            canvas.Children.Add(star);
            _stars.Add((star, scale, secs));
        }
        Children.Add(new Viewbox { Child = canvas });
        IsHitTestVisible = false;
    }

    // the same logo as a picture, for the rail and menus (built in the theme's accent of the moment)
    public static DrawingImage Image()
    {
        var accent = new SolidColorBrush(ZMark.Accent);
        var g = new DrawingGroup();
        g.Children.Add(new GeometryDrawing(null, new Pen(Brushes.Transparent, 0), new RectangleGeometry(new Rect(0, 0, 64, 64))));
        g.Children.Add(new GeometryDrawing(null, new Pen(accent, 7) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round, LineJoin = PenLineJoin.Round },
            Geometry.Combine(Geometry.Parse("M50,13 H14 L50,51 H14"), Geometry.Empty, GeometryCombineMode.Union, new TranslateTransform(-4, 3))) { });
        g.Children[1] = new GeometryDrawing(null, ((GeometryDrawing)g.Children[1]).Pen, new PathGeometry { Figures = PathFigureCollection.Parse("M46,16 H10 L46,54 H10") });
        foreach (var (x, y, size) in new[] { (55.0, 9.0, 0.95), (9.0, 55.0, 0.55), (58.0, 34.0, 0.38) })
        {
            var star = Star.Clone();
            star.Transform = new TransformGroup { Children = { new ScaleTransform(size, size), new TranslateTransform(x, y) } };
            g.Children.Add(new GeometryDrawing(accent, null, star));
        }
        var img = new DrawingImage(g);
        img.Freeze();
        return img;
    }

    public void Twinkle(bool on)
    {
        foreach (var (star, scale, secs) in _stars)
        {
            var size = scale.ScaleX;
            var grow = on ? new DoubleAnimation(size * 0.65, size * 1.12, TimeSpan.FromSeconds(secs)) { AutoReverse = true, RepeatBehavior = RepeatBehavior.Forever, EasingFunction = new SineEase { EasingMode = EasingMode.EaseInOut } } : null;
            scale.BeginAnimation(ScaleTransform.ScaleXProperty, grow);
            scale.BeginAnimation(ScaleTransform.ScaleYProperty, grow);
            star.BeginAnimation(OpacityProperty, on ? new DoubleAnimation(0.55, 1, TimeSpan.FromSeconds(secs)) { AutoReverse = true, RepeatBehavior = RepeatBehavior.Forever } : null);
        }
    }
}
