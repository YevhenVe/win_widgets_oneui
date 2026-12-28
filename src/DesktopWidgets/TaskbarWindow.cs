using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using System.Windows.Threading;

namespace DesktopWidgets;

/// <summary>
/// Demo of a taskbar in the widgets' style: one glass dock along a side of the main monitor, the bottom at first, in
/// place of the Windows taskbar, which is hidden meanwhile (see WindowsTaskbar). It makes way for full-screen windows,
/// and for maximized ones if set so (see TaskbarCover).
/// </summary>
internal sealed partial class TaskbarWindow : Window
{
    public const int MinSize = 36, MaxSize = 96, MaxMargin = 60;
    private const double NaturalHeight = 56; // the dock is laid out at this height and scaled to the chosen one
    private const double Side = 10;     // from the ends of its side of the screen
    private const double Shadow = 20;   // transparent room on its inner side for the drop shadow
    private const double Cell = 48, Plate = 40;
    public const int MaxLift = 40, MaxFps = 120;
    private static readonly FontFamily Glyphs = new("Segoe Fluent Icons, Segoe MDL2 Assets");

    private readonly Grid _bar = new();
    private readonly TranslateTransform _slide = new();
    private readonly GlassPill _dock = new();
    private readonly StackPanel _row, _left, _right; // everything, and the fixed buttons before and after the apps
    private readonly Border _clock;
    private readonly StackPanel _clockText = new() { VerticalAlignment = VerticalAlignment.Center };
    private readonly Viewbox _clockFit; // for long names on an upright dock
    private readonly Rectangle[] _dividers;
    private readonly StackPanel _apps = new() { Orientation = Orientation.Horizontal };
    private readonly TextBlock _time = new() { FontSize = 14, FontWeight = FontWeights.SemiBold };
    private readonly TextBlock _date = new() { FontSize = 11.5, Opacity = 0.8 };
    private readonly DispatcherTimer _tick = new() { Interval = TimeSpan.FromMilliseconds(150) };
    private readonly DispatcherTimer _refresh = new() { Interval = TimeSpan.FromMilliseconds(120) };
    private readonly List<IntPtr> _hooks = new();
    private readonly Native.WinEventProc _onWindowEvent;
    private IntPtr _hwnd;
    private readonly ScaleTransform _size = new(1, 1), _fit = new(1, 1);
    private readonly Dictionary<string, AppButton> _buttons = new();
    private readonly Border _start, _arrow, _search, _taskView, _sound, _battery, _network, _quickSettings, _notifications;
    private readonly DockNetwork _connection;
    private readonly DockSpace _space;
    private bool _shown = true, _live;
    private readonly LiveBackdrop _backdrop;
    private LiquidGlass.Source? _behind; // the last capture, for the glass over a window
    private CalendarWindow? _calendar;
    private string _signature = "";
    private readonly List<DockPin> _pins;
    private readonly Rectangle _runningDivider = Divider(); // pinned apps on its left, others that run on its right
    private AppButton? _dragged;

    public TaskbarWindow()
    {
        Title = "PillsWidgets taskbar";
        _pins = SettingsStore.Current.DockPins ?? TaskbarApps.Import();
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        ResizeMode = ResizeMode.NoResize;
        ShowInTaskbar = false;
        ShowActivated = false;
        Topmost = true;
        WindowStartupLocation = WindowStartupLocation.Manual;
        FontFamily = new FontFamily("Segoe UI Variable Text, Segoe UI");

        _search = Glyph("\uE721", Strings.TaskbarSearch, () => Keys(VK_LWIN, 'S'));
        _taskView = Glyph("\uE7C4", Strings.TaskbarTaskView, () => Keys(VK_LWIN, VK_TAB));
        _start = StartButton();
        _start.MouseRightButtonUp += (_, e) =>
        {
            e.Handled = true;
            ToggleStartPanel();
        };
        _left = Row(_start, _search, _taskView);
        _clockText.Children.Add(_time);
        _clockText.Children.Add(_date);
        _clockFit = new Viewbox { Child = _clockText, StretchDirection = StretchDirection.DownOnly };
        _clock = Button(_clockFit, null, ToggleCalendar);
        _arrow = Glyph("\uE70E", Strings.TaskbarTray, ToggleTrayPanel);
        _arrow.MouseRightButtonUp += (_, e) =>
        {
            e.Handled = true;
            ShowMenu(menu => Item(menu, Strings.TrayWindows, OpenWindowsIcons));
        };
        _sound = SoundButton();
        _battery = BatteryButton();
        _network = Glyph("\uE701", Strings.NetworkWiFi, ToggleWifiPanel);
        _quickSettings = Glyph("\uE9E9", Strings.TaskbarQuickSettings, () => Keys(VK_LWIN, 'A'));
        _notifications = Glyph("\uEA8F", Strings.TaskbarNotifications, () => Keys(VK_LWIN, 'N'));
        _right = Row(_arrow, _tray, _sound, _network, _battery, _quickSettings, _notifications, _clock);
        ShowButtons();
        StartSound();
        StartBattery();
        _connection = new DockNetwork(kind => Dispatcher.InvokeAsync(() => ShowNetwork(kind)));
        _apps.LayoutTransform = _fit;
        _dividers = new[] { Divider(), Divider(), _runningDivider };
        _row = Row(_left, _dividers[0], _apps, _dividers[1], _right);
        _row.LayoutTransform = _size;
        _dock.Child = _row;
        SetEdge();

        _bar.RenderTransform = _slide;
        _dock.SizeChanged += (_, _) => UpdateLook();
        _dock.MouseRightButtonUp += (_, e) =>
        {
            e.Handled = true;
            ShowMenu(menu =>
            {
                Item(menu, Strings.TaskManager, OpenTaskManager);
                Item(menu, Strings.DockLocked, ToggleLocked, SettingsStore.Current.DockLocked);
                Item(menu, Strings.DockCovered, ToggleCovered, SettingsStore.Current.DockCovered);
                var place = new MenuItem { Header = new TextBlock { Text = Strings.DockEdge } };
                foreach (var (edge, name) in Edges)
                    Item(place, name, () => ChooseEdge(edge), edge == _edge);
                menu.Items.Add(place);
                menu.Items.Add(new Separator());
                Item(menu, Strings.TaskbarSettings, OpenSettings);
                Item(menu, Strings.TaskbarTurnOff, () => Application.Current.Shutdown());
            });
        };
        _bar.Children.Add(_dock);
        _left.SizeChanged += (_, _) => FitApps();
        _right.SizeChanged += (_, _) => FitApps();
        Content = _bar;
        _space = new DockSpace(SpaceEnd);
        Place();

        _backdrop = new LiveBackdrop(() => ScreenRect(_dock) is { } r ? (CaptureArea(r), _hwnd) : null, behind =>
        {
            (_live, _behind) = (true, behind);
            UpdateLook();
        });
        UpdateClock();
        _tick.Tick += (_, _) => Tick();
        _refresh.Tick += (_, _) =>
        {
            _refresh.Stop();
            RefreshApps();
        };
        _onWindowEvent = (_, _, _, idObject, _, _, _) =>
        {
            if (idObject == 0 && !_refresh.IsEnabled)
                _refresh.Start();
        };
        Backdrop.Changed += UpdateLook;
        Microsoft.Win32.SystemEvents.DisplaySettingsChanged += OnDisplayChanged;
        Closed += (_, _) =>
        {
            _tick.Stop();
            _refresh.Stop();
            _backdrop.Stop();
            _panel?.Close();
            _startPanel?.Close();
            ClosePreview();
            _area.Dispose();
            _connection.Dispose();
            StopSound();
            StopBattery();
            _wifiPanel?.Close();
            _space.Dispose();
            WindowsTaskbar.Restore();
            foreach (var hook in _hooks)
                Native.UnhookWinEvent(hook);
            Backdrop.Changed -= UpdateLook;
            Microsoft.Win32.SystemEvents.DisplaySettingsChanged -= OnDisplayChanged;
        };
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        _hwnd = new WindowInteropHelper(this).Handle;
        HwndSource.FromHwnd(_hwnd)!.AddHook((IntPtr _, int msg, IntPtr _, IntPtr _, ref bool handled) =>
        {
            if (msg != Native.WM_MOUSEACTIVATE)
                return IntPtr.Zero;
            handled = true; // the app in front must stay in front: a click on its button minimizes it
            return new IntPtr(Native.MA_NOACTIVATE);
        });
        Native.SetToolWindow(_hwnd);
        Native.SetNoActivate(_hwnd, true);
        // Foreground and minimize, then create..hide, cloak (virtual desktops, Store apps) and title changes.
        foreach (var (from, to) in new (uint, uint)[] { (0x0003, 0x0003), (0x0016, 0x0017), (0x8000, 0x8003), (0x8017, 0x8018) })
            _hooks.Add(Native.SetWinEventHook(from, to, IntPtr.Zero, _onWindowEvent, 0, 0, Native.WINEVENT_OUTOFCONTEXT));
        Place();
        RefreshApps();
        UpdateLook();
        _tick.Start();
        // Only once this one is up, so there is never no taskbar.
        Dispatcher.InvokeAsync(() =>
        {
            WindowsTaskbar.Hide();
            MoveWindowsTaskbar();
        }, DispatcherPriority.ApplicationIdle);
        StartTray();
        if (SettingsStore.Current.DockPins is null)
            SaveLists();
    }

