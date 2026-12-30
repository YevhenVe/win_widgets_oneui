using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace DesktopWidgets;

public sealed partial class SettingsWindow
{
    private IEnumerable<(string Glyph, string Name, string? Badge, Action<StackPanel> Build)> Pages()
    {
        yield return ("\uE713", Strings.PageGeneral, null, GeneralPage);
        yield return ("\uE71D", Strings.PageWidgets, null, WidgetsPage);
        yield return ("\uE787", Strings.PageCalendar, null, CalendarPage);
        yield return ("\uE790", Strings.PageAppearance, null, AppearancePage);
        yield return ("\uE706", Strings.PageWeather, null, WeatherPage);
        yield return ("\uE90E", Strings.PageTaskbar, "BETA", TaskbarPage);
        yield return ("\uE946", "About", null, page => page.Children.Add(About.Content())); // English in every language
    }

    private static AppSettings Settings => SettingsStore.Current;

    private void GeneralPage(StackPanel page)
    {
        Strings.Rescan(); // a language file dropped in shows up without a restart
        var languages = Strings.Available.Select(l => (l.Code, l.Name)).ToList();
        page.Children.Add(Header(Strings.LanguageMenu));
        page.Children.Add(Card(ChoiceRow("\uF2B7", Strings.LanguageMenu, Strings.LanguageHint, languages, () => Strings.CurrentCode, code =>
        {
            App.Instance.SetLanguage(code);
            Dispatcher.InvokeAsync(Fill); // once the list has closed
        })));

        var autostart = Autostart.Current; // looks into Task Scheduler: once per page, not on every change
        page.Children.Add(Header(Strings.StartWithWindows));
        page.Children.Add(Card(ChoiceRow("\uE7E8", Strings.StartWithWindows, Strings.AutostartHint, new[]
        {
            (AutostartMethod.Off, Strings.AutostartOff),
            (AutostartMethod.Shortcut, Strings.AutostartShortcut),
            (AutostartMethod.Registry, Strings.AutostartRegistry),
            (AutostartMethod.Task, Strings.AutostartTask),
        }, () => autostart, method =>
        {
            Autostart.Set(method);
            autostart = Autostart.Current; // another program may have blocked it
            Sync();
        })));

        page.Children.Add(Header(Strings.UpdatesMenu));
        var check = Button(Strings.CheckForUpdates, () => { });
        check.Click += async (_, _) =>
        {
            check.IsEnabled = false;
            await Updater.CheckAsync(manual: true);
            Sync();
        };
        var install = Button("", () => _ = Updater.InstallAsync(), accent: true);
        _sync.Add(() =>
        {
            check.IsEnabled = install.IsEnabled = !Updater.Busy;
            install.Visibility = Updater.Available is null ? Visibility.Collapsed : Visibility.Visible;
            check.Visibility = Updater.Available is null ? Visibility.Visible : Visibility.Collapsed;
            install.Content = Updater.Available is { } release ? Strings.UpdateTo(release.Version.ToString(3)) : "";
        });
        page.Children.Add(Card(
            Row("\uE895", "PillsWidgets " + About.Version, null, new StackPanel { VerticalAlignment = VerticalAlignment.Center, Children = { check, install } }),
            SwitchRow(null, Strings.CheckAutomatically, Strings.CheckAutomaticallyHint, () => Settings.CheckUpdates, on =>
            {
                Settings.CheckUpdates = on;
                SettingsStore.Save();
            })));
    }

