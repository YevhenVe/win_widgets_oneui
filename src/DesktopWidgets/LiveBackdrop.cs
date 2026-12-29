using System;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Threading;
using Microsoft.Win32.SafeHandles;

namespace DesktopWidgets;

/// <summary>
/// Watches what is behind a glass window. The screen is captured and compared on another thread, as Windows takes
/// several milliseconds to hand it over. While the picture moves it follows at the rate from the settings; when it
/// stands still it only looks four times a second, and nothing is drawn.
/// </summary>
internal sealed class LiveBackdrop
{
    public const int MinFps = 4, MaxFps = 60;
    private const int QuietLooks = 3; // the same picture this often in a row counts as standing still

    private readonly DispatcherTimer _timer = new(DispatcherPriority.Render);
    private readonly Func<(Native.RECT Area, IntPtr Window)?> _where;
    private readonly Action<LiquidGlass.Source> _changed;
    private LiquidGlass.Source? _last;
    private byte[]? _spare; // the buffer of the picture before, to capture into: at 60 a second new ones would pile up
    private int _quiet, _run;
    private bool _busy;

    /// <param name="where">The part of the screen to watch and the window to leave out; null to skip this time.</param>
    /// <param name="changed">Gets every new picture; the one before must not be used any more.</param>
    public LiveBackdrop(Func<(Native.RECT Area, IntPtr Window)?> where, Action<LiquidGlass.Source> changed)
    {
        (_where, _changed) = (where, changed);
        _timer.Tick += (_, _) => Look();
    }

    public bool Running { get; private set; }

    /// <summary>Starts watching; the first picture comes at once.</summary>
    public void Start()
    {
        if (Running)
            return;
        (Running, _quiet) = (true, 0);
        _run++;
        Look();
    }

    public void Stop()
    {
        Running = false;
        _run++;
        _timer.Stop();
        (_last, _spare) = (null, null);
    }

    private async void Look()
    {
        _timer.Stop();
        if (!Running || _busy)
            return;
        var (run, started) = (_run, Stopwatch.GetTimestamp());
        if (_where() is { } where)
        {
            var (last, spare) = (_last, _spare);
            _busy = true;
            Native.FindPopups();
            var (pixels, change) = await Task.Run(() =>
            {
                var captured = Native.CaptureScreenWithout(where.Window, where.Area, spare);
                return (captured, captured is not null && last is not null && Fits(last, where.Area) ? Difference(captured, last.Pixels, last.Width) : (Int32Rect?)null);
            });
            _busy = false;
            if (run != _run)
            {
                // Stopped meanwhile, and perhaps started again.
                if (Running)
                    Look();
                return;
            }
            if (change is { IsEmpty: true })
            {
                (_spare, _quiet) = (pixels, _quiet + 1);
            }
            else if (pixels is not null)
            {
                _last = new LiquidGlass.Source(pixels, where.Area) { Before = change is null ? -1 : last!.Version, Change = change ?? default };
                _quiet = 0;
                _changed(_last);
                _spare = last?.Pixels;
                if (run != _run)
                    return;
            }
        }
        var fps = Math.Clamp(SettingsStore.Current.GlassFps, MinFps, MaxFps);
        var wait = Math.Max(1, 1000.0 / (_quiet >= QuietLooks ? MinFps : fps) - Stopwatch.GetElapsedTime(started).TotalMilliseconds);
        if (wait > 60)
        {
            _timer.Interval = TimeSpan.FromMilliseconds(wait);
            _timer.Start();
            return;
        }
        await Task.Run(() => Pause(wait));
        if (run == _run)
            Look();
    }

    /// <summary>Waits to the millisecond; the usual timers go in steps of 16, too coarse for 60 pictures a second.</summary>
    internal static void Pause(double milliseconds)
    {
        using var timer = new SafeWaitHandle(CreateWaitableTimerEx(IntPtr.Zero, null, 2, 0x1F0003), true); // high resolution, all access
        var due = -(long)(milliseconds * 10_000); // relative, in units of 100 ns
        if (timer.IsInvalid || !SetWaitableTimer(timer, ref due, 0, IntPtr.Zero, IntPtr.Zero, false))
            Thread.Sleep((int)milliseconds);
        else
            _ = WaitForSingleObject(timer, 1000);
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, EntryPoint = "CreateWaitableTimerExW")]
    private static extern IntPtr CreateWaitableTimerEx(IntPtr attributes, string? name, uint flags, uint access);

    [DllImport("kernel32.dll")]
    private static extern bool SetWaitableTimer(SafeWaitHandle timer, ref long due, int period, IntPtr done, IntPtr argument, bool resume);

    [DllImport("kernel32.dll")]
    private static extern uint WaitForSingleObject(SafeWaitHandle handle, uint milliseconds);

    /// <summary>The part in which two pictures differ; empty when they are the same.</summary>
    internal static Int32Rect Difference(byte[] a, byte[] b, int width)
    {
        Span<uint> one = MemoryMarshal.Cast<byte, uint>(a.AsSpan()), two = MemoryMarshal.Cast<byte, uint>(b.AsSpan());
        int left = width, right = -1, top = -1, bottom = -1;
        for (var y = 0; y < one.Length / width; y++)
        {
            Span<uint> p = one.Slice(y * width, width), q = two.Slice(y * width, width);
            var first = p.CommonPrefixLength(q);
            if (first == width)
                continue;
            var last = width - 1;
            while (last > right && p[last] == q[last])
                last--;
            (left, right, bottom) = (Math.Min(left, first), Math.Max(right, last), y);
            if (top < 0)
                top = y;
        }
        return top < 0 ? Int32Rect.Empty : new Int32Rect(left, top, right - left + 1, bottom - top + 1);
    }

    private static bool Fits(LiquidGlass.Source source, Native.RECT area) =>
        source.OriginX == area.Left && source.OriginY == area.Top && source.Width == area.Right - area.Left && source.Height == area.Bottom - area.Top;
}
