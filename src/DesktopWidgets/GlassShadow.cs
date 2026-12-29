using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Effects;

namespace DesktopWidgets;

/// <summary>
/// The shadow under a glass shape as a layer of its own, kept as a picture: as an effect of the glass it was
/// blurred again for every new picture behind it, which took more time than the glass itself.
/// </summary>
internal sealed class GlassShadow : Grid
{
    private readonly Border _shape = new() { Background = Brushes.Black, Margin = new Thickness(1) }; // stays under the smooth edge of the glass
    private (double, double, double, bool) _drawn, _cut;

    public GlassShadow(double blur, double depth)
    {
        IsHitTestVisible = false;
        _shape.Effect = new DropShadowEffect { BlurRadius = blur, ShadowDepth = depth, Opacity = 0.28, Direction = 270 };
        CacheMode = new BitmapCache();
        Children.Add(_shape);
    }

    public void Shape(double radius, double width, double height)
    {
        var shape = (radius, width, height, Corners.Smooth);
        if (shape == _drawn || width <= 2 || height <= 2)
            return;
        _drawn = shape;
        Corners.Shape(_shape, System.Math.Max(0, radius - 1), width - 2, height - 2);
    }

    /// <summary>Leaves out what lies under the glass, for a picture that is below this window and would be darkened.</summary>
    public void Hollow(bool on, double radius, double width, double height)
    {
        var cut = on ? (radius, width, height, Corners.Smooth) : default;
        if (cut == _cut)
            return;
        _cut = cut;
        const double around = 100; // more than any shadow reaches
        Clip = on ? Geometry.Combine(new RectangleGeometry(new Rect(-around, -around, width + around * 2, height + around * 2)),
            Corners.Clip(new Rect(0, 0, width, height), radius), GeometryCombineMode.Exclude, null) : null;
    }
}
