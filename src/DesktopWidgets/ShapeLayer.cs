using System.Windows;
using System.Windows.Media;

namespace DesktopWidgets;

/// <summary>
/// A layer in the shape of the corners from the settings, filled or as a thin line. Draws the shape itself: the
/// opacity masks of <see cref="Corners"/> look the same, but for glass that changes many times a second they took
/// most of the time.
/// </summary>
internal sealed class ShapeLayer : FrameworkElement
{
    private readonly double _line;
    private Brush? _background;
    private (double, double, double, bool) _shape;
    private Geometry? _geometry;

    /// <param name="line">The thickness of the line, or 0 to fill the shape.</param>
    public ShapeLayer(double line = 0) => _line = line;

    public Brush? Background
    {
        get => _background;
        set
        {
            if (ReferenceEquals(_background, value) || _background is SolidColorBrush a && value is SolidColorBrush b && a.Color == b.Color && a.Opacity == b.Opacity)
                return;
            _background = value;
            InvalidateVisual();
        }
    }

    public void Shape(double radius, double width, double height)
    {
        var shape = (radius, width, height, Corners.Smooth);
        if (shape == _shape)
            return;
        _shape = shape;
        _geometry = null;
        if (width > _line && height > _line)
        {
            var half = _line / 2;
            _geometry = Corners.Clip(new Rect(half, half, width - _line, height - _line), System.Math.Max(0, radius - half));
            _geometry.Freeze();
        }
        InvalidateVisual();
    }

    protected override void OnRender(DrawingContext context)
    {
        if (_geometry is not null && _background is not null)
            context.DrawGeometry(_line > 0 ? null : _background, _line > 0 ? new Pen(_background, _line) : null, _geometry);
    }
}
