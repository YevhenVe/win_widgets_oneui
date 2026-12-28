using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace DesktopWidgets;

/// <summary>
/// A card styled like the widgets that grows out of what was clicked and folds back into it: the calendar from a
/// clock, the hidden icons from the dock's arrow. Created on click and closed on focus loss.
/// </summary>
internal abstract partial class CardWindow : Window
{
    private const double ShadowMargin = 22; // transparent room around the card for its drop shadow
    private const double Gap = 10;          // between the clock and the card
    private const double FullCornerRadius = 28; // the card's corners at Roundness 100 %
    private const double MinBand = 22;           // the narrowest liquid glass band on the card

    /// <summary>The card's corner radius, following the widgets' Roundness: 8 at 0 %, 28 at 100 %.</summary>
    private static double CornerRadius =>
        WidgetWindow.MinCornerRadius + (FullCornerRadius - WidgetWindow.MinCornerRadius) * WidgetWindow.Roundness;

    private readonly Window _anchor;
    private readonly Func<Native.RECT?> _anchorRect; // the pill it opens from, in screen pixels
    private double _anchorScale;
    private readonly ImageBrush _frost = new() { ViewboxUnits = BrushMappingMode.Absolute, Stretch = Stretch.Fill };
    private readonly ShapeLayer _frostLayer = new(), _tint = new();
    private readonly Border _card = new()
    {
        CornerRadius = new System.Windows.CornerRadius(CornerRadius),
        BorderThickness = new Thickness(1),
        Padding = new Thickness(18, 14, 18, 18),
    };
    private bool _closing;
    private bool _wasActive;

    // The card floats over other windows, so its glass shows a capture of the screen behind it, refreshed
    // while it is open so moving windows show through. The card is left out of each capture only for the
    // moment it takes, so it still shows in screenshots.
    private readonly LiquidGlass _liquid = new();
    private readonly LiveBackdrop _backdrop;
    private readonly GlassShadow _shadow = new(20, 4);
    private LiquidGlass.Source? _behind;
    private WriteableBitmap? _glass;
    private ImageBrush? _glassBrush;
    private bool _rendered;

    // Opening and closing, like an app in iOS 26: the card grows out of the pill on a spring, its
    // corners flowing from the pill's round ends to the card's radius, the glass bent along the moving edge.
    private const double OpenSeconds = 0.55;   // the spring has settled well before this
    private const double CloseSeconds = 0.24;
    private const double Damping = 0.78;       // a light overshoot, about 2 %
    private const double Stiffness = 15;       // natural frequency, rad/s
    private readonly Grid _root = new();
    private readonly Grid _scaled = new();
    private readonly Grid _shape = new();
    // Glass and tint go under the month, the outline over it; both only while animating.
    private readonly Canvas _anim = new() { IsHitTestVisible = false, Visibility = Visibility.Collapsed };
    private readonly Canvas _animFront = new() { IsHitTestVisible = false, Visibility = Visibility.Collapsed };
    private readonly Image _animGlass = new() { Stretch = Stretch.Fill };
    private readonly Border _animTint = new();
    private readonly Border _animOutline = new();
    private double _animOutlineThickness = 1;
    private Brush _animOutlineBrush = Brushes.Transparent;
    // The card's thin border as its own layer: a smooth-corner mask would cut the card's own border at the corners.
    private readonly ShapeLayer _cardOutline = new(line: 1) { IsHitTestVisible = false };
    private Rect _from, _to;                   // the pill and the card, in window units
    private double _fromRadius, _toRadius;
    private double _fromBand, _toBand;          // liquid glass band widths, in window units
    private double _progress;                  // 0 = the pill, 1 = the card
    private bool _animating, _dismissing;
    private long _animStartTicks;
    private double _animFrom;
    private Native.RECT _animArea;             // screen pixels the animation covers (the pill and the card)

    // Where OnSourceInitialized put the window, in screen pixels. The window only gets there a little later,
    // so screen positions are worked out from this rather than from where the window happens to be.
    private bool _placed, _opened;
    private int _windowX, _windowY;
    private double _dpi = 1;
    private Native.RECT _pillPx;

    /// <summary>The side of the screen the dock lies along, in its process: beside an upright one, cards open next to it.</summary>
    internal static DockEdge DockSide { get; set; }

