using System;
using System.Windows;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace DesktopWidgets;

/// <summary>
/// Everything that moves in this program: a value on its way from one number to another, with the curves they all share
/// and one place that knows whether animations are on.
/// </summary>
internal sealed class Motion
{
    /// <summary>Whether anything moves at all, in the widgets and in the dock: Windows' own setting and ours.</summary>
    public static bool On => SystemParameters.ClientAreaAnimation && SettingsStore.Current.TaskbarAnimation;

    /// <summary>Lets the menus, tips and lists fade in, or not: WPF shows those by itself and has to be told.</summary>
    public static void ApplyToMenus(ResourceDictionary resources)
    {
        var fade = On ? PopupAnimation.Fade : PopupAnimation.None;
        if (resources["Menu.Appears"] is PopupAnimation now && now == fade)
            return;
        resources["Menu.Appears"] = fade;
        foreach (var key in new[] { SystemParameters.MenuPopupAnimationKey, SystemParameters.ToolTipPopupAnimationKey, SystemParameters.ComboBoxPopupAnimationKey })
        {
            if (On)
                resources.Remove(key); // as Windows has it
            else
                resources[key] = PopupAnimation.None;
        }
    }

    // The curves, from 0 to 1

    /// <summary>Fast at first, then settling.</summary>
    public static double Settle(double k) => 1 - Math.Pow(1 - k, 3);

    /// <summary>Slow at first, for what leaves.</summary>
    public static double Leave(double k) => k * k * k;

    /// <summary>Slow at both ends.</summary>
    public static double Smooth(double k) => k < 0.5 ? 4 * k * k * k : 1 - Math.Pow(-2 * k + 2, 3) / 2;

    /// <summary>A damped spring that overshoots by about 2 % and has settled by the end of its <see cref="SpringSeconds"/>.</summary>
    public static double Spring(double k)
    {
        const double damping = 0.78, stiffness = 15; // the latter in rad/s
        if (k >= 1)
            return 1;
        var t = k * SpringSeconds;
        var w = stiffness * Math.Sqrt(1 - damping * damping);
        return 1 - Math.Exp(-damping * stiffness * t) * (Math.Cos(w * t) + damping * stiffness / w * Math.Sin(w * t));
    }

    public const double SpringSeconds = 0.55;

    // One that is drawn frame by frame

    private readonly Action<double> _frame;
    private Action? _arrived;
    private Func<double, double> _curve = Settle;
    private double _from, _to, _seconds;
    private long _start;

    public Motion(Action<double> frame) => _frame = frame;

    public bool Running { get; private set; }

    /// <summary>Whether the first frame has been drawn.</summary>
    public bool Started => _start != 0;

    /// <summary>Frames to let pass first.</summary>
    public int Wait { get; set; }

    /// <summary>Sets off, in place of any way it was on. The clock starts with the first frame on screen, so the start isn't skipped.</summary>
    public void Go(double from, double to, double seconds, Func<double, double> curve, Action arrived)
    {
        Stop();
        (_from, _to, _seconds, _curve, _arrived, Running) = (from, to, seconds, curve, arrived, true);
        CompositionTarget.Rendering += OnFrame; // every frame of the screen: the dock's rate is for its icons
    }

    /// <summary>Stays where it is.</summary>
    public void Stop()
    {
        CompositionTarget.Rendering -= OnFrame;
        (Running, _start) = (false, 0);
    }

    private void OnFrame(object? sender, EventArgs e)
    {
        if (Wait > 0 && --Wait > 0)
            return;
        var now = DateTime.UtcNow.Ticks;
        if (_start == 0)
            _start = now;
        var k = Math.Min(1, (now - _start) / (double)TimeSpan.TicksPerSecond / _seconds);
        _frame(_from + (_to - _from) * _curve(k));
        if (k < 1 || !Running)
            return;
        Stop();
        _arrived?.Invoke();
    }

    // One that WPF moves by itself, at the dock's frame rate

    private sealed record Curve(Func<double, double> Shape) : IEasingFunction
    {
        public double Ease(double k) => Shape(k);
    }

    public const int MaxFps = 120;

    /// <summary>Moves something of the dock there, or puts it there at once when animations are off.</summary>
    public static void Shift(TranslateTransform target, DependencyProperty axis, double? from, double to, int milliseconds, Func<double, double>? curve = null)
    {
        var fps = Math.Min(SettingsStore.Current.TaskbarFps, MaxFps);
        if (!On || fps <= 0)
        {
            Place(target, axis, to);
            return;
        }
        var animation = new DoubleAnimation { From = from, To = to, Duration = TimeSpan.FromMilliseconds(milliseconds), EasingFunction = new Curve(curve ?? Settle) };
        Timeline.SetDesiredFrameRate(animation, fps);
        target.BeginAnimation(axis, animation);
    }

    /// <summary>Puts it there; a finished animation would still hold its value.</summary>
    public static void Place(TranslateTransform target, DependencyProperty axis, double at)
    {
        target.BeginAnimation(axis, null);
        target.SetValue(axis, at);
    }
}
