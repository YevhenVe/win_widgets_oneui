using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Microsoft.Win32;

namespace DesktopWidgets;

public partial class App : Application
{
    public static App Instance => (App)Current;

    private readonly List<WidgetWindow> _widgets = new();
    private Mutex? _singleInstance;
    private TrayIcon? _tray;

    /// <summary>The widgets on the desktop, for the settings window.</summary>
    internal IReadOnlyList<WidgetWindow> Widgets => _widgets;

    /// <summary>The notification area icon, for update notices.</summary>
    internal TrayIcon? Tray => _tray;
    private bool _darkMenus;
    private Native.WinEventProc? _foregroundChanged; // kept alive: Windows calls it
    private IntPtr _foregroundHook;
    private readonly System.Windows.Threading.DispatcherTimer _lowerTimer = new() { Interval = TimeSpan.FromMilliseconds(300) };
    private IntPtr _locationDialog;

    protected override void OnStartup(StartupEventArgs e)
    {
        if (e.Args.Contains(TaskbarHost.Argument))
        {
            StartTaskbar();
            return;
        }

        _singleInstance = new Mutex(true, "DesktopWidgets.SingleInstance", out var isFirst);
        // Started by an update: the old copy is closing, wait for it.
        if (!isFirst && e.Args.Contains("--updated"))
            isFirst = WaitForOldCopy(_singleInstance);
        if (!isFirst)
        {
            Shutdown();
            return;
        }

        base.OnStartup(e);
        // Two small, mostly static windows don't need a Direct3D device; the GPU driver
        // alone costs tens of MB of private memory.
        System.Windows.Media.RenderOptions.ProcessRenderMode = System.Windows.Interop.RenderMode.SoftwareOnly;
        WidgetWindow.Preview = e.Args.Contains("--preview");
        SettingsStore.Load();
        ApplyMenuTheme();
        SystemEvents.UserPreferenceChanged += (_, args) =>
        {
            if (args.Category == UserPreferenceCategory.General)
                Dispatcher.InvokeAsync(SyncMenuTheme);
        };
        Backdrop.Initialize();

        if (SettingsStore.Current.Widgets.Count == 0)
        {
            var area = SystemParameters.WorkArea;
            SettingsStore.Current.Widgets.Add(new WidgetConfig { Type = "clock", Left = area.Right - 340, Top = area.Top + 40 });
            SettingsStore.Current.Widgets.Add(new WidgetConfig { Type = "weather", Left = area.Right - 340, Top = area.Top + 172 });
            SettingsStore.Save();
        }

        SettingsStore.Current.TaskbarScreen ??= TaskbarWindow.ScreenKey(Screens.Primary()); // set before there was a size for each
        foreach (var config in SettingsStore.Current.Widgets)
            Open(config);
        Places = new WidgetPlaces(() => _widgets);
        Places.Apply();

        WindowsTaskbar.Restore(); // left hidden if both processes were killed
        _tray = new TrayIcon();
        Updater.Feed = e.Args.FirstOrDefault(a => a.StartsWith("--update-feed=", StringComparison.Ordinal))?["--update-feed=".Length..];
        Updater.Start();
        if (SettingsStore.Current.TaskbarDemo)
            TaskbarHost.Start();

        // Win+D raises the desktop, and the widgets with it as it owns them; when another window comes
        // to the front again the desktop drops back, so put the widgets back just above it each time.
        // The desktop drops back only after the foreground event, so check a moment later.
        _lowerTimer.Tick += (_, _) =>
        {
            _lowerTimer.Stop();
            KeepWidgetsOnDesktop();
        };
        _foregroundChanged = (_, _, _, _, _, _, _) => ScheduleKeepOnDesktop();
        _foregroundHook = Native.SetWinEventHook(Native.EVENT_SYSTEM_FOREGROUND, Native.EVENT_SYSTEM_FOREGROUND, IntPtr.Zero,
            _foregroundChanged, 0, 0, Native.WINEVENT_OUTOFCONTEXT);
        _lowerTimer.Start();

        if (WidgetWindow.Preview)
        {
            var diag = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(10) };
            diag.Tick += (_, _) =>
            {
                using var p = System.Diagnostics.Process.GetCurrentProcess();
                WidgetWindow.Log($"diag managed={GC.GetTotalMemory(false) / 1048576.0:N1}MB private={p.PrivateMemorySize64 / 1048576}MB " +
                    $"gc0={GC.CollectionCount(0)} gc2={GC.CollectionCount(2)} backdropUpdates={WidgetWindow.BackdropUpdates} cpu={p.TotalProcessorTime.TotalSeconds:N2}s");
            };
            diag.Start();
        }
    }

    /// <summary>This process is the demo taskbar: only that window, with the settings the widgets send (see TaskbarHost).</summary>
    private void StartTaskbar()
    {
        DispatcherUnhandledException += (_, args) =>
        {
            // A fault closes the demo and nothing else.
            args.Handled = true;
            WindowsTaskbar.Restore();
            try
            {
                System.IO.File.AppendAllText(System.IO.Path.Combine(System.IO.Path.GetTempPath(), "PillsWidgets-taskbar.log"), $"{DateTime.Now:s} {args.Exception}{Environment.NewLine}");
            }
            catch (Exception)
            {
                // Only a log.
            }
            Shutdown(1);
        };
        var input = new System.IO.StreamReader(Console.OpenStandardInput(), System.Text.Encoding.UTF8);
        if (input.ReadLine() is not { } first)
        {
            Shutdown();
            return;
        }
        System.Windows.Media.RenderOptions.ProcessRenderMode = System.Windows.Interop.RenderMode.SoftwareOnly;
        SettingsStore.LoadLine(first);
        ApplyMenuTheme();
        SystemEvents.UserPreferenceChanged += (_, args) =>
        {
            if (args.Category == UserPreferenceCategory.General)
                Dispatcher.InvokeAsync(SyncMenuTheme);
        };
        Backdrop.Initialize();
        var taskbar = new TaskbarWindow();
        taskbar.Show();

        string? latest = null;
        new Thread(() =>
        {
            while (input.ReadLine() is { } line)
            {
                // Only the newest settings count: a slider sends many, and some take a while to apply.
                if (Interlocked.Exchange(ref latest, line) is null)
                    Dispatcher.InvokeAsync(() => ApplyTaskbarSettings(taskbar, Interlocked.Exchange(ref latest, null)), System.Windows.Threading.DispatcherPriority.Background);
            }
            // The widgets closed, or switched the demo off.
            Dispatcher.InvokeAsync(() => Shutdown(), System.Windows.Threading.DispatcherPriority.Send);
        }) { IsBackground = true }.Start();
    }

    private static void ApplyTaskbarSettings(TaskbarWindow taskbar, string? line)
    {
        if (line is null)
            return;
        var blur = SettingsStore.Current.BlurAmount;
        SettingsStore.LoadLine(line);
        Backdrop.LiquidGlassChanged(); // does nothing unless it was switched
        if (SettingsStore.Current.BlurAmount != blur)
            Backdrop.BlurAmountChanged();
        taskbar.SettingsChanged();
    }

    /// <summary>Changes a setting of the demo taskbar; saving sends it there.</summary>
    public void SetTaskbar(Action<AppSettings> change)
    {
        change(SettingsStore.Current);
        SettingsStore.Save();
    }

    /// <summary>Switches the demo taskbar on or off.</summary>
    public void SetTaskbarDemo(bool enabled)
    {
        SettingsStore.Current.TaskbarDemo = enabled;
        SettingsStore.Save();
        if (enabled)
            TaskbarHost.Start();
        else
            TaskbarHost.Stop();
    }

    private static bool WaitForOldCopy(Mutex mutex)
    {
        try
        {
            return mutex.WaitOne(TimeSpan.FromSeconds(20));
        }
        catch (AbandonedMutexException)
        {
            return true; // the old copy ended without releasing it: ours now
        }
    }

    /// <summary>Where the widgets go when monitors come and go; none in the dock's process.</summary>
    internal WidgetPlaces? Places { get; private set; }

    protected override void OnExit(ExitEventArgs e)
    {
        Places?.Dispose();
        TaskbarHost.Stop();
        _tray?.Dispose();
        if (_foregroundHook != IntPtr.Zero)
            Native.UnhookWinEvent(_foregroundHook);
        if (_widgets.Count > 0)
            SettingsStore.Save();
        _singleInstance?.Dispose();
        base.OnExit(e);
    }

    public void AddWidget(string type)
    {
        var area = SystemParameters.WorkArea;
        var config = new WidgetConfig
        {
            Type = type,
            Left = area.Left + area.Width / 2 - 120,
            Top = area.Top + area.Height / 2 - 60,
        };
        SettingsStore.Current.Widgets.Add(config);
        SettingsStore.Save();
        Open(config);
    }

    public void RemoveWidget(WidgetWindow widget)
    {
        SettingsStore.Current.Widgets.Remove(widget.Config);
        _widgets.Remove(widget);
        SettingsStore.Save();
        widget.Remove();
    }

    public void SetBlurAmount(int amount)
    {
        SettingsStore.Current.BlurAmount = amount;
        SettingsStore.Save();
        Backdrop.BlurAmountChanged();
    }

    public void SetWidgetShadow(bool enabled)
    {
        SettingsStore.Current.WidgetShadow = enabled;
        SettingsStore.Save();
        foreach (var w in _widgets)
            w.ApplyShadow();
    }

    public void SetTint(int tint)
    {
        SettingsStore.Current.Tint = tint;
        SettingsStore.Save();
        foreach (var w in _widgets)
            w.UpdateBackdrop();
    }

    public void SetLiquidGlass(bool enabled)
    {
        SettingsStore.Current.LiquidGlass = enabled;
        SettingsStore.Save();
        Backdrop.LiquidGlassChanged(); // loads or frees the full-resolution wallpaper, then redraws the widgets
    }

    public void SetRoundness(int roundness)
    {
        SettingsStore.Current.Roundness = roundness;
        SettingsStore.Save();
        foreach (var w in _widgets)
        {
            w.ApplyRoundness();
            w.UpdateBackdrop();
        }
    }

    public void SetSmoothCorners(bool enabled)
    {
        SettingsStore.Current.SmoothCorners = enabled;
        SettingsStore.Save();
        foreach (var w in _widgets)
        {
            w.ApplyRoundness();
            w.UpdateBackdrop();
        }
    }

    public void SetRefraction(int refraction)
    {
        SettingsStore.Current.Refraction = refraction;
        SettingsStore.Save();
        foreach (var w in _widgets)
            w.UpdateBackdrop();
    }

    /// <summary>Follows a switch of the Windows mode. Widget menus are recreated, as closed menus miss the change.</summary>
    private void SyncMenuTheme()
    {
        if (WindowsUsesDarkApps() == _darkMenus)
            return;
        ApplyMenuTheme();
        SettingsWindow.ThemeChanged();
        foreach (var w in _widgets)
            w.ResetMenu();
        if (_locationDialog != IntPtr.Zero)
            Native.SetDarkTitleBar(_locationDialog, _darkMenus);
    }

    internal static bool WindowsUsesDarkApps()
    {
        using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
        return key?.GetValue("AppsUseLightTheme") is 0;
    }

    public void SetLanguage(string language)
    {
        SettingsStore.Current.Language = language;
        SettingsStore.Save();
        foreach (var w in _widgets)
        {
            if (w is ClockWidget clock)
                clock.Refresh();
            else if (w is WeatherWidget weather)
                weather.Rerender();
        }
        // City names come from the geocoder in the UI language, so fetch them again.
        RefreshWeather();
        _ = NameCitiesAsync();
    }

    /// <summary>Adds a city to the calendar; false when it is there already or the list is full.</summary>
    public bool AddWorldCity(WorldCity city)
    {
        var cities = SettingsStore.Current.WorldCities;
        if (cities.Count >= WorldClock.MaxCities || cities.Exists(c => c.Id == city.Id))
            return false;
        cities.Add(city);
        SettingsStore.Save();
        _ = NameCitiesAsync(); // it may have been found under its name in another language
        return true;
    }

    /// <summary>Puts the cities' names into the UI language; without the network they stay as they are.</summary>
    private static async System.Threading.Tasks.Task NameCitiesAsync()
    {
        var changed = false;
        foreach (var city in SettingsStore.Current.WorldCities.ToArray())
        {
            var name = await WeatherService.PlaceNameAsync(city.Id);
            var cities = SettingsStore.Current.WorldCities;
            var i = cities.FindIndex(c => c.Id == city.Id); // moved or removed meanwhile
            if (name is null || i < 0 || cities[i].Name == name)
                continue;
            cities[i] = cities[i] with { Name = name };
            changed = true;
        }
        if (changed)
            SettingsStore.Save();
    }

    /// <summary>Menu colours (Menus.xaml) follow the Windows app mode: dark #2A2A2A or Windows 11 light.</summary>
    private void ApplyMenuTheme()
    {
        var dark = _darkMenus = WindowsUsesDarkApps();
        Resources["Menu.Background"] = Brush(dark ? 0xFF2A2A2A : 0xFFF9F9F9);
        Resources["Menu.Border"] = Brush(dark ? 0xFF3C3C3C : 0xFFE0E0E0);
        Resources["Menu.Highlight"] = Brush(dark ? 0xFF3D3D3D : 0xFFEAEAEA);
        Resources["Menu.Text"] = Brush(dark ? 0xFFF2F2F2 : 0xFF1A1A1A);
        Resources["Menu.DisabledText"] = Brush(dark ? 0xFF7A7A7A : 0xFFA0A0A0);
        Resources["Menu.Separator"] = Brush(dark ? 0xFF424242 : 0xFFE5E5E5);
    }

    internal static System.Windows.Media.SolidColorBrush Brush(uint argb)
    {
        var brush = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromArgb(
            (byte)(argb >> 24), (byte)(argb >> 16), (byte)(argb >> 8), (byte)argb));
        brush.Freeze();
        return brush;
    }

    public void SetTextColor(TextColor color)
    {
        SettingsStore.Current.TextColor = color;
        SettingsStore.Save();
        foreach (var w in _widgets)
            w.UpdateBackdrop();
    }

    public void SetFahrenheit(bool enabled)
    {
        SettingsStore.Current.Fahrenheit = enabled;
        SettingsStore.Save();
        RerenderWeather();
        // Weather saved by 0.8.0 and older is in the old unit and can't be converted; fetch it again.
        if (SettingsStore.Current.LastWeather is { Celsius: false })
            RefreshWeather();
    }

    /// <summary>Shows the cached weather again, e.g. in the other temperature unit.</summary>
    public void RerenderWeather()
    {
        foreach (var w in _widgets.OfType<WeatherWidget>())
            w.Rerender();
    }

    public async void RefreshWeather()
    {
        foreach (var w in _widgets.OfType<WeatherWidget>().ToList())
            await w.RefreshAsync();
    }

    public void AskCity()
    {
        var box = new TextBox { Text = SettingsStore.Current.City ?? "", Margin = new Thickness(0, 8, 0, 12), Padding = new Thickness(4) };
        var ok = new Button { Content = "OK", IsDefault = true, Width = 90, Margin = new Thickness(0, 0, 8, 0) };
        var auto = new Button { Content = Strings.AutoIp, Width = 90 };
        var dialog = new Window
        {
            Title = Strings.WeatherLocationTitle,
            SizeToContent = SizeToContent.WidthAndHeight,
            ResizeMode = ResizeMode.NoResize,
            WindowStartupLocation = WindowStartupLocation.CenterScreen,
            Topmost = true,
            Content = new StackPanel
            {
                Margin = new Thickness(16),
                Width = 300,
                Children =
                {
                    new TextBlock { Text = Strings.CityPrompt, TextWrapping = TextWrapping.Wrap },
                    box,
                    new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Children = { ok, auto } },
                },
            },
        };
        dialog.SetResourceReference(Control.BackgroundProperty, "Menu.Background");
        dialog.SetResourceReference(Control.ForegroundProperty, "Menu.Text");
        dialog.SourceInitialized += (_, _) =>
        {
            _locationDialog = new System.Windows.Interop.WindowInteropHelper(dialog).Handle;
            Native.SetDarkTitleBar(_locationDialog, _darkMenus);
        };
        dialog.Closed += (_, _) => _locationDialog = IntPtr.Zero;
        ok.Click += (_, _) => dialog.DialogResult = true;
        auto.Click += (_, _) =>
        {
            box.Text = "";
            dialog.DialogResult = true;
        };
        dialog.Loaded += (_, _) =>
        {
            box.SelectAll();
            Keyboard.Focus(box);
        };

        if (dialog.ShowDialog() != true)
            return;
        SetCity(box.Text);
    }

    /// <summary>The city for the weather; empty finds it by IP.</summary>
    public void SetCity(string city)
    {
        SettingsStore.Current.City = string.IsNullOrWhiteSpace(city) ? null : city.Trim();
        SettingsStore.Current.CityPlace = null; // look the new name up again
        SettingsStore.Save();
        RefreshWeather();
    }

    public void ScheduleKeepOnDesktop()
    {
        _lowerTimer.Stop();
        _lowerTimer.Start();
    }

    private void KeepWidgetsOnDesktop()
    {
        // While Win+D shows the desktop it is the foreground window; moving any window would cancel it.
        // A focused widget (its menu is open) is left alone too.
        var foreground = Native.GetForegroundWindow();
        var handles = _widgets.Select(w => w.Handle).ToHashSet();
        if (Native.IsDesktop(foreground) || handles.Contains(foreground))
            return;
        // LowerToDesktop leaves widgets that are already under every app window where they are.
        foreach (var w in _widgets)
            w.LowerToDesktop();
    }

    /// <summary>
    /// Explorer restarted: the desktop window is new, so widgets are attached to it again, and any
    /// widget Windows destroyed together with the old desktop is opened again.
    /// </summary>
    public async void OnExplorerRestarted()
    {
        await System.Threading.Tasks.Task.Delay(TimeSpan.FromSeconds(2)); // let the desktop window appear
        foreach (var widget in _widgets.ToList())
        {
            if (widget.IsGone)
            {
                _widgets.Remove(widget);
                Open(widget.Config);
            }
            else
            {
                widget.AttachToDesktop();
            }
        }
    }

    private void Open(WidgetConfig config)
    {
        WidgetWindow widget = config.Type switch
        {
            "weather" => new WeatherWidget(config),
            _ => new ClockWidget(config),
        };
        _widgets.Add(widget);
        widget.Show();
        Places?.Keep(widget);
        // Showing a window puts it on top of everything. Lower it straight away, before it is drawn: the
        // delayed check below skips while the desktop has focus, which it often has right after the tray menu.
        widget.LowerToDesktop();
        ScheduleKeepOnDesktop();
    }
}
