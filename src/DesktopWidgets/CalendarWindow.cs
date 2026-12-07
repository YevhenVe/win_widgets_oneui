using System;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using System.Windows.Shapes;

namespace DesktopWidgets;

/// <summary>Month view opened by clicking the clock, styled like the widgets. Created on click and closed on focus loss.</summary>
internal sealed class CalendarWindow : Window
{
    private const double CellWidth = 40;
    private const double CellHeight = 36;
    private const double ShadowMargin = 22; // transparent room around the card for its drop shadow
    private const double Gap = 10;          // between the clock and the card
    private const double CornerRadius = 28;

    private readonly WidgetWindow _anchor;
    private readonly ImageBrush _frost = new() { ViewboxUnits = BrushMappingMode.Absolute, Stretch = Stretch.Fill };
    private readonly Border _frostLayer = new() { CornerRadius = new System.Windows.CornerRadius(CornerRadius) };
    private readonly Border _card = new()
    {
        CornerRadius = new System.Windows.CornerRadius(CornerRadius),
        BorderThickness = new Thickness(1),
        Padding = new Thickness(18, 14, 18, 18),
    };
    private readonly TextBlock _title = new()
    {
        FontSize = 19,
        FontWeight = FontWeights.SemiBold,
        VerticalAlignment = VerticalAlignment.Center,
        HorizontalAlignment = HorizontalAlignment.Center,
        Cursor = Cursors.Hand,
    };
    private readonly UniformGrid _weekdays = new() { Columns = 7, Rows = 1, Height = 28 };
    private readonly UniformGrid _days = new() { Columns = 7, Rows = 6 };
    private DateTime _month = new(DateTime.Today.Year, DateTime.Today.Month, 1);
    private bool _closing;
    private bool _wasActive;

    // The card floats over other windows, so its glass shows a capture of the screen behind it (the card
    // itself is left out of captures), refreshed while it is open so moving windows show through.
    private readonly LiquidGlass _liquid = new();
    private readonly DispatcherTimer _captureTimer = new() { Interval = TimeSpan.FromMilliseconds(250) };
    private LiquidGlass.Source? _behind;
    private int _captureVersion;
    private WriteableBitmap? _glass;
    private ImageBrush? _glassBrush;
    private bool _rendered;