    /// <summary>The widgets' process keeps the settings: it reads this from the output (see TaskbarHost).</summary>
    private void SaveLists()
    {
        try
        {
            using var output = Console.OpenStandardOutput();
            output.Write(System.Text.Encoding.UTF8.GetBytes(System.Text.Json.JsonSerializer.Serialize(new DockLists(_pins, _trayShown, SettingsStore.Current.DockLocked, SettingsStore.Current.DockEdge, SettingsStore.Current.DockCovered)) + "\n"));
            output.Flush();
        }
        catch (Exception)
        {
            // The widgets are closing.
        }
    }

    /// <summary>
    /// The dock's thickness and its distance from the edge of the main monitor: as set, or fitted to the Windows
    /// taskbar's height. On a monitor of another size than they were set on, in proportion, unless set there too.
    /// </summary>
    public static (int Size, int Margin) Metrics() => Metrics(Screens.Primary());

    internal static (int Size, int Margin) Metrics(ScreenSpot screen)
    {
        var settings = SettingsStore.Current;
        // Not from the work area: that follows the dock itself.
        var strip = Math.Max(MinSize, WindowsTaskbar.Height() ?? NaturalHeight + 24);
        var size = settings.TaskbarSize ?? (int)Math.Clamp(strip - 10, MinSize, NaturalHeight);
        var margin = settings.TaskbarMargin ?? (int)Math.Max(2, (strip - size) / 2);
        var key = ScreenKey(screen);
        if (settings.TaskbarScreen is { } from && from != key && from.Split('x') is [var w, var h] && int.TryParse(w, out var width) && int.TryParse(h, out var height))
        {
            var own = settings.DockFits.GetValueOrDefault(key);
            var factor = screen.FactorFrom(width, height);
            size = own?.Size ?? (int)Math.Round(size * factor);
            margin = own?.Margin ?? (int)Math.Round(margin * factor);
        }
        return (Math.Clamp(size, MinSize, MaxSize), Math.Clamp(margin, 0, MaxMargin));
    }

    internal static string ScreenKey(ScreenSpot screen) => $"{Math.Round(screen.Width):0}x{Math.Round(screen.Height):0}";

    /// <summary>Notes a size chosen in the settings, for main monitors of this size.</summary>
    internal static void SetFit(AppSettings settings, int? size = null, int? margin = null)
    {
        var key = ScreenKey(Screens.Primary());
        var now = Metrics();
        if ((settings.TaskbarScreen ??= key) == key)
        {
            // The margin that goes with the size by itself stays as it is once the size is chosen: one slider moves one thing.
            settings.TaskbarMargin = margin ?? settings.TaskbarMargin ?? now.Margin;
            settings.TaskbarSize = size ?? settings.TaskbarSize;
            return;
        }
        var fit = settings.DockFits.GetValueOrDefault(key) ?? new DockFit();
        settings.DockFits[key] = new DockFit(size ?? fit.Size, margin ?? fit.Margin ?? now.Margin);
    }

    private ScreenSpot? _screen; // the main monitor as of the last Place
    private int _placeTries;

