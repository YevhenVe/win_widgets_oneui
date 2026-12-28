using System;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;

namespace DesktopWidgets;

/// <summary>A picture framed in glass, on the upper edge of a card.</summary>
internal sealed class GlassFrame : Glass
{
    private const double Edge = 7; // of glass around the picture

    private readonly double _radius; // at Roundness 100 %
    private readonly Path _photo = new();
    private (double, bool) _shape;

    public GlassFrame(double width, double height, double radius, ImageSource? picture, TextBlock instead, string tip, Action click) : base(16)
    {
        Floats = true;
        (Width, Height, _radius, Cursor, ToolTip) = (width, height, radius, Cursors.Hand, tip);
        var inner = new Grid { Margin = new Thickness(Edge) };
        _photo.Fill = picture is null ? new SolidColorBrush(Color.FromRgb(0x5A, 0x62, 0x70)) : new ImageBrush(picture) { Stretch = Stretch.UniformToFill };
        inner.Children.Add(_photo);
        if (picture is null)
            inner.Children.Add(instead);
        RenderOptions.SetBitmapScalingMode(inner, BitmapScalingMode.HighQuality);
        Children.Add(inner);
        MouseLeftButtonUp += (_, e) =>
        {
            e.Handled = true;
            click();
        };
        AutomationProperties.SetName(this, tip);
    }

    /// <summary>Draws the frame for that place on the screen, and gives the picture the corners that go with it.</summary>
    public void Paint(Native.RECT at, LiquidGlass.Source? behind, int step)
    {
        var radius = Rounded(_radius);
        if (_shape != (radius, Corners.Smooth))
        {
            _shape = (radius, Corners.Smooth);
            _photo.Data = Corners.Clip(new Rect(0, 0, Width - 2 * Edge, Height - 2 * Edge), Math.Max(3, radius - Edge));
        }
        Paint(at, radius, Width / 4, behind, step);
    }
}
