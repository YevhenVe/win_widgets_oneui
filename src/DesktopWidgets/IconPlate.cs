using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace DesktopWidgets;

/// <summary>What colour the squircle under each taskbar icon has.</summary>
public enum PlateColor
{
    Off,
    White,
    Dark,
    Accent,
    Icon,
    Custom,
}

/// <summary>The iOS-style plate under a taskbar icon.</summary>
internal static class IconPlate
{
    private static readonly Dictionary<ImageSource, Color> FromIcon = new();

    private const double Exponent = 4, Squarest = 14; // at Roundness 100 % and 0 %; 2 is a circle, more is squarer

    /// <summary>
    /// A whole superellipse. Rounding only the corners, as the pills do, looks like a plain rounded square at this
    /// size; here the sides bend too, like on an iOS icon.
    /// </summary>
    public static Geometry Shape(double size) => Superellipse(size, 1 / (1 / Squarest + (1 / Exponent - 1 / Squarest) * Glass.Roundness));

    private static Geometry Superellipse(double size, double exponent)
    {
        const int steps = 128;
        var half = size / 2;
        double Along(double v) => half + half * Math.Sign(v) * Math.Pow(Math.Abs(v), 2 / exponent);
        var points = new Point[steps];
        for (var i = 0; i < steps; i++)
        {
            var angle = 2 * Math.PI * i / steps;
            points[i] = new Point(Along(Math.Cos(angle)), Along(Math.Sin(angle)));
        }
        var shape = new StreamGeometry();
        using (var draw = shape.Open())
        {
            draw.BeginFigure(points[0], isFilled: true, isClosed: true);
            draw.PolyLineTo(points[1..], isStroked: true, isSmoothJoin: true);
        }
        shape.Freeze();
        return shape;
    }

    /// <summary>The flat fill for the current settings; null when plates are off.</summary>
    public static Brush? Fill(ImageSource? icon)
    {
        var settings = SettingsStore.Current;
        if (settings.PlateColor == PlateColor.Off)
            return null;
        var color = settings.PlateColor switch
        {
            PlateColor.Dark => Color.FromRgb(0x1C, 0x1C, 0x1F),
            PlateColor.Accent => SystemParameters.WindowGlassColor,
            PlateColor.Icon when icon is BitmapSource bitmap => Pastel(bitmap),
            PlateColor.Custom => FromHsl(settings.PlateHue, 0.75, settings.PlateLightness / 100.0),
            _ => Colors.White,
        };
        color.A = (byte)Math.Round(Math.Clamp(settings.PlateOpacity, 0, 100) * 2.55);
        var brush = new SolidColorBrush(color);
        brush.Freeze();
        return brush;
    }

    /// <summary>A light shade of the icon's main colour: the average of its pixels, vivid ones counting most.</summary>
    private static Color Pastel(BitmapSource icon)
    {
        if (FromIcon.TryGetValue(icon, out var known))
            return known;
        var stride = icon.PixelWidth * 4;
        var p = new byte[stride * icon.PixelHeight];
        icon.CopyPixels(p, stride, 0);
        double r = 0, g = 0, b = 0, sum = 0;
        for (var i = 0; i < p.Length; i += 4)
        {
            var weight = (Math.Max(p[i], Math.Max(p[i + 1], p[i + 2])) - Math.Min(p[i], Math.Min(p[i + 1], p[i + 2]))) * p[i + 3] / 255.0;
            (b, g, r, sum) = (b + p[i] * weight, g + p[i + 1] * weight, r + p[i + 2] * weight, sum + weight);
        }
        if (sum < 1)
            return FromIcon[icon] = Color.FromRgb(0xE4, 0xE4, 0xE8); // a grey icon
        byte Light(double c) => (byte)Math.Clamp(255 - (255 - c / sum) * 0.38, 0, 255);
        return FromIcon[icon] = Color.FromRgb(Light(r), Light(g), Light(b));
    }

    private static Color FromHsl(double hue, double saturation, double lightness)
    {
        var a = saturation * Math.Min(lightness, 1 - lightness);
        byte Channel(double n)
        {
            var k = (n + hue / 30) % 12;
            return (byte)Math.Round(255 * (lightness - a * Math.Max(-1, Math.Min(Math.Min(k - 3, 9 - k), 1))));
        }
        return Color.FromRgb(Channel(0), Channel(8), Channel(4));
    }
}
