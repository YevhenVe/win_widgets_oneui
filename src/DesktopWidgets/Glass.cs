using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace DesktopWidgets;

/// <summary>
/// The glass everything in this program is made of: widgets, the dock, cards, frames, menus and tips. A shadow, the
/// picture behind it blurred and bent at the corners, the tint, and a thin line of bare glass around it. What is added
/// to it lies on top. The settings of the look are read here and nowhere else, and <see cref="SettingsChanged"/> is
/// the one way a change of them gets to the screen.
/// </summary>
internal class Glass : Grid
{
    // The style

    /// <summary>The smallest corner radius (Roundness 0 %), like a Windows 11 window.</summary>
    public const double MinCornerRadius = 8;

    /// <summary>Everything made of glass has to be painted again: a setting, the wallpaper or the blur has changed.</summary>
    public static event Action? Changed;

    static Glass() => Backdrop.Changed += () => Changed?.Invoke();

    /// <summary>After any change of the settings of the look.</summary>
    public static void SettingsChanged()
    {
        Backdrop.Sync();
        Changed?.Invoke();
    }

    private static AppSettings Settings => SettingsStore.Current;

    /// <summary>The Roundness setting as 0..1.</summary>
    public static double Roundness => Math.Clamp(Settings.Roundness, 0, 100) / 100.0;

    /// <summary>The radius for something that has this one at Roundness 100 %, down to <paramref name="least"/> at 0 %.</summary>
    public static double Rounded(double full, double least = MinCornerRadius) =>
        Math.Min(full, least) + Math.Max(0, full - least) * Roundness;

    private static double Refraction => Settings.LiquidGlass ? Settings.Refraction / 100.0 : 0;

    private static int Tint => Math.Clamp(Settings.Tint, -50, 50);

    /// <summary>The translucent layer over the picture: near-black or white, by the tint slider.</summary>
    private static Brush TintBrush()
    {
        var alpha = (byte)Math.Round(Math.Abs(Tint) * 2.55);
        return Frozen(Tint < 0 ? Color.FromArgb(alpha, 0x1C, 0x1C, 0x1F) : Color.FromArgb(alpha, 0xFF, 0xFF, 0xFF));
    }

    /// <summary>The thin white line, fainter towards black so it doesn't glow against the dark tint.</summary>
    private static Brush LineBrush() =>
        Frozen(Color.FromArgb((byte)(Tint < 0 ? 0x40 + (0x1F - 0x40) * -Tint / 50 : 0x40), 0xFF, 0xFF, 0xFF));

    public static readonly Brush DarkText = Frozen(Color.FromRgb(0x10, 0x10, 0x14));
    public static readonly Brush LightText = Frozen(Colors.White);

    /// <summary>The text colour on a picture of this luminance: the manual setting, or what is readable once tinted.</summary>
    private static Brush TextOn(double luminance)
    {
        var tinted = luminance + ((Tint < 0 ? 0.11 : 1.0) - luminance) * Math.Abs(Tint) / 100.0;
        return Settings.TextColor switch { TextColor.Dark => true, TextColor.White => false, _ => tinted > 0.5 } ? DarkText : LightText;
    }

    private static Brush Frozen(Color color)
    {
        var brush = new SolidColorBrush(color);
        brush.Freeze();
        return brush;
    }

    // What is behind it

    /// <summary>The part of the screen a glass there shows, with room for the blur and the bent edge.</summary>
    /// <param name="band">How wide the edge bends, in pixels.</param>
    public static Native.RECT Area(Native.RECT at, double band)
    {
        var screen = Native.VirtualScreen();
        var margin = LiquidGlass.Reach(band) + 8;
        return new Native.RECT
        {
            Left = Math.Max(screen.Left, at.Left - margin),
            Top = Math.Max(screen.Top, at.Top - margin),
            Right = Math.Min(screen.Right, at.Right + margin),
            Bottom = Math.Min(screen.Bottom, at.Bottom + margin),
        };
    }

    /// <summary>The screen there as it is now, without that window and without menus and tips.</summary>
    public static LiquidGlass.Source? Behind(Native.RECT at, double band, IntPtr window)
    {
        var area = Area(at, band);
        Native.FindPopups();
        return Native.CaptureScreenWithout(window, area) is { } pixels ? new LiquidGlass.Source(pixels, area) : null;
    }

    /// <summary>Average relative luminance (0..1) of the picture there.</summary>
    private static double Luminance(LiquidGlass.Source s, Native.RECT at)
    {
        double sum = 0;
        var count = 0;
        for (var y = Math.Max(at.Top, s.OriginY); y < Math.Min(at.Bottom, s.OriginY + s.Height); y += 4)
        for (var x = Math.Max(at.Left, s.OriginX); x < Math.Min(at.Right, s.OriginX + s.Width); x += 4)
        {
            var i = ((y - s.OriginY) * s.Width + (x - s.OriginX)) * 4; // BGRA
            sum += (0.0722 * s.Pixels[i] + 0.7152 * s.Pixels[i + 1] + 0.2126 * s.Pixels[i + 2]) / 255;
            count++;
        }
        return count == 0 ? 0.5 : sum / count;
    }

    // One piece of it

    // Invisible, but Windows passes clicks through pixels with zero alpha.
    private static readonly Brush Clear = Frozen(Color.FromArgb(0x01, 0x00, 0x00, 0x00));