    private void WidgetsPage(StackPanel page)
    {
        page.Children.Add(new Border { Height = 14 });
        page.Children.Add(Card(Row("\uE710", Strings.AddWidgetTitle, Strings.AddWidgetHint, Side(
            Button(Strings.AddClock, () => App.Instance.AddWidget("clock")),
            Button(Strings.AddWeather, () => App.Instance.AddWidget("weather"))))));

        var shown = App.Instance.Widgets.ToList();
        foreach (var widget in shown)
        {
            var clock = widget as ClockWidget;
            var name = clock is null ? Strings.PageWeather : Strings.ClockName;
            var rows = new List<UIElement>
            {
                SliderRow(clock is null ? "\uE706" : "\uE823", v => $"{Strings.ScaleName}: {(v / 100.0).ToString("P0", Strings.Culture)}", null,
                    (int)(WidgetWindow.MinScale * 100), (int)(WidgetWindow.MaxScale * 100), () => (int)Math.Round(widget.Config.Scale * 100), v => widget.ApplyScale(v / 100.0), step: 5),
            };
            if (clock is not null)
            {
                rows.Add(SliderRow(null, Strings.DateTextSize, null, ClockWidget.MinTextSize, ClockWidget.MaxTextSize, () => (int)clock.TextSize, v => clock.SetTextSize(v)));
                rows.Add(SwitchRow(null, Strings.ShortDate, Strings.ShortDateHint, () => clock.Config.ShortDate, clock.SetShortDate));
            }
            rows.Add(SwitchRow(null, Strings.LockPosition, Strings.LockPositionHint, () => widget.Config.Locked, widget.SetLocked));
            rows.Add(Row(null, Strings.RemoveWidget, null, Button(Strings.RemoveButton, () => App.Instance.RemoveWidget(widget))));
            page.Children.Add(Header(name));
            page.Children.Add(Card(rows.ToArray()));
        }

        // Added or removed here, or from a widget's own menu.
        var rebuilding = false;
        _sync.Add(() =>
        {
            if (rebuilding || App.Instance.Widgets.SequenceEqual(shown))
                return;
            rebuilding = true;
            Dispatcher.InvokeAsync(() => ShowPage(top: false));
        });
    }