    private void Place()
    {
        var screen = Screens.Primary();
        var (size, margin) = Metrics(screen);
        (_dock.Width, _dock.Height) = Upright ? ((double)size, double.NaN) : (double.NaN, size);
        _size.ScaleX = _size.ScaleY = size / NaturalHeight;
        // Room on the inner side of the dock for its shadow and for a raised icon, which leaves the dock.
        var inner = Math.Max(Shadow, Math.Ceiling(Raised * _size.ScaleY) + 2);
        _bar.Margin = _edge switch
        {
            DockEdge.Left => new Thickness(margin, Side, inner, Side),
            DockEdge.Right => new Thickness(inner, Side, margin, Side),
            DockEdge.Top => new Thickness(Side, margin, Side, inner),
            _ => new Thickness(Side, inner, Side, margin),
        };
        var changed = _screen is not null && !_screen.SamePlace(screen);
        (_screen, _depth) = (screen, inner + size + margin);
        if (_hwnd == IntPtr.Zero)
        {
            // Close enough to open on the right monitor; put right once there is a window.
            (Width, Height) = Upright ? (_depth, screen.Height) : (screen.Width, _depth);
            (Left, Top) = (_edge == DockEdge.Right ? screen.Width - _depth : 0, _edge == DockEdge.Bottom ? screen.Height - _depth : 0);
        }
        else
        {
            var r = Bounds(screen, _depth, _edge);
            Native.SetWindowPos(_hwnd, IntPtr.Zero, r.Left, r.Top, r.Right - r.Left, r.Bottom - r.Top, Native.SWP_NOZORDER | Native.SWP_NOACTIVATE);
        }
        FitApps();
        if (_hwnd != IntPtr.Zero)
            UpdateTray(); // its icons are sized in screen pixels
        if (changed)
            _space.ScreenChanged();
        else
            _space.Update();
    }

    private double _depth; // of the window, from the edge of the screen inwards, in units

    /// <summary>The window's place in screen pixels: all along its side of the screen.</summary>
    internal static Native.RECT Bounds(ScreenSpot screen, double depth, DockEdge edge = DockEdge.Bottom)
    {
        var pixels = (int)Math.Ceiling(depth * screen.Scale);
        return new Native.RECT
        {
            Left = edge == DockEdge.Right ? screen.Right - pixels : screen.Left,
            Top = edge == DockEdge.Bottom ? screen.Bottom - pixels : screen.Top,
            Right = edge == DockEdge.Left ? screen.Left + pixels : screen.Right,
            Bottom = edge == DockEdge.Top ? screen.Top + pixels : screen.Bottom,
        };
    }

    // The side of the screen

    private DockEdge _edge;

    /// <summary>On the left or right, where everything goes from top to bottom.</summary>
    private bool Upright => _edge is DockEdge.Left or DockEdge.Right;

    /// <summary>Towards its side of the screen: it slides away there, and icons rise the other way.</summary>
    private Vector Outwards => _edge switch
    {
        DockEdge.Left => new Vector(-1, 0),
        DockEdge.Right => new Vector(1, 0),
        DockEdge.Top => new Vector(0, -1),
        _ => new Vector(0, 1),
    };

    private double Along(Point p) => Upright ? p.Y : p.X;

    private DependencyProperty AlongAxis => Upright ? TranslateTransform.YProperty : TranslateTransform.XProperty;

    private DependencyProperty AcrossAxis => Upright ? TranslateTransform.XProperty : TranslateTransform.YProperty;

    internal static IEnumerable<(DockEdge Edge, string Name)> Edges => new[]
    {
        (DockEdge.Bottom, Strings.EdgeBottom), (DockEdge.Top, Strings.EdgeTop), (DockEdge.Left, Strings.EdgeLeft), (DockEdge.Right, Strings.EdgeRight),
    };

    /// <summary>Start and Windows' panels open where its taskbar is.</summary>
    private void MoveWindowsTaskbar() => WindowsSide.Follow(_edge, SettingsStore.Current.DockAlign, () =>
    {
        WindowsTaskbar.Hide(); // it may have been drawn anew
        Dispatcher.InvokeAsync(_space.Update);
    });

    private void ChooseEdge(DockEdge edge)
    {
        SettingsStore.Current.DockEdge = edge;
        SettingsChanged();
        SaveLists();
    }

    /// <summary>Turns everything in the dock to the side of the screen in the settings; Place then moves it there.</summary>
    private void SetEdge()
    {
        var settings = SettingsStore.Current;
        var changed = _edge != settings.DockEdge;
        CardWindow.DockSide = _edge = settings.DockEdge;
        var along = settings.DockAlign;
        _dock.HorizontalAlignment = Upright ? HorizontalAlignment.Stretch : along switch
        {
            DockAlign.Start => HorizontalAlignment.Left,
            DockAlign.End => HorizontalAlignment.Right,
            _ => HorizontalAlignment.Center,
        };
        _dock.VerticalAlignment = !Upright ? VerticalAlignment.Stretch : along switch
        {
            DockAlign.Start => VerticalAlignment.Top,
            DockAlign.End => VerticalAlignment.Bottom,
            _ => VerticalAlignment.Center,
        };
        _dock.Upright = Upright;
        foreach (var panel in new[] { _row, _left, _apps, _right, _tray, _batteryRow })
            panel.Orientation = Upright ? Orientation.Vertical : Orientation.Horizontal;
        const double gap = (DividerWidth - 1) / 2;
        foreach (var line in _dividers)
        {
            (line.Width, line.Height) = Upright ? (26d, 1d) : (1d, 26d);
            line.Margin = Upright ? new Thickness(0, gap, 0, gap) : new Thickness(gap, 0, gap, 0);
        }
        _time.TextAlignment = _date.TextAlignment = Upright ? TextAlignment.Center : TextAlignment.Right;
        _clockFit.MaxWidth = Upright ? 46 : double.PositiveInfinity;
        _clock.MaxHeight = _battery.MaxHeight = Upright ? double.PositiveInfinity : 42;
        _clockFit.Margin = _batteryRow.Margin = Upright ? new Thickness(0, 7, 0, 7) : new Thickness(8, 0, 8, 0);
        _batteryPercent.Margin = Upright ? new Thickness(0, 2, 0, 0) : new Thickness(5, 0, 0, 1);
        _batteryRow.HorizontalAlignment = _batteryPercent.HorizontalAlignment = HorizontalAlignment.Center;
        if (!changed)
            return;
        ClosePreview();
        foreach (var axis in new[] { TranslateTransform.XProperty, TranslateTransform.YProperty })
            _slide.BeginAnimation(axis, null);
        (_slide.X, _slide.Y) = (0, 0);
        _shown = true; // the next tick hides it again under a full-screen window
        foreach (var button in _buttons.Values)
            button.Turn();
    }

