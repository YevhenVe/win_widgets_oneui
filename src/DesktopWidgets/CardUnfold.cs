using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace DesktopWidgets;

/// <summary>A part of a card that opens and closes in place: the glass grows, and what is around the part makes room.</summary>
internal abstract partial class CardWindow
{
    private const double UnfoldSeconds = 0.30, FoldSeconds = 0.22;

    private FrameworkElement? _part; // the one moving
    private Action<double>? _follow;
    private bool _unfolding;         // or folding
    private double _unfoldFrom, _unfolded; // 0 closed .. 1 open
    private long _unfoldStart;
    private Native.RECT _closedCard, _openCard; // in screen pixels
    private readonly Dictionary<UIElement, double> _closedAt = new(); // how far from its open place each neighbour is when closed, in pixels

    /// <summary>How much higher the card can become by unfolding; the window keeps that room free.</summary>
    protected double Spare { get; set; }

    /// <summary>Opens or closes the part; <paramref name="follow"/> is told how far open it is, 0 to 1. A second click turns it round on the way.</summary>
    protected void Unfold(FrameworkElement part, Action<double> follow)
    {
        if (!_opened || !_placed || _animating || _dismissing || _closing)
            return;
        if (_part is not null)
        {
            (_unfolding, _unfoldFrom, _unfoldStart) = (!_unfolding, _unfolded, 0);
            return;
        }
        var open = part.Visibility != Visibility.Visible;
        if (open)
        {
            var neighbours = ((Panel)part.Parent).Children.Cast<UIElement>().Where(c => c != part).ToList();
            _closedCard = CardOnScreen();
            var before = neighbours.Select(ScreenTop).ToList();
            SetOpen(part, true);
            _openCard = CardOnScreen();
            _closedAt.Clear();
            for (var i = 0; i < neighbours.Count; i++)
                _closedAt[neighbours[i]] = before[i] - ScreenTop(neighbours[i]);
        }
        if (!AnimationsOn)
        {
            if (!open)
                SetOpen(part, false);
            follow(open ? 1 : 0);
            RefreshBehind();
            return;
        }
        (_part, _follow, _unfolding, _unfoldFrom, _unfoldStart) = (part, follow, open, open ? 0 : 1, 0);
        // One picture of what is behind for the whole way.
        if (CaptureBehind(_openCard, CardReach) is { } behind)
        {
            _behind = behind;
            _liquid.Prepare(Inflate(_openCard, 0.06), Math.Max(CornerRadius, MinBand) * _dpi * _anchorScale, behind);
        }
        UnfoldFrame(_unfoldFrom);
        CompositionTarget.Rendering += OnUnfoldFrame;
    }

    private double ScreenTop(UIElement element) => _windowY + element.TranslatePoint(default, _root).Y * _dpi;

    /// <summary>Lays the card out with the part there or not, in one go: the window itself stays as it is.</summary>
    private void SetOpen(FrameworkElement part, bool open)
    {
        Spare = open ? 0 : part.ActualHeight;
        part.Visibility = open ? Visibility.Visible : Visibility.Collapsed;
        _scaled.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        Place();
    }

    private void OnUnfoldFrame(object? sender, EventArgs e)
    {
        var now = DateTime.UtcNow.Ticks;
        if (_unfoldStart == 0)
            _unfoldStart = now;
        var k = Math.Min(1, (now - _unfoldStart) / (double)TimeSpan.TicksPerSecond / (_unfolding ? UnfoldSeconds : FoldSeconds));
        var eased = 1 - Math.Pow(1 - k, 3);
        UnfoldFrame(_unfoldFrom + ((_unfolding ? 1 : 0) - _unfoldFrom) * eased);
        if (k < 1)
            return;
        var part = _part!;
        StopUnfolding();
        if (!_unfolding)
        {
            SetOpen(part, false);
            UnfoldLayers(0, 0);
        }
        UpdateLook();
    }

    /// <summary>One frame, drawn over the open layout: the glass as high as it is by now, everything moved to where it would be.</summary>
    private void UnfoldFrame(double share)
    {
        _unfolded = share;
        var unit = _dpi * _anchorScale;
        var left = 1 - share;
        UnfoldLayers((_closedCard.Top - _openCard.Top) / unit * left, (_openCard.Bottom - _closedCard.Bottom) / unit * left);
        foreach (var (neighbour, away) in _closedAt)
            neighbour.RenderTransform = new TranslateTransform(0, away / unit * left);
        // The part hangs on the line above it and is uncovered from there.
        var siblings = ((Panel)_part!.Parent).Children;
        var above = siblings.IndexOf(_part) is > 0 and var at ? _closedAt.GetValueOrDefault(siblings[at - 1]) : 0;
        _part.RenderTransform = new TranslateTransform(0, Away(above));
        _part.Clip = new RectangleGeometry(new Rect(0, 0, _part.ActualWidth, Math.Max(0, _part.ActualHeight * share)));
        _part.Opacity = Math.Clamp((share - 0.15) / 0.6, 0, 1);
        _follow?.Invoke(share);
        UpdateLayout();
        UpdateLook();

        double Away(double pixels) => pixels / unit * left;
    }

    /// <summary>Makes the card's layers end that far from the top and bottom of its layout.</summary>
    private void UnfoldLayers(double top, double bottom)
    {
        foreach (var layer in new FrameworkElement[] { _shadow, _frostLayer, _tint, _cardOutline })
            layer.Margin = new Thickness(0, Math.Max(0, top), 0, Math.Max(0, bottom));
    }

    /// <summary>Stops where it is.</summary>
    private void StopUnfolding()
    {
        CompositionTarget.Rendering -= OnUnfoldFrame;
        if (_part is null)
            return;
        if (_unfolded is <= 0 or >= 1)
        {
            foreach (var element in _closedAt.Keys.Append(_part))
                element.RenderTransform = Transform.Identity;
            _part.Clip = null;
            _part.Opacity = 1;
        }
        (_part, _follow) = (null, null);
    }
}