    private readonly GlassShadow? _shadow;
    private readonly ShapeLayer _picture = new();
    // The tint stops short of the line all the way round, so the line is bare glass.
    private readonly ShapeLayer _tint = new() { Margin = new Thickness(1), IsHitTestVisible = false };
    private readonly ShapeLayer _line = new(line: 1) { IsHitTestVisible = false };
    private readonly LiquidGlass _liquid = new();
    private readonly ImageBrush _small = new() { ViewboxUnits = BrushMappingMode.Absolute, Stretch = Stretch.Fill };
    private WriteableBitmap? _bitmap; // the last one, drawn again in place while the size stays the same
    private ImageBrush? _brush;

    /// <param name="shadow">How far its shadow reaches, or 0 for none.</param>
    public Glass(double shadow = 20)
    {
        if (shadow > 0)
            Children.Add(_shadow = new GlassShadow(shadow, shadow / 5));
        Children.Add(_picture);
        Children.Add(_tint);
        Children.Add(_line);
    }

    /// <summary>It lies over other windows, so without a picture of them it has a plain background. Else it shows the wallpaper.</summary>
    public bool Floats { get; init; }

    /// <summary>
    /// The window it is in, while that rests: a live picture then goes into a <see cref="GlassPane"/> below it. For glass
    /// that is there all day; what opens for a moment, or is moving, draws the picture itself.
    /// </summary>
    public IntPtr Resting { get; set; }

    private readonly GlassPane _pane = new();

    /// <summary>For a glass that had a window in <see cref="Resting"/>, when that closes.</summary>
    public void Close() => _pane.Close();

    /// <summary>How much of its shadow there is, 0 to 1, for one that comes in gently.</summary>
    public double ShadowShare
    {
        set
        {
            if (_shadow is not null)
                _shadow.Opacity = value;
        }
    }

    /// <summary>The text colour on it, which what lies on it inherits.</summary>
    public Brush Text { get; private set; } = LightText;

    /// <summary>Blurs the picture once for everything painted within that area; the band in pixels.</summary>
    public void Prepare(Native.RECT area, double band, LiquidGlass.Source behind) => _liquid.Prepare(area, band, behind);

    /// <summary>Uses what the other one has prepared.</summary>
    public void Share(Glass other) => _liquid.Share(other._liquid);

    /// <summary>Draws it for that place on the screen.</summary>
    /// <param name="radius">Of the corners, in its own units.</param>
    /// <param name="band">The least width the edge bends in, in its own units.</param>
    /// <param name="behind">The picture behind it, for one that floats or a dock over windows.</param>
    /// <param name="step">2 for half the resolution, while it moves.</param>
    public void Paint(Native.RECT at, double radius, double band, LiquidGlass.Source? behind = null, int step = 1)
    {
        var (w, h) = (double.IsNaN(Width) ? ActualWidth : Width, double.IsNaN(Height) ? ActualHeight : Height);
        if (w <= 0 || h <= 0)
            return;
        radius = Math.Min(radius, Math.Min(w, h) / 2);
        _picture.Shape(radius, w, h);
        _tint.Shape(Math.Max(0, radius - 1), w - 2, h - 2);
        _line.Shape(radius, w, h);
        _shadow?.Shape(radius, w, h);

        var pixels = (at.Bottom - at.Top) / h;
        var (picture, luminance) = Picture(at, radius * pixels, band * pixels, behind, step);
        var plain = picture is null && Floats;
        _picture.Background = plain ? (Brush)FindResource("Menu.Background") : picture ?? Clear;
        _tint.Background = plain ? Brushes.Transparent : TintBrush();
        _line.Background = LineBrush();
        if (_shadow is not null) // under clear glass it would show
        {
            _shadow.Visibility = Settings.WidgetShadow && (_pane.Shown || _picture.Background != Clear) ? Visibility.Visible : Visibility.Hidden;
            _shadow.Hollow(_pane.Shown, radius, w, h);
        }
        Text = plain ? (Brush)FindResource("Menu.Text") : TextOn(luminance);
        if (!ReferenceEquals(TextElement.GetForeground(this), Text))
            TextElement.SetForeground(this, Text);
    }

    private (Brush? Picture, double Luminance) Picture(Native.RECT at, double radius, double band, LiquidGlass.Source? behind, int step)
    {
        if (behind is null || Resting == IntPtr.Zero)
            _pane.Hide();
        if (behind is null && (Floats || Backdrop.Image is null))
            return (null, 0.25);
        var area = Backdrop.Map(at);
        var luminance = behind is null ? Backdrop.Luminance(area) : Luminance(behind, at);
        if (behind is null && !Settings.LiquidGlass && Settings.BlurAmount <= 0)
            return (null, luminance);
        if (behind is not null && Resting != IntPtr.Zero)
        {
            if (_liquid.Draw(at, Refraction, radius, behind, step, band, Corners.Smooth, exact: true) is var (pixels, width, height, changed) && (!changed && _pane.Shown || _pane.Show(Resting, at, pixels, width, height)))
                return (null, luminance);
            _pane.Hide();
        }
        if (_liquid.Render(at, Refraction, radius, behind, step, band, Corners.Smooth) is { } bitmap)
        {
            if (_bitmap != bitmap)
                (_bitmap, _brush) = (bitmap, new ImageBrush(bitmap) { Stretch = Stretch.Fill });
            return (_brush, luminance);
        }
        if (behind is not null || Settings.BlurAmount <= 0)
            return (null, luminance);
        _small.ImageSource = Backdrop.Image;
        _small.Viewbox = area;
        return (_small, luminance);
    }
}