    /// <summary>
    /// Goes by where the window really is: while monitors change, Windows moves and resizes it after the dock has
    /// already found its place, and not every change is announced.
    /// </summary>
    private void KeepPlace()
    {
        var screen = Screens.Primary();
        if (_hwnd == IntPtr.Zero || _screen is null || !Native.GetWindowRect(_hwnd, out var r))
            return;
        if (_screen.SamePlace(screen) && r.Equals(Bounds(screen, _depth, _edge)))
        {
            _placeTries = 0;
            return;
        }
        if (_screen.SamePlace(screen) && ++_placeTries > 10)
            return; // something else insists on moving it
        Place();
        UpdateLook();
    }

    /// <summary>Where maximized windows end: as far from the dock as it is from the screen edge, within reason, or at the edge if they may cover it.</summary>
    private (DockEdge Edge, int End)? SpaceEnd()
    {
        var covered = SettingsStore.Current.DockCovered;
        if (!SettingsStore.Current.TaskbarReserve && !covered)
            return null;
        var screen = Screens.Primary();
        var (size, margin) = Metrics(screen);
        var depth = covered ? 0 : (int)Math.Round((size + margin + Math.Clamp(margin, 4, 12)) * screen.Scale);
        return (_edge, _edge switch
        {
            DockEdge.Left => screen.Left + depth,
            DockEdge.Top => screen.Top + depth,
            DockEdge.Right => screen.Right - depth,
            _ => screen.Bottom - depth,
        });
    }

    private void OnDisplayChanged(object? sender, EventArgs e) => Dispatcher.InvokeAsync(() =>
    {
        _placeTries = 0;
        Place();
        UpdateLook();
    }, DispatcherPriority.Background);

    /// <summary>Applies settings changed in the widgets' menu.</summary>
    public void SettingsChanged()
    {
        SetEdge();
        if (_tick.IsEnabled)
            MoveWindowsTaskbar();
        if (!SettingsStore.Current.DockPreviews)
            ClosePreview();
        UpdateClock();
        ShowButtons();
        UpdateTray();
        Place();
        foreach (var button in _buttons.Values)
            button.Update();
        UpdateLayout();
        UpdateLook();
    }

    // Look

    private void UpdateLook()
    {
        if (_hwnd == IntPtr.Zero)
            return;
        _dock.UpdateLook(ScreenRect(_dock), _live ? _behind : null);
    }

    /// <summary>An element's place on screen in physical pixels, as if the dock was not slid away.</summary>
    private Native.RECT? ScreenRect(FrameworkElement pill)
    {
        if (pill.ActualWidth <= 0 || PresentationSource.FromVisual(pill) is null)
            return null;
        var dpi = VisualTreeHelper.GetDpi(this).DpiScaleX;
        var a = pill.PointToScreen(new Point(0, 0));
        var b = pill.PointToScreen(new Point(pill.ActualWidth, pill.ActualHeight));
        var (x, y) = (_slide.X * dpi, _slide.Y * dpi);
        return new Native.RECT { Left = (int)Math.Round(a.X - x), Top = (int)Math.Round(a.Y - y), Right = (int)Math.Round(b.X - x), Bottom = (int)Math.Round(b.Y - y) };
    }

    /// <summary>The screen under the dock without the dock itself, for the glass over other windows.</summary>
    private LiquidGlass.Source? Capture() => ScreenRect(_dock) is { } r ? Capture(r, _hwnd) : null;

    private LiquidGlass.Source? Capture(Native.RECT r, IntPtr without)
    {
        var area = CaptureArea(r);
        return Native.CaptureScreenWithout(without, area) is { } pixels
            ? new LiquidGlass.Source(pixels, area)
            : null;
    }

    /// <summary>The part of the screen the glass at <paramref name="r"/> shows, with room for the blur and the bent edge.</summary>
    private static Native.RECT CaptureArea(Native.RECT r)
    {
        var screen = Native.VirtualScreen();
        var margin = LiquidGlass.Reach(Math.Min(r.Right - r.Left, r.Bottom - r.Top) / 2.0) + 8;
        return new Native.RECT
        {
            Left = Math.Max(screen.Left, r.Left - margin),
            Top = Math.Max(screen.Top, r.Top - margin),
            Right = Math.Min(screen.Right, r.Right + margin),
            Bottom = Math.Min(screen.Bottom, r.Bottom + margin),
        };
    }

    // Showing and hiding

    private void Tick()
    {
        UpdateClock();
        KeepPlace();
        if (ScreenRect(_dock) is not { } dock)
            return;
        WindowsTaskbar.Hide(); // Explorer shows it again now and then, e.g. after a restart

        var show = !Native.IsFullScreenOver(Native.GetForegroundWindow(), dock) && !MakesWay(dock);
        var live = show && Native.AnyAppWindowOver(new List<Native.RECT> { dock });
        if (live)
            _backdrop.Start();
        else if (_backdrop.Running)
        {
            _backdrop.Stop();
            (_live, _behind) = (false, null);
            UpdateLook();
        }
        if (show != _shown)
            Slide(show);
    }

