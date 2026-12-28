using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Interop;
using System.Windows.Threading;

namespace DesktopWidgets;

/// <summary>
/// Glass that looks after itself, for menus, tips and small windows: it finds out where it is and follows what is
/// behind it. Menus.xaml puts it into every menu and tip of the program.
/// </summary>
internal sealed class GlassPopup : Glass
{
    /// <summary>Transparent room around it for the shadow.</summary>
    public const double Room = 12;

    private readonly LiveBackdrop _live;
    private LiquidGlass.Source? _behind;
    private bool _there;

    /// <summary>Of the corners at Roundness 100 %.</summary>
    public double Radius { get; set; } = 16;

    private double CornerRadius => Rounded(Radius, 6);

    private double Band => Radius;

    public GlassPopup() : base(Room)
    {
        Floats = true;
        Margin = new Thickness(Room);
        _live = new LiveBackdrop(
            () => Place() is var (at, unit, window) ? (Area(at, Math.Max(CornerRadius, Band) * unit), window) : null,
            behind =>
            {
                _behind = behind;
                Paint();
            });
        Loaded += (_, _) =>
        {
            Opacity = 0;
            Changed -= Paint;
            Changed += Paint;
            // A popup only gets to its place after this.
            Dispatcher.InvokeAsync(() =>
            {
                if (!IsLoaded)
                    return;
                Aim();
                _there = true;
                Look();
                Opacity = 1;
                _live.Start();
            }, DispatcherPriority.Loaded);
        };
        Unloaded += (_, _) =>
        {
            _there = false;
            _live.Stop();
            Changed -= Paint;
            _behind = null;
        };
        SizeChanged += (_, _) => Look();
    }

    /// <summary>Where it is in screen pixels, the pixels in a unit, and its window.</summary>
    private (Native.RECT At, double Unit, IntPtr Window)? Place()
    {
        if (ActualHeight <= 0 || PresentationSource.FromVisual(this) is not HwndSource { IsDisposed: false } source)
            return null;
        var (a, b) = (PointToScreen(default), PointToScreen(new Point(ActualWidth, ActualHeight)));
        var at = new Native.RECT { Left = (int)Math.Round(a.X), Top = (int)Math.Round(a.Y), Right = (int)Math.Round(b.X), Bottom = (int)Math.Round(b.Y) };
        return (at, (b.Y - a.Y) / ActualHeight, source.Handle);
    }

    private void Look()
    {
        if (!_there)
            return;
        if (Place() is var (at, unit, window))
            _behind = Behind(at, Math.Max(CornerRadius, Band) * unit, window);
        Paint();
    }

    private void Paint()
    {
        if (Place() is var (at, _, _))
            Paint(at, CornerRadius, Band, _behind);
    }

    /// <summary>Windows places the popup with the room for the shadow; the glass itself has to be where the menu belongs.</summary>
    private void Aim()
    {
        if (Place() is not var (at, _, _))
            return;
        if (TemplatedParent is ContextMenu menu)
        {
            Native.RECT anchor;
            var gap = 0.0;
            if (menu.Placement == PlacementMode.MousePoint || menu.PlacementTarget is not FrameworkElement target || PresentationSource.FromVisual(target) is null)
            {
                var (x, y) = Native.Cursor();
                anchor = new Native.RECT { Left = x, Top = y, Right = x, Bottom = y };
            }
            else
            {
                var (a, b) = (target.PointToScreen(default), target.PointToScreen(new Point(target.ActualWidth, target.ActualHeight)));
                anchor = new Native.RECT { Left = (int)a.X, Top = (int)a.Y, Right = (int)b.X, Bottom = (int)b.Y };
                gap = 6;
            }
            menu.HorizontalOffset = at.Right <= anchor.Left ? Room : -Room;
            menu.VerticalOffset = at.Bottom <= anchor.Top ? Room - gap : gap - Room;
        }
        else if (Parent is Popup { TemplatedParent: MenuItem item } popup)
        {
            // Here Windows goes by the glass itself. Just past the menu's own edge, with the first entries in line.
            popup.HorizontalOffset = at.Left >= item.PointToScreen(new Point(item.ActualWidth / 2, 0)).X ? 8 : -8;
            popup.VerticalOffset = -6;
        }
    }
}
