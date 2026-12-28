using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace DesktopWidgets;

/// <summary>
/// The rounded plate under anything on the glass that can be pointed at or chosen: buttons, lines of a list, apps,
/// entries of a menu. In the colour of the text and with the corners from the settings.
/// </summary>
internal class Plate : Border
{
    private const double HotShade = 0.14, ChosenShade = 0.22;

    public static readonly DependencyProperty HotProperty = DependencyProperty.Register(nameof(Hot), typeof(bool), typeof(Plate),
        new FrameworkPropertyMetadata(false, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty ChosenProperty = DependencyProperty.Register(nameof(Chosen), typeof(bool), typeof(Plate),
        new FrameworkPropertyMetadata(false, FrameworkPropertyMetadataOptions.AffectsRender));

    /// <summary>The mouse is over it; set by itself unless it <see cref="Follows"/> something else.</summary>
    public bool Hot
    {
        get => (bool)GetValue(HotProperty);
        set => SetValue(HotProperty, value);
    }

    public bool Chosen
    {
        get => (bool)GetValue(ChosenProperty);
        set => SetValue(ChosenProperty, value);
    }

    /// <summary>Whether it takes the mouse as the reason to light up.</summary>
    public bool Follows { get; set; } = true;

    /// <summary>Of the corners at Roundness 100 %.</summary>
    public double Radius { get; set; } = 14;

    /// <summary>How strong it is when nothing happens, 0 to 1.</summary>
    public double Rest { get; set; }

    /// <summary>A thin edge around it.</summary>
    public bool Edge { get; set; }

    /// <summary>Another colour while the mouse is over it.</summary>
    public Brush? HotFill { get; set; }

    /// <summary>A click with the left button.</summary>
    public Action? Click { get; set; }

    protected override void OnMouseEnter(MouseEventArgs e)
    {
        base.OnMouseEnter(e);
        if (Follows)
            Hot = true;
    }

    protected override void OnMouseLeave(MouseEventArgs e)
    {
        base.OnMouseLeave(e);
        if (Follows)
            Hot = false;
    }

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonUp(e);
        if (Click is null || e.Handled)
            return;
        e.Handled = true;
        Click();
    }

    protected override void OnRender(DrawingContext context)
    {
        var line = Edge ? 1.0 : 0;
        if (ActualWidth <= line || ActualHeight <= line)
            return;
        var radius = Math.Min(Glass.Rounded(Radius, Math.Min(4, Radius / 3)), Math.Min(ActualWidth, ActualHeight) / 2);
        var shape = Corners.Clip(new Rect(line / 2, line / 2, ActualWidth - line, ActualHeight - line), radius);
        if (Background is not null)
            context.DrawGeometry(Background, null, shape);
        var text = (System.Windows.Documents.TextElement.GetForeground(this) as SolidColorBrush)?.Color ?? Colors.White;
        var fill = Hot && HotFill is not null ? HotFill : Shade(text, Rest + (Hot ? HotShade : 0) + (Chosen ? ChosenShade : 0));
        context.DrawGeometry(fill, Edge ? new Pen(Shade(text, 0.32), line) : null, shape); // also when clear, for the mouse
    }

    private static Brush Shade(Color colour, double share)
    {
        var brush = new SolidColorBrush(Color.FromArgb((byte)Math.Round(255 * Math.Min(1, share)), colour.R, colour.G, colour.B));
        brush.Freeze();
        return brush;
    }
}
