using System;
using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using System.Windows.Threading;

namespace DesktopWidgets;

/// <summary>
/// The moving picture of a <see cref="Glass"/> in a window of its own, right below the one the glass is in. For a new
/// picture WPF draws everything on top again, icons, text and all; here only the picture is handed to Windows.
/// </summary>
internal sealed class GlassPane
{
    private const int Lag = 50; // ms the window above may take to show a picture itself

    private static readonly ConcurrentDictionary<IntPtr, IntPtr> Below = new();

    private readonly DispatcherTimer _hide = new() { Interval = TimeSpan.FromMilliseconds(Lag) };
    private IntPtr _over, _hwnd, _memory, _bitmap, _before, _bits;
    private int _width, _height;

    public GlassPane() => _hide.Tick += (_, _) =>
    {
        _hide.Stop();
        ShowWindow(_hwnd, 0);
    };

    /// <summary>The pane that belongs to this window, which is no more behind its glass than the window itself.</summary>
    public static IntPtr Of(IntPtr window) => Below.TryGetValue(window, out var pane) ? pane : IntPtr.Zero;

    /// <summary>Whether it is there, or about to go.</summary>
    public bool Shown { get; private set; }

    /// <summary>Shows the picture (BGRA, premultiplied) there, below that window; false when Windows refuses.</summary>
    public bool Show(IntPtr over, Native.RECT at, byte[] pixels, int width, int height)
    {
        if (_hwnd == IntPtr.Zero)
        {
            _hwnd = CreateWindowEx(Layered | Transparent | ToolWindow | Topmost | NoActivate, "Static", "", Popup, at.Left, at.Top, width, height, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero);
            if (_hwnd == IntPtr.Zero)
                return false;
            Below[_over = over] = _hwnd;
        }
        if (!Fit(width, height))
            return false;
        Marshal.Copy(pixels, 0, _bits, width * height * 4);
        var (place, size, from, blend) = (new Pair(at.Left, at.Top), new Pair(width, height), new Pair(0, 0), 0x01FF0000); // with the picture's own alpha
        if (!UpdateLayeredWindow(_hwnd, IntPtr.Zero, ref place, ref size, _memory, ref from, 0, ref blend, 2))
            return false;
        _hide.Stop();
        if (!Shown || Native.GetWindow(over, 2) != _hwnd) // the next one below
            Native.SetWindowPos(_hwnd, over, 0, 0, 0, 0, Native.SWP_NOMOVE | Native.SWP_NOSIZE | Native.SWP_NOACTIVATE | 0x0040); // and show it
        return Shown = true;
    }

    /// <summary>Takes it away once the window above shows something else.</summary>
    public void Hide()
    {
        if (!Shown)
            return;
        Shown = false;
        _hide.Start();
    }

    public void Close()
    {
        _hide.Stop();
        Shown = false;
        Below.TryRemove(_over, out _);
        if (_hwnd != IntPtr.Zero)
            DestroyWindow(_hwnd);
        _hwnd = IntPtr.Zero;
        Free();
    }

    private bool Fit(int width, int height)
    {
        if (_bits != IntPtr.Zero && (_width, _height) == (width, height))
            return true;
        Free();
        var info = new Header { Size = Marshal.SizeOf<Header>(), Width = width, Height = -height, Planes = 1, Bits = 32 };
        _memory = CreateCompatibleDC(IntPtr.Zero);
        _bitmap = CreateDIBSection(_memory, ref info, 0, out _bits, IntPtr.Zero, 0);
        if (_bitmap == IntPtr.Zero)
        {
            Free();
            return false;
        }
        _before = SelectObject(_memory, _bitmap);
        (_width, _height) = (width, height);
        return true;
    }

    private void Free()
    {
        if (_before != IntPtr.Zero)
            SelectObject(_memory, _before);
        if (_bitmap != IntPtr.Zero)
            DeleteObject(_bitmap);
        if (_memory != IntPtr.Zero)
            DeleteDC(_memory);
        (_memory, _bitmap, _before, _bits) = (IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero);
    }

    private const int Topmost = 0x8, Transparent = 0x20, ToolWindow = 0x80, Layered = 0x80000, NoActivate = 0x8000000;
    private const uint Popup = 0x80000000;

    [StructLayout(LayoutKind.Sequential)]
    private readonly record struct Pair(int X, int Y);

    [StructLayout(LayoutKind.Sequential)]
    private struct Header
    {
        public int Size, Width, Height;
        public short Planes, Bits;
        public int Compression, ImageSize, PerMeterX, PerMeterY, Used, Important;
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode, EntryPoint = "CreateWindowExW")]
    private static extern IntPtr CreateWindowEx(int exStyle, string type, string title, uint style, int x, int y, int width, int height, IntPtr parent, IntPtr menu, IntPtr instance, IntPtr data);

    [DllImport("user32.dll")]
    private static extern bool DestroyWindow(IntPtr hwnd);

    [DllImport("user32.dll")]
    private static extern bool ShowWindow(IntPtr hwnd, int command);

    [DllImport("user32.dll")]
    private static extern bool UpdateLayeredWindow(IntPtr hwnd, IntPtr screen, ref Pair place, ref Pair size, IntPtr source, ref Pair from, int key, ref int blend, int flags);

    [DllImport("gdi32.dll")]
    private static extern IntPtr CreateCompatibleDC(IntPtr hdc);

    [DllImport("gdi32.dll")]
    private static extern IntPtr CreateDIBSection(IntPtr hdc, ref Header info, uint usage, out IntPtr bits, IntPtr section, uint offset);

    [DllImport("gdi32.dll")]
    private static extern IntPtr SelectObject(IntPtr hdc, IntPtr obj);

    [DllImport("gdi32.dll")]
    private static extern bool DeleteObject(IntPtr obj);

    [DllImport("gdi32.dll")]
    private static extern bool DeleteDC(IntPtr hdc);
}
