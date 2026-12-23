using System;
using System.Runtime.InteropServices;

namespace DesktopWidgets;

/// <summary>
/// Hides the Windows taskbar while the demo taskbar stands in for it. The window is only hidden: Explorer keeps
/// running and keeps the space reserved, so no window or desktop icon moves. It is marked while hidden, so
/// whichever process is left after a fault can tell it has to be shown again, and one hidden by another tool is
/// left alone. An Explorer restart or a sign-out brings it back too.
/// </summary>
internal static class WindowsTaskbar
{
    private const string Mark = "PillsWidgets.Hidden";

    /// <summary>Hides it, also when Explorer has shown it again.</summary>
    public static void Hide()
    {
        var tray = Native.FindWindow("Shell_TrayWnd", null);
        if (tray == IntPtr.Zero || !Native.IsWindowVisible(tray))
            return;
        SetProp(tray, Mark, new IntPtr(1));
        ShowWindowAsync(tray, 0); // SW_HIDE
    }

    /// <summary>Shows it again if <see cref="Hide"/> hid it.</summary>
    public static void Restore()
    {
        var tray = Native.FindWindow("Shell_TrayWnd", null);
        if (tray == IntPtr.Zero || GetProp(tray, Mark) == IntPtr.Zero)
            return;
        RemoveProp(tray, Mark);
        ShowWindowAsync(tray, 8); // SW_SHOWNA
    }

    /// <summary>The overflow panel with the hidden notification icons is open.</summary>
    public static bool OverflowOpen()
    {
        var overflow = Native.FindWindow("TopLevelWindowForOverflowXamlIsland", null);
        return overflow != IntPtr.Zero && Native.IsWindowVisible(overflow) && !Native.IsCloaked(overflow);
    }

    [DllImport("user32.dll")]
    private static extern bool ShowWindowAsync(IntPtr hwnd, int command);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern bool SetProp(IntPtr hwnd, string name, IntPtr data);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr GetProp(IntPtr hwnd, string name);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr RemoveProp(IntPtr hwnd, string name);
}
