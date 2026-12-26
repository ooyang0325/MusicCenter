using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
namespace MusicCenter.App;

/// <summary>
/// Apple-style continuous-curvature Squircle geometry (G2 join with zero curvature at straight edges).
/// </summary>
public static class Squircle
{
    public static readonly AttachedProperty<double> ClipRadiusProperty =
        AvaloniaProperty.RegisterAttached<Control, double>("ClipRadius", typeof(Squircle), 0);

    static Squircle()
    {
        ClipRadiusProperty.Changed.AddClassHandler<Control>((c, e) =>
        {
            UpdateClip(c, (double)(e.NewValue ?? 0.0));
            c.PropertyChanged -= OnBoundsChanged;
            if ((double)(e.NewValue ?? 0.0) > 0) c.PropertyChanged += OnBoundsChanged;
        });
    }

    static readonly Dictionary<(int W, int H, int R), Geometry> Cache = [];

    static void OnBoundsChanged(object? sender, AvaloniaPropertyChangedEventArgs e)
    {
        if (e.Property == Visual.BoundsProperty && sender is Control c)
            UpdateClip(c, GetClipRadius(c));
    }

    public static double GetClipRadius(Control c) => c.GetValue(ClipRadiusProperty);
    public static void SetClipRadius(Control c, double v) => c.SetValue(ClipRadiusProperty, v);

    static void UpdateClip(Control c, double radius)
    {
        var sz = c.Bounds.Size;
        if (radius <= 0 || sz.Width <= 0 || sz.Height <= 0) { c.Clip = null; return; }
        var geo = Path(new Rect(sz), radius);
        if (!ReferenceEquals(c.Clip, geo)) c.Clip = geo;
    }

    public static Geometry Path(Rect rect, double radius)
    {
        double x = rect.X, y = rect.Y, w = rect.Width, h = rect.Height;
        if (x == 0 && y == 0)
        {
            var key = ((int)Math.Round(w * 2), (int)Math.Round(h * 2), (int)Math.Round(radius * 2));
            if (Cache.TryGetValue(key, out var cached)) return cached;
            if (Cache.Count > 512) Cache.Clear();
            return Cache[key] = BuildPath(0, 0, w, h, radius);
        }
        return BuildPath(x, y, w, h, radius);
    }

    static Geometry BuildPath(double x, double y, double w, double h, double radius)
    {
        double maxR = Math.Min(w, h) * 0.5;
        double r = Math.Min(radius, maxR);
        if (r >= maxR - 0.5 && Math.Abs(w - h) < 1.0)
            return new EllipseGeometry(new Rect(x, y, w, h));
        if (w <= 64 && h <= 64)
            return new RectangleGeometry(new Rect(x, y, w, h), r, r);
        // Apple continuous corner entry distance ~ 1.528665 * r, clamped to half-side
        double d = Math.Min(maxR, r * 1.528665);
        double k1 = d * 0.62;  // collinear along straight edge -> kappa(0) = 0 (G2 smooth)
        double k2 = r * 0.586; // collinear along straight edge -> exact -45 deg tangent to apex
        double apex = r * 0.293;

        var fig = new PathFigure { IsClosed = true, IsFilled = true, StartPoint = new Point(x + d, y) };
        var seg = fig.Segments!;

        // Top edge -> Top-Right corner
        seg.Add(new LineSegment { Point = new Point(x + w - d, y) });
        seg.Add(new BezierSegment { Point1 = new Point(x + w - k1, y), Point2 = new Point(x + w - k2, y), Point3 = new Point(x + w - apex, y + apex) });
        seg.Add(new BezierSegment { Point1 = new Point(x + w, y + k2), Point2 = new Point(x + w, y + k1), Point3 = new Point(x + w, y + d) });

        // Right edge -> Bottom-Right corner
        seg.Add(new LineSegment { Point = new Point(x + w, y + h - d) });
        seg.Add(new BezierSegment { Point1 = new Point(x + w, y + h - k1), Point2 = new Point(x + w, y + h - k2), Point3 = new Point(x + w - apex, y + h - apex) });
        seg.Add(new BezierSegment { Point1 = new Point(x + w - k2, y + h), Point2 = new Point(x + w - k1, y + h), Point3 = new Point(x + w - d, y + h) });

        // Bottom edge -> Bottom-Left corner
        seg.Add(new LineSegment { Point = new Point(x + d, y + h) });
        seg.Add(new BezierSegment { Point1 = new Point(x + k1, y + h), Point2 = new Point(x + k2, y + h), Point3 = new Point(x + apex, y + h - apex) });
        seg.Add(new BezierSegment { Point1 = new Point(x, y + h - k2), Point2 = new Point(x, y + h - k1), Point3 = new Point(x, y + h - d) });

        // Left edge -> Top-Left corner
        seg.Add(new LineSegment { Point = new Point(x, y + d) });
        seg.Add(new BezierSegment { Point1 = new Point(x, y + k1), Point2 = new Point(x, y + k2), Point3 = new Point(x + apex, y + apex) });
        seg.Add(new BezierSegment { Point1 = new Point(x + k2, y), Point2 = new Point(x + k1, y), Point3 = new Point(x + d, y) });

        return new PathGeometry { Figures = [fig] };
    }
}
