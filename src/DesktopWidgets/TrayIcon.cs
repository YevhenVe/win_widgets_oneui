using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Microsoft.Win32;

namespace DesktopWidgets;

/// <summary>
/// Notification-area icon built on Shell_NotifyIcon directly (no WinForms, which would
/// cost ~20 MB just for this), with a WPF context menu.
/// </summary>
public sealed class TrayIcon : IDisposable
{
    internal const string WindowName = "DesktopWidgetsTray";
    internal const int CallbackMessage = 0x8000 + 1; // WM_APP + 1
    private const int WM_LBUTTONUP = 0x0202;
    internal const int WM_RBUTTONUP = 0x0205;

    private readonly HwndSource _window;
    private readonly IntPtr _hIcon;
    private readonly int _taskbarCreated = RegisterWindowMessage("TaskbarCreated");
    private ContextMenu _menu = new();

    public TrayIcon()
    {
        Autostart.RefreshPath();
        // Hidden popup window that receives the icon's mouse callbacks.
        _window = new HwndSource(new HwndSourceParameters(WindowName)
        {
            WindowStyle = unchecked((int)0x80000000), // WS_POPUP, never shown
            Width = 0,
            Height = 0,
        });
        _window.AddHook(WndProc);
        _hIcon = DrawIcon();
        Add();
    }

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == CallbackMessage && (int)lParam is WM_RBUTTONUP or WM_LBUTTONUP)
        {
            ShowMenu();
            handled = true;
        }

        else if (msg == _taskbarCreated)
        {
            Add(); // Explorer restarted
            App.Instance.OnExplorerRestarted();
        }
        return IntPtr.Zero;
    }

    private void ShowMenu()
    {
        // A closed menu misses theme colour changes (it is outside any visual tree), so start fresh.
        _menu.IsOpen = false;
        _menu = new ContextMenu { Placement = PlacementMode.MousePoint };
        BuildMenu();
        _menu.IsOpen = true;
        // Without foreground the menu would not close when clicking elsewhere.
        if (PresentationSource.FromVisual(_menu) is HwndSource popup)
            SetForegroundWindow(popup.Handle);
    }

    private void BuildMenu()
    {
        var settings = SettingsStore.Current;
        _menu.Items.Clear();
        if (Updater.Available is { } update)
        {
            var install = new MenuItem { Header = Strings.UpdateTo(update.Version.ToString(3)), FontWeight = FontWeights.SemiBold, IsEnabled = !Updater.Busy };
            install.Click += (_, _) => _ = Updater.InstallAsync();
            _menu.Items.Add(install);
            _menu.Items.Add(new Separator());
        }
        Item(Strings.AddClock, () => App.Instance.AddWidget("clock"));
        Item(Strings.AddWeather, () => App.Instance.AddWidget("weather"));
        _menu.Items.Add(new Separator());

        var background = new MenuItem { Header = Strings.Background };
        background.Items.Add(SliderItem(0, 100, settings.BlurAmount, Strings.BlurAmount, App.Instance.SetBlurAmount));
        background.Items.Add(SliderItem(-50, 50, settings.Tint, Strings.Tint, App.Instance.SetTint));
        background.Items.Add(SliderItem(0, 100, settings.Roundness, Strings.Roundness, App.Instance.SetRoundness));
        var smooth = new MenuItem { Header = Strings.SmoothCorners, IsCheckable = true, IsChecked = settings.SmoothCorners, StaysOpenOnClick = true };
        smooth.Click += (_, _) => App.Instance.SetSmoothCorners(smooth.IsChecked);
        background.Items.Add(smooth);
        background.Items.Add(new Separator());
        var liquid = new MenuItem { Header = Strings.LiquidGlass, IsCheckable = true, IsChecked = settings.LiquidGlass, StaysOpenOnClick = true };
        var refraction = SliderItem(0, 100, settings.Refraction, Strings.Refraction, App.Instance.SetRefraction);
        refraction.IsEnabled = settings.LiquidGlass;
        liquid.Click += (_, _) =>
        {
            App.Instance.SetLiquidGlass(liquid.IsChecked);
            refraction.IsEnabled = liquid.IsChecked;
        };
        background.Items.Add(liquid);
        background.Items.Add(refraction);
        background.Items.Add(new Separator());
        background.Items.Add(new MenuItem { Header = Strings.TextColorHeader, IsEnabled = false });
        foreach (var (value, label) in new[] { (TextColor.Auto, Strings.TextAuto), (TextColor.Dark, Strings.TextDark), (TextColor.White, Strings.TextWhite) })
        {
            var item = new MenuItem { Header = label, IsCheckable = true, IsChecked = settings.TextColor == value };
            item.Click += (_, _) => App.Instance.SetTextColor(value);
            background.Items.Add(item);
        }
        _menu.Items.Add(background);
        Item(Strings.RefreshBackground, () => Backdrop.Rebuild("tray menu"));
        Item(Strings.WidgetShadow, () => App.Instance.SetWidgetShadow(!settings.WidgetShadow), settings.WidgetShadow);

        _menu.Items.Add(TaskbarMenu());

        // Language names stay in their own language so they can be found from any one.
        // The folder is read again on every open, so a file dropped in shows up without a restart.
        Strings.Rescan();
        var language = new MenuItem { Header = Strings.LanguageMenu };
        var currentLanguage = Strings.CurrentCode;
        foreach (var lang in Strings.Available)
        {
            var item = new MenuItem { Header = lang.Name, IsCheckable = true, IsChecked = lang.Code == currentLanguage };
            item.Click += (_, _) => App.Instance.SetLanguage(lang.Code);
            language.Items.Add(item);
        }
        _menu.Items.Add(language);

        Item(Strings.WeatherLocationMenu, App.Instance.AskCity);
        Item(Strings.UseFahrenheit, () =>
        {
            settings.Fahrenheit = !settings.Fahrenheit;
            SettingsStore.Save();
            App.Instance.RerenderWeather();
            // Weather saved by 0.8.0 and older is in the old unit and can't be converted; fetch it again.
            if (settings.LastWeather is { Celsius: false })
                App.Instance.RefreshWeather();
        }, settings.Fahrenheit);
        var autostart = new MenuItem { Header = Strings.StartWithWindows };
        var current = Autostart.Current;
        foreach (var (method, label) in new[]
        {
            (AutostartMethod.Off, Strings.AutostartOff),
            (AutostartMethod.Shortcut, Strings.AutostartShortcut),
            (AutostartMethod.Registry, Strings.AutostartRegistry),
            (AutostartMethod.Task, Strings.AutostartTask),
        })
        {
            var item = new MenuItem { Header = label, IsCheckable = true, IsChecked = current == method };
            item.Click += (_, _) => Autostart.Set(method);
            autostart.Items.Add(item);
            if (method == AutostartMethod.Off)
                autostart.Items.Add(new Separator());
        }
        autostart.IsChecked = current != AutostartMethod.Off;
        _menu.Items.Add(autostart);
        _menu.Items.Add(new Separator());
        var updates = new MenuItem { Header = Strings.UpdatesMenu };
        var checkNow = new MenuItem { Header = Strings.CheckForUpdates, IsEnabled = !Updater.Busy };
        checkNow.Click += (_, _) => _ = Updater.CheckAsync(manual: true);
        updates.Items.Add(checkNow);
        var automatic = new MenuItem { Header = Strings.CheckAutomatically, IsCheckable = true, IsChecked = settings.CheckUpdates };
        automatic.Click += (_, _) =>
        {
            settings.CheckUpdates = automatic.IsChecked;
            SettingsStore.Save();
        };
        updates.Items.Add(automatic);
        _menu.Items.Add(updates);
        Item("About", AboutWindow.ShowOnce); // English in every language, like the About box itself
        Item(Strings.Exit, () => App.Instance.Shutdown());
    }

    private static MenuItem TaskbarMenu()
    {
        var settings = SettingsStore.Current;
        var app = App.Instance;
        var root = new MenuItem { Header = Strings.TaskbarDemo };
        var on = new MenuItem { Header = Strings.TaskbarOn, IsCheckable = true, IsChecked = settings.TaskbarDemo, StaysOpenOnClick = true };
        on.Click += (_, _) => app.SetTaskbarDemo(on.IsChecked);
        root.Items.Add(on);
        root.Items.Add(new Separator());
        var (size, margin) = TaskbarWindow.Metrics();
        root.Items.Add(SliderItem(TaskbarWindow.MinSize, TaskbarWindow.MaxSize, size, Strings.TaskbarSize, v => app.SetTaskbar(s => s.TaskbarSize = v)));
        root.Items.Add(SliderItem(0, TaskbarWindow.MaxMargin, margin, Strings.TaskbarMargin, v => app.SetTaskbar(s => s.TaskbarMargin = v)));
        var reserve = new MenuItem { Header = Strings.TaskbarReserve, IsCheckable = true, IsChecked = settings.TaskbarReserve, StaysOpenOnClick = true };
        reserve.Click += (_, _) => app.SetTaskbar(s => s.TaskbarReserve = reserve.IsChecked);
        root.Items.Add(reserve);
        root.Items.Add(new Separator());
        root.Items.Add(new MenuItem { Header = Strings.PlateHeader, IsEnabled = false });
        var choices = new System.Collections.Generic.List<(PlateColor Color, MenuItem Item)>();
        void Choose(PlateColor color)
        {
            foreach (var choice in choices)
                choice.Item.IsChecked = choice.Color == color;
            app.SetTaskbar(s => s.PlateColor = color);
        }
        foreach (var (color, text) in new[]
        {
            (PlateColor.Off, Strings.PlateOff), (PlateColor.White, Strings.PlateWhite), (PlateColor.Dark, Strings.PlateDark),
            (PlateColor.Accent, Strings.PlateAccent), (PlateColor.Icon, Strings.PlateIcon), (PlateColor.Custom, Strings.PlateCustom),
        })
        {
            var item = new MenuItem { Header = text, IsCheckable = true, IsChecked = settings.PlateColor == color, StaysOpenOnClick = true };
            item.Click += (_, _) => Choose(color);
            choices.Add((color, item));
            root.Items.Add(item);
        }
        // Moving a colour slider picks the custom colour.
        root.Items.Add(SliderItem(0, 360, settings.PlateHue, Strings.PlateHue, v => { settings.PlateHue = v; Choose(PlateColor.Custom); }));
        root.Items.Add(SliderItem(0, 100, settings.PlateLightness, Strings.PlateLightness, v => { settings.PlateLightness = v; Choose(PlateColor.Custom); }));
        root.Items.Add(SliderItem(0, 100, settings.PlateOpacity, Strings.PlateOpacity, v => app.SetTaskbar(s => s.PlateOpacity = v)));
        return root;
    }

    /// <summary>A labelled slider in 1 % steps (the wheel moves it by one); the menu stays open while dragging and the widgets update live.</summary>
    internal static MenuItem SliderItem(int min, int max, int value, Func<int, string> text, Action<int> apply)
    {
        var label = new TextBlock { Text = text(value) };
        var slider = new Slider
        {
            Minimum = min,
            Maximum = max,
            Value = value,
            Width = 240,
            TickFrequency = 1,
            IsSnapToTickEnabled = true,
            IsMoveToPointEnabled = true,
            Margin = new Thickness(0, 4, 0, 0),
        };
        slider.ValueChanged += (_, e) =>
        {
            label.Text = text((int)e.NewValue);
            apply((int)e.NewValue);
        };
        slider.PreviewMouseWheel += (_, e) =>
        {
            slider.Value += Math.Sign(e.Delta);
            e.Handled = true;
        };
        return new MenuItem
        {
            Header = new StackPanel { Children = { label, slider } },
            StaysOpenOnClick = true,
        };
    }

    private void Item(string header, Action action, bool? isChecked = null)
    {
        var item = new MenuItem { Header = header, IsCheckable = isChecked.HasValue, IsChecked = isChecked == true };
        item.Click += (_, _) => action();
        _menu.Items.Add(item);
    }

    private void Add()
    {
        var data = NewData();
        data.uFlags = NIF_MESSAGE | NIF_ICON | NIF_TIP;
        data.uCallbackMessage = CallbackMessage;
        data.hIcon = _hIcon;
        data.szTip = "PillsWidgets";
        Shell_NotifyIcon(NIM_ADD, ref data);
    }

    /// <summary>The icon's tooltip: the app name, or a status such as a running download.</summary>
    public void SetTip(string? status)
    {
        var data = NewData();
        data.uFlags = NIF_TIP;
        data.szTip = status is null ? "PillsWidgets" : "PillsWidgets: " + status;
        Shell_NotifyIcon(NIM_MODIFY, ref data);
    }

    private NOTIFYICONDATA NewData() => new()
    {
        cbSize = (uint)Marshal.SizeOf<NOTIFYICONDATA>(),
        hWnd = _window.Handle,
        uID = 1,
    };

    /// <summary>The app icon at the notification area's own size, so it is drawn sharp rather than scaled down.</summary>
    private static IntPtr DrawIcon()
    {
        var size = Math.Max(16, GetSystemMetrics(SM_CXSMICON));
        var png = AppIcon.Png(size);
        return CreateIconFromResourceEx(png, (uint)png.Length, true, 0x00030000, size, size, 0);
    }

    public void Dispose()
    {
        var data = NewData();
        Shell_NotifyIcon(NIM_DELETE, ref data);
        DestroyIcon(_hIcon);
        _window.Dispose();
    }

    private const uint NIM_ADD = 0, NIM_MODIFY = 1, NIM_DELETE = 2;
    private const uint NIF_MESSAGE = 0x1, NIF_ICON = 0x2, NIF_TIP = 0x4;

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct NOTIFYICONDATA
    {
        public uint cbSize;
        public IntPtr hWnd;
        public uint uID;
        public uint uFlags;
        public int uCallbackMessage;
        public IntPtr hIcon;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string szTip;
        public uint dwState;
        public uint dwStateMask;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)] public string szInfo;
        public uint uTimeoutOrVersion;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)] public string szInfoTitle;
        public uint dwInfoFlags;
        public Guid guidItem;
        public IntPtr hBalloonIcon;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern bool Shell_NotifyIcon(uint message, ref NOTIFYICONDATA data);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int RegisterWindowMessage(string message);

    [DllImport("user32.dll")]
    private static extern bool SetForegroundWindow(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern IntPtr CreateIconFromResourceEx(byte[] data, uint size, bool icon, uint version, int cx, int cy, uint flags);

    [DllImport("user32.dll")]
    private static extern bool DestroyIcon(IntPtr hIcon);

    private const int SM_CXSMICON = 49;

    [DllImport("user32.dll")]
    private static extern int GetSystemMetrics(int index);
}
