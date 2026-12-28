using System;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Automation;

namespace DesktopWidgets;

/// <summary>
/// Makes the Windows taskbar invisible and click-through while the demo taskbar stands in for it. It is not really
/// hidden: Explorer keeps the space reserved, so no window or desktop icon moves. The window is marked meanwhile, so whichever process is left
/// after a fault can bring it back. An Explorer restart or a sign-out does so too.
/// </summary>
internal static class WindowsTaskbar
{
    private const string Mark = "PillsWidgets.Hidden"; // holds the window's own style + 1
    private const long Layered = 0x80000, Transparent = 0x20;

    /// <summary>Makes it invisible, also when Explorer has reset it.</summary>
    public static void Hide()
    {
        var tray = Tray;
        if (tray == IntPtr.Zero)
            return;
        var style = Native.GetWindowLongPtr(tray, Native.GWL_EXSTYLE).ToInt64();
        if ((style & (Layered | Transparent)) == (Layered | Transparent) && GetProp(tray, Mark) != IntPtr.Zero)
            return;
        if (GetProp(tray, Mark) == IntPtr.Zero)
            SetProp(tray, Mark, new IntPtr(style + 1));
        Native.SetWindowLongPtr(tray, Native.GWL_EXSTYLE, new IntPtr(style | Layered | Transparent));
        SetLayeredWindowAttributes(tray, 0, 0, LWA_ALPHA);
    }

    /// <summary>Brings it back if <see cref="Hide"/> hid it.</summary>
    public static void Restore()
    {
        DockSpace.RestoreTaskbar();
        WindowsSide.Restore();
        var tray = Tray;
        if (tray == IntPtr.Zero || GetProp(tray, Mark) is var mark && mark == IntPtr.Zero)
            return;
        RemoveProp(tray, Mark);
        SetLayeredWindowAttributes(tray, 0, 255, LWA_ALPHA);
        var own = mark.ToInt64() - 1;
        var style = Native.GetWindowLongPtr(tray, Native.GWL_EXSTYLE).ToInt64();
        Native.SetWindowLongPtr(tray, Native.GWL_EXSTYLE, new IntPtr(style & ~(Layered | Transparent) | own & (Layered | Transparent)));
        ShowWindowAsync(tray, 8); // SW_SHOWNA
    }

    private const string Band = "TaskbandHWND"; // Explorer's own name for it

    /// <summary>
    /// Gives the dock's stand-in the mark by which Windows finds the list of windows on the taskbar. Windows looks for
    /// it on the first Shell_TrayWnd; without it ITaskbarList fails with E_NOTIMPL in every program: no progress or
    /// badges on icons, and WinUI programs that keep a window off the taskbar (AppWindow.IsShownInSwitchers) crash.
    /// </summary>
    public static void MarkBand(IntPtr standIn)
    {
        var tray = Tray;
        var band = tray == IntPtr.Zero ? IntPtr.Zero : GetProp(tray, Band); // another one after a restart of Explorer
        if (GetProp(standIn, Band) == band)
            return;
        if (band == IntPtr.Zero)
            RemoveProp(standIn, Band);
        else
            SetProp(standIn, Band, band);
    }

    private static double? _height;

    /// <summary>Its height when it lies along the bottom of the main monitor, shown or not; elsewhere (see WindowsSide) what it was there, if known.</summary>
    public static double? Height()
    {
        if (!Native.GetWindowRect(Tray, out var r) || r.Right - r.Left <= r.Bottom - r.Top || r.Top <= 0)
            return _height;
        return _height = (r.Bottom - r.Top) / Screens.Primary().Scale;
    }

