using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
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

    private static double CornerRadius => Glass.Rounded(FullCornerRadius);

    private readonly Window _anchor;
    private readonly Func<Native.RECT?> _anchorRect; // the pill it opens from, in screen pixels
    private double _anchorScale;
    private readonly Glass _glass = new() { Floats = true };
    private readonly Border _card = new()
    {
        BorderThickness = new Thickness(1),
        Padding = new Thickness(18, 14, 18, 18),
    };
    private bool _closing;
    private bool _wasActive;

    // The card floats over other windows, so its glass shows a capture of the screen behind it, refreshed
    // while it is open so moving windows show through. The card is left out of each capture only for the
    // moment it takes, so it still shows in screenshots.
    private readonly LiveBackdrop _backdrop;
    private LiquidGlass.Source? _behind;
    private bool _rendered;

    // Opening and closing, like an app in iOS 26: the card grows out of the pill and settles, its
    // corners flowing from the pill's round ends to the card's radius, the glass bent along the moving edge.
    private const double OpenSeconds = 0.34, CloseSeconds = 0.24, ShadowSeconds = 0.16;
    private readonly Motion _growth, _shadow; // the shadow only comes once the card has arrived

    private readonly Grid _root = new();
    private readonly Grid _scaled = new();
    private readonly Grid _shape = new();
    // The glass that takes the card's place on the way, in the window's units.
    private readonly Canvas _anim = new() { IsHitTestVisible = false, Visibility = Visibility.Collapsed };
    private readonly Glass _moving = new(shadow: 0) { Floats = true };
    private Rect _from, _to;                   // the pill and the card, in window units
    private double _fromRadius, _toRadius;
    private double _fromBand, _toBand;          // liquid glass band widths, in window units
    private double _progress;                  // 0 = the pill, 1 = the card
    private bool _animating, _dismissing;
    private Native.RECT _animArea;             // screen pixels the animation covers (the pill and the card)

    // Where OnSourceInitialized put the window, in screen pixels. The window only gets there a little later,
    // so screen positions are worked out from this rather than from where the window happens to be.
    private bool _placed, _opened;
    private int _windowX, _windowY;
    private double _dpi = 1;
    private Native.RECT _pillPx;

    // Something that stands on the card's upper edge, half out of it
    private double _above;

    protected GlassFrame? Crown { get; private set; }

    /// <summary>Puts the element in the middle of the upper edge, so much of it above the card.</summary>
    protected void SetCrown(GlassFrame crown, double above)
    {
        if (Crown is not null)
            _scaled.Children.Remove(Crown);
        (Crown, _above) = (crown, above);
        (crown.HorizontalAlignment, crown.VerticalAlignment, crown.Margin) = (HorizontalAlignment.Center, VerticalAlignment.Top, new Thickness(0, ShadowMargin, 0, 0));
        crown.RenderTransformOrigin = new Point(0.5, 0.5);
        _shape.Margin = new Thickness(ShadowMargin, ShadowMargin + above, ShadowMargin, ShadowMargin);
        _scaled.Children.Add(crown);
        if (_animating)
            FrameCrown(_progress);
        else if (_opened)
        {
            UpdateLayout();
            UpdateLook();
        }
    }

    /// <summary>The card in screen pixels, with what stands out of it.</summary>
    private Native.RECT GlassOnScreen()
    {
        var card = CardOnScreen();
        card.Top -= (int)Math.Ceiling(_above * _anchorScale * _dpi);
        return card;
    }

    /// <summary>The crown comes last and goes first.</summary>
    private void FrameCrown(double progress)
    {
        if (Crown is null)
            return;
        var share = Math.Clamp((progress - 0.5) / 0.45, 0, 1);
        Crown.Opacity = share;
        Crown.RenderTransform = share >= 1 ? Transform.Identity : new ScaleTransform(0.7 + 0.3 * share, 0.7 + 0.3 * share);
    }

    /// <summary>The scale it is shown at, less than asked for on a low screen.</summary>
    protected double CardScale => _anchorScale;

    /// <summary>Room to keep free on the right for a second card, in units.</summary>
    protected virtual double Companion => 0;

    /// <summary>Whether it opens in the middle of the screen, still next to the dock.</summary>
    protected virtual bool Centred => false;

    /// <summary>For that second card: the first one in screen pixels, and the gap between them in units.</summary>
    protected virtual (Native.RECT Card, double Gap)? NextTo => null;

    protected virtual void OnDismissing()
    {
    }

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
        _shape.Children.Add(_glass);
        _shape.Children.Add(_card);
        _card.BorderBrush = Brushes.Transparent; // keeps the layout; the visible line is the glass's
        _glass.SizeChanged += (_, _) => UpdateLook();
        _scaled.LayoutTransform = new ScaleTransform(scale, scale);
        _scaled.Children.Add(_shape);
        _anim.Children.Add(_moving);
        _root.Children.Add(_anim);
        _root.Children.Add(_scaled);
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
        (_growth, _slide, _unfold) = (new Motion(ApplyFrame), new Motion(SlideFrame), new Motion(UnfoldFrame));
        _shadow = new Motion(share => _glass.ShadowShare = share);

        GpuGlass.Warm();
        _backdrop = new LiveBackdrop(
            () => _animating || _part is not null || !_placed || _glass.ActualHeight <= 0 ? null : (Glass.Area(GlassOnScreen(), CardBand), new WindowInteropHelper(this).Handle),
            behind =>
            {
                _behind = behind;
                UpdateLook();
            });
        Glass.Changed += UpdateLook;
        Closed += (_, _) =>
        {
            _growth.Stop();
            _shadow.Stop();
            StopUnfolding();
            StopSliding();
            _backdrop.Stop();
            StopWatchingFront();
            Glass.Changed -= UpdateLook;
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

    /// <summary>
    /// What a click on the button of a card does: opens it, or closes the one that is open. <paramref name="keep"/> notes
    /// the open one, and null once it is gone.
    /// </summary>
    public static T? OpenOrClose<T>(T? open, Func<T> create, Action<T?> keep) where T : CardWindow
    {
        if (open is not null)
        {
            open.Dismiss();
            return null;
        }
        var card = create();
        keep(card);
        card.Closed += (_, _) =>
        {
            keep(null);
            MemoryTrim.Schedule();
        };
        card.Show();
        card.TakeFocus();
        return card;
    }

    /// <summary>So that it closes when it loses it again.</summary>
    protected internal void TakeFocus()
    {
        var hwnd = new WindowInteropHelper(this).Handle;
        if (!Activate())
            Native.SetForegroundWindow(hwnd);
        if (Native.GetForegroundWindow() != hwnd)
            WatchFront();
    }

    private IntPtr _frontHook;
    private Native.WinEventProc? _onFront; // kept, as Windows calls it

    /// <summary>
    /// Windows refused the focus, as it does while its own panels are open (notifications, quick settings). WPF takes
    /// the card for active all the same and never hears that it isn't any more, so the card would stay for good:
    /// the next window that comes to the front closes it.
    /// </summary>
    private void WatchFront()
    {
        if (_frontHook != IntPtr.Zero)
            return;
        _onFront = (_, _, front, _, _, _, _) =>
        {
            if (!StaysOpen && front != new WindowInteropHelper(this).Handle)
                CloseOnce();
        };
        _frontHook = Native.SetWinEventHook(Native.EVENT_SYSTEM_FOREGROUND, Native.EVENT_SYSTEM_FOREGROUND, IntPtr.Zero, _onFront, 0, 0, Native.WINEVENT_OUTOFCONTEXT);
    }

    private void StopWatchingFront()
    {
        if (_frontHook != IntPtr.Zero)
            Native.UnhookWinEvent(_frontHook);
        _frontHook = IntPtr.Zero;
    }

    /// <summary>Closes the card, folding it back into where it came from first when animations are on.</summary>
    public void Dismiss()
    {
        if (_closing || _dismissing || _resting)
            return;
        StopWatchingFront();
        if (SlidesNow && _placed && !_hidden)
        {
            _dismissing = true;
            StopUnfolding();
            _backdrop.Stop();
            Slide(false);
            OnDismissing();
            return;
        }
        if (Slides || !Motion.On || !Grows || !_placed || _anchorRect() is null)
        {
            _dismissing = true;
            OnDismissing();
            Finish();
            return;
        }
        OnDismissing();
        _dismissing = true;
        StopUnfolding();
        _backdrop.Stop();
        if (!_animating)
            SetShapes();
        // A fresh capture of the whole area: the live ones only cover the card.
        if (CaptureBehind(_animArea, MaxRadiusPx) is { } behind)
            _behind = behind;
        if (_behind is not null)
            _moving.Prepare(Inflate(_animArea, 0.06), MaxRadiusPx, _behind);
        BeginAnimation(_animating ? _progress : 1);
    }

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
        if (_preparing)
        {
            _behind = CaptureBehind(GlassOnScreen(), CardBand);
            UpdateLook();
            return;
        }
        if (SlidesNow)
        {
            _behind = CaptureBehind(GlassOnScreen(), CardBand);
            UpdateLook();
            _slid = 0;
            Slide(true);
            return;
        }
        SetShapes();
        if (!Motion.On || !Grows)
        {
            _behind = CaptureBehind(GlassOnScreen(), CardBand);
            UpdateLook();
            _backdrop.Start();
            return;
        }

        _behind = CaptureBehind(_animArea, MaxRadiusPx);
        if (_behind is null)
        {
            UpdateLook();
            return;
        }
        _moving.Prepare(Inflate(_animArea, 0.06), MaxRadiusPx, _behind);
        BeginAnimation(0);
    }

    /// <summary>Works out the two shapes the animation goes between.</summary>
    private void SetShapes()
    {
        _to = _glass.TransformToAncestor(_root).TransformBounds(new Rect(0, 0, _glass.ActualWidth, _glass.ActualHeight));
        var card = ToScreen(_to);
        var pill = _pillPx;
        _from = FromScreen(pill);
        // Start from the clock's own shape: its corner radius and glass band, scaled to its size on screen.
        var pillScale = _from.Height / WidgetWindow.PillHeight;
        _fromRadius = WidgetWindow.PillRadius * pillScale;
        _fromBand = Math.Max(_fromRadius, WidgetWindow.PillMinBand * pillScale);
        var cardScale = _to.Height / Math.Max(1, _glass.ActualHeight);
        _toRadius = CornerRadius * cardScale;
        _toBand = Math.Max(_toRadius, MinBand * cardScale);
        _animArea = new Native.RECT
        {
            Left = Math.Min(pill.Left, card.Left),
            Top = Math.Min(pill.Top, card.Top),
            Right = Math.Max(pill.Right, card.Right),
            Bottom = Math.Max(pill.Bottom, card.Bottom),
        };
    }

    /// <summary>The larger corner radius of the two shapes, in screen pixels (how far the glass can bend).</summary>
    private double MaxRadiusPx => Math.Max(_fromBand, _toBand) * _dpi;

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
        _onItsWay = this;
        _glass.Visibility = Visibility.Hidden;
        _anim.Visibility = Visibility.Visible;
        ApplyFrame(from);
        TakeText(_moving);
        if (_dismissing)
            _growth.Go(from, 0, CloseSeconds, Motion.Smooth, Finish);
        else
            _growth.Go(from, 1, OpenSeconds, Motion.Settle, EndOpening); // not past its size: creeping back, its edge would flicker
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
        rect = FromScreen(ToScreen(rect)); // whole pixels, or the thin line around it is now sharp, now two pixels wide and dim
        var radius = Math.Min(_fromRadius + (_toRadius - _fromRadius) * Math.Clamp(p, 0, 1), Math.Min(rect.Width, rect.Height) / 2);

        Canvas.SetLeft(_moving, rect.X);
        Canvas.SetTop(_moving, rect.Y);
        (_moving.Width, _moving.Height) = (rect.Width, rect.Height);
        // The glass for this exact shape; at half resolution while it moves, which the eye can't tell.
        _moving.Paint(ToScreen(rect), radius, _fromBand + (_toBand - _fromBand) * Math.Clamp(p, 0, 1), _behind, step: 2);

        // The month shows through the shape and fades in early, while the shape is still growing.
        var local = _root.TransformToVisual(_shape).TransformBounds(rect);
        var scale = local.Height / rect.Height;
        _shape.Clip = Corners.Clip(local, radius * scale);
        if (_card.Child is UIElement month)
            month.Opacity = Math.Clamp((p - 0.12) / 0.38, 0, 1);
        FrameCrown(p);
    }

    /// <summary>The card has arrived: back to the normal layers and live captures.</summary>
    private void EndOpening()
    {
        _animating = false;
        Arrived();
        _anim.Visibility = Visibility.Collapsed;
        _shape.Clip = null;
        if (_card.Child is UIElement month)
            month.Opacity = 1;
        FrameCrown(1);
        _glass.ShadowShare = 0;
        _glass.Visibility = Visibility.Visible;
        _shadow.Go(0, 1, ShadowSeconds, Motion.Smooth, () => { });
        Reposition(); // the content may have changed meanwhile
        UpdateLook();
        _backdrop.Start();
    }

    /// <summary>How wide the card's edge bends, in pixels.</summary>
    private double CardBand => Math.Max(CornerRadius, MinBand) * _dpi * _anchorScale;

    /// <summary>A new capture of what is behind the card, so windows moving behind it show through.</summary>
    private void RefreshBehind()
    {
        if (_animating || !_placed || _glass.ActualHeight <= 0)
            return;
        if (CaptureBehind(GlassOnScreen(), CardBand) is { } behind)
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
        if (SlidesNow && _placed)
            Hide(hwnd, true);
        Open(); // without a place to grow from, it shows the card without the animation
    }

    /// <summary>Keeps the card where it belongs when its content changes size.</summary>
    protected void Reposition()
    {
        if (!_placed || !_opened || _animating || _sliding || _part is not null || _closing || _dismissing)
            return;
        var before = CardOnScreen();
        Place();
        if (!CardOnScreen().Equals(before))
            RefreshBehind();
    }

    protected Native.RECT CardOnScreen() =>
        ToScreen(_glass.TransformToAncestor(_root).TransformBounds(new Rect(0, 0, _glass.ActualWidth, _glass.ActualHeight)));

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

        var companion = (int)Math.Round(Companion * _anchorScale * dpi);
        (int X, int Y) Spot(int height)
        {
            if (NextTo is var (card, apart))
                return (card.Right + (int)Math.Round(apart * _anchorScale * dpi) - margin, card.Bottom + margin - height);
            var x = Math.Max(work.Left - margin, Math.Min((pill.Left + pill.Right - width - companion) / 2, work.Right + margin - width - companion));
            if (Centred)
                x = (work.Left + work.Right - width - companion) / 2;
            var y = pill.Bottom + gap - margin;
            if (y + height - margin > work.Bottom)
                y = pill.Top - gap + margin - height;
            if (y < work.Top - margin)
            {
                // Too tall for either: beside the clock where that is possible, rather than over it.
                y = Math.Max(work.Top - margin, Math.Min((pill.Top + pill.Bottom - height) / 2, work.Bottom + margin - height));
                int right = pill.Right + gap - margin, left = pill.Left - gap + margin - width;
                if (Centred)
                    x = Math.Max(work.Left - margin, x);
                else if (right + width - margin <= work.Right)
                    x = right;
                else if (left + margin >= work.Left)
                    x = left;
            }
            if (DockSide is DockEdge.Left or DockEdge.Right)
            {
                x = DockSide == DockEdge.Left ? pill.Right + gap - margin : pill.Left - gap + margin - width - companion;
                y = Math.Max(work.Top - margin, Math.Min(((Centred ? work.Top + work.Bottom : pill.Top + pill.Bottom) - height) / 2, work.Bottom + margin - height));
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
        if (Slides)
            (extendLeft, extendTop, extendRight, extendBottom) = (0, 0, 0, 0); // nothing starts from the clock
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

    /// <summary>Paints the card's glass, and that of what stands on it, over the last picture of the screen behind them.</summary>
    private void UpdateLook()
    {
        if (_animating || !_opened || _resting)
            return; // the glass on the way is painted frame by frame
        var step = _part is null ? 1 : 2;
        if (_placed && _behind is { } behind && Crown is not null)
            _glass.Prepare(GlassOnScreen(), CardBand, behind); // one blur for both
        _glass.Paint(_placed ? CardOnScreen() : default, CornerRadius, MinBand, _placed ? _behind : null, step);
        if (Crown is { ActualHeight: > 0 } crown)
        {
            crown.Share(_glass);
            crown.Paint(ToScreen(crown.TransformToAncestor(_root).TransformBounds(new Rect(crown.RenderSize))), _placed ? _behind : null, step);
        }
        TakeText(_glass);
    }

    /// <summary>The content only needs drawing again when the text colour changes; the picture behind changes often.</summary>
    private void TakeText(Glass glass)
    {
        if (_rendered && ReferenceEquals(Foreground, glass.Text))
            return;
        Foreground = glass.Text;
        Render();
        _rendered = true;
    }

    /// <summary>The screen around the card, without the card itself.</summary>
    private LiquidGlass.Source? CaptureBehind(Native.RECT card, double band) => Glass.Behind(card, band, new WindowInteropHelper(this).Handle);
}
