using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;

namespace DesktopWidgets;

/// <summary>An on/off switch in the style of the cards.</summary>
internal sealed class Toggle : Border
{
    private static readonly Brush OnBrush = App.Brush(0xFF34C759), OffBrush = App.Brush(0x66909090);
    private readonly Ellipse _knob = new() { Width = 20, Height = 20, Fill = Brushes.White, Margin = new Thickness(3) };

    public bool On { get; private set; }
    public event Action? Clicked;

    public Toggle()
    {
        (Width, Height) = (46, 26);
        CornerRadius = new CornerRadius(13);
        VerticalAlignment = VerticalAlignment.Center;
        Cursor = Cursors.Hand;
        Child = _knob;
        Set(false, true);
        MouseLeftButtonUp += (_, e) =>
        {
            e.Handled = true;
            Clicked?.Invoke();
        };
    }

    public void Set(bool on, bool enabled)
    {
        On = on;
        Background = on ? OnBrush : OffBrush;
        _knob.HorizontalAlignment = on ? HorizontalAlignment.Right : HorizontalAlignment.Left;
        (IsEnabled, Opacity) = (enabled, enabled ? 1 : 0.4);
    }
}
