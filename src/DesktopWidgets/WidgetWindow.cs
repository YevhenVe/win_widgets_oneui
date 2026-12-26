using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Media.Effects;
using System.Windows.Threading;

namespace DesktopWidgets;

/// <summary>
/// Borderless, frosted, pill-shaped window that lives on the desktop layer.
/// Subclasses only provide the content.
/// </summary>
public abstract class WidgetWindow : Window
{
    public const double PillHeight = 112;
    public const double PillWidth = 260; // every widget has the same footprint

    /// <summary>The smallest corner radius (Roundness 0 %), like a Windows 11 window.</summary>
    public const double MinCornerRadius = 8;

    /// <summary>The Roundness setting as 0..1.</summary>
    public static double Roundness => Math.Clamp(SettingsStore.Current.Roundness, 0, 100) / 100.0;

    /// <summary>The pill's corner radius: from 8 at 0 % to a full pill (half the height) at 100 %.</summary>
    public static double PillRadius => MinCornerRadius + (PillHeight / 2 - MinCornerRadius) * Roundness;

    /// <summary>The narrowest liquid glass band on a pill, whatever its corners.</summary>
    public const double PillMinBand = PillHeight * 0.35;

    public void ApplyRoundness()
    {
        Corners.Shape(_frostLayer, PillRadius, PillWidth, PillHeight);
        Corners.Shape(_pill, PillRadius, PillWidth, PillHeight);
        Corners.Outline(_outline, PillRadius, PillWidth, PillHeight, 1, TintBorder());
    }
    private const double ShadowMargin = 22; // transparent room around the pill for its drop shadow
    internal const double MinScale = 0.5;
    internal const double MaxScale = 3.0;

    /// <summary>Dev aid (--preview): show widgets above all windows instead of on the desktop layer.</summary>
    public static bool Preview { get; set; }

    public WidgetConfig Config { get; }

    private readonly ScaleTransform _scale = new(1, 1);
    private readonly ImageBrush _frost = new() { ViewboxUnits = BrushMappingMode.Absolute, Stretch = Stretch.Fill };
    private readonly Border _frostLayer = new();
    // The thin border is its own layer: a mask for smooth corners would cut the pill's own border at the corners.
    private readonly Border _outline = new() { IsHitTestVisible = false };
    private readonly LiquidGlass _liquid = new();
    private WriteableBitmap? _glass; // the last liquid glass bitmap, redrawn in place while the size stays the same
    private ImageBrush? _glassBrush;
    private readonly Border _pill = new();
    private readonly DispatcherTimer _saveTimer = new() { Interval = TimeSpan.FromMilliseconds(600) };
    private IntPtr _hwnd;
    private bool _removing;
    private IntPtr _foregroundBeforeMenu;

    /// <summary>True once the window is gone, also when Windows destroyed it with its owner (Explorer restart).</summary>
    public bool IsGone { get; private set; }

    protected WidgetWindow(WidgetConfig config)
    {
        Config = config;

        Title = "Desktop Widget";
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        ResizeMode = ResizeMode.NoResize;
        ShowInTaskbar = false;
        ShowActivated = false;
        WindowStartupLocation = WindowStartupLocation.Manual;
        Left = config.Left;
        Top = config.Top;
        FontFamily = new FontFamily("Segoe UI Variable Display, Segoe UI");

        _pill.Height = PillHeight;
        _pill.Width = PillWidth;
        ApplyRoundness();
        _pill.BorderThickness = new Thickness(1); // keeps the layout; the visible line is _outline
        _pill.BorderBrush = Brushes.Transparent;
        _pill.Padding = new Thickness(20, 0, 36, 0);

        // The margin sits inside the scale transform so the shadow room grows with the widget.
        Content = new Grid
        {
            LayoutTransform = _scale,
            Children = { new Grid { Margin = new Thickness(ShadowMargin), Children = { _frostLayer, _pill, _outline } } },
        };
        ApplyScale(config.Scale);
        ApplyShadow();

        _saveTimer.Tick += (_, _) =>
        {
            _saveTimer.Stop();
            SettingsStore.Save();
        };

        MouseLeftButtonDown += (_, e) =>
        {
            if (e.ButtonState != MouseButtonState.Pressed)
                return;
            // DragMove blocks until the button is released; if the widget didn't move it was a click.
            var (left, top) = (Left, Top);
            if (!Config.Locked)
            {
                IsDragged = true;
                try
                {
                    DragMove();
                }
                finally
                {
                    IsDragged = false;
                }
                KeepPlace();
            }
            if (Math.Abs(Left - left) < 2 && Math.Abs(Top - top) < 2)
                OnClick();
        };
        LocationChanged += (_, _) =>
        {
            // Not noted here: Windows moves windows too, when a monitor goes. See WidgetPlaces.
            UpdateBackdrop();
        };
        PreviewMouseWheel += OnMouseWheel;
        SizeChanged += (_, _) => UpdateBackdrop();
        Backdrop.Changed += UpdateBackdrop;
        Closed += (_, _) =>
        {
            IsGone = true;
            Backdrop.Changed -= UpdateBackdrop;
        };

        ResetMenu();
        // A context menu closes at once on a window without focus, so the widget has it while the menu is open.
        ContextMenuOpening += (_, _) =>
        {
            _foregroundBeforeMenu = Native.GetForegroundWindow();
            // Detached while focused: when Windows activates the desktop (Win+D) it hands focus on to the
            // desktop's last focused owned window, and that must never be a widget.
            if (!Preview)
                Native.SetOwner(_hwnd, IntPtr.Zero);
            Native.SetNoActivate(_hwnd, false);
            Native.SetForegroundWindow(_hwnd);
        };
    }

