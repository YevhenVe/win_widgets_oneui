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
/// Demo of a taskbar in the widgets' style: one glass dock at the bottom centre of the main monitor, in the space of
/// the Windows taskbar, which is hidden meanwhile (see WindowsTaskbar). It only makes way for full-screen windows.
/// </summary>
internal sealed class TaskbarWindow : Window
{
    private const double MaxPillHeight = 56, MinPillHeight = 38;
    private const double Side = 10;     // from the left and right screen edges
    private const double Shadow = 20;   // transparent room above for the drop shadow
    private const double MaxCell = 46;
    private static readonly FontFamily Glyphs = new("Segoe Fluent Icons, Segoe MDL2 Assets");

    private readonly Grid _bar = new();
    private readonly TranslateTransform _slide = new();
    private readonly GlassPill _dock = new(HorizontalAlignment.Center);
    private readonly StackPanel _left, _right; // the fixed buttons around the apps
    private readonly Border _clock;
    private readonly StackPanel _apps = new() { Orientation = Orientation.Horizontal };
    private readonly TextBlock _time = new() { FontSize = 14, FontWeight = FontWeights.SemiBold, TextAlignment = TextAlignment.Right };
    private readonly TextBlock _date = new() { FontSize = 11.5, Opacity = 0.8, TextAlignment = TextAlignment.Right };
    private readonly DispatcherTimer _tick = new() { Interval = TimeSpan.FromMilliseconds(150) };
    private readonly DispatcherTimer _refresh = new() { Interval = TimeSpan.FromMilliseconds(120) };
    private readonly List<IntPtr> _hooks = new();
    private readonly Native.WinEventProc _onWindowEvent;
    private IntPtr _hwnd;
    private double _pillHeight = MaxPillHeight, _edge = 12; // fitted to the space Windows reserves for its taskbar
    private bool _shown = true, _live;
    private int _captureTicks, _captureVersion;
    private LiquidGlass.Source? _behind; // the last capture, for the glass over a window
    private DateTime? _peekUntil; // the Windows taskbar is shown for its notification icons until then
    private CalendarWindow? _calendar;
    private string _signature = "";

