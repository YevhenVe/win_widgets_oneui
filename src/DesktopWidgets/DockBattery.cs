using System;
using System.Runtime.InteropServices;
using System.Threading;
using Microsoft.Win32;

namespace DesktopWidgets;

/// <summary>The laptop's battery, for the dock's battery button. Null everywhere on a PC without one.</summary>
internal sealed class DockBattery : IDisposable
{
    /// <param name="Left">Windows' own estimate; null while charging and for a while after unplugging.</param>
    public sealed record Status(int Percent, bool PluggedIn, bool Charging, bool Saver, TimeSpan? Left);

    private readonly Action<Status?> _changed;
    private readonly Timer _timer;

    /// <summary><paramref name="changed"/> gets the state now, on every plug or unplug and twice a minute, on a background thread.</summary>
    public DockBattery(Action<Status?> changed)
    {
        _changed = changed;
        SystemEvents.PowerModeChanged += OnPower;
        _timer = new Timer(_ => _changed(Read()), null, TimeSpan.Zero, TimeSpan.FromSeconds(30));
    }

    private void OnPower(object sender, PowerModeChangedEventArgs e) => _changed(Read());

    public static Status? Read() => GetSystemPowerStatus(out var power) ? From(power) : null;

    internal static Status? From(PowerStatus power)
    {
        // Flag 128: no battery, 255: unknown; percent 255: unknown.
        if ((power.BatteryFlag & 128) != 0 || power.Percent > 100)
            return null;
        var plugged = power.Line == 1;
        return new Status(power.Percent, plugged, (power.BatteryFlag & 8) != 0, power.Saver == 1,
            plugged || power.SecondsLeft <= 0 ? null : TimeSpan.FromSeconds(power.SecondsLeft));
    }

    public void Dispose()
    {
        SystemEvents.PowerModeChanged -= OnPower;
        _timer.Dispose();
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct PowerStatus
    {
        public byte Line, BatteryFlag, Percent, Saver;
        public int SecondsLeft, SecondsFull; // -1: unknown
    }

    [DllImport("kernel32.dll")]
    private static extern bool GetSystemPowerStatus(out PowerStatus status);
}
