using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace DesktopWidgets;

/// <summary>
/// Corner shapes for the widgets and the calendar: plain round corners, or "smooth corners" (the iOS squircle,
/// continuous curvature) when the option is on. WPF borders can only round with circle arcs, so smooth corners
/// are drawn as a geometry (Figma's corner smoothing, 60 % like iOS) and applied as an opacity mask, which the
/// drop shadow follows too.
/// </summary>
internal static class Corners
{
    /// <summary>Corner smoothing, 0..1. 0.6 is what iOS uses.</summary>
    public const double Smoothing = 0.6;

    public static bool Smooth => SettingsStore.Current.SmoothCorners;

    /// <summary>A rounded rectangle with continuous (squircle) corners of the given radius.</summary>
    public static Geometry Squircle(Rect rect, double radius)
    {
        double x = rect.X, y = rect.Y, w = rect.Width, h = rect.Height;
        var budget = Math.Min(w, h) / 2;
        var r = Math.Clamp(radius, 0, budget);
        if (r <= 0.01)
            return new RectangleGeometry(rect);

        // Figma's continuous corner: a circular arc in the middle, eased into the straight edges by two curves,
        // the whole corner spanning p = (1 + smoothing) r along each edge (less when the shape is too small).
        var smoothing = Math.Min(Smoothing, Math.Max(0, budget / r - 1));
        var p = Math.Min((1 + smoothing) * r, budget);
        var arcMeasure = 90 * (1 - smoothing);
        var arc = Math.Sin(Rad(arcMeasure / 2)) * r * Math.Sqrt(2);
        var alpha = (90 - arcMeasure) / 2;
        var p3ToP4 = r * Math.Tan(Rad(alpha / 2));
        var beta = 45 * smoothing;
        var c = p3ToP4 * Math.Cos(Rad(beta));
        var d = c * Math.Tan(Rad(beta));
        var b = (p - arc - c - d) / 3;
        var a = 2 * b;

        var g = new StreamGeometry();
        using (var ctx = g.Open())
        {
            var size = new Size(r, r);
            var s = new Point(x + w - p, y);
            ctx.BeginFigure(new Point(x + p, y), true, true);
            ctx.LineTo(s, true, true);
            // top right
            var e = new Point(s.X + a + b + c, s.Y + d);
            ctx.BezierTo(new Point(s.X + a, s.Y), new Point(s.X + a + b, s.Y), e, true, true);
            var e2 = new Point(e.X + arc, e.Y + arc);
            ctx.ArcTo(e2, size, 0, false, SweepDirection.Clockwise, true, true);
            ctx.BezierTo(new Point(e2.X + d, e2.Y + c), new Point(e2.X + d, e2.Y + b + c), new Point(x + w, y + p), true, true);
            // bottom right
            s = new Point(x + w, y + h - p);
            ctx.LineTo(s, true, true);
            e = new Point(s.X - d, s.Y + a + b + c);
            ctx.BezierTo(new Point(s.X, s.Y + a), new Point(s.X, s.Y + a + b), e, true, true);
            e2 = new Point(e.X - arc, e.Y + arc);
            ctx.ArcTo(e2, size, 0, false, SweepDirection.Clockwise, true, true);
            ctx.BezierTo(new Point(e2.X - c, e2.Y + d), new Point(e2.X - b - c, e2.Y + d), new Point(x + w - p, y + h), true, true);
            // bottom left
            s = new Point(x + p, y + h);
            ctx.LineTo(s, true, true);
            e = new Point(s.X - a - b - c, s.Y - d);
            ctx.BezierTo(new Point(s.X - a, s.Y), new Point(s.X - a - b, s.Y), e, true, true);
            e2 = new Point(e.X - arc, e.Y - arc);
            ctx.ArcTo(e2, size, 0, false, SweepDirection.Clockwise, true, true);
            ctx.BezierTo(new Point(e2.X - d, e2.Y - c), new Point(e2.X - d, e2.Y - b - c), new Point(x, y + h - p), true, true);
            // top left
            s = new Point(x, y + p);
            ctx.LineTo(s, true, true);
            e = new Point(s.X + d, s.Y - a - b - c);
            ctx.BezierTo(new Point(s.X, s.Y - a), new Point(s.X, s.Y - a - b), e, true, true);
            e2 = new Point(e.X + arc, e.Y - arc);
            ctx.ArcTo(e2, size, 0, false, SweepDirection.Clockwise, true, true);
            ctx.BezierTo(new Point(e2.X + c, e2.Y - d), new Point(e2.X + b + c, e2.Y - d), new Point(x + p, y), true, true);
        }
        g.Freeze();
        return g;
    }

    /// <summary>The shape as a clip geometry: round or smooth corners.</summary>
    public static Geometry Clip(Rect rect, double radius) =>
        Smooth ? Squircle(rect, radius) : new RectangleGeometry(rect, radius, radius);

    /// <summary>Gives a filled border its shape: its own corner radius, or a squircle mask of its size.</summary>
    public static void Shape(Border border, double radius, double width, double height)
    {
        if (Smooth && width > 0 && height > 0)
        {
            border.CornerRadius = new CornerRadius(0);
            border.OpacityMask = Mask(new GeometryDrawing(Brushes.Black, null, Squircle(new Rect(0, 0, width, height), radius)), width, height);
        }
        else
        {
            border.CornerRadius = new CornerRadius(radius);
            border.OpacityMask = null;
        }
    }

    /// <summary>Turns a border into the thin outline of the shape (a squircle ring when corners are smooth).</summary>
    public static void Outline(Border border, double radius, double width, double height, double thickness, Brush brush)
    {
        if (Smooth && width > 0 && height > 0)
        {
            border.CornerRadius = new CornerRadius(0);
            border.BorderThickness = new Thickness(0);
            border.Background = brush;
            var half = thickness / 2;
            var ring = Squircle(new Rect(half, half, Math.Max(0, width - thickness), Math.Max(0, height - thickness)), Math.Max(0, radius - half));
            border.OpacityMask = Mask(new GeometryDrawing(null, new Pen(Brushes.Black, thickness), ring), width, height);
        }
        else
        {
            border.CornerRadius = new CornerRadius(radius);
            border.BorderThickness = new Thickness(thickness);
            border.BorderBrush = brush;
            border.Background = null;
            border.OpacityMask = null;
        }
    }

    private static Brush Mask(Drawing drawing, double width, double height)
    {
        var box = new Rect(0, 0, width, height);
        var brush = new DrawingBrush(drawing)
        {
            Stretch = Stretch.None,
            ViewboxUnits = BrushMappingMode.Absolute,
            Viewbox = box,
            ViewportUnits = BrushMappingMode.Absolute,
            Viewport = box,
        };
        brush.Freeze();
        return brush;
    }

    private static double Rad(double degrees) => degrees * Math.PI / 180;
}