    public TaskbarWindow()
    {
        Title = "PillsWidgets taskbar";
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        ResizeMode = ResizeMode.NoResize;
        ShowInTaskbar = false;
        ShowActivated = false;
        Topmost = true;
        WindowStartupLocation = WindowStartupLocation.Manual;
        FontFamily = new FontFamily("Segoe UI Variable Text, Segoe UI");

        _left = Row(StartButton(), Glyph("\uE721", Strings.TaskbarSearch, () => Keys(VK_LWIN, 'S')), Glyph("\uE7C4", Strings.TaskbarTaskView, () => Keys(VK_LWIN, VK_TAB)));
        var clock = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0, 8, 0), Children = { _time, _date } };
        _clock = Button(clock, null, ToggleCalendar);
        _right = Row(
            Glyph("\uE70E", Strings.TaskbarTray, Peek),
            Glyph("\uE9E9", Strings.TaskbarQuickSettings, () => Keys(VK_LWIN, 'A')),
            Glyph("\uEA8F", Strings.TaskbarNotifications, () => Keys(VK_LWIN, 'N')),
            _clock);
        _dock.Child = Row(_left, Divider(), _apps, Divider(), _right);

        _bar.RenderTransform = _slide;
        _dock.SizeChanged += (_, _) => UpdateLook();
        _dock.MouseRightButtonUp += (_, e) =>
        {
            e.Handled = true;
            ShowMenu(menu =>
            {
                Item(menu, Strings.TaskbarSettings, OpenWidgetsMenu);
                Item(menu, Strings.TaskbarTray, Peek);
                menu.Items.Add(new Separator());
                Item(menu, Strings.TaskbarTurnOff, () => Application.Current.Shutdown());
            });
        };
        _bar.Children.Add(_dock);
        _left.SizeChanged += (_, _) => FitApps();
        _right.SizeChanged += (_, _) => FitApps();
        Content = _bar;
        Place();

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
        RefreshApps();
        UpdateLook();
        _tick.Start();
        // Only once this one is up, so there is never no taskbar.
        Dispatcher.InvokeAsync(WindowsTaskbar.Hide, DispatcherPriority.ApplicationIdle);
    }

    /// <summary>Fits the dock into the strip Windows keeps free for its taskbar at the bottom of the main monitor.</summary>
    private void Place()
    {
        var strip = SystemParameters.PrimaryScreenHeight - SystemParameters.WorkArea.Bottom;
        if (strip < MinPillHeight)
            strip = MaxPillHeight + 24; // set to hide by itself, or on another side: float over the windows
        _pillHeight = Math.Clamp(strip - 10, MinPillHeight, MaxPillHeight);
        _edge = Math.Max(2, (strip - _pillHeight) / 2);
        _dock.Height = _pillHeight;
        _bar.Margin = new Thickness(Side, Shadow, Side, _edge);
        (Width, Height) = (SystemParameters.PrimaryScreenWidth, Shadow + _pillHeight + _edge);
        (Left, Top) = (0, SystemParameters.PrimaryScreenHeight - Height);
    }

    private void OnDisplayChanged(object? sender, EventArgs e) => Dispatcher.InvokeAsync(() =>
    {
        Place();
        FitApps();
        UpdateLook();
    }, DispatcherPriority.Background);

    /// <summary>Applies settings changed in the widgets' menu.</summary>
    public void SettingsChanged()
    {
        UpdateClock();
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
        var offset = _slide.Y * dpi;
        return new Native.RECT { Left = (int)Math.Round(a.X), Top = (int)Math.Round(a.Y - offset), Right = (int)Math.Round(b.X), Bottom = (int)Math.Round(b.Y - offset) };
    }

    /// <summary>The screen under the dock without the dock itself, for the glass over other windows.</summary>
    private LiquidGlass.Source? Capture()
    {
        if (ScreenRect(_dock) is not { } r)
            return null;
        var screen = Native.VirtualScreen();
        var margin = LiquidGlass.Reach((r.Bottom - r.Top) / 2.0) + 8;
        var area = new Native.RECT
        {
            Left = Math.Max(screen.Left, r.Left - margin),
            Top = Math.Max(screen.Top, r.Top - margin),
            Right = Math.Min(screen.Right, r.Right + margin),
            Bottom = Math.Min(screen.Bottom, r.Bottom + margin),
        };
        return Native.CaptureScreenWithout(_hwnd, area) is { } pixels
            ? new LiquidGlass.Source(pixels, area.Right - area.Left, area.Bottom - area.Top, area.Left, area.Top, ++_captureVersion)
            : null;
    }

    // Showing and hiding

    private void Tick()
    {
        UpdateClock();
        if (ScreenRect(_dock) is not { } dock)
            return;
        if (_peekUntil is { } until)
        {
            // The Windows taskbar stays while the mouse is on it or its icon panel is open.
            GetCursorPos(out var mouse);
            if (mouse.Y >= dock.Top || WindowsTaskbar.OverflowOpen())
                _peekUntil = until = Later(until, 1.5);
            if (DateTime.UtcNow < until)
                return;
            _peekUntil = null;
        }
        WindowsTaskbar.Hide(); // Explorer shows it again now and then, e.g. after a restart

        var show = !Native.IsFullScreenOver(Native.GetForegroundWindow(), dock);
        var live = show && Native.AnyAppWindowOver(new List<Native.RECT> { dock });
        if (live && (!_live || ++_captureTicks % 2 == 0)) // about 3 times a second while over a window
        {
            // Drawing the glass costs far more than capturing, so only when something behind it changed.
            var behind = Capture();
            if (!_live || behind is null || _behind is null || !behind.Pixels.AsSpan().SequenceEqual(_behind.Pixels) || behind.OriginX != _behind.OriginX)
            {
                (_live, _behind) = (true, behind);
                UpdateLook();
            }
        }
        else if (!live && _live)
        {
            (_live, _behind) = (false, null);
            UpdateLook();
        }
        if (show != _shown)
            Slide(show);
    }

    private static DateTime Later(DateTime until, double seconds)
    {
        var other = DateTime.UtcNow.AddSeconds(seconds);
        return other > until ? other : until;
    }

    /// <summary>Swaps in the Windows taskbar for a few seconds, for the notification icons this demo has no list of yet.</summary>
    private void Peek()
    {
        _peekUntil = DateTime.UtcNow.AddSeconds(4);
        Slide(false);
        WindowsTaskbar.Restore();
    }

    /// <summary>Opens the widgets' tray menu at the mouse: its icon is on the hidden taskbar.</summary>
    private static void OpenWidgetsMenu()
    {
        var tray = Native.FindWindow(null, TrayIcon.WindowName);
        if (tray == IntPtr.Zero)
            return;
        AllowSetForegroundWindow(-1); // let the other process focus its menu
        PostMessage(tray, TrayIcon.CallbackMessage, IntPtr.Zero, new IntPtr(TrayIcon.WM_RBUTTONUP));
    }

    private void Slide(bool show)
    {
        _shown = show;
        var to = show ? 0 : Height;
        if (!SystemParameters.ClientAreaAnimation)
        {
            _slide.BeginAnimation(TranslateTransform.YProperty, null);
            _slide.Y = to;
            return;
        }
        _slide.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(to, TimeSpan.FromMilliseconds(show ? 260 : 200))
        {
            EasingFunction = new CubicEase { EasingMode = show ? EasingMode.EaseOut : EasingMode.EaseIn },
        });
    }

    // Apps

    private void RefreshApps()
    {
        var apps = TaskbarApps.Read();
        var active = Native.GetForegroundWindow();
        var signature = string.Join("|", apps.Select(a => $"{a.Key}:{string.Join(",", a.Windows)}:{a.Windows.Contains(active)}"));
        if (signature == _signature)
            return;
        _signature = signature;
        _apps.Children.Clear();
        foreach (var app in apps)
            _apps.Children.Add(AppButton(app, app.Windows.Contains(active)));
        FitApps();
    }

    /// <summary>Makes the app buttons narrower when they would not fit on the screen.</summary>
    private void FitApps()
    {
        if (_apps.Children.Count == 0)
            return;
        var room = Width - 2 * (Side + GlassPill.SidePadding + DividerWidth) - _left.ActualWidth - _right.ActualWidth;
        var cell = Math.Clamp(room / _apps.Children.Count, 18, MaxCell);
        foreach (FrameworkElement child in _apps.Children)
            child.Width = cell;
    }

    private Border AppButton(TaskbarApp app, bool active)
    {
        var icon = new Image { Source = TaskbarApps.Icon(app), Margin = new Thickness(3), MaxWidth = 32, MaxHeight = 32, RenderTransformOrigin = new Point(0.5, 0.5) };
        RenderOptions.SetBitmapScalingMode(icon, BitmapScalingMode.HighQuality);
        var mark = new Rectangle
        {
            Width = active ? 16 : app.Windows.Count > 1 ? 10 : 5,
            Height = 3.5,
            RadiusX = 1.75,
            RadiusY = 1.75,
            Opacity = active ? 1 : 0.6,
            VerticalAlignment = VerticalAlignment.Bottom,
            Margin = new Thickness(0, 0, 0, 1),
            Visibility = app.Windows.Count > 0 ? Visibility.Visible : Visibility.Hidden,
        };
        mark.SetBinding(Shape.FillProperty, new System.Windows.Data.Binding { Path = new PropertyPath(TextElement.ForegroundProperty), Source = _dock });
        var button = Button(new Grid { Children = { icon, mark } }, app.Name, () => Click(app));
        button.MouseUp += (_, e) =>
        {
            if (e.ChangedButton == MouseButton.Middle)
                app.Launch();
        };
        button.MouseRightButtonUp += (_, e) =>
        {
            e.Handled = true;
            ShowMenu(menu => FillAppMenu(menu, app));
        };
        return button;
    }

    private void Click(TaskbarApp app)
    {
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

    private static void FillAppMenu(ContextMenu menu, TaskbarApp app)
    {
        AddWindows(menu, app);
        if (app.Windows.Count > 0)
            menu.Items.Add(new Separator());
        Item(menu, app.Name, app.Launch);
        if (app.Windows.Count > 0)
            Item(menu, app.Windows.Count > 1 ? Strings.TaskbarCloseAll : Strings.TaskbarClose, () => app.Windows.ForEach(TaskbarApps.Close));
    }

    // Building blocks

    private const double DividerWidth = 17;

    private static Rectangle Divider() => new()
    {
        Width = 1,
        Height = 26,
        Margin = new Thickness((DividerWidth - 1) / 2, 0, (DividerWidth - 1) / 2, 0),
        Fill = new SolidColorBrush(Color.FromArgb(0x55, 0xA0, 0xA0, 0xA0)),
    };

    private static StackPanel Row(params UIElement[] items)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal };
        foreach (var item in items)
            row.Children.Add(item);
        return row;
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

    private static void Item(ContextMenu menu, string text, Action click)
    {
        // A TextBlock, as an underscore in a plain header would become an access key.
        var item = new MenuItem { Header = new TextBlock { Text = text } };
        item.Click += (_, _) => click();
        menu.Items.Add(item);
    }

    private void ShowMenu(Action<ContextMenu> fill)
    {
        var menu = new ContextMenu { Placement = PlacementMode.MousePoint };
        fill(menu);
        var before = Native.GetForegroundWindow();
        menu.Closed += (_, _) =>
        {
            // Nothing chosen that took the focus: hand it back.
            Dispatcher.InvokeAsync(() =>
            {
                if (Native.GetForegroundWindow() == IntPtr.Zero && before != IntPtr.Zero)
                    Native.SetForegroundWindow(before);
            }, DispatcherPriority.Background);
        };
        menu.IsOpen = true;
        // Without foreground the menu would not close when clicking elsewhere.
        if (PresentationSource.FromVisual(menu) is HwndSource popup)
            Native.SetForegroundWindow(popup.Handle);
    }

    private void UpdateClock()
    {
        var now = DateTime.Now;
        var (time, date) = (now.ToString("t", Strings.Culture), now.ToString("ddd, d MMM", Strings.Culture));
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
    private static void Keys(params int[] keys)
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

        private readonly Border _frostLayer = new(), _tint = new(), _outline = new() { IsHitTestVisible = false };
        private readonly Border _content = new() { Padding = new Thickness(SidePadding, 0, SidePadding, 0), Background = new SolidColorBrush(Color.FromArgb(1, 0, 0, 0)) };
        private readonly ImageBrush _frost = new() { ViewboxUnits = BrushMappingMode.Absolute, Stretch = Stretch.Fill };
        private readonly LiquidGlass _liquid = new();
        private WriteableBitmap? _glass;
        private ImageBrush? _glassBrush;

        public GlassPill(HorizontalAlignment side)
        {
            HorizontalAlignment = side;
            foreach (var layer in new[] { _frostLayer, _tint, _outline, _content })
                Children.Add(layer);
        }

        public UIElement Child
        {
            set
            {
                ((FrameworkElement)value).VerticalAlignment = VerticalAlignment.Center;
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
            var share = h / WidgetWindow.PillHeight; // the widgets' proportions at this height
            var radius = WidgetWindow.PillRadius * share;
            var pixels = (r.Bottom - r.Top) / h;

            Corners.Shape(_frostLayer, radius, w, h);
            Corners.Shape(_tint, radius, w, h);
            Corners.Outline(_outline, radius, w, h, 1, WidgetWindow.TintBorder());
            _tint.Background = WidgetWindow.TintBrush();
            if (settings.WidgetShadow != _frostLayer.Effect is not null)
                _frostLayer.Effect = settings.WidgetShadow ? new DropShadowEffect { BlurRadius = 14, ShadowDepth = 3, Opacity = 0.28, Direction = 270 } : null;

            var luminance = 0.25;
            Brush background = Brushes.Transparent;
            var area = Backdrop.Map(r);
            if (behind is not null)
                luminance = CalendarWindow.Luminance(behind, r);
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
            TextElement.SetForeground(this, WidgetWindow.UsesDarkText(luminance) ? WidgetWindow.DarkText : WidgetWindow.LightText);
        }
    }
}

internal static class TaskbarExtensions
{
    public static T Do<T>(this T value, Action<T> action)
    {
        action(value);
        return value;
    }
}