    protected void SetPillContent(UIElement content) => _pill.Child = content;

    protected void SetPillPadding(Thickness padding) => _pill.Padding = padding;

    /// <summary>
    /// A closed context menu is outside any visual tree and misses theme colour changes,
    /// so a fresh one is created whenever the theme switches.
    /// </summary>
    public void ResetMenu()
    {
        var menu = new ContextMenu();
        menu.Opened += (_, _) => BuildMenu(menu);
        menu.Closed += (_, _) =>
        {
            Native.SetNoActivate(_hwnd, true);
            AttachToDesktop();
            // Opening the menu raised and focused the widget; put it back and give focus back.
            LowerToDesktop();
            if (Native.GetForegroundWindow() == _hwnd && _foregroundBeforeMenu != IntPtr.Zero)
                Native.SetForegroundWindow(_foregroundBeforeMenu);
        };
        ContextMenu = menu;
    }

    protected virtual void AddMenuItems(ContextMenu menu) { }

    /// <summary>
    /// Makes the desktop (Progman) the widget's owner. Show desktop (Win+D) raises Progman above all
    /// windows, and Windows keeps owned windows above their owner, so the widget comes up with it.
    /// </summary>
    public void AttachToDesktop()
    {
        if (_hwnd == IntPtr.Zero || Preview)
            return;
        var progman = Native.FindWindow("Progman", null);
        if (progman != IntPtr.Zero)
            Native.SetOwner(_hwnd, progman);
    }

    internal IntPtr Handle => _hwnd;

    /// <summary>
    /// Puts the widget right under the lowest app window, so it is under every app and above the desktop.
    /// Does nothing when no app window is below it (it is in place) or none is open.
    /// </summary>
    public void LowerToDesktop()
    {
        if (_hwnd == IntPtr.Zero || Preview || IsGone)
            return;
        var progman = Native.FindWindow("Progman", null);
        if (progman == IntPtr.Zero || !Native.HasAppWindowBelow(_hwnd, progman))
            return;
        var lowest = Native.LowestAppWindow(progman);
        if (lowest != IntPtr.Zero)
            Native.SetWindowPos(_hwnd, lowest, 0, 0, 0, 0, Native.SWP_NOMOVE | Native.SWP_NOSIZE | Native.SWP_NOACTIVATE);
    }

    /// <summary>Closes the widget for good; any other close request (such as Alt+F4) is ignored.</summary>
    public void Remove()
    {
        _removing = true;
        Close();
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        e.Cancel = !_removing; // application shutdown ignores this
        base.OnClosing(e);
    }

    /// <summary>The soft drop shadow every widget glyph (clock face, weather icon) gets.</summary>
    protected static Effect GlyphShadow() =>
        new DropShadowEffect { BlurRadius = 10, ShadowDepth = 1.5, Opacity = 0.18, Direction = 270 };

