using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text.Json.Serialization;

namespace DesktopWidgets;

/// <summary>One monitor: its place in screen pixels and its scale (1.25 for 125 %).</summary>
public sealed record ScreenSpot(string Id, int Left, int Top, int Right, int Bottom, double Scale)
{
    /// <summary>The size in units, which is what things on it are measured in.</summary>
    [JsonIgnore] public double Width => (Right - Left) / Scale;
    [JsonIgnore] public double Height => (Bottom - Top) / Scale;
    [JsonIgnore] public bool Primary => Left == 0 && Top == 0; // by definition

    public bool SamePlace(ScreenSpot other) => this with { Id = "" } == other with { Id = "" };

    /// <summary>How much bigger or smaller things have to be to look the same here as on a screen of the given size.</summary>
    public double FactorFrom(double width, double height) => width <= 0 || height <= 0 ? 1 : Math.Min(Width / width, Height / height);
}

/// <summary>
/// The monitors as they are right now. WPF's SystemParameters are no help while monitors come and go: they are kept
/// and renewed at some point after the change, and count in the scale the main monitor had at sign-in.
/// </summary>
internal static class Screens
{
    /// <summary>All monitors, the main one first. Replaced in tests.</summary>
    internal static Func<List<ScreenSpot>> Read = ReadAll;

    public static List<ScreenSpot> All() => Read();

    public static ScreenSpot Primary() => Read().FirstOrDefault() ?? new ScreenSpot("", 0, 0, 1920, 1080, 1);

    private static List<ScreenSpot> ReadAll()
    {
        var found = new List<ScreenSpot>();
        EnumDisplayMonitors(IntPtr.Zero, IntPtr.Zero, (IntPtr monitor, IntPtr _, ref Native.RECT r, IntPtr _) =>
        {
            var info = new MonitorInfo { Size = Marshal.SizeOf<MonitorInfo>() };
            if (GetMonitorInfo(monitor, ref info) && info.Bounds.Right > info.Bounds.Left)
            {
                var b = info.Bounds;
                var scale = GetDpiForMonitor(monitor, 0, out var dpi, out _) == 0 && dpi > 0 ? dpi / 96.0 : 1;
                found.Add(new ScreenSpot(DeviceId(info.Device), b.Left, b.Top, b.Right, b.Bottom, scale));
            }
            return true;
        }, IntPtr.Zero);
        return found.OrderByDescending(s => s.Primary).ThenBy(s => s.Left).ThenBy(s => s.Top).ToList();
    }

    /// <summary>Tells a monitor from the others; DISPLAY1 and so on may change when one is unplugged.</summary>
    private static string DeviceId(string adapter)
    {
        var device = new DisplayDevice { Size = Marshal.SizeOf<DisplayDevice>() };
        return EnumDisplayDevices(adapter, 0, ref device, 1) && device.Id.Length > 0 ? device.Id : adapter;
    }

    private delegate bool MonitorProc(IntPtr monitor, IntPtr dc, ref Native.RECT rect, IntPtr data);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct MonitorInfo
    {
        public int Size;
        public Native.RECT Bounds, Work;
        public int Flags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string Device;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct DisplayDevice
    {
        public int Size;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string Name;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string Text;
        public int Flags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string Id;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string Key;
    }

    [DllImport("user32.dll")]
    private static extern bool EnumDisplayMonitors(IntPtr dc, IntPtr clip, MonitorProc proc, IntPtr data);

    [DllImport("user32.dll", EntryPoint = "GetMonitorInfoW", CharSet = CharSet.Unicode)]
    private static extern bool GetMonitorInfo(IntPtr monitor, ref MonitorInfo info);

    [DllImport("user32.dll", EntryPoint = "EnumDisplayDevicesW", CharSet = CharSet.Unicode)]
    private static extern bool EnumDisplayDevices(string adapter, int index, ref DisplayDevice device, int flags);

    [DllImport("shcore.dll")]
    private static extern int GetDpiForMonitor(IntPtr monitor, int type, out int x, out int y);
}
