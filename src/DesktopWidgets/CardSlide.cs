using System;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;

namespace DesktopWidgets;

/// <summary>
/// The other way for a card to open, for large ones: it is drawn once, out of sight, and then Windows moves and fades
/// the finished picture. Growing would draw the whole card again for every frame, too much for two of this size.
/// </summary>
internal abstract partial class CardWindow
{
    private const double SlideSeconds = 0.24, SlideBackSeconds = 0.15;
    private const double SlideWay = 44; // how far it comes, in units
    private const int FramesToDraw = 2; // until what was laid out is certainly in the window

    private bool _sliding, _slidesIn, _hidden;
    private double _slid = 1; // 0 away .. 1 in its place
    private readonly Motion _slide;
    private static CardWindow? _onItsWay;
    private CardWindow? _follower; // moves along with this one

    /// <summary>A card is on its way, growing or sliding: whatever else can wait should, or it jerks.</summary>
    internal static bool Moving => _onItsWay is not null;

    /// <summary>Whether it opens this way.</summary>
    protected virtual bool Slides => false;

    /// <summary>The card this one comes and goes with.</summary>
    protected virtual CardWindow? Leader => null;

    private bool SlidesNow => Slides && Motion.On;

    /// <summary>It is about to appear.</summary>
    protected virtual void OnAppearing()
    {
    }

    /// <summary>It has arrived; what takes long can start now.</summary>
    protected virtual void OnArrived()
    {
    }

    /// <summary>Hides the window from the screen but lets it be drawn.</summary>
    private void Hide(IntPtr hwnd, bool hidden)
    {
        var value = hidden ? 1 : 0;
        DwmSetWindowAttribute(hwnd, 13, ref value, sizeof(int)); // DWMWA_CLOAK
        _hidden = hidden;
    }

    private void Slide(bool into)
    {
        (_sliding, _slidesIn) = (true, into);
        _root.IsHitTestVisible = false; // the mouse over it would have it drawn again
        _slide.Stop();
        if (Leader is { _sliding: true } leader && leader._slidesIn == into && !leader._slide.Started)
        {
            leader._follower = this;
            if (into)
                leader._slide.Wait = FramesToDraw;
            return;
        }
        _onItsWay = this;
        // A second card on its way here resets this; making it can take some frames, and both have to set off together.
        _slide.Wait = !into ? 0 : Companion > 0 ? 30 : FramesToDraw;
        _slide.Go(_slid, into ? 1 : 0, into ? SlideSeconds : SlideBackSeconds, into ? Motion.Settle : Motion.Leave, SlideEnd);
    }

    private void StopSliding()
    {
        _slide.Stop();
        _sliding = false;
        Arrived();
    }

    /// <summary>What waited for it may go on; another card may be on its way by now.</summary>
    private void Arrived()
    {
        if (_onItsWay == this)
            _onItsWay = null;
    }

    private void SlideFrame(double at)
    {
        _follower?.SlideFrame(at);
        if (!_sliding)
            return; // closed meanwhile
        _slid = at;
        var hwnd = new WindowInteropHelper(this).Handle;
        var away = (int)Math.Round((1 - _slid) * SlideWay * _anchorScale * _dpi);
        var (x, y) = DockSide switch
        {
            DockEdge.Left => (-away, 0),
            DockEdge.Right => (away, 0),
            DockEdge.Top => (0, -away),
            _ => (0, away),
        };
        Native.SetWindowPos(hwnd, IntPtr.Zero, _windowX + x, _windowY + y, 0, 0, Native.SWP_NOSIZE | Native.SWP_NOZORDER | Native.SWP_NOACTIVATE);
        var blend = 0x01000000 | (uint)Math.Round(255 * Math.Clamp(_slid * 1.4, 0, 1)) << 16; // AC_SRC_ALPHA, the opacity of the whole
        UpdateLayeredWindow(hwnd, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, 0, ref blend, 2);
        if (!_hidden)
            return;
        Hide(hwnd, false);
        OnAppearing();
    }

    private void SlideEnd()
    {
        var follower = _follower;
        _follower = null;
        follower?.SlideEnd();
        if (!_sliding)
            return;
        StopSliding();
        if (!_slidesIn)
        {
            Finish();
            return;
        }
        _root.IsHitTestVisible = true;
        _backdrop.Start();
        Reposition(); // the content may have changed meanwhile
        OnArrived();
    }

    // Making a large card takes longer than showing it, so one that is opened often is made ahead and kept.

    private bool _preparing, _resting;

    /// <summary>Whether it is only hidden when it closes, for the next time.</summary>
    protected virtual bool Keeps => false;

    /// <summary>It is out of sight, and ready to be opened again.</summary>
    public event Action? Resting;

    /// <summary>It is out of sight: time to put back what the next opening should find.</summary>
    protected virtual void OnResting()
    {
    }

    /// <summary>Makes it and has it drawn once, without anything to be seen.</summary>
    public virtual void Prepare()
    {
        var activates = ShowActivated;
        (_preparing, ShowActivated) = (true, false);
        Show();
        ShowActivated = activates;
        var frames = 0;
        CompositionTarget.Rendering += Drawn;

        void Drawn(object? sender, EventArgs e)
        {
            if (++frames <= FramesToDraw && !_closing)
                return;
            CompositionTarget.Rendering -= Drawn;
            if (!_closing && _preparing)
                Rest();
        }
    }

    /// <summary>Shows it, whether it was made ahead or not.</summary>
    public void Appear()
    {
        if (!_opened)
        {
            Show();
            return;
        }
        (_preparing, _resting, _dismissing, _wasActive) = (false, false, false, false);
        if (SlidesNow)
            Hide(new WindowInteropHelper(this).Handle, true);
        Show();
        Place();
        Open();
    }

    private void Finish()
    {
        if (Keeps)
            Rest();
        else
            Close();
    }

    private void Rest()
    {
        StopSliding();
        _backdrop.Stop();
        (_preparing, _resting, _behind) = (false, true, null);
        _root.IsHitTestVisible = true;
        Hide();
        OnResting();
        Resting?.Invoke();
    }

    [DllImport("user32.dll")]
    private static extern bool UpdateLayeredWindow(IntPtr hwnd, IntPtr screen, IntPtr place, IntPtr size, IntPtr source, IntPtr from, uint key, ref uint blend, uint flags);

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);
}