    /// <summary>Soft shadow under the whole pill, toggled from the tray menu.</summary>
    public void ApplyShadow() => _frostLayer.Effect = SettingsStore.Current.WidgetShadow
        ? new DropShadowEffect { BlurRadius = 20, ShadowDepth = 4, Opacity = 0.28, Direction = 270 }
        : null;

    /// <summary>Left click that did not turn into a drag.</summary>
    protected virtual void OnClick() { }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        _hwnd = new WindowInteropHelper(this).Handle;
        HwndSource.FromHwnd(_hwnd)!.AddHook(WndProc);
        Native.SetToolWindow(_hwnd);
        Native.SetNoActivate(_hwnd, true);
        EnsureOnScreen();
        UpdateBackdrop();
        if (Preview)
        {
            Topmost = true;
            return;
        }
        AttachToDesktop();
        LowerToDesktop();
    }

    internal static int BackdropUpdates;

    public void UpdateBackdrop()
    {
        if (_hwnd == IntPtr.Zero)
            return;
        BackdropUpdates++;

        var luminance = 0.25;
        Brush background = ClickableClear;
        if (Backdrop.Image is { } image && PillScreenRect() is { } rect)
        {
            var area = Backdrop.Map(rect);
            luminance = Backdrop.Luminance(area);
            var settings = SettingsStore.Current;
            var pixelsPerUnit = (rect.Bottom - rect.Top) / PillHeight; // includes the widget's scale
            if (settings.LiquidGlass &&
                _liquid.Render(rect, settings.Refraction / 100.0, PillRadius * pixelsPerUnit, minBand: PillMinBand * pixelsPerUnit, smooth: Corners.Smooth) is { } glass)
            {
                if (_glass != glass)
                    (_glass, _glassBrush) = (glass, new ImageBrush(glass) { Stretch = Stretch.Fill });
                background = _glassBrush!;
            }
            else if (settings.BlurAmount > 0)
            {
                _frost.ImageSource = image;
                _frost.Viewbox = area;
                background = _frost;
            }
        }
        _frostLayer.Background = background;

        _pill.Background = TintBrush();
        Corners.Outline(_outline, PillRadius, PillWidth, PillHeight, 1, TintBorder());

        // Text inherits Window.Foreground, so every widget uses the same colour.
        Foreground = UsesDarkText(luminance) ? DarkText : LightText;
    }

    /// <summary>Whether text on a backdrop of this luminance is dark: the manual setting, or what is readable once tinted.</summary>
    internal static bool UsesDarkText(double luminance) => SettingsStore.Current.TextColor switch
    {
        TextColor.Dark => true,
        TextColor.White => false,
        _ => luminance + (TintLuminance - luminance) * Math.Abs(Tint) / 100.0 > 0.5,
    };

    private static int Tint => Math.Clamp(SettingsStore.Current.Tint, -50, 50);
    private static double TintLuminance => Tint < 0 ? 0.11 : 1.0;

    /// <summary>The translucent layer over the frost: near-black or white, by the tint slider.</summary>
    internal static Brush TintBrush()
    {
        var alpha = (byte)Math.Round(Math.Abs(Tint) * 2.55);
        return Frozen(Tint < 0 ? Color.FromArgb(alpha, 0x1C, 0x1C, 0x1F) : Color.FromArgb(alpha, 0xFF, 0xFF, 0xFF));
    }

    /// <summary>The thin white border, fainter towards black so it doesn't glow against the dark tint.</summary>
    internal static Brush TintBorder() =>
        Frozen(Color.FromArgb((byte)(Tint < 0 ? 0x40 + (0x1F - 0x40) * -Tint / 50 : 0x40), 0xFF, 0xFF, 0xFF));

    /// <summary>The pill's bounds in physical screen pixels (the window itself is larger because of the shadow room).</summary>
    internal Native.RECT? PillScreenRect()
    {
        if (_frostLayer.ActualWidth <= 0 || PresentationSource.FromVisual(_frostLayer) is null)
            return null;
        var topLeft = _frostLayer.PointToScreen(new Point(0, 0));
        var bottomRight = _frostLayer.PointToScreen(new Point(_frostLayer.ActualWidth, _frostLayer.ActualHeight));
        return new Native.RECT
        {
            Left = (int)Math.Round(topLeft.X),
            Top = (int)Math.Round(topLeft.Y),
            Right = (int)Math.Round(bottomRight.X),
            Bottom = (int)Math.Round(bottomRight.Y),
        };
    }

    // Invisible, but Windows passes clicks through pixels with zero alpha.
    private static readonly Brush ClickableClear = Frozen(Color.FromArgb(0x01, 0x00, 0x00, 0x00));
    internal static readonly Brush DarkText = Frozen(Color.FromRgb(0x10, 0x10, 0x14));
    internal static readonly Brush LightText = Frozen(Colors.White);

    private static Brush Frozen(Color color)
    {
        var brush = new SolidColorBrush(color);
        brush.Freeze();
        return brush;
    }

    public void ApplyScale(double scale)
    {
        scale = Math.Round(Math.Clamp(scale, MinScale, MaxScale), 2);
        Config.Scale = scale;
        _scale.ScaleX = _scale.ScaleY = scale;
        // Not SizeToContent: that stops following once Windows has resized the window for a monitor of another scale.
        (Width, Height) = ((PillWidth + 2 * ShadowMargin) * scale, (PillHeight + 2 * ShadowMargin) * scale);
        KeepPlace();
    }

    private void OnMouseWheel(object sender, MouseWheelEventArgs e)
    {
        if ((Keyboard.Modifiers & ModifierKeys.Control) == 0 || Config.Locked)
            return;
        ApplyScale(Config.Scale + (e.Delta > 0 ? 0.05 : -0.05));
        e.Handled = true;
    }

    public void SetLocked(bool locked)
    {
        Config.Locked = locked;
        QueueSave();
    }

    private void QueueSave()
    {
        _saveTimer.Stop();
        _saveTimer.Start();
    }

    internal static void Log(string message)
    {
        if (!Preview)
            return;
        var path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "DesktopWidgets.log");
        System.IO.File.AppendAllText(path, $"{DateTime.Now:HH:mm:ss.fff} {message}{Environment.NewLine}");
    }

    /// <summary>The user is moving it.</summary>
    internal bool IsDragged { get; private set; }

    private bool _moving;

    private void KeepPlace()
    {
        if (_hwnd == IntPtr.Zero || _moving)
            return;
        (Config.Left, Config.Top) = (Left, Top);
        App.Instance.Places?.Keep(this);
        QueueSave();
    }

    /// <summary>Its place on the monitor its middle is on, or the nearest one.</summary>
    internal WidgetPlace? PlaceOn(List<ScreenSpot> screens)
    {
        if (screens.Count == 0 || !Native.GetWindowRect(_hwnd, out var r))
            return null;
        double Off(double at, int from, int to) => Math.Max(0, Math.Max(from - at, at - to));
        double x = (r.Left + r.Right) / 2.0, y = (r.Top + r.Bottom) / 2.0;
        var index = Enumerable.Range(0, screens.Count).MinBy(i => Off(x, screens[i].Left, screens[i].Right) + Off(y, screens[i].Top, screens[i].Bottom));
        var screen = screens[index];
        var margin = ShadowMargin * Config.Scale;
        return new WidgetPlace(index, Math.Round((r.Left - screen.Left) / screen.Scale + margin, 1), Math.Round((r.Top - screen.Top) / screen.Scale + margin, 1), Config.Scale);
    }

    /// <summary>Goes to a place on a monitor. In screen pixels, as WPF's own units depend on the monitor it is on.</summary>
    internal void MoveTo(ScreenSpot screen, WidgetPlace place)
    {
        if (_hwnd == IntPtr.Zero || IsGone)
            return;
        _moving = true;
        try
        {
            if (Math.Abs(Config.Scale - place.Scale) > 0.001)
                ApplyScale(place.Scale);
            var margin = ShadowMargin * Config.Scale;
            var x = (int)Math.Round(screen.Left + (place.Left - margin) * screen.Scale);
            var y = (int)Math.Round(screen.Top + (place.Top - margin) * screen.Scale);
            var width = (int)Math.Ceiling(Math.Round((PillWidth + 2 * ShadowMargin) * Config.Scale * screen.Scale, 2));
            var height = (int)Math.Ceiling(Math.Round((PillHeight + 2 * ShadowMargin) * Config.Scale * screen.Scale, 2));
            // Twice at most: a monitor with another scale resizes the window on the way.
            for (var i = 0; i < 2 && Native.GetWindowRect(_hwnd, out var r) && (r.Left != x || r.Top != y || r.Right - r.Left != width || r.Bottom - r.Top != height); i++)
                Native.SetWindowPos(_hwnd, IntPtr.Zero, x, y, width, height, Native.SWP_NOZORDER | Native.SWP_NOACTIVATE);
            (Config.Left, Config.Top) = (Left, Top);
        }
        finally
        {
            _moving = false;
        }
    }

    protected override void OnDpiChanged(DpiScale oldDpi, DpiScale newDpi)
    {
        base.OnDpiChanged(oldDpi, newDpi);
        App.Instance.Places?.Schedule();
    }

    private void EnsureOnScreen()
    {
        var left = SystemParameters.VirtualScreenLeft;
        var top = SystemParameters.VirtualScreenTop;
        var right = left + SystemParameters.VirtualScreenWidth;
        var bottom = top + SystemParameters.VirtualScreenHeight;
        if (Left + 40 > right || Top + 40 > bottom || Left + ActualWidth < left + 40 || Top < top - 20)
        {
            var area = SystemParameters.WorkArea;
            Left = area.Right - 320;
            Top = area.Top + 40;
        }
    }

    /// <summary>
    /// Keeps the widget glued right above the desktop: when Windows tries to raise it (e.g. for its
    /// context menu) or send it to the very bottom, it goes just above Progman instead. Other moves
    /// are left alone: Windows uses them to keep the widget above its owner, the desktop, on Win+D.
    /// </summary>
    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        // A click must not activate anything: by default Windows would activate the owner, the desktop.
        if (msg == Native.WM_MOUSEACTIVATE)
        {
            handled = true;
            return new IntPtr(Native.MA_NOACTIVATE);
        }
        if (msg == Native.WM_WINDOWPOSCHANGING && !Preview)
        {
            var pos = Marshal.PtrToStructure<Native.WINDOWPOS>(lParam);
            // Requests to go to the top, the bottom or the top of the normal windows (Windows does these when a
            // window is shown or clicked, other apps do them too) are ignored: a widget only moves when it is
            // put under a given window, which is what LowerToDesktop does. Changing the target here instead
            // does not work: Windows then puts the widget on top of the normal windows.
            // While Show desktop (Win+D) is on, the desktop is raised and takes the widgets up with it, so going
            // up is allowed then; going to the very bottom would hide a widget behind the desktop, so never.
            var toTop = pos.hwndInsertAfter == IntPtr.Zero || pos.hwndInsertAfter == Native.HWND_NOTOPMOST;
            if ((pos.flags & Native.SWP_NOZORDER) == 0 &&
                (pos.hwndInsertAfter == Native.HWND_BOTTOM || (toTop && !Native.IsDesktop(Native.GetForegroundWindow()))))
            {
                pos.flags |= Native.SWP_NOZORDER;
                Marshal.StructureToPtr(pos, lParam, false);
            }
        }
        return IntPtr.Zero;
    }

    private void BuildMenu(ContextMenu menu)
    {
        menu.Items.Clear();
        AddMenuItems(menu);
        if (menu.Items.Count > 0)
            menu.Items.Add(new Separator());

        var scaleMenu = new MenuItem { Header = Strings.Scale(Config.Scale) };
        foreach (var s in new[] { 0.5, 0.75, 1.0, 1.25, 1.5, 2.0, 2.5 })
        {
            var item = new MenuItem { Header = s.ToString("P0", Strings.Culture), IsCheckable = true, IsChecked = Math.Abs(Config.Scale - s) < 0.001 };
            item.Click += (_, _) => ApplyScale(s);
            scaleMenu.Items.Add(item);
        }
        menu.Items.Add(scaleMenu);

        var lockItem = new MenuItem { Header = Strings.LockPosition, IsCheckable = true, IsChecked = Config.Locked };
        lockItem.Click += (_, _) => SetLocked(lockItem.IsChecked);
        menu.Items.Add(lockItem);

        menu.Items.Add(new Separator());
        var remove = new MenuItem { Header = Strings.RemoveWidget };
        remove.Click += (_, _) => App.Instance.RemoveWidget(this);
        menu.Items.Add(remove);
        var exit = new MenuItem { Header = Strings.Exit };
        exit.Click += (_, _) => App.Instance.Shutdown();
        menu.Items.Add(exit);
    }
}