    protected CardWindow(Window anchor, Func<Native.RECT?> anchorRect, double scale)
    {
        (_anchor, _anchorRect, _anchorScale) = (anchor, anchorRect, scale);

        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        ResizeMode = ResizeMode.NoResize;
        ShowInTaskbar = false;
        Topmost = true;
        SizeToContent = SizeToContent.WidthAndHeight;
        WindowStartupLocation = WindowStartupLocation.Manual;
        FontFamily = new FontFamily("Segoe UI Variable Display, Segoe UI");

        _shape.Margin = new Thickness(ShadowMargin);
        if (SettingsStore.Current.WidgetShadow)
            _shape.Children.Add(_shadow);
        _shape.Children.Add(_frostLayer);
        _shape.Children.Add(_tint);
        _shape.Children.Add(_card);
        _shape.Children.Add(_cardOutline);
        _card.BorderBrush = Brushes.Transparent; // keeps the layout; the visible line is _cardOutline
        _frostLayer.SizeChanged += (_, _) => ApplyShape();
        _scaled.LayoutTransform = new ScaleTransform(scale, scale);
        _scaled.Children.Add(_shape);
        _anim.Children.Add(_animGlass);
        _anim.Children.Add(_animTint);
        _animFront.Children.Add(_animOutline);
        _root.Children.Add(_anim);
        _root.Children.Add(_scaled);
        _root.Children.Add(_animFront);
        _root.Opacity = 0; // nothing shows until Open has set up the first frame
        Content = _root;

        KeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape)
                CloseOnce();
        };
        // Close on focus loss only once it had focus, so a late activation elsewhere can't close it at once.
        Activated += (_, _) => _wasActive = true;
        Deactivated += (_, _) =>
        {
            if (_wasActive && !StaysOpen)
                CloseOnce();
        };
        Closing += (_, _) => _closing = true;
        SizeChanged += (_, _) => Reposition();

        GpuGlass.Warm();
        _backdrop = new LiveBackdrop(
            () => _animating || _part is not null || !_placed || _frostLayer.ActualHeight <= 0 ? null : (CaptureArea(CardOnScreen(), CardReach), new WindowInteropHelper(this).Handle),
            behind =>
            {
                _behind = behind;
                UpdateLook();
            });
        Backdrop.Changed += UpdateLook;
        Closed += (_, _) =>
        {
            CompositionTarget.Rendering -= OnFrame;
            StopUnfolding();
            _backdrop.Stop();
            Backdrop.Changed -= UpdateLook;
        };
    }

    /// <summary>What the card shows.</summary>
    protected UIElement Body
    {
        set => _card.Child = value;
    }

    protected Thickness BodyPadding
    {
        set => _card.Padding = value;
    }

    /// <summary>True while losing the focus must not close the card.</summary>
    protected virtual bool StaysOpen => false;

    /// <summary>The text colour (Foreground) is set or has changed.</summary>
    protected virtual void Render()
    {
    }

    /// <summary>Whether it grows out of what was clicked; else it is just there.</summary>
    protected virtual bool Grows => true;

    private void CloseOnce() => Dismiss();

    /// <summary>Closes the card, folding it back into where it came from first when animations are on.</summary>
    public void Dismiss()
    {
        if (_closing || _dismissing)
            return;
        if (!AnimationsOn || !Grows || !_placed || _anchorRect() is null)
        {
            Close();
            return;
        }
        _dismissing = true;
        StopUnfolding();
        _backdrop.Stop();
        if (!_animating)
            SetShapes();
        // A fresh capture of the whole area: the live ones only cover the card.
        if (CaptureBehind(_animArea, LiquidGlass.Reach(MaxRadiusPx) + 8) is { } behind)
            _behind = behind;
        if (_behind is not null)
            _liquid.Prepare(Inflate(_animArea, 0.06), MaxRadiusPx, _behind);
        BeginAnimation(_animating ? _progress : 1);
    }

    // In the dock's process its own animation settings count too.
    private static bool InDock => SettingsStore.ReadOnly;

    private static bool AnimationsOn => SystemParameters.ClientAreaAnimation &&
        (!InDock || SettingsStore.Current.TaskbarAnimation);

    /// <summary>Opens with the animation, or just shows the card when animations are off.</summary>
    private void Open()
    {
        _root.Opacity = 1;
        _opened = true;
        if (!_placed)
        {
            UpdateLook();
            return;
        }
        var card = SetShapes();
        if (!AnimationsOn || !Grows)
        {
            _behind = CaptureBehind(card, CardReach);
            UpdateLook();
            _backdrop.Start();
            return;
        }

        _behind = CaptureBehind(_animArea, LiquidGlass.Reach(MaxRadiusPx) + 8);
        if (_behind is null)
        {
            UpdateLook();
            return;
        }
        _liquid.Prepare(Inflate(_animArea, 0.06), MaxRadiusPx, _behind);
        Foreground = WidgetWindow.UsesDarkText(Luminance(_behind, card)) ? WidgetWindow.DarkText : WidgetWindow.LightText;
        Render();
        _rendered = true;
        BeginAnimation(0);
    }

    /// <summary>Works out the two shapes the animation goes between; returns the card in screen pixels.</summary>
    private Native.RECT SetShapes()
    {
        _to = _frostLayer.TransformToAncestor(_root).TransformBounds(new Rect(0, 0, _frostLayer.ActualWidth, _frostLayer.ActualHeight));
        var card = ToScreen(_to);
        var pill = _pillPx;
        _from = FromScreen(pill);
        // Start from the clock's own shape: its corner radius and glass band, scaled to its size on screen.
        var pillScale = _from.Height / WidgetWindow.PillHeight;
        _fromRadius = WidgetWindow.PillRadius * pillScale;
        _fromBand = Math.Max(_fromRadius, WidgetWindow.PillMinBand * pillScale);
        var cardScale = _to.Height / Math.Max(1, _frostLayer.ActualHeight);
        _toRadius = CornerRadius * cardScale;
        _toBand = Math.Max(_toRadius, MinBand * cardScale);
        _animArea = new Native.RECT
        {
            Left = Math.Min(pill.Left, card.Left),
            Top = Math.Min(pill.Top, card.Top),
            Right = Math.Max(pill.Right, card.Right),
            Bottom = Math.Max(pill.Bottom, card.Bottom),
        };
        return card;
    }

    /// <summary>Screen pixels per window unit.</summary>
    private double PixelsPerUnit => _dpi;

    /// <summary>The larger corner radius of the two shapes, in screen pixels (how far the glass can bend).</summary>
    private double MaxRadiusPx => Math.Max(_fromBand, _toBand) * PixelsPerUnit;

    /// <summary>A screen rectangle in window units, from where the window was placed.</summary>
    private Rect FromScreen(Native.RECT r) =>
        new((r.Left - _windowX) / _dpi, (r.Top - _windowY) / _dpi, (r.Right - r.Left) / _dpi, (r.Bottom - r.Top) / _dpi);

    /// <summary>A rectangle in window units on screen, from where the window was placed.</summary>
    private Native.RECT ToScreen(Rect r) => new()
    {
        Left = _windowX + (int)Math.Round(r.Left * _dpi),
        Top = _windowY + (int)Math.Round(r.Top * _dpi),
        Right = _windowX + (int)Math.Round(r.Right * _dpi),
        Bottom = _windowY + (int)Math.Round(r.Bottom * _dpi),
    };

    private static Native.RECT Inflate(Native.RECT r, double share)
    {
        var dx = (int)Math.Ceiling((r.Right - r.Left) * share);
        var dy = (int)Math.Ceiling((r.Bottom - r.Top) * share);
        return new Native.RECT { Left = r.Left - dx, Top = r.Top - dy, Right = r.Right + dx, Bottom = r.Bottom + dy };
    }

    /// <summary>Switches to the animation layers and starts from <paramref name="from"/> (0 = pill, 1 = card).</summary>
    private void BeginAnimation(double from)
    {
        _animating = true;
        _animFrom = from;
        _animStartTicks = 0; // the clock starts at the first frame on screen, so the start isn't skipped
        _frostLayer.Visibility = _shadow.Visibility = Visibility.Hidden;
        _tint.Background = Brushes.Transparent;
        _cardOutline.Visibility = Visibility.Hidden;
        _animTint.Background = WidgetWindow.TintBrush();
        _animOutlineBrush = WidgetWindow.TintBorder();
        _animOutlineThickness = _to.Height / Math.Max(1, _frostLayer.ActualHeight);
        _anim.Visibility = Visibility.Visible;
        _animFront.Visibility = Visibility.Visible;
        ApplyFrame(from);
        CompositionTarget.Rendering -= OnFrame;
        CompositionTarget.Rendering += OnFrame;
    }

    private void OnFrame(object? sender, EventArgs e)
    {
        if (_animStartTicks == 0)
            _animStartTicks = DateTime.UtcNow.Ticks;
        var t = (DateTime.UtcNow.Ticks - _animStartTicks) / (double)TimeSpan.TicksPerSecond;
        // Every frame of the screen: the dock's frame rate is for its icons, and skipping frames here makes the card jerk.
        if (_dismissing)
        {
            var k = Math.Min(1, t / CloseSeconds);
            var eased = k < 0.5 ? 4 * k * k * k : 1 - Math.Pow(-2 * k + 2, 3) / 2; // ease in-out
            ApplyFrame(_animFrom * (1 - eased));
            if (k >= 1)
            {
                CompositionTarget.Rendering -= OnFrame;
                Close();
            }
            return;
        }

        if (t >= OpenSeconds)
        {
            CompositionTarget.Rendering -= OnFrame;
            ApplyFrame(1);
            EndOpening();
            return;
        }
        ApplyFrame(_animFrom + (1 - _animFrom) * Spring(t));
    }

    /// <summary>A damped spring from 0 to 1 that overshoots slightly and settles.</summary>
    private static double Spring(double t)
    {
        var w = Stiffness;
        var wd = w * Math.Sqrt(1 - Damping * Damping);
        return 1 - Math.Exp(-Damping * w * t) * (Math.Cos(wd * t) + Damping * w / wd * Math.Sin(wd * t));
    }

    /// <summary>Lays out one frame: the glass, tint and outline in the in-between shape, the month clipped to it.</summary>
    private void ApplyFrame(double p)
    {
        _progress = p;
        var rect = new Rect(
            _from.X + (_to.X - _from.X) * p,
            _from.Y + (_to.Y - _from.Y) * p,
            Math.Max(1, _from.Width + (_to.Width - _from.Width) * p),
            Math.Max(1, _from.Height + (_to.Height - _from.Height) * p));
        var radius = Math.Min(_fromRadius + (_toRadius - _fromRadius) * Math.Clamp(p, 0, 1), Math.Min(rect.Width, rect.Height) / 2);

        foreach (FrameworkElement layer in new FrameworkElement[] { _animGlass, _animTint, _animOutline })
        {
            Canvas.SetLeft(layer, rect.X);
            Canvas.SetTop(layer, rect.Y);
            layer.Width = rect.Width;
            layer.Height = rect.Height;
        }
        Corners.Shape(_animTint, radius, rect.Width, rect.Height);
        Corners.Outline(_animOutline, radius, rect.Width, rect.Height, _animOutlineThickness, _animOutlineBrush);

        // The glass for this exact shape; at half resolution while it moves, which the eye can't tell.
        var px = ToScreen(rect);
        var settings = SettingsStore.Current;
        var refraction = settings.LiquidGlass ? settings.Refraction / 100.0 : 0;
        var band = _fromBand + (_toBand - _fromBand) * Math.Clamp(p, 0, 1);
        if (_behind is not null)
            _animGlass.Source = _liquid.Render(px, refraction, radius * PixelsPerUnit, _behind, step: 2, minBand: band * PixelsPerUnit, smooth: Corners.Smooth);

        // The month shows through the shape and fades in early, while the shape is still growing.
        var local = _root.TransformToVisual(_shape).TransformBounds(rect);
        var scale = local.Height / rect.Height;
        _shape.Clip = Corners.Clip(local, radius * scale);
        if (_card.Child is UIElement month)
            month.Opacity = Math.Clamp((p - 0.12) / 0.38, 0, 1);
    }

    /// <summary>The card has arrived: back to the normal layers and live captures.</summary>
    private void EndOpening()
    {
        _animating = false;
        _anim.Visibility = Visibility.Collapsed;
        _animFront.Visibility = Visibility.Collapsed;
        _shape.Clip = null;
        if (_card.Child is UIElement month)
            month.Opacity = 1;
        _frostLayer.Visibility = _shadow.Visibility = Visibility.Visible;
        _cardOutline.Visibility = Visibility.Visible;
        Reposition(); // the content may have changed meanwhile
        UpdateLook();
        _backdrop.Start();
    }

    /// <summary>How far around the card a capture has to reach for its blur and bent edge.</summary>
    private int CardReach => LiquidGlass.Reach(Math.Max(CornerRadius, MinBand) * _dpi * _anchorScale) + 8;

    /// <summary>A new capture of what is behind the card, so windows moving behind it show through.</summary>
    private void RefreshBehind()
    {
        if (_animating || !_placed || _frostLayer.ActualHeight <= 0)
            return;
        if (CaptureBehind(CardOnScreen(), CardReach) is { } behind)
        {
            _behind = behind;
            UpdateLook();
        }
    }

    /// <summary>Opens centred below the clock, above or beside it when there is no room, inside the monitor's work area.</summary>
    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        var hwnd = new WindowInteropHelper(this).Handle;
        Native.SetToolWindow(hwnd);
        ((UIElement)Content).Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        FitScreen();
        Place();
        Open(); // without a place to grow from, it shows the card without the animation
    }

    /// <summary>Keeps the card where it belongs when its content changes size.</summary>
    protected void Reposition()
    {
        if (!_placed || !_opened || _animating || _part is not null || _closing || _dismissing)
            return;
        var before = CardOnScreen();
        Place();
        if (!CardOnScreen().Equals(before))
            RefreshBehind();
    }

    protected Native.RECT CardOnScreen() =>
        ToScreen(_frostLayer.TransformToAncestor(_root).TransformBounds(new Rect(0, 0, _frostLayer.ActualWidth, _frostLayer.ActualHeight)));

    /// <summary>Makes a card taller than the screen smaller: many cities next to a clock scaled up, or a low screen.</summary>
    private void FitScreen()
    {
        var work = Native.WorkAreaOf(new WindowInteropHelper(_anchor).Handle);
        var room = (work.Bottom - work.Top) / VisualTreeHelper.GetDpi(_anchor).DpiScaleX;
        var height = _scaled.DesiredSize.Height + (Spare - ShadowMargin * 2) * _anchorScale; // the shadow may hang over the edge
        if (height <= room || room <= 0)
            return;
        _anchorScale *= room / height;
        _scaled.LayoutTransform = new ScaleTransform(_anchorScale, _anchorScale);
        ((UIElement)Content).Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
    }

    private void Place()
    {
        if (_anchorRect() is not { } pill)
            return;
        var hwnd = new WindowInteropHelper(this).Handle;
        var dpi = VisualTreeHelper.GetDpi(_anchor).DpiScaleX;
        var (size, extended) = (_scaled.DesiredSize, _scaled.Margin); // the size includes the last extension below
        var width = (int)Math.Ceiling((size.Width - extended.Left - extended.Right) * dpi);
        var height = (int)Math.Ceiling((size.Height - extended.Top - extended.Bottom) * dpi);
        var margin = (int)Math.Round(ShadowMargin * _anchorScale * dpi);
        var gap = (int)Math.Round(Gap * _anchorScale * dpi);
        var work = Native.WorkAreaOf(new WindowInteropHelper(_anchor).Handle);

        (int X, int Y) Spot(int height)
        {
            var x = Math.Max(work.Left - margin, Math.Min((pill.Left + pill.Right - width) / 2, work.Right + margin - width));
            var y = pill.Bottom + gap - margin;
            if (y + height - margin > work.Bottom)
                y = pill.Top - gap + margin - height;
            if (y < work.Top - margin)
            {
                // Too tall for either: beside the clock where that is possible, rather than over it.
                y = Math.Max(work.Top - margin, Math.Min((pill.Top + pill.Bottom - height) / 2, work.Bottom + margin - height));
                int right = pill.Right + gap - margin, left = pill.Left - gap + margin - width;
                if (right + width - margin <= work.Right)
                    x = right;
                else if (left + margin >= work.Left)
                    x = left;
            }
            if (DockSide is DockEdge.Left or DockEdge.Right)
            {
                x = DockSide == DockEdge.Left ? pill.Right + gap - margin : pill.Left - gap + margin - width;
                y = Math.Max(work.Top - margin, Math.Min((pill.Top + pill.Bottom - height) / 2, work.Bottom + margin - height));
            }
            return (x, y);
        }

        var (x, y) = Spot(height);
        // The window also covers the clock, so the opening can start from it, and the place the card may unfold into,
        // so it needn't change then. Those parts stay transparent, and clicks go through them.
        var tall = height + (int)Math.Ceiling(Spare * _anchorScale * dpi);
        var (tallX, tallY) = Spot(tall);
        int extendLeft = Math.Max(0, x - Math.Min(pill.Left, tallX)), extendTop = Math.Max(0, y - Math.Min(pill.Top, tallY));
        int extendRight = Math.Max(0, Math.Max(pill.Right, tallX + width) - (x + width)), extendBottom = Math.Max(0, Math.Max(pill.Bottom, tallY + tall) - (y + height));
        _scaled.Margin = new Thickness(extendLeft / dpi, extendTop / dpi, extendRight / dpi, extendBottom / dpi);
        x -= extendLeft;
        y -= extendTop;
        Native.SetWindowPos(hwnd, IntPtr.Zero, x, y, 0, 0, Native.SWP_NOSIZE | Native.SWP_NOZORDER | Native.SWP_NOACTIVATE);
        // WPF would otherwise move the window to its own Left/Top once it is shown.
        Left = x / dpi;
        Top = y / dpi;
        (_placed, _windowX, _windowY, _dpi, _pillPx) = (true, x, y, dpi, pill);
        UpdateLayout();
    }

    /// <summary>
    /// Same layers as a widget: glass, the tint and the thin border. The glass is the screen behind the card,
    /// blurred, and bent at the rounded corners when liquid glass is on.
    /// </summary>
    private void UpdateLook()
    {
        if (_animating)
            return; // the animation draws its own layers
        ApplyShape();

        if (_placed && _behind is { } behind && _frostLayer.ActualHeight > 0 &&
            ToScreen(_frostLayer.TransformToAncestor(_root).TransformBounds(new Rect(0, 0, _frostLayer.ActualWidth, _frostLayer.ActualHeight))) is var glassRect &&
            (glassRect.Bottom - glassRect.Top) / _frostLayer.ActualHeight is var pixelsPerUnit)
        {
            var settings = SettingsStore.Current;
            var refraction = settings.LiquidGlass ? settings.Refraction / 100.0 : 0;
            if (_liquid.Render(glassRect, refraction, CornerRadius * pixelsPerUnit, behind, step: _part is null ? 1 : 2, minBand: MinBand * pixelsPerUnit, smooth: Corners.Smooth) is { } glass)
            {
                if (_glass != glass)
                    (_glass, _glassBrush) = (glass, new ImageBrush(glass) { Stretch = Stretch.Fill });
                _frostLayer.Background = _glassBrush;
                _tint.Background = WidgetWindow.TintBrush();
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
            _tint.Background = WidgetWindow.TintBrush();
            Foreground = WidgetWindow.UsesDarkText(Backdrop.Luminance(area)) ? WidgetWindow.DarkText : WidgetWindow.LightText;
        }
        else
        {
            // The card can cover other windows, so without the frost it needs a solid background.
            _frostLayer.Background = (Brush)FindResource("Menu.Background");
            _tint.Background = Brushes.Transparent;
            Foreground = (Brush)FindResource("Menu.Text");
        }
        Render();
        _rendered = true;
    }

    /// <summary>The card's corners (round or smooth) and its thin border, for its current size.</summary>
    private void ApplyShape()
    {
        double w = _frostLayer.ActualWidth, h = _frostLayer.ActualHeight;
        _frostLayer.Shape(CornerRadius, w, h);
        _shadow.Shape(CornerRadius, w, h);
        _tint.Shape(CornerRadius, w, h);
        _cardOutline.Shape(CornerRadius, w, h);
        _cardOutline.Background = WidgetWindow.TintBorder();
    }

    /// <summary>The screen around the card, without the card itself.</summary>
    private LiquidGlass.Source? CaptureBehind(Native.RECT card, int margin)
    {
        var area = CaptureArea(card, margin);
        return Native.CaptureScreenWithout(new WindowInteropHelper(this).Handle, area) is { } pixels
            ? new LiquidGlass.Source(pixels, area)
            : null;
    }

    private static Native.RECT CaptureArea(Native.RECT card, int margin)
    {
        var screen = Native.VirtualScreen();
        return new Native.RECT
        {
            Left = Math.Max(screen.Left, card.Left - margin),
            Top = Math.Max(screen.Top, card.Top - margin),
            Right = Math.Min(screen.Right, card.Right + margin),
            Bottom = Math.Min(screen.Bottom, card.Bottom + margin),
        };
    }

    /// <summary>Average relative luminance (0..1) of the capture under the card, for the text colour.</summary>
    internal static double Luminance(LiquidGlass.Source s, Native.RECT card)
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
}
