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

    private void AppearancePage(StackPanel page)
    {
        var app = App.Instance;
        page.Children.Add(Header(Strings.Background));
        page.Children.Add(Card(
            SliderRow("\uE7B3", Strings.BlurAmount, Strings.BlurHint, 0, 100, () => Settings.BlurAmount, app.SetBlurAmount),
            SliderRow("\uE793", Strings.Tint, Strings.TintHint, -50, 50, () => Settings.Tint, app.SetTint)));
        page.Children.Add(Card(
            SwitchRow("\uEB42", Strings.LiquidGlass, Strings.LiquidGlassHint, () => Settings.LiquidGlass, app.SetLiquidGlass),
            SliderRow(null, Strings.Refraction, null, 0, 100, () => Settings.Refraction, app.SetRefraction, enabled: () => Settings.LiquidGlass)));
        page.Children.Add(Card(Row("\uE72C", Strings.RefreshBackground, Strings.RefreshBackgroundHint,
            Button(Strings.RefreshButton, () => Backdrop.Rebuild("settings")))));

        page.Children.Add(Header(Strings.ShapeHeader));
        page.Children.Add(Card(
            SliderRow("\uE71A", Strings.Roundness, Strings.RoundnessHint, 0, 100, () => Settings.Roundness, app.SetRoundness),
            SwitchRow(null, Strings.SmoothCorners, Strings.SmoothCornersHint, () => Settings.SmoothCorners, app.SetSmoothCorners),
            SwitchRow(null, Strings.WidgetShadow, null, () => Settings.WidgetShadow, app.SetWidgetShadow)));

        page.Children.Add(Header(Strings.TextColorHeader));
        page.Children.Add(Card(ChoiceRow("\uE8D2", Strings.TextColorHeader, Strings.TextColorHint, new[]
        {
            (TextColor.Auto, Strings.TextAuto), (TextColor.Dark, Strings.TextDark), (TextColor.White, Strings.TextWhite),
        }, () => Settings.TextColor, app.SetTextColor)));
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
            SliderRow("\uE740", Strings.TaskbarSize, null, TaskbarWindow.MinSize, TaskbarWindow.MaxSize, () => TaskbarWindow.Metrics().Size, v => app.SetTaskbar(s => s.TaskbarSize = v)),
            SliderRow(null, Strings.TaskbarMargin, null, 0, TaskbarWindow.MaxMargin, () => TaskbarWindow.Metrics().Margin, v => app.SetTaskbar(s => s.TaskbarMargin = v)),
            SwitchRow(null, Strings.TaskbarReserve, Strings.TaskbarReserveHint, () => Settings.TaskbarReserve, on => app.SetTaskbar(s => s.TaskbarReserve = on))));

        UIElement ButtonRow(string glyph, string name, Func<bool> get, Action<AppSettings, bool> set) => SwitchRow(glyph, name, null, get, on => app.SetTaskbar(s => set(s, on)));
        page.Children.Add(Header(Strings.DockButtonsHeader));
        page.Children.Add(Card(
            ButtonRow("\uE721", Strings.TaskbarSearch, () => Settings.DockSearch, (s, on) => s.DockSearch = on),
            ButtonRow("\uE7C4", Strings.TaskbarTaskView, () => Settings.DockTaskView, (s, on) => s.DockTaskView = on),
            ButtonRow("\uE767", Strings.DockSound, () => Settings.DockSound, (s, on) => s.DockSound = on),
            ButtonRow("\uE701", Strings.NetworkWiFi, () => Settings.DockNetwork, (s, on) => s.DockNetwork = on),
            ButtonRow("\uE9E9", Strings.TaskbarQuickSettings, () => Settings.DockQuickSettings, (s, on) => s.DockQuickSettings = on),
            ButtonRow("\uEA8F", Strings.TaskbarNotifications, () => Settings.DockNotifications, (s, on) => s.DockNotifications = on)));
        page.Children.Add(Card(SwitchRow("\uE72E", Strings.DockLocked, Strings.DockLockedHint, () => Settings.DockLocked, on => app.SetTaskbar(s => s.DockLocked = on))));

        page.Children.Add(Header(Strings.TaskbarAnimation));
        page.Children.Add(Card(
            SwitchRow("\uE945", Strings.TaskbarAnimation, Strings.TaskbarAnimationHint, () => Settings.TaskbarAnimation, on => app.SetTaskbar(s => s.TaskbarAnimation = on)),
            SliderRow(null, Strings.TaskbarLift, Strings.TaskbarLiftHint, 0, TaskbarWindow.MaxLift, () => Settings.TaskbarLift, v => app.SetTaskbar(s => s.TaskbarLift = v), enabled: () => Settings.TaskbarAnimation),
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
