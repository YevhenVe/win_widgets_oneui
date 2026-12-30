using System;
using System.Runtime.InteropServices;

namespace DesktopWidgets;

/// <summary>
/// Maximized windows may cover the dock: they get the whole screen, and the dock slides away while one is there. It
/// comes back when the mouse rests at its place for a moment, and stays while it is used.
/// </summary>
internal sealed partial class TaskbarWindow
{
    public const int MinDelay = 100, MaxDelay = 2000;
    private const int LeaveDelay = 450; // ms the mouse may be elsewhere before it goes again
    private bool _menuOpen;
    private bool _pressed; // a mouse button was used at the dock's place: that was meant for the window there
    private bool _held, _carries;
    private long _since;   // when the mouse came to the dock's place, or left the dock; 0: it hasn't

    /// <summary>Whether a maximized or snapped window is where the dock is. Replaced in tests, like the next one.</summary>
    internal static Func<Native.RECT, bool> CoveredAt = Native.AnyFilledWindowOver;

    /// <summary>Whether a mouse button is down or was since the last call.</summary>
    internal static Func<bool> MousePressed = () => GetAsyncKeyState(1) != 0 | GetAsyncKeyState(2) != 0 | GetAsyncKeyState(4) != 0;

    private bool WatchesMouse { get; set; }

    /// <summary>Whether the dock has to be out of the way of a window now.</summary>
    private bool MakesWay(Native.RECT dock)
    {
        WatchesMouse = SettingsStore.Current.DockCovered && CoveredAt(dock);
        if (!WatchesMouse)
        {
            (_since, _pressed) = (0, false);
            return false;
        }
        var now = Environment.TickCount64;
        var pressed = MousePressed();
        var held = pressed && _held; // since before the mouse came here: something is being dragged to the dock
        _held = pressed;
        var here = Holds(ToEdge(dock), _shown ? (int)(12 * _screen!.Scale) : 0);
        if (_shown)
        {
            _pressed = false;
            if (here || InUse)
                _since = 0;
            else if (_since == 0)
                _since = now;
            if (_since == 0 || now - _since < LeaveDelay)
                return false;
            _since = 0;
            return true;
        }
        if (!here)
        {
            (_since, _pressed, _carries) = (0, false, false);
            return true;
        }
        if (_since == 0)
            (_since, _carries) = (now, held);
        _carries &= pressed;
        _pressed |= pressed && !_carries;
        if (_pressed || now - _since < Math.Clamp(SettingsStore.Current.DockDelay, MinDelay, MaxDelay))
            return true;
        _since = 0;
        return false;
    }

    /// <summary>Something of the dock's is open or being dragged.</summary>
    private bool InUse => _menuOpen || _dragged is not null || _trayDrag is not null || _preview is not null || _panel is not null ||
        _startPanel is not null || _startMenu is not null || _dropping || _calendar is not null || _soundPanel is not null || _wifiPanel is not null || _batteryPanel is not null || _languagePanel is not null;

    /// <summary>The dock's place with the gap to its side of the screen, where the mouse ends up by itself.</summary>
    private Native.RECT ToEdge(Native.RECT dock)
    {
        switch (_edge)
        {
            case DockEdge.Left: dock.Left = _screen!.Left; break;
            case DockEdge.Top: dock.Top = _screen!.Top; break;
            case DockEdge.Right: dock.Right = _screen!.Right; break;
            default: dock.Bottom = _screen!.Bottom; break;
        }
        return dock;
    }

    private void ToggleCovered()
    {
        SettingsStore.Current.DockCovered = !SettingsStore.Current.DockCovered;
        _space.Update();
        SaveLists();
    }

    [DllImport("user32.dll")]
    private static extern short GetAsyncKeyState(int key);
}
