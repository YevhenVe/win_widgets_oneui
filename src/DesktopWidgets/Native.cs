using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;

namespace DesktopWidgets;

/// <summary>Replaced by BlurAmount = 0; only read from old settings files.</summary>
public enum BlurMode
{
    Blur,
    None,
}

internal static class Native
{
    public const int GWL_EXSTYLE = -20;
    public const int WS_EX_TOOLWINDOW = 0x00000080;
    public const int WS_EX_APPWINDOW = 0x00040000;
    public const int WS_EX_NOACTIVATE = 0x08000000;

    public const int WM_WINDOWPOSCHANGING = 0x0046;
    public const int WM_MOUSEACTIVATE = 0x0021;
    public const int MA_NOACTIVATE = 3;

    public const uint SWP_NOSIZE = 0x0001;
    public const uint SWP_NOMOVE = 0x0002;
    public const uint SWP_NOZORDER = 0x0004;
    public const uint SWP_NOACTIVATE = 0x0010;

    public const uint GW_HWNDPREV = 3;

    public static readonly IntPtr HWND_BOTTOM = new(1);
    public static readonly IntPtr HWND_NOTOPMOST = new(-2);

    [StructLayout(LayoutKind.Sequential)]
    public struct WINDOWPOS
    {
        public IntPtr hwnd;
        public IntPtr hwndInsertAfter;
        public int x, y, cx, cy;
        public uint flags;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct RECT
    {
        public int Left, Top, Right, Bottom;
    }

    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")]
    public static extern IntPtr GetWindowLongPtr(IntPtr hWnd, int nIndex);

    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW")]
    public static extern IntPtr SetWindowLongPtr(IntPtr hWnd, int nIndex, IntPtr dwNewLong);

    [DllImport("user32.dll", SetLastError = true)]
    public static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter, int x, int y, int cx, int cy, uint flags);

    [DllImport("user32.dll")]
    public static extern bool GetWindowRect(IntPtr hWnd, out RECT rect);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    public static extern IntPtr FindWindow(string? lpClassName, string? lpWindowName);

    [DllImport("user32.dll")]
    public static extern IntPtr GetWindow(IntPtr hWnd, uint uCmd);

    [StructLayout(LayoutKind.Sequential)]
    private struct MONITORINFO
    {
        public int cbSize;
        public RECT rcMonitor;
        public RECT rcWork;
        public uint dwFlags;
    }

    private const uint MONITOR_DEFAULTTONEAREST = 2;

    [DllImport("user32.dll")]
    private static extern IntPtr MonitorFromWindow(IntPtr hwnd, uint flags);

    [DllImport("user32.dll", EntryPoint = "GetMonitorInfoW")]
    private static extern bool GetMonitorInfo(IntPtr monitor, ref MONITORINFO info);

    /// <summary>Work area (without the taskbar) of the monitor a window is on, in physical pixels.</summary>
    public static RECT WorkAreaOf(IntPtr hwnd)
    {
        var info = new MONITORINFO { cbSize = Marshal.SizeOf<MONITORINFO>() };
        GetMonitorInfo(MonitorFromWindow(hwnd, MONITOR_DEFAULTTONEAREST), ref info);
        return info.rcWork;
    }