    private void CalendarPage(StackPanel page)
    {
        var shown = Settings.WorldCities.ToList();
        var full = shown.Count >= WorldClock.MaxCities;
        var query = new TextBox { Width = 200, IsEnabled = !full };
        System.Windows.Automation.AutomationProperties.SetName(query, Strings.AddCity);
        var results = new StackPanel();
        var search = Button(Strings.SearchButton, () => { }, accent: true);
        search.IsEnabled = !full;
        var find = Row("\uE774", Strings.AddCity, full ? Strings.CitiesFull(WorldClock.MaxCities) : Strings.AddCityHint, Side(query, search), out var hint);

        async void Search()
        {
            var text = query.Text.Trim();
            if (text.Length == 0 || !search.IsEnabled)
                return;
            search.IsEnabled = false;
            results.Children.Clear();
            SetHint(hint, Strings.Loading);
            try
            {
                var found = await WeatherService.FindCitiesAsync(text);
                SetHint(hint, found.Count == 0 ? Strings.CityNotFound(text) : Strings.AddCityHint);
                if (found.Count > 0)
                    results.Children.Add(Card(found.Select(Found).ToArray()));
            }
            catch (Exception e)
            {
                SetHint(hint, Strings.CitySearchError(e.Message));
            }
            search.IsEnabled = true;
        }

        UIElement Found(FoundCity found)
        {
            var now = DateTimeOffset.Now;
            var time = WorldClock.TimeIn(found.City, now) is { } there ? there.ToString("t", Strings.Culture) : "";
            var add = Button(Strings.AddButton, () => App.Instance.AddWorldCity(found.City));
            add.IsEnabled = shown.All(c => c.Id != found.City.Id);
            return Row(null, found.City.Name, found.Region.Length == 0 ? time : $"{found.Region} · {time}", add);
        }

        search.Click += (_, _) => Search();
        query.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter)
                Search();
        };

        page.Children.Add(Header(Strings.WorldClockHeader));
        var windows = SwitchRow("\uE823", Strings.WindowsClocks, null, () => Settings.WindowsClocks, on =>
        {
            Settings.WindowsClocks = on;
            SettingsStore.Save();
        });
        var change = Row(null, Strings.WindowsClocksSet, null, Button(Strings.ChangeButton, OpenWindowsClocks), out var names);
        void ShowNames() => SetHint(names, WorldClock.FromWindows() is { Count: > 0 } set ? string.Join(", ", set.Select(c => c.Name)) : Strings.WindowsClocksNone);
        _sync.Add(ShowNames); // also when the window is active again, after the Windows dialog
        page.Children.Add(Card(windows, change));
        page.Children.Add(Card(find));
        page.Children.Add(results);
        if (shown.Count > 0)
            page.Children.Add(Card(shown.Select(CityRow).ToArray()));

        // A city added, moved or renamed here or by a language switch.
        var rebuilding = false;
        _sync.Add(() =>
        {
            if (rebuilding || Settings.WorldCities.SequenceEqual(shown))
                return;
            rebuilding = true;
            Dispatcher.InvokeAsync(() => ShowPage(top: false));
        });
    }

    /// <summary>The Additional clocks tab of Windows' own Date and time window.</summary>
    private static void OpenWindowsClocks() => Shell.Open("control.exe", "timedate.cpl,,1");

    private UIElement CityRow(WorldCity city, int index)
    {
        void Change(Action<List<WorldCity>, int> change)
        {
            var cities = Settings.WorldCities;
            var i = cities.FindIndex(c => c.Id == city.Id);
            if (i < 0)
                return;
            change(cities, i);
            SettingsStore.Save();
        }
        void Move(int by) => Change((cities, i) =>
        {
            if (i + by < 0 || i + by >= cities.Count)
                return;
            (cities[i], cities[i + by]) = (cities[i + by], cities[i]);
        });
        Button Arrow(string glyph, string name, int by, bool enabled)
        {
            var button = Button(name, () => Move(by));
            button.Content = Glyph(glyph, 12, default);
            button.ToolTip = name;
            button.IsEnabled = enabled;
            return button;
        }
        var now = DateTimeOffset.Now;
        return Row(null, city.Name, WorldClock.TimeIn(city, now) is { } there ? WorldClock.Difference(there, now) : city.TimeZone, Side(
            Arrow("\uE70E", Strings.MoveUp, -1, index > 0),
            Arrow("\uE70D", Strings.MoveDown, 1, index < Settings.WorldCities.Count - 1),
            Button(Strings.RemoveButton, () => Change((cities, i) => cities.RemoveAt(i)))));
    }

    private void AppearancePage(StackPanel page)
    {
        var app = App.Instance;
        page.Children.Add(Header(Strings.Background));
        page.Children.Add(Card(
            SliderRow("\uE7B3", Strings.BlurAmount, Strings.BlurHint, 0, 100, () => Settings.BlurAmount, v => app.SetLook(s => s.BlurAmount = v)),
            SliderRow("\uE793", Strings.Tint, Strings.TintHint, -50, 50, () => Settings.Tint, v => app.SetLook(s => s.Tint = v))));
        page.Children.Add(Card(
            SwitchRow("\uEB42", Strings.LiquidGlass, Strings.LiquidGlassHint, () => Settings.LiquidGlass, v => app.SetLook(s => s.LiquidGlass = v)),
            SliderRow(null, Strings.Refraction, null, 0, 100, () => Settings.Refraction, v => app.SetLook(s => s.Refraction = v), enabled: () => Settings.LiquidGlass)));
        page.Children.Add(Card(
            SliderRow("\uE916", Strings.GlassFps, Strings.GlassFpsHint, LiveBackdrop.MinFps, LiveBackdrop.MaxFps, () => Settings.GlassFps, v => app.SetTaskbar(s => s.GlassFps = v)),
            SwitchRow(null, Strings.GlassOnGpu, Strings.GlassOnGpuHint, () => Settings.GlassOnGpu, on => app.SetTaskbar(s => s.GlassOnGpu = on))));
        page.Children.Add(Card(Row("\uE72C", Strings.RefreshBackground, Strings.RefreshBackgroundHint,
            Button(Strings.RefreshButton, () => Backdrop.Rebuild("settings")))));

        page.Children.Add(Header(Strings.ShapeHeader));
        page.Children.Add(Card(
            SliderRow("\uE71A", Strings.Roundness, Strings.RoundnessHint, 0, 100, () => Settings.Roundness, v => app.SetLook(s => s.Roundness = v)),
            SwitchRow(null, Strings.SmoothCorners, Strings.SmoothCornersHint, () => Settings.SmoothCorners, v => app.SetLook(s => s.SmoothCorners = v)),
            SwitchRow(null, Strings.WidgetShadow, null, () => Settings.WidgetShadow, v => app.SetLook(s => s.WidgetShadow = v))));

        page.Children.Add(Header(Strings.TextColorHeader));
        page.Children.Add(Card(ChoiceRow("\uE8D2", Strings.TextColorHeader, Strings.TextColorHint, new[]
        {
            (TextColor.Auto, Strings.TextAuto), (TextColor.Dark, Strings.TextDark), (TextColor.White, Strings.TextWhite),
        }, () => Settings.TextColor, v => app.SetLook(s => s.TextColor = v))));
    }

    private void WeatherPage(StackPanel page)
    {
        var app = App.Instance;
        var city = new TextBox { Width = 200, Text = Settings.City ?? "" };
        System.Windows.Automation.AutomationProperties.SetName(city, Strings.WeatherLocationTitle);
        void Apply() => app.SetCity(city.Text);
        city.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter)
                Apply();
        };
        var location = Row("\uE81D", Strings.WeatherLocationTitle, null, Side(city, Button(Strings.SaveButton, Apply, accent: true), Button(Strings.AutoIp, () =>
        {
            city.Text = "";
            Apply();
        })), out var place);
        var refresh = Row("\uE72C", Strings.RefreshWeather, null, Button(Strings.RefreshButton, app.RefreshWeather), out var updated);
        _sync.Add(() =>
        {
            var last = Settings.LastWeather;
            SetHint(place, last is null ? Strings.CityHint : $"{Strings.CityHint}{Environment.NewLine}{Strings.CityNow(last.City)}");
            SetHint(updated, last is null ? null : Strings.Updated(last.FetchedAt));
        });
        page.Children.Add(new Border { Height = 14 });
        page.Children.Add(Card(location));
        page.Children.Add(Card(SwitchRow("\uE9CA", Strings.UseFahrenheit, null, () => Settings.Fahrenheit, app.SetFahrenheit)));
        page.Children.Add(Card(refresh));
    }

    private void TaskbarPage(StackPanel page)
    {
        var app = App.Instance;
        page.Children.Add(new Border { Height = 14 });
        page.Children.Add(Card(SwitchRow("\uE90E", Strings.TaskbarOn, Strings.TaskbarOnHint, () => Settings.TaskbarDemo, app.SetTaskbarDemo)));

        page.Children.Add(Header(Strings.SizeHeader));
        page.Children.Add(Card(
            ChoiceRow("\uE7C2", Strings.DockEdge, null, TaskbarWindow.Edges.ToArray(), () => Settings.DockEdge, edge => app.SetTaskbar(s => s.DockEdge = edge)),
            ChoiceRow(null, Strings.DockAlign, null, new[]
            {
                (DockAlign.Start, Strings.AlignStart), (DockAlign.Center, Strings.AlignCenter), (DockAlign.End, Strings.AlignEnd),
            }, () => Settings.DockAlign, align => app.SetTaskbar(s => s.DockAlign = align))));
        page.Children.Add(Card(
            SliderRow("\uE740", Strings.TaskbarSize, null, TaskbarWindow.MinSize, TaskbarWindow.MaxSize, () => TaskbarWindow.Metrics().Size, v => app.SetTaskbar(s => TaskbarWindow.SetFit(s, size: v))),
            SliderRow(null, Strings.TaskbarMargin, null, 0, TaskbarWindow.MaxMargin, () => TaskbarWindow.Metrics().Margin, v => app.SetTaskbar(s => TaskbarWindow.SetFit(s, margin: v))),
            SwitchRow(null, Strings.TaskbarReserve, Strings.TaskbarReserveHint, () => Settings.TaskbarReserve, on => app.SetTaskbar(s => s.TaskbarReserve = on))));
        page.Children.Add(Card(
            SwitchRow("\uE740", Strings.DockCovered, Strings.DockCoveredHint, () => Settings.DockCovered, on => app.SetTaskbar(s => s.DockCovered = on)),
            SliderRow(null, Strings.DockDelay, null, TaskbarWindow.MinDelay, TaskbarWindow.MaxDelay, () => Settings.DockDelay, v => app.SetTaskbar(s => s.DockDelay = v), step: 100, enabled: () => Settings.DockCovered)));

        page.Children.Add(Header(Strings.TaskbarStart));
        page.Children.Add(Card(
            SwitchRow("\uE782", Strings.StartOwn, Strings.StartOwnHint, () => Settings.Start.On, on => app.SetTaskbar(s => s.Start.On = on)),
            SwitchRow(null, Strings.StartWinKey, Strings.StartWinKeyHint, () => Settings.Start.WinKey, on => app.SetTaskbar(s => s.Start.WinKey = on)),
            SwitchRow("\uE8EA", Strings.StartPhone, Strings.StartPhoneHint, () => Settings.Start.Phone, on => app.SetTaskbar(s => s.Start.Phone = on))));

        UIElement ButtonRow(string glyph, string name, Func<bool> get, Action<AppSettings, bool> set) => SwitchRow(glyph, name, null, get, on => app.SetTaskbar(s => set(s, on)));
        page.Children.Add(Header(Strings.DockButtonsHeader));
        page.Children.Add(Card(
            ButtonRow("\uE721", Strings.TaskbarSearch, () => Settings.DockSearch, (s, on) => s.DockSearch = on),
            ButtonRow("\uE7C4", Strings.TaskbarTaskView, () => Settings.DockTaskView, (s, on) => s.DockTaskView = on),
            SwitchRow("\uE765", Strings.DockLanguage, Strings.DockLanguageHint, () => Settings.DockLanguage, on => app.SetTaskbar(s => s.DockLanguage = on)),
            ButtonRow("\uE767", Strings.DockSound, () => Settings.DockSound, (s, on) => s.DockSound = on),
            ButtonRow("\uE701", Strings.NetworkWiFi, () => Settings.DockNetwork, (s, on) => s.DockNetwork = on),
            SwitchRow("\uE83F", Strings.DockBattery, DesktopWidgets.DockBattery.Read() is null ? Strings.DockBatteryHint : null, () => Settings.DockBattery, on => app.SetTaskbar(s => s.DockBattery = on)),
            SwitchRow(null, Strings.DockBatteryPercent, Strings.DockBatteryPercentHint, () => Settings.DockBatteryPercent, on => app.SetTaskbar(s => s.DockBatteryPercent = on)),
            ButtonRow("\uE9E9", Strings.TaskbarQuickSettings, () => Settings.DockQuickSettings, (s, on) => s.DockQuickSettings = on),
            ButtonRow("\uEA8F", Strings.TaskbarNotifications, () => Settings.DockNotifications, (s, on) => s.DockNotifications = on)));
        page.Children.Add(Card(SwitchRow("\uE7C4", Strings.DockPreviews, Strings.DockPreviewsHint, () => Settings.DockPreviews, on => app.SetTaskbar(s => s.DockPreviews = on))));
        page.Children.Add(Card(SwitchRow("\uE72E", Strings.DockLocked, Strings.DockLockedHint, () => Settings.DockLocked, on => app.SetTaskbar(s => s.DockLocked = on))));

        page.Children.Add(Header(Strings.TaskbarAnimation));
        page.Children.Add(Card(SwitchRow("\uE945", Strings.AnimationAll, Strings.TaskbarAnimationHint, () => Settings.TaskbarAnimation, on => app.SetTaskbar(s => s.TaskbarAnimation = on))));

        page.Children.Add(Header(Strings.IconAnimationHeader));
        page.Children.Add(Card(
            SliderRow("\uE74A", Strings.TaskbarLift, Strings.TaskbarLiftHint, 0, TaskbarWindow.MaxLift, () => Settings.TaskbarLift, v => app.SetTaskbar(s => s.TaskbarLift = v), enabled: () => Settings.TaskbarAnimation),
            SliderRow(null, Strings.TaskbarFps, Strings.TaskbarFpsHint, 0, TaskbarWindow.MaxFps, () => Settings.TaskbarFps, v => app.SetTaskbar(s => s.TaskbarFps = v), enabled: () => Settings.TaskbarAnimation)));

        bool Custom() => Settings.PlateColor == PlateColor.Custom;
        page.Children.Add(Header(Strings.PlateHeader));
        page.Children.Add(Card(
            ChoiceRow("\uE790", Strings.PlateHeader, null, new[]
            {
                (PlateColor.Off, Strings.PlateOff), (PlateColor.White, Strings.PlateWhite), (PlateColor.Dark, Strings.PlateDark),
                (PlateColor.Accent, Strings.PlateAccent), (PlateColor.Icon, Strings.PlateIcon), (PlateColor.Custom, Strings.PlateCustom),
            }, () => Settings.PlateColor, color => app.SetTaskbar(s => s.PlateColor = color)),
            SliderRow(null, Strings.PlateHue, Strings.PlateCustomHint, 0, 360, () => Settings.PlateHue, v => app.SetTaskbar(s => s.PlateHue = v), enabled: Custom),
            SliderRow(null, Strings.PlateLightness, Strings.PlateCustomHint, 0, 100, () => Settings.PlateLightness, v => app.SetTaskbar(s => s.PlateLightness = v), enabled: Custom),
            SliderRow(null, Strings.PlateOpacity, null, 0, 100, () => Settings.PlateOpacity, v => app.SetTaskbar(s => s.PlateOpacity = v), enabled: () => Settings.PlateColor != PlateColor.Off)));
    }
}
