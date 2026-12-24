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
    private (double, double, double, bool) _drawn;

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
}