    private const int DWMWA_USE_IMMERSIVE_DARK_MODE = 20;

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);

    private const int DWMWA_CAPTION_COLOR = 35; // Windows 11; older ones ignore it

    /// <summary>Paints the title bar in the window's own colour.</summary>
    public static void SetTitleBarColor(IntPtr hwnd, System.Windows.Media.Color color)
    {
        var value = color.R | color.G << 8 | color.B << 16;
        DwmSetWindowAttribute(hwnd, DWMWA_CAPTION_COLOR, ref value, sizeof(int));
    }

    public static void SetDarkTitleBar(IntPtr hwnd, bool dark)
    {
        var value = dark ? 1 : 0;
        DwmSetWindowAttribute(hwnd, DWMWA_USE_IMMERSIVE_DARK_MODE, ref value, sizeof(int));
    }

    [DllImport("user32.dll")]
    public static extern bool SetForegroundWindow(IntPtr hWnd);

    public const uint EVENT_SYSTEM_FOREGROUND = 0x0003;
    public const uint WINEVENT_OUTOFCONTEXT = 0x0000;

    public delegate void WinEventProc(IntPtr hook, uint eventType, IntPtr hwnd, int idObject, int idChild, uint thread, uint time);

    [DllImport("user32.dll")]
    public static extern IntPtr SetWinEventHook(uint eventMin, uint eventMax, IntPtr module, WinEventProc proc, uint process, uint thread, uint flags);

    [DllImport("user32.dll")]
    public static extern bool UnhookWinEvent(IntPtr hook);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetClassName(IntPtr hwnd, System.Text.StringBuilder name, int max);

    /// <summary>The desktop window itself (Progman, or the WorkerW Explorer puts behind the icons).</summary>
    [DllImport("user32.dll")]
    public static extern IntPtr GetForegroundWindow();

    public static bool IsDesktop(IntPtr hwnd)
    {
        var name = new System.Text.StringBuilder(16);
        GetClassName(hwnd, name, name.Capacity);
        return name.ToString() is "Progman" or "WorkerW";
    }

    private const long WS_EX_TOPMOST = 0x8;

    public static bool IsTopmost(IntPtr hwnd) => (GetWindowLongPtr(hwnd, GWL_EXSTYLE).ToInt64() & WS_EX_TOPMOST) != 0;

    [DllImport("user32.dll")]
    public static extern bool IsWindowVisible(IntPtr hWnd);

    [DllImport("user32.dll")]
    public static extern bool IsIconic(IntPtr hWnd);

    private delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern bool EnumWindows(EnumWindowsProc callback, IntPtr lParam);

    [DllImport("dwmapi.dll")]
    private static extern int DwmGetWindowAttribute(IntPtr hwnd, int attribute, out int value, int size);

    private const int DWMWA_CLOAKED = 14;

    /// <summary>
    /// All top-level windows from the top down, in one consistent pass. Walking with GetWindow is not safe
    /// here: hidden IME windows jump to another part of the list, so a walk up from the desktop can land
    /// on windows near the top.
    /// </summary>
    internal static List<IntPtr> TopToBottom()
    {
        var list = new List<IntPtr>(512);
        EnumWindows((h, _) =>
        {
            list.Add(h);
            return true;
        }, IntPtr.Zero);
        return list;
    }

    /// <summary>
    /// A window that can cover a widget: a visible, not minimized app window on this virtual desktop.
    /// Always-on-top and tool windows (the taskbar, the widgets themselves, hidden helper windows some
    /// apps keep, like Bambu Studio's) don't count.
    /// </summary>
    private static bool IsAppWindow(IntPtr h)
    {
        if (!IsWindowVisible(h) || IsIconic(h))
            return false;
        if ((GetWindowLongPtr(h, GWL_EXSTYLE).ToInt64() & (WS_EX_TOPMOST | WS_EX_TOOLWINDOW)) != 0)
            return false;
        return DwmGetWindowAttribute(h, DWMWA_CLOAKED, out var cloaked, sizeof(int)) != 0 || cloaked == 0;
    }

    public static bool IsCloaked(IntPtr h) =>
        DwmGetWindowAttribute(h, DWMWA_CLOAKED, out var cloaked, sizeof(int)) == 0 && cloaked != 0;

    public static string ClassName(IntPtr hwnd)
    {
        var name = new System.Text.StringBuilder(256);
        GetClassName(hwnd, name, name.Capacity);
        return name.ToString();
    }

    [DllImport("dwmapi.dll", EntryPoint = "DwmGetWindowAttribute")]
    private static extern int DwmGetWindowRect(IntPtr hwnd, int attribute, out RECT value, int size);

    private const int DWMWA_EXTENDED_FRAME_BOUNDS = 9; // without the invisible resize borders

    /// <summary>Whether an app window covers part of any of the rectangles (physical pixels).</summary>
    public static bool AnyAppWindowOver(List<RECT> areas)
    {
        foreach (var h in TopToBottom())
        {
            if (!IsAppWindow(h) || IsDesktop(h) || DwmGetWindowRect(h, DWMWA_EXTENDED_FRAME_BOUNDS, out var w, Marshal.SizeOf<RECT>()) != 0)
                continue;
            foreach (var a in areas)
            {
                if (w.Left < a.Right && w.Right > a.Left && w.Top < a.Bottom && w.Bottom > a.Top)
                    return true;
            }
        }
        return false;
    }

    /// <summary>Whether a maximized window, or one snapped to a part of the screen, reaches into the area.</summary>
    public static bool AnyFilledWindowOver(RECT a)
    {
        foreach (var h in TopToBottom())
        {
            if (IsAppWindow(h) && (IsZoomed(h) || IsWindowArranged(h)) && !IsDesktop(h) &&
                DwmGetWindowRect(h, DWMWA_EXTENDED_FRAME_BOUNDS, out var w, Marshal.SizeOf<RECT>()) == 0 &&
                w.Left < a.Right && w.Right > a.Left && w.Top < a.Bottom && w.Bottom > a.Top)
                return true;
        }
        return false;
    }

    [DllImport("user32.dll")]
    private static extern bool IsWindowArranged(IntPtr hwnd);

    [DllImport("user32.dll", EntryPoint = "SystemParametersInfoW")]
    private static extern bool GetWorkArea(int action, int param, out RECT area, int flags);

    /// <summary>What maximized windows get on the main monitor, in screen pixels.</summary>
    public static RECT WorkArea() => GetWorkArea(0x0030, 0, out var area, 0) ? area : PrimaryMonitor();

    /// <summary>The main monitor in screen pixels.</summary>
    public static RECT PrimaryMonitor() => new() { Right = GetSystemMetrics(0), Bottom = GetSystemMetrics(1) };

    [DllImport("user32.dll")]
    private static extern bool IsZoomed(IntPtr hWnd);

    [DllImport("user32.dll", EntryPoint = "GetWindowLongW")]
    private static extern int GetStyle(IntPtr hWnd, int index);

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint pid);

    /// <summary>A window of Windows itself: search, Start, the panels, the lock screen. Some span the whole screen, mostly see-through.</summary>
    private static bool IsShell(IntPtr hwnd)
    {
        GetWindowThreadProcessId(hwnd, out var pid);
        try
        {
            using var process = System.Diagnostics.Process.GetProcessById((int)pid);
            return process.ProcessName is "explorer" or "SearchHost" or "SearchApp" or "StartMenuExperienceHost" or "ShellExperienceHost" or "ShellHost" or "TextInputHost" or "LockApp" or "Widgets";
        }
        catch (Exception)
        {
            return false; // it has just closed
        }
    }

    /// <summary>
    /// Whether the window fills its whole monitor (a game, a video) and that is where <paramref name="area"/> is.
    /// Not the desktop, maximized windows, or Windows' own screens such as Start and Task view.
    /// </summary>
    public static bool IsFullScreenOver(IntPtr hwnd, RECT area)
    {
        if (hwnd == IntPtr.Zero || !GetWindowRect(hwnd, out var w))
            return false;
        // A browser that was maximized stays so in full screen, but drops its title bar and frame.
        if (IsZoomed(hwnd) && (GetStyle(hwnd, -16) & 0x00C40000) != 0) // GWL_STYLE: WS_CAPTION, WS_THICKFRAME
            return false;
        if (ClassName(hwnd) is "Progman" or "WorkerW" or "Windows.UI.Core.CoreWindow" or "XamlExplorerHostIslandWindow" or "Shell_TrayWnd" || IsShell(hwnd))
            return false;
        var info = new MONITORINFO { cbSize = Marshal.SizeOf<MONITORINFO>() };
        GetMonitorInfo(MonitorFromWindow(hwnd, MONITOR_DEFAULTTONEAREST), ref info);
        var m = info.rcMonitor;
        return w.Left <= m.Left && w.Top <= m.Top && w.Right >= m.Right && w.Bottom >= m.Bottom &&
            area.Left >= m.Left && area.Left < m.Right && area.Top >= m.Top && area.Top < m.Bottom;
    }

    /// <summary>A bitmap's pixels as top-down BGRA; null if it could not be read.</summary>
    public static byte[]? BitmapPixels(IntPtr bitmap, int w, int h)
    {
        var info = new BITMAPINFOHEADER { biSize = Marshal.SizeOf<BITMAPINFOHEADER>(), biWidth = w, biHeight = -h, biPlanes = 1, biBitCount = 32 };
        var pixels = new byte[w * h * 4];
        var screen = GetDC(IntPtr.Zero);
        var lines = GetDIBits(screen, bitmap, 0, (uint)h, pixels, ref info, 0);
        ReleaseDC(IntPtr.Zero, screen);
        return lines == h ? pixels : null;
    }

    public static void DeleteBitmap(IntPtr bitmap) => DeleteObject(bitmap);

    /// <summary>The lowest app window above the desktop: a widget placed right under it is under every app. Zero when none is open.</summary>
    public static IntPtr LowestAppWindow(IntPtr progman)
    {
        var lowest = IntPtr.Zero;
        foreach (var h in TopToBottom())
        {
            if (h == progman)
                break;
            if (IsAppWindow(h))
                lowest = h;
        }
        return lowest;
    }

    /// <summary>Whether some app window sits between the window and the desktop, i.e. the window is in front of it.</summary>
    public static bool HasAppWindowBelow(IntPtr window, IntPtr progman)
    {
        var below = false;
        foreach (var h in TopToBottom())
        {
            if (h == progman)
                return false;
            if (below && IsAppWindow(h))
                return true;
            if (h == window)
                below = true;
        }
        return false;
    }

    private const int GWLP_HWNDPARENT = -8;

    /// <summary>Sets a top-level window's owner; Windows keeps owned windows above their owner.</summary>
    public static void SetOwner(IntPtr hwnd, IntPtr owner) => SetWindowLongPtr(hwnd, GWLP_HWNDPARENT, owner);

    /// <summary>A no-activate window takes no focus, so Windows skips it when the last app closes and Alt+F4 can't reach it.</summary>
    public static void SetNoActivate(IntPtr hwnd, bool enabled)
    {
        var ex = GetWindowLongPtr(hwnd, GWL_EXSTYLE).ToInt64();
        ex = enabled ? ex | WS_EX_NOACTIVATE : ex & ~WS_EX_NOACTIVATE;
        SetWindowLongPtr(hwnd, GWL_EXSTYLE, new IntPtr(ex));
    }

    public static void SetToolWindow(IntPtr hwnd)
    {
        var ex = GetWindowLongPtr(hwnd, GWL_EXSTYLE).ToInt64();
        ex = (ex | WS_EX_TOOLWINDOW) & ~WS_EX_APPWINDOW;
        SetWindowLongPtr(hwnd, GWL_EXSTYLE, new IntPtr(ex));
    }

    // Screen capture (calendar glass): what is on screen under the calendar, without the calendar itself.

    [DllImport("user32.dll")]
    private static extern bool SetWindowDisplayAffinity(IntPtr hWnd, uint affinity);

    /// <summary>
    /// Captures the screen with <paramref name="hidden"/> left out. The window is excluded from capture only for
    /// these few milliseconds, so screenshots and recordings still show it the rest of the time.
    /// </summary>
    public static byte[]? CaptureScreenWithout(IntPtr hidden, RECT r, byte[]? into = null)
    {
        lock (CaptureGate) // or one capture would show the window again in the middle of another
        {
            var excluded = hidden != IntPtr.Zero && SetWindowDisplayAffinity(hidden, 0x11); // WDA_EXCLUDEFROMCAPTURE
            var pane = GlassPane.Of(hidden);
            if (pane != IntPtr.Zero)
                SetWindowDisplayAffinity(pane, 0x11);
            var popups = Array.FindAll(Popups, popup => SetWindowDisplayAffinity(popup, 0x11));
            try
            {
                return CaptureScreen(r, into);
            }
            finally
            {
                if (excluded)
                    SetWindowDisplayAffinity(hidden, 0); // WDA_NONE
                if (pane != IntPtr.Zero)
                    SetWindowDisplayAffinity(pane, 0);
                foreach (var popup in popups)
                    SetWindowDisplayAffinity(popup, 0);
            }
        }
    }

    /// <summary>Where the mouse is, in screen pixels.</summary>
    public static (int X, int Y) Cursor() => GetCursorPos(out var at) ? ((int)at.X, (int)at.Y) : (0, 0);

    [StructLayout(LayoutKind.Sequential)]
    private struct CursorPoint
    {
        public int X, Y;
    }

    [DllImport("user32.dll")]
    private static extern bool GetCursorPos(out CursorPoint point);

    /// <summary>Our menus and tooltips: they lie over the glass, not behind it. Called on their thread before a capture.</summary>
    public static void FindPopups()
    {
        var found = new List<IntPtr>();
        foreach (var source in System.Windows.PresentationSource.CurrentSources)
        {
            if (source is System.Windows.Interop.HwndSource { IsDisposed: false, RootVisual: { } root } window && root.GetType().Name == "PopupRoot")
                found.Add(window.Handle);
        }
        Popups = found.ToArray();
    }

    private static volatile IntPtr[] Popups = Array.Empty<IntPtr>();
    private static readonly object CaptureGate = new();
    private const int SRCCOPY = 0x00CC0020, CAPTUREBLT = 0x40000000;


    [DllImport("user32.dll")]
    private static extern IntPtr GetDC(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern int ReleaseDC(IntPtr hWnd, IntPtr hdc);

    [DllImport("gdi32.dll")]
    private static extern IntPtr CreateCompatibleDC(IntPtr hdc);

    [DllImport("gdi32.dll")]
    private static extern IntPtr CreateCompatibleBitmap(IntPtr hdc, int width, int height);

    [DllImport("gdi32.dll")]
    private static extern IntPtr SelectObject(IntPtr hdc, IntPtr obj);

    [DllImport("gdi32.dll")]
    private static extern bool BitBlt(IntPtr dest, int x, int y, int width, int height, IntPtr src, int srcX, int srcY, int rop);

    [DllImport("gdi32.dll")]
    private static extern int GetDIBits(IntPtr hdc, IntPtr bitmap, uint start, uint lines, byte[] bits, ref BITMAPINFOHEADER info, uint usage);

    [DllImport("gdi32.dll")]
    private static extern bool DeleteObject(IntPtr obj);

    [DllImport("gdi32.dll")]
    private static extern bool DeleteDC(IntPtr hdc);

    [StructLayout(LayoutKind.Sequential)]
    private struct BITMAPINFOHEADER
    {
        public int biSize, biWidth, biHeight;
        public short biPlanes, biBitCount;
        public int biCompression, biSizeImage, biXPelsPerMeter, biYPelsPerMeter, biClrUsed, biClrImportant;
    }

    [DllImport("user32.dll")]
    private static extern int GetSystemMetrics(int index);

    /// <summary>The whole desktop across all monitors, in physical pixels.</summary>
    public static RECT VirtualScreen()
    {
        int x = GetSystemMetrics(76), y = GetSystemMetrics(77); // SM_XVIRTUALSCREEN, SM_YVIRTUALSCREEN
        return new RECT { Left = x, Top = y, Right = x + GetSystemMetrics(78), Bottom = y + GetSystemMetrics(79) };
    }


    /// <summary>What is on screen inside the rectangle (physical pixels), as top-down BGRA; null if it failed.</summary>
    public static byte[]? CaptureScreen(RECT r, byte[]? into = null)
    {
        int w = r.Right - r.Left, h = r.Bottom - r.Top;
        if (w <= 0 || h <= 0)
            return null;
        var screen = GetDC(IntPtr.Zero);
        var memory = CreateCompatibleDC(screen);
        var bitmap = CreateCompatibleBitmap(screen, w, h);
        var old = SelectObject(memory, bitmap);
        try
        {
            if (!BitBlt(memory, 0, 0, w, h, screen, r.Left, r.Top, SRCCOPY | CAPTUREBLT))
                return null;
            var info = new BITMAPINFOHEADER { biSize = Marshal.SizeOf<BITMAPINFOHEADER>(), biWidth = w, biHeight = -h, biPlanes = 1, biBitCount = 32 };
            var pixels = into?.Length == w * h * 4 ? into : new byte[w * h * 4];
            SelectObject(memory, old);
            return GetDIBits(memory, bitmap, 0, (uint)h, pixels, ref info, 0) == h ? pixels : null;
        }
        finally
        {
            SelectObject(memory, old);
            DeleteObject(bitmap);
            DeleteDC(memory);
            ReleaseDC(IntPtr.Zero, screen);
        }
    }
}

