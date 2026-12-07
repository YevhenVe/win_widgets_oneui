using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace DesktopWidgets;

/// <summary>
/// Corner shapes for the widgets and the calendar: plain round corners, or squircle corners when the option is on.
/// A squircle corner is a superellipse that starts further along each edge than the circle arc and is squarer in
/// the middle, so it reads as a different shape even on a small pill. WPF borders can only round with circle arcs,
/// so squircles are drawn as a geometry and applied as an opacity mask, which the drop shadow follows too.
/// </summary>
internal static class Corners
{
    /// <summary>How far a squircle corner reaches along each edge, relative to the round corner's radius.</summary>
    public const double Reach = 1.6;

    /// <summary>The superellipse exponent: 2 would be a circle, higher is squarer.</summary>
    private const double Exponent = 5;

    private const int Steps = 32; // points per corner

    public static bool Smooth => SettingsStore.Current.SmoothCorners;

    /// <summary>
    /// The squircle corner for a round corner of this radius: its size along each edge and its exponent. When the
    /// shape is too small for the full reach, the corner is made rounder instead, so its middle keeps moving inward
    /// as the radius grows and the Roundness slider still changes the shape up to 100 %.
    /// </summary>
    public static (double Extent, double Exponent) Superellipse(double radius, double width, double height)
    {
        var wanted = Math.Max(0, radius * Reach);
        var extent = Math.Min(wanted, Math.Min(width, height) / 2);
        if (extent <= 0 || wanted <= extent)
            return (extent, Exponent);
        // Inset of the corner's middle (per axis) of the unlimited corner, reached with the smaller extent.
        var inset = wanted * (1 - Math.Pow(2, -1 / Exponent));
        var exponent = -Math.Log(2) / Math.Log(1 - Math.Min(inset / extent, 0.29));
        return (extent, Math.Max(2, exponent));
    }

    /// <summary>A rectangle with squircle corners matching round corners of the given radius.</summary>
    public static Geometry Squircle(Rect rect, double radius)
    {
        double x = rect.X, y = rect.Y, w = rect.Width, h = rect.Height;
        var (e, n) = Superellipse(radius, w, h);
        if (e <= 0.01)
            return new RectangleGeometry(rect);

        var g = new StreamGeometry();
        using (var ctx = g.Open())
        {
            ctx.BeginFigure(new Point(x + e, y), true, true);
            // Each corner: centre of its superellipse, and the directions of its two edges from there.
            Corner(ctx, x + w - e, y + e, e, n, 1, -1);  // top right
            Corner(ctx, x + w - e, y + h - e, e, n, 1, 1); // bottom right
            Corner(ctx, x + e, y + h - e, e, n, -1, 1);  // bottom left
            Corner(ctx, x + e, y + e, e, n, -1, -1);     // top left
        }
        g.Freeze();
        return g;
    }

    /// <summary>Lines along the edge to the corner, then the superellipse quarter, clockwise.</summary>
    private static void Corner(StreamGeometryContext ctx, double cx, double cy, double e, double n, int sx, int sy)
    {
        // Going clockwise, the bottom right and top left corners start on a vertical edge (angle 0°),
        // the other two on a horizontal edge (angle 90°).
        var startsVertical = sx == sy;
        var points = new Point[Steps + 1];
        for (var i = 0; i <= Steps; i++)
        {
            var t = i / (double)Steps * Math.PI / 2;
            var a = startsVertical ? t : Math.PI / 2 - t;
            var px = Math.Pow(Math.Cos(a), 2 / n) * e;
            var py = Math.Pow(Math.Sin(a), 2 / n) * e;
            points[i] = new Point(cx + sx * px, cy + sy * py);
        }
        ctx.LineTo(points[0], true, true);
        ctx.PolyLineTo(points[1..], true, true);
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

}