    public CalendarWindow(WidgetWindow anchor)
    {
        _anchor = anchor;

        Title = "Calendar";
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        ResizeMode = ResizeMode.NoResize;
        ShowInTaskbar = false;
        Topmost = true;
        SizeToContent = SizeToContent.WidthAndHeight;
        WindowStartupLocation = WindowStartupLocation.Manual;
        FontFamily = new FontFamily("Segoe UI Variable Display, Segoe UI");

        _title.MouseLeftButtonUp += (_, _) =>
        {
            _month = new DateTime(DateTime.Today.Year, DateTime.Today.Month, 1);
            Render();
        };

        var header = new Grid { Height = 40, Margin = new Thickness(0, 0, 0, 4) };
        header.Children.Add(_title);
        header.Children.Add(NavButton("M5,0 L0,5 L5,10", -1, HorizontalAlignment.Left));
        header.Children.Add(NavButton("M0,0 L5,5 L0,10", 1, HorizontalAlignment.Right));

        _days.Width = CellWidth * 7;
        _days.Height = CellHeight * 6;
        _card.Child = new StackPanel { Children = { header, _weekdays, _days } };
        if (SettingsStore.Current.WidgetShadow)
            _frostLayer.Effect = new DropShadowEffect { BlurRadius = 20, ShadowDepth = 4, Opacity = 0.28, Direction = 270 };

        Content = new Grid
        {
            LayoutTransform = new ScaleTransform(anchor.Config.Scale, anchor.Config.Scale),
            Children = { new Grid { Margin = new Thickness(ShadowMargin), Children = { _frostLayer, _card } } },
        };

        MouseWheel += (_, e) => ShowMonth(e.Delta > 0 ? -1 : 1);
        KeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape)
                CloseOnce();
        };
        // Close on focus loss only once it had focus, so a late activation elsewhere can't close it at once.
        Activated += (_, _) => _wasActive = true;
        Deactivated += (_, _) =>
        {
            if (_wasActive)
                CloseOnce();
        };
        Closing += (_, _) => _closing = true;

        Loaded += (_, _) => UpdateLook();
        ContentRendered += (_, _) =>
        {
            UpdateLook();
            _captureTimer.Start();
        };
        LocationChanged += (_, _) =>
        {
            _behind = null; // captured for the old place
            UpdateLook();
        };
        _captureTimer.Tick += (_, _) =>
        {
            _behind = null;
            UpdateLook();
        };
        Backdrop.Changed += UpdateLook;
        Closed += (_, _) =>
        {
            _captureTimer.Stop();
            Backdrop.Changed -= UpdateLook;
        };
    }

    private void CloseOnce()
    {
        if (!_closing)
            Close();
    }

    /// <summary>Opens centred below the clock, or above it when there is no room, inside the monitor's work area.</summary>
    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        var hwnd = new WindowInteropHelper(this).Handle;
        Native.SetToolWindow(hwnd);
        Native.ExcludeFromCapture(hwnd); // so a screen capture shows what is behind the card
        if (_anchor.PillScreenRect() is not { } pill)
            return;

        var dpi = VisualTreeHelper.GetDpi(_anchor).DpiScaleX;
        var content = (UIElement)Content;
        content.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        var size = content.DesiredSize;
        var width = (int)Math.Ceiling(size.Width * dpi);
        var height = (int)Math.Ceiling(size.Height * dpi);
        var margin = (int)Math.Round(ShadowMargin * _anchor.Config.Scale * dpi);
        var gap = (int)Math.Round(Gap * _anchor.Config.Scale * dpi);
        var work = Native.WorkAreaOf(new WindowInteropHelper(_anchor).Handle);

        var x = Math.Max(work.Left - margin, Math.Min((pill.Left + pill.Right - width) / 2, work.Right + margin - width));
        var y = pill.Bottom + gap - margin;
        if (y + height - margin > work.Bottom)
            y = pill.Top - gap + margin - height;
        y = Math.Max(work.Top - margin, y);
        Native.SetWindowPos(hwnd, IntPtr.Zero, x, y, 0, 0, Native.SWP_NOSIZE | Native.SWP_NOZORDER | Native.SWP_NOACTIVATE);
    }

    private Border NavButton(string chevron, int months, HorizontalAlignment side)
    {
        var button = new Border
        {
            Width = 36,
            Height = 36,
            CornerRadius = new CornerRadius(18),
            Background = Brushes.Transparent,
            HorizontalAlignment = side,
            Cursor = Cursors.Hand,
            Child = new Path
            {
                Data = Geometry.Parse(chevron),
                StrokeThickness = 1.8,
                StrokeStartLineCap = PenLineCap.Round,
                StrokeEndLineCap = PenLineCap.Round,
                StrokeLineJoin = PenLineJoin.Round,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
            },
        };
        ((Path)button.Child).SetBinding(Shape.StrokeProperty, new System.Windows.Data.Binding(nameof(Foreground)) { Source = this });
        button.MouseEnter += (_, _) => button.Background = new SolidColorBrush(Color.FromArgb(0x26, TextColor.R, TextColor.G, TextColor.B));
        button.MouseLeave += (_, _) => button.Background = Brushes.Transparent;
        button.MouseLeftButtonUp += (_, _) => ShowMonth(months);
        return button;
    }

    private Color TextColor => ((SolidColorBrush)Foreground).Color;

    private void ShowMonth(int delta)
    {
        _month = _month.AddMonths(delta);
        Render();
    }

    /// <summary>
    /// Same layers as a widget: glass, the tint and the thin border. The glass is the screen behind the card,
    /// blurred, and bent at the rounded corners when liquid glass is on.
    /// </summary>
    private void UpdateLook()
    {
        _card.BorderBrush = WidgetWindow.TintBorder();

        if (ScreenRect() is { } glassRect &&
            CornerRadius * (glassRect.Bottom - glassRect.Top) / Math.Max(1, _frostLayer.ActualHeight) is var radius &&
            (_behind ??= CaptureBehind(glassRect, LiquidGlass.Reach(radius) + 4)) is { } behind)
        {
            var settings = SettingsStore.Current;
            var refraction = settings.LiquidGlass ? settings.Refraction / 100.0 : 0;
            if (_liquid.Render(glassRect, refraction, radius, behind) is { } glass)
            {
                if (_glass != glass)
                    (_glass, _glassBrush) = (glass, new ImageBrush(glass) { Stretch = Stretch.Fill });
                _frostLayer.Background = _glassBrush;
                _card.Background = WidgetWindow.TintBrush();
                var text = WidgetWindow.UsesDarkText(Luminance(behind, glassRect)) ? WidgetWindow.DarkText : WidgetWindow.LightText;
                // The month only needs drawing again when the text colour changes (the capture refreshes often).
                if (!_rendered || !ReferenceEquals(Foreground, text))
                {
                    Foreground = text;
                    Render();
                    _rendered = true;
                }
                return;
            }
        }

        if (SettingsStore.Current.BlurAmount > 0 && Backdrop.Image is { } image && ScreenRect() is { } rect)
        {
            var area = Backdrop.Map(rect);
            _frost.ImageSource = image;
            _frost.Viewbox = area;
            _frostLayer.Background = _frost;
            _card.Background = WidgetWindow.TintBrush();
            Foreground = WidgetWindow.UsesDarkText(Backdrop.Luminance(area)) ? WidgetWindow.DarkText : WidgetWindow.LightText;
        }
        else
        {
            // The card can cover other windows, so without the frost it needs a solid background.
            _frostLayer.Background = (Brush)FindResource("Menu.Background");
            _card.Background = Brushes.Transparent;
            Foreground = (Brush)FindResource("Menu.Text");
        }
        Render();
        _rendered = true;
    }

    /// <summary>The screen around the card, without the card itself (it is left out of captures).</summary>
    private LiquidGlass.Source? CaptureBehind(Native.RECT card, int margin)
    {
        var screen = Native.VirtualScreen();
        var area = new Native.RECT
        {
            Left = Math.Max(screen.Left, card.Left - margin),
            Top = Math.Max(screen.Top, card.Top - margin),
            Right = Math.Min(screen.Right, card.Right + margin),
            Bottom = Math.Min(screen.Bottom, card.Bottom + margin),
        };
        return Native.CaptureScreen(area) is { } pixels
            ? new LiquidGlass.Source(pixels, area.Right - area.Left, area.Bottom - area.Top, area.Left, area.Top, ++_captureVersion)
            : null;
    }

    /// <summary>Average relative luminance (0..1) of the capture under the card, for the text colour.</summary>
    private static double Luminance(LiquidGlass.Source s, Native.RECT card)
    {
        double sum = 0;
        var count = 0;
        for (var y = Math.Max(card.Top, s.OriginY); y < Math.Min(card.Bottom, s.OriginY + s.Height); y += 4)
        for (var x = Math.Max(card.Left, s.OriginX); x < Math.Min(card.Right, s.OriginX + s.Width); x += 4)
        {
            var i = ((y - s.OriginY) * s.Width + (x - s.OriginX)) * 4; // BGRA
            sum += (0.0722 * s.Pixels[i] + 0.7152 * s.Pixels[i + 1] + 0.2126 * s.Pixels[i + 2]) / 255;
            count++;
        }
        return count == 0 ? 0.5 : sum / count;
    }

    private Native.RECT? ScreenRect()
    {
        if (_frostLayer.ActualWidth <= 0 || PresentationSource.FromVisual(_frostLayer) is null)
            return null;
        var topLeft = _frostLayer.PointToScreen(new Point(0, 0));
        var bottomRight = _frostLayer.PointToScreen(new Point(_frostLayer.ActualWidth, _frostLayer.ActualHeight));
        return new Native.RECT
        {
            Left = (int)Math.Round(topLeft.X),
            Top = (int)Math.Round(topLeft.Y),
            Right = (int)Math.Round(bottomRight.X),
            Bottom = (int)Math.Round(bottomRight.Y),
        };
    }

    private void Render()
    {
        var culture = Strings.Culture;
        _title.Text = culture.TextInfo.ToTitleCase(_month.ToString("MMMM yyyy", culture));

        // The first day of the week follows the Windows region, not the UI language.
        var firstDay = CultureInfo.CurrentCulture.DateTimeFormat.FirstDayOfWeek;
        _weekdays.Children.Clear();
        for (var i = 0; i < 7; i++)
        {
            _weekdays.Children.Add(new TextBlock
            {
                Text = culture.TextInfo.ToTitleCase(culture.DateTimeFormat.GetShortestDayName((DayOfWeek)(((int)firstDay + i) % 7))),
                FontSize = 13,
                Opacity = 0.65,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
            });
        }

        var offset = ((int)_month.DayOfWeek - (int)firstDay + 7) % 7;
        var day = _month.AddDays(-offset);
        _days.Children.Clear();
        for (var i = 0; i < 42; i++, day = day.AddDays(1))
            _days.Children.Add(DayCell(day));
    }

    private FrameworkElement DayCell(DateTime day)
    {
        var text = new TextBlock
        {
            Text = day.Day.ToString(CultureInfo.InvariantCulture),
            FontSize = 15,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
        };
        if (day.Month != _month.Month)
            text.Opacity = 0.35;
        if (day != DateTime.Today)
            return text;

        // Today: a filled circle in the text colour, with the number knocked out.
        text.FontWeight = FontWeights.SemiBold;
        text.Foreground = TextColor.R < 128 ? WidgetWindow.LightText : WidgetWindow.DarkText;
        return new Grid
        {
            Children =
            {
                new Ellipse { Width = 32, Height = 32, Fill = Foreground, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center },
                text,
            },
        };
    }
}