/// <summary>Shell API that knows each monitor's wallpaper and how it is fitted.</summary>
[ComImport, Guid("B92B56A9-8B55-4E14-9A89-0199BBB6F93B"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IDesktopWallpaper
{
    void SetWallpaper([MarshalAs(UnmanagedType.LPWStr)] string? monitorId, [MarshalAs(UnmanagedType.LPWStr)] string wallpaper);

    [return: MarshalAs(UnmanagedType.LPWStr)]
    string GetWallpaper([MarshalAs(UnmanagedType.LPWStr)] string? monitorId);

    [return: MarshalAs(UnmanagedType.LPWStr)]
    string GetMonitorDevicePathAt(uint monitorIndex);

    uint GetMonitorDevicePathCount();

    Native.RECT GetMonitorRECT([MarshalAs(UnmanagedType.LPWStr)] string monitorId);

    void SetBackgroundColor(uint color);

    uint GetBackgroundColor();

    void SetPosition(WallpaperPosition position);

    WallpaperPosition GetPosition();
}

[ComImport, Guid("C2CF3110-460E-4FC1-B9D0-8A1C0C9CC4BD")]
internal class DesktopWallpaperClass
{
}

internal enum WallpaperPosition
{
    Center = 0,
    Tile = 1,
    Stretch = 2,
    Fit = 3,
    Fill = 4,
    Span = 5,

}