    /// <summary>Explorer's taskbar window, not the dock's stand-in for it (see TrayArea).</summary>
    public static IntPtr Tray
    {
        get
        {
            var found = IntPtr.Zero;
            while ((found = FindWindowEx(IntPtr.Zero, found, "Shell_TrayWnd", null)) != IntPtr.Zero && GetWindowTextLength(found) > 0)
            {
            }
            return found;
        }
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr FindWindowEx(IntPtr parent, IntPtr after, string type, string? title);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetWindowTextLength(IntPtr hwnd);

    private static int _opening;

    /// <summary>
    /// Opens or closes Windows' own panel of hidden notification icons by pressing its arrow, and puts the panel
    /// beside <paramref name="anchor"/> (screen pixels), away from the dock's side of the screen. Works in the background: Explorer can take a moment.
    /// </summary>
    public static void ToggleHiddenIcons(Native.RECT anchor, int gap, DockEdge edge)
    {
        if (Interlocked.Exchange(ref _opening, 1) == 1)
            return;
        Task.Run(() =>
        {
            try
            {
                var wasOpen = Overflow() != IntPtr.Zero;
                SlideIn();
                if (wasOpen && Overflow() == IntPtr.Zero)
                    return; // that closed it
                // The arrow is the first button of the notification area; its name depends on the Windows language.
                var arrow = AutomationElement.FromHandle(Tray)
                    .FindAll(TreeScope.Descendants, new PropertyCondition(AutomationElement.ClassNameProperty, "SystemTray.NormalButton"))
                    .Cast<AutomationElement>().OrderBy(e => e.Current.BoundingRectangle.X).FirstOrDefault();
                if (arrow is null || arrow.Current.AutomationId != "SystemTrayIcon" || !arrow.TryGetCurrentPattern(InvokePattern.Pattern, out var press))
                    return;
                ((InvokePattern)press).Invoke();
                if (wasOpen)
                    return;
                for (var i = 0; i < 150; i++, Thread.Sleep(10))
                {
                    var panel = Overflow();
                    if (panel == IntPtr.Zero || !Native.GetWindowRect(panel, out var r) || r.Right - r.Left < 20)
                        continue;
                    int w = r.Right - r.Left, h = r.Bottom - r.Top;
                    var screen = Native.PrimaryMonitor();
                    var x = Math.Clamp((anchor.Left + anchor.Right - w) / 2, 0, Math.Max(0, screen.Right - w));
                    var y = Math.Clamp((anchor.Top + anchor.Bottom - h) / 2, 0, Math.Max(0, screen.Bottom - h));
                    (x, y) = edge switch
                    {
                        DockEdge.Left => (anchor.Right + gap, y),
                        DockEdge.Right => (anchor.Left - gap - w, y),
                        DockEdge.Top => (x, anchor.Bottom + gap),
                        _ => (x, anchor.Top - gap - h),
                    };
                    Native.SetWindowPos(panel, IntPtr.Zero, x, y, 0, 0, Native.SWP_NOSIZE | Native.SWP_NOZORDER | Native.SWP_NOACTIVATE);
                    Native.SetForegroundWindow(panel); // so a click elsewhere closes it
                    return;
                }
            }
            catch (Exception)
            {
                // Explorer is restarting, or has no such button.
            }
            finally
            {
                Interlocked.Exchange(ref _opening, 0);
            }
        });
    }

    /// <summary>
    /// While it hides by itself (see DockSpace) it has no buttons to press. Win+B makes Explorer slide it in, still
    /// invisible; it leaves again on its own.
    /// </summary>
    private static void SlideIn()
    {
        var screen = Native.PrimaryMonitor();
        bool Away() => Native.GetWindowRect(Tray, out var r) && (r.Bottom > screen.Bottom + 1 || r.Right > screen.Right + 1 || r.Top < -1 || r.Left < -1);
        if (!Away())
            return;
        TaskbarWindow.Keys(0x5B, 'B');
        for (var i = 0; i < 100 && Away(); i++)
            Thread.Sleep(10);
        Thread.Sleep(60);
    }

    private static IntPtr Overflow()
    {
        var panel = Native.FindWindow("TopLevelWindowForOverflowXamlIsland", null);
        return panel != IntPtr.Zero && Native.IsWindowVisible(panel) && !Native.IsCloaked(panel) ? panel : IntPtr.Zero;
    }

    private const uint LWA_ALPHA = 2;

    [DllImport("user32.dll")]
    private static extern bool SetLayeredWindowAttributes(IntPtr hwnd, uint key, byte alpha, uint flags);

    [DllImport("user32.dll")]
    private static extern bool ShowWindowAsync(IntPtr hwnd, int command);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern bool SetProp(IntPtr hwnd, string name, IntPtr data);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr GetProp(IntPtr hwnd, string name);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr RemoveProp(IntPtr hwnd, string name);
}