    private static void OpenTaskManager()
    {
        try
        {
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("taskmgr.exe") { UseShellExecute = true })?.Dispose();
        }
        catch (Exception)
        {
            // Declined, or blocked on this PC.
        }
    }

    private void ToggleLocked()
    {
        SettingsStore.Current.DockLocked = !SettingsStore.Current.DockLocked;
        SaveLists();
    }

    /// <summary>Opens the settings window, which belongs to the widgets' process, as a click on its tray icon does.</summary>
    private static void OpenSettings()
    {
        var tray = Native.FindWindow(null, TrayIcon.WindowName);
        if (tray == IntPtr.Zero)
            return;
        AllowSetForegroundWindow(-1); // let the other process focus its window
        PostMessage(tray, TrayIcon.CallbackMessage, IntPtr.Zero, new IntPtr(TrayIcon.WM_LBUTTONUP));
    }

    /// <summary>Off in the dock's settings or in Windows itself.</summary>
    private static bool Animated => SettingsStore.Current is { TaskbarAnimation: true, TaskbarFps: > 0 } && SystemParameters.ClientAreaAnimation;

    private static double Raised => SettingsStore.Current.TaskbarAnimation ? Math.Clamp(SettingsStore.Current.TaskbarLift, 0, MaxLift) : 0;

    /// <summary>Moves an icon or the dock; at the set frame rate, as each frame is drawn by the processor.</summary>
    private static void Animate(TranslateTransform target, DependencyProperty axis, double? from, double to, int ms, EasingMode easing = EasingMode.EaseOut)
    {
        var animation = new DoubleAnimation { From = from, To = to, Duration = TimeSpan.FromMilliseconds(ms), EasingFunction = new CubicEase { EasingMode = easing } };
        Timeline.SetDesiredFrameRate(animation, Math.Clamp(SettingsStore.Current.TaskbarFps, 1, MaxFps));
        target.BeginAnimation(axis, animation);
    }

    private void Slide(bool show)
    {
        _shown = show;
        if (!show)
            ClosePreview();
        var to = show ? 0 : _depth * (Outwards.X + Outwards.Y);
        if (!Animated)
        {
            _slide.BeginAnimation(AcrossAxis, null);
            _slide.SetValue(AcrossAxis, to);
            return;
        }
        Animate(_slide, AcrossAxis, null, to, show ? 260 : 200, show ? EasingMode.EaseOut : EasingMode.EaseIn);
    }

    // Apps

    private void RefreshApps()
    {
        if (_dragged is not null)
            return; // read again at the end of it
        var apps = TaskbarApps.Read(_pins);
        if (TaskbarApps.PinsChanged)
        {
            TaskbarApps.PinsChanged = false;
            SaveLists();
            apps = TaskbarApps.Read(_pins);
        }
        var active = Native.GetForegroundWindow();
        var signature = string.Join("|", apps.Select(a => $"{a.Key}:{a.Pin is not null}:{string.Join(",", a.Windows)}:{a.Windows.Contains(active)}"));
        if (signature == _signature)
        {
            UpdatePreview(); // a title may have changed
            return;
        }
        _signature = signature;
        // Buttons are kept, so one that is lifted under the mouse doesn't drop when its app is clicked.
        var views = new List<AppButton>();
        foreach (var app in apps)
        {
            if (!_buttons.TryGetValue(app.Key, out var button))
                _buttons[app.Key] = button = new AppButton(this);
            button.Show(app, app.Windows.Contains(active));
            views.Add(button);
        }
        if (_previewed is { } previewed && !views.Contains(previewed))
            ClosePreview(); // its last window is gone
        UpdatePreview();
        var row = views.Cast<UIElement>().ToList();
        if (apps.Any(a => a.Pin is null))
            row.Insert(apps.Count(a => a.Pin is not null), _runningDivider);
        if (row.SequenceEqual(_apps.Children.Cast<UIElement>()))
            return;
        SetRow(row);
        foreach (var gone in _buttons.Where(b => !views.Contains(b.Value)).Select(b => b.Key).ToList())
            _buttons.Remove(gone);
        FitApps();
    }

    /// <summary>Shrinks the app icons when they would not fit on the screen.</summary>
    private void FitApps()
    {
        if (_apps.Children.Count == 0)
            return;
        var (length, buttons) = Upright
            ? (_screen?.Height ?? Height, _left.ActualHeight + _right.ActualHeight)
            : (_screen?.Width ?? Width, _left.ActualWidth + _right.ActualWidth);
        var room = (length - 2 * (Side + GlassPill.SidePadding)) / _size.ScaleX - 2 * DividerWidth - buttons;
        var need = _apps.Children.OfType<AppButton>().Count() * Cell + DividerWidth;
        _fit.ScaleX = _fit.ScaleY = Math.Clamp(room / need, 0.3, 1);
    }

    // Moving and pinning apps

    /// <summary>Puts the row in a new order; what was there already slides to its new place.</summary>
    private void SetRow(List<UIElement> row)
    {
        var before = _apps.Children.OfType<AppButton>().ToDictionary(v => v, v => Along(v.TranslatePoint(default, _apps)));
        _apps.Children.Clear();
        row.ForEach(v => _apps.Children.Add(v));
        _apps.UpdateLayout();
        foreach (var (view, x) in before)
            if (view != _dragged && _apps.Children.Contains(view))
                view.SlideFrom(x - (Along(view.TranslatePoint(default, _apps)) - view.Shift));
    }

    private void StartAppDrag(AppButton button)
    {
        ClosePreview();
        _dragged = button;
        Panel.SetZIndex(button, 1);
        button.IsDragged = true;
    }

    private void MoveAppDrag()
    {
        if (_dragged is not { } button)
            return;
        var x = Along(Mouse.GetPosition(_apps));
        var row = _apps.Children.Cast<UIElement>().ToList();
        var others = row.Where(v => v != button).ToList();
        double Middle(UIElement v) => v is AppButton b ? b.Home(_apps) + Cell / 2 : Along(v.TranslatePoint(new Point(0.5, 0.5), _apps));
        var at = others.Count(v => Middle(v) < x);
        // Right of the line are only running apps; one that is closed would vanish there. The menu unpins it.
        var line = others.IndexOf(_runningDivider);
        if (line >= 0 && at > line && button.App.Windows.Count == 0)
            at = line;
        if (at != row.IndexOf(button))
        {
            others.Insert(at, button);
            SetRow(others);
        }
        var limit = Math.Max(0, (Upright ? _apps.ActualHeight : _apps.ActualWidth) - Cell);
        button.Shift = Math.Clamp(x - Cell / 2, 0, limit) - button.Home(_apps);
    }

    private void EndAppDrag()
    {
        if (_dragged is not { } button)
            return;
        _dragged = null;
        Panel.SetZIndex(button, 0);
        button.IsDragged = false;
        button.SlideFrom(button.Shift);
        var line = _apps.Children.IndexOf(_runningDivider);
        var apps = _apps.Children.Cast<UIElement>().Select((v, i) => (View: v as AppButton, Pinned: line < 0 || i < line)).Where(v => v.View is not null).ToList();
        _pins.Clear();
        _pins.AddRange(apps.Where(a => a.Pinned).Select(a => a.View!.App.ToPin()));
        TaskbarApps.SetOrder(apps.Where(a => !a.Pinned).Select(a => a.View!.App.AppId ?? a.View.App.Exe ?? a.View.App.Key));
        ListsChanged();
    }

    private void SetPinned(TaskbarApp app, bool pinned)
    {
        if (pinned)
            _pins.Add(app.ToPin());
        else
            _pins.RemoveAll(p => p.Key == app.Key);
        ListsChanged();
    }

    private void ListsChanged()
    {
        _signature = "";
        RefreshApps();
        SaveLists();
    }

    /// <summary>An app: its icon on a squircle plate that rises under the mouse, and a mark while it runs.</summary>
    private sealed class AppButton : Grid
    {
        private readonly Image _icon = new() { HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        private readonly Path _plate = new() { Data = IconPlate.Shape(Plate) };
        private readonly TranslateTransform _lift = new();
        private readonly Rectangle _mark = new() { RadiusX = 1.75, RadiusY = 1.75 };
        private readonly TranslateTransform _move = new();
        private readonly TaskbarWindow _owner;
        private readonly Grid _face;
        private TaskbarApp _app = null!;

        public TaskbarApp App => _app;

        public bool IsDragged { get; set; }

        /// <summary>How far it is drawn from its place in the row.</summary>
        public double Shift
        {
            get => (double)_move.GetValue(_owner.AlongAxis);
            set
            {
                _move.BeginAnimation(_owner.AlongAxis, null);
                _move.SetValue(_owner.AlongAxis, value);
            }
        }

        /// <summary>Where its place in the row begins.</summary>
        public double Home(UIElement row) => _owner.Along(TranslatePoint(default, row)) - Shift;

        public void SlideFrom(double shift)
        {
            Shift = 0;
            if (Math.Abs(shift) > 0.5 && Animated)
                Animate(_move, _owner.AlongAxis, shift, 0, 190);
        }

        public AppButton(TaskbarWindow owner)
        {
            _owner = owner;
            RenderTransform = _move;
            Background = Brushes.Transparent; // the whole cell takes the mouse, and it stays put while the icon rises
            RenderOptions.SetBitmapScalingMode(_icon, BitmapScalingMode.HighQuality);
            _mark.SetBinding(Shape.FillProperty, new System.Windows.Data.Binding { Path = new PropertyPath(TextElement.ForegroundProperty), Source = owner._dock });
            Children.Add(_face = new Grid { Width = Plate, Height = Plate, RenderTransform = _lift, Children = { _plate, _icon } });
            Children.Add(_mark);
            Turn();
            MouseEnter += (_, _) =>
            {
                Rise(Raised);
                owner.HoverApp(this);
            };
            MouseLeave += (_, _) => Rise(0);
            Dragging.Attach(this, owner._bar, _ => owner.Click(_app), () => owner.StartAppDrag(this), owner.MoveAppDrag, owner.EndAppDrag);
            MouseUp += (_, e) =>
            {
                if (e.ChangedButton == MouseButton.Middle)
                    _app.Launch();
            };
            MouseRightButtonUp += (_, e) =>
            {
                e.Handled = true;
                owner.ShowMenu(menu => owner.FillAppMenu(menu, _app));
            };
        }

        public void Show(TaskbarApp app, bool active)
        {
            _app = app;
            _icon.Source = TaskbarApps.Icon(app);
            _markLength = active ? 16 : app.Windows.Count > 1 ? 10 : 5;
            _mark.Opacity = active ? 1 : 0.6;
            _mark.Visibility = app.Windows.Count > 0 ? Visibility.Visible : Visibility.Hidden;
            Update();
        }

        /// <summary>Follows the settings.</summary>
        public void Update()
        {
            _plate.Fill = IconPlate.Fill(_icon.Source);
            _icon.Width = _icon.Height = _plate.Fill is null ? 34 : 28;
            (_mark.Width, _mark.Height) = _owner.Upright ? (3.5d, _markLength) : (_markLength, 3.5d);
            ToolTip = _app.Windows.Count > 0 && SettingsStore.Current.DockPreviews ? null : _app.Name; // the preview has the name
        }

        private double _markLength = 5;

        /// <summary>Lays it out for the dock's side of the screen: the mark lies on that side, the icon away from it.</summary>
        public void Turn()
        {
            foreach (var move in new[] { _lift, _move })
            {
                move.BeginAnimation(TranslateTransform.XProperty, null);
                move.BeginAnimation(TranslateTransform.YProperty, null);
                (move.X, move.Y) = (0, 0);
            }
            (Width, Height) = _owner.Upright ? (52d, Cell) : (Cell, 52d);
            var center = (HorizontalAlignment.Center, VerticalAlignment.Center);
            ((_mark.HorizontalAlignment, _mark.VerticalAlignment), (_face.HorizontalAlignment, _face.VerticalAlignment), _face.Margin) = _owner._edge switch
            {
                DockEdge.Left => ((HorizontalAlignment.Left, center.Item2), (HorizontalAlignment.Right, center.Item2), new Thickness(0, 0, 5, 0)),
                DockEdge.Right => ((HorizontalAlignment.Right, center.Item2), (HorizontalAlignment.Left, center.Item2), new Thickness(5, 0, 0, 0)),
                DockEdge.Top => ((center.Item1, VerticalAlignment.Top), (center.Item1, VerticalAlignment.Bottom), new Thickness(0, 0, 0, 5)),
                _ => ((center.Item1, VerticalAlignment.Bottom), (center.Item1, VerticalAlignment.Top), new Thickness(0, 5, 0, 0)),
            };
        }

        private void Rise(double height)
        {
            var to = -height * (_owner.Outwards.X + _owner.Outwards.Y);
            if (!Animated)
            {
                _lift.BeginAnimation(_owner.AcrossAxis, null); // a finished animation still holds the value
                _lift.SetValue(_owner.AcrossAxis, to);
            }
            else
                Animate(_lift, _owner.AcrossAxis, null, to, height > 0 ? 170 : 240);
        }
    }

    private void Click(TaskbarApp app)
    {
        if (app.Windows.Count > 1 && SettingsStore.Current.DockPreviews && _buttons.TryGetValue(app.Key, out var button))
        {
            ShowPreview(button);
            return;
        }
        ClosePreview();
        switch (app.Windows.Count)
        {
            case 0:
                app.Launch();
                break;
            case 1 when Native.GetForegroundWindow() == app.Windows[0]:
                TaskbarApps.Minimize(app.Windows[0]);
                break;
            case 1:
                TaskbarApps.Activate(app.Windows[0]);
                break;
            default:
                ShowMenu(menu => AddWindows(menu, app));
                break;
        }
    }

    private static void AddWindows(ContextMenu menu, TaskbarApp app)
    {
        foreach (var hwnd in app.Windows)
        {
            var title = TaskbarApps.Title(hwnd);
            Item(menu, title.Length > 60 ? title[..60] + "…" : title, () => TaskbarApps.Activate(hwnd));
        }
    }

    private void FillAppMenu(ContextMenu menu, TaskbarApp app)
    {
        AddWindows(menu, app);
        if (app.Windows.Count > 0)
            menu.Items.Add(new Separator());
        Item(menu, app.Name, app.Launch);
        Item(menu, app.Pin is null ? Strings.TaskbarPin : Strings.TaskbarUnpin, () => SetPinned(app, app.Pin is null));
        if (app.Windows.Count > 0)
            Item(menu, app.Windows.Count > 1 ? Strings.TaskbarCloseAll : Strings.TaskbarClose, () => app.Windows.ForEach(TaskbarApps.Close));
    }

    // Building blocks

    private const double DividerWidth = 17;

    private static Rectangle Divider() => new()
    {
        Fill = new SolidColorBrush(Color.FromArgb(0x55, 0xA0, 0xA0, 0xA0)),
    };

    private static StackPanel Row(params UIElement[] items)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal };
        foreach (var item in items)
            row.Children.Add(item);
        return row;
    }

    /// <summary>Which of the fixed buttons are on in the settings.</summary>
    private void ShowButtons()
    {
        var settings = SettingsStore.Current;
        foreach (var (button, on) in new[]
        {
            (_search, settings.DockSearch), (_taskView, settings.DockTaskView), (_sound, settings.DockSound), (_battery, settings.DockBattery && _charge is not null), (_network, settings.DockNetwork),
            (_quickSettings, settings.DockQuickSettings), (_notifications, settings.DockNotifications),
        })
            button.Visibility = on ? Visibility.Visible : Visibility.Collapsed;
        _batteryPercent.Visibility = settings.DockBatteryPercent ? Visibility.Visible : Visibility.Collapsed;
    }

    private void ShowNetwork(DockNetwork.Kind kind)
    {
        (((TextBlock)_network.Child).Text, _network.ToolTip) = kind switch
        {
            DockNetwork.Kind.WiFi => ("\uE701", Strings.NetworkWiFi),
            DockNetwork.Kind.Wired => ("\uE839", Strings.NetworkWired),
            _ => ("\uF384", Strings.NetworkNone),
        };
    }

    /// <summary>Windows' list of Wi-Fi networks.</summary>
    private static void OpenNetworks()
    {
        try
        {
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("ms-availablenetworks:") { UseShellExecute = true })?.Dispose();
        }
        catch (Exception)
        {
            Keys(VK_LWIN, 'A');
        }
    }

    private static Border StartButton() => Button(new Path
    {
        Data = Geometry.Parse("M0,0 H8 V8 H0 Z M9.5,0 H17.5 V8 H9.5 Z M0,9.5 H8 V17.5 H0 Z M9.5,9.5 H17.5 V17.5 H9.5 Z"),
        HorizontalAlignment = HorizontalAlignment.Center,
        VerticalAlignment = VerticalAlignment.Center,
    }.Do(path => path.SetBinding(Shape.FillProperty, new System.Windows.Data.Binding
    {
        Path = new PropertyPath(TextElement.ForegroundProperty),
        RelativeSource = System.Windows.Data.RelativeSource.Self,
    })), Strings.TaskbarStart, () => Keys(VK_LWIN), 42);

    private static Border Glyph(string glyph, string tip, Action click) => Button(new TextBlock
    {
        Text = glyph,
        FontFamily = Glyphs,
        FontSize = 17,
        HorizontalAlignment = HorizontalAlignment.Center,
        VerticalAlignment = VerticalAlignment.Center,
    }, tip, click, 42);

    private static Border Button(UIElement content, string? tip, Action click, double width = double.NaN)
    {
        var button = new Border { Child = content, Width = width, MaxHeight = 42, MinHeight = 34, CornerRadius = new CornerRadius(12), Background = Brushes.Transparent, ToolTip = tip };
        button.MouseEnter += (_, _) => button.Background = new SolidColorBrush(Color.FromArgb(0x2C, 0x90, 0x90, 0x90));
        button.MouseLeave += (_, _) => button.Background = Brushes.Transparent;
        button.MouseLeftButtonUp += (_, e) =>
        {
            e.Handled = true;
            click();
        };
        return button;
    }

    private static void Item(ItemsControl menu, string text, Action click, bool isChecked = false)
    {
        // A TextBlock, as an underscore in a plain header would become an access key.
        var item = new MenuItem { Header = new TextBlock { Text = text }, IsChecked = isChecked };
        item.Click += (_, _) => click();
        menu.Items.Add(item);
    }

    private void ShowMenu(Action<ContextMenu> fill)
    {
        ClosePreview();
        var menu = new ContextMenu { Placement = PlacementMode.MousePoint };
        fill(menu);
        var before = Native.GetForegroundWindow();
        menu.Closed += (_, _) =>
        {
            _menuOpen = false;
            // Nothing chosen that took the focus: hand it back.
            Dispatcher.InvokeAsync(() =>
            {
                if (Native.GetForegroundWindow() == IntPtr.Zero && before != IntPtr.Zero)
                    Native.SetForegroundWindow(before);
            }, DispatcherPriority.Background);
        };
        menu.IsOpen = _menuOpen = true;
        // Without foreground the menu would not close when clicking elsewhere.
        if (PresentationSource.FromVisual(menu) is HwndSource popup)
            Native.SetForegroundWindow(popup.Handle);
    }

    private void UpdateClock()
    {
        var now = DateTime.Now;
        var (time, date) = (now.ToString("t", Strings.Culture), now.ToString("ddd, d MMM", Strings.Culture));
        if (Upright) // in short lines
            (time, date) = (string.Join("\n", time.Split(' ', '\u00A0', '\u202F')), now.ToString("ddd", Strings.Culture) + "\n" + now.ToString("d MMM", Strings.Culture));
        if (_time.Text != time)
            _time.Text = time;
        if (_date.Text != date)
            _date.Text = date;
    }

    private void ToggleCalendar()
    {
        if (_calendar is not null)
        {
            _calendar.Dismiss();
            return;
        }
        _calendar = new CalendarWindow(this, () => ScreenRect(_clock), 1);
        _calendar.Closed += (_, _) =>
        {
            _calendar = null;
            MemoryTrim.Schedule();
        };
        _calendar.Show();
        if (!_calendar.Activate())
            Native.SetForegroundWindow(new WindowInteropHelper(_calendar).Handle);
    }

    [DllImport("user32.dll")]
    private static extern bool AllowSetForegroundWindow(int process);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern bool PostMessage(IntPtr hwnd, int message, IntPtr wParam, IntPtr lParam);

    private const byte VK_LWIN = 0x5B, VK_TAB = 0x09;

    /// <summary>Presses a Windows shortcut: Start, search and the panels are Windows' own.</summary>
    internal static void Keys(params int[] keys)
    {
        foreach (var key in keys)
            keybd_event((byte)key, 0, key == VK_LWIN ? 1u : 0u, IntPtr.Zero);
        foreach (var key in keys.Reverse())
            keybd_event((byte)key, 0, 2u | (key == VK_LWIN ? 1u : 0u), IntPtr.Zero);
    }

    [DllImport("user32.dll")]
    private static extern void keybd_event(byte key, byte scan, uint flags, IntPtr extra);

    [StructLayout(LayoutKind.Sequential)]
    private struct POINT
    {
        public int X, Y;
    }

    [DllImport("user32.dll")]
    private static extern bool GetCursorPos(out POINT point);

    /// <summary>The widgets' layers (glass, tint, thin outline) around a row of buttons.</summary>
    private sealed class GlassPill : Grid
    {
        public const double SidePadding = 9;

        private readonly ShapeLayer _frostLayer = new(), _tint = new(), _outline = new(line: 1) { IsHitTestVisible = false };
        private readonly ShapeLayer _hit = new() { Background = new SolidColorBrush(Color.FromArgb(1, 0, 0, 0)) }; // takes the mouse where the glass is clear
        private readonly Border _content = new(); // not cut to the shape: icons rise out of it
        private readonly ImageBrush _frost = new() { ViewboxUnits = BrushMappingMode.Absolute, Stretch = Stretch.Fill };
        private readonly GlassShadow _shadow = new(14, 3);
        private readonly LiquidGlass _liquid = new();
        private WriteableBitmap? _glass;
        private ImageBrush? _glassBrush;

        public GlassPill()
        {
            foreach (var layer in new FrameworkElement[] { _shadow, _frostLayer, _tint, _outline, _hit, _content })
                Children.Add(layer);
        }

        public bool Upright
        {
            set => _content.Padding = value ? new Thickness(0, SidePadding, 0, SidePadding) : new Thickness(SidePadding, 0, SidePadding, 0);
        }

        public UIElement Child
        {
            set
            {
                ((FrameworkElement)value).VerticalAlignment = VerticalAlignment.Center;
                ((FrameworkElement)value).HorizontalAlignment = HorizontalAlignment.Center;
                _content.Child = value;
            }
        }

        /// <summary>Redraws the pill at <paramref name="rect"/> over the wallpaper, or over <paramref name="behind"/> when given.</summary>
        public void UpdateLook(Native.RECT? rect, LiquidGlass.Source? behind)
        {
            double w = ActualWidth, h = ActualHeight;
            if (rect is not { } r || w <= 0 || h <= 0)
                return;
            var settings = SettingsStore.Current;
            var share = Math.Min(w, h) / WidgetWindow.PillHeight; // the widgets' proportions at this thickness
            var radius = WidgetWindow.PillRadius * share;
            var pixels = (r.Bottom - r.Top) / h;

            foreach (var layer in new[] { _frostLayer, _tint, _outline, _hit })
                layer.Shape(radius, w, h);
            _outline.Background = WidgetWindow.TintBorder();
            _tint.Background = WidgetWindow.TintBrush();
            _shadow.Shape(radius, w, h);

            var luminance = 0.25;
            Brush background = Brushes.Transparent;
            var area = Backdrop.Map(r);
            if (behind is not null)
                luminance = CardWindow.Luminance(behind, r);
            else if (Backdrop.Image is not null)
                luminance = Backdrop.Luminance(area);
            if ((behind is not null || settings.LiquidGlass) &&
                _liquid.Render(r, settings.LiquidGlass ? settings.Refraction / 100.0 : 0, radius * pixels, behind, minBand: WidgetWindow.PillMinBand * share * pixels, smooth: Corners.Smooth) is { } glass)
            {
                if (_glass != glass)
                    (_glass, _glassBrush) = (glass, new ImageBrush(glass) { Stretch = Stretch.Fill });
                background = _glassBrush!;
            }
            else if (settings.BlurAmount > 0 && Backdrop.Image is { } image)
            {
                _frost.ImageSource = image;
                _frost.Viewbox = area;
                background = _frost;
            }
            _frostLayer.Background = background;
            _shadow.Visibility = settings.WidgetShadow && background != Brushes.Transparent ? Visibility.Visible : Visibility.Hidden; // under clear glass it would show
            TextElement.SetForeground(this, WidgetWindow.UsesDarkText(luminance) ? WidgetWindow.DarkText : WidgetWindow.LightText);
        }
    }
}

/// <summary>What the dock tells the widgets to save.</summary>
internal sealed record DockLists(List<DockPin> Pins, List<string>? Tray, bool? Locked = null, DockEdge? Edge = null, bool? Covered = null);

internal static class TaskbarExtensions
{
    public static T Do<T>(this T value, Action<T> action)
    {
        action(value);
        return value;
    }
}
