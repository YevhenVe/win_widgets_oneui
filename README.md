# PillsWidgets

Samsung One UI–style clock and weather widgets for the Windows 11 desktop: frosted, translucent pills that sit right on top of your wallpaper, can be dragged anywhere and scaled freely.

![Clock and weather widgets](docs/screenshot.png)

## Features

- **Analog clock** with a One UI "cookie" face, plus the full day and month in your language. Right-click the clock for the text size and a short format; text that doesn't fit ends with an ellipsis.
- **Current weather** from [Open-Meteo](https://open-meteo.com/) (no API key needed). Location is detected by IP or set by city name. Click the widget to open the Windows Weather app (weather.com if the app is not installed).
- **Frosted glass look**: the wallpaper behind each widget is blurred with adjustable strength (0 turns it off), edges are smooth, multiple monitors and every wallpaper fit mode are supported. New wallpapers are picked up in about a second.
- **Soft shadow** under the widgets, can be turned off.
- **Lives on the desktop**: widgets stay below your windows and are hidden from the taskbar and Alt+Tab.
- **Calendar**: click the clock to open a month view; it grows out of the clock like an iOS app. Arrows or the mouse wheel change the month.
- **Corners**: a Roundness slider from a full pill down to slightly rounded corners, and an optional squircle (superellipse) shape. The calendar follows both.
- **Move and scale**: drag to move, <kbd>Ctrl</kbd> + mouse wheel to resize (50–300 %). Positions and sizes are remembered.
- **Tint**: one slider from black 50 % through fully transparent (default) to white 50 %.
- **Menus** follow the Windows light or dark mode.
- **Text color**: picked automatically for the tinted background, or set to dark or white manually.
- **Languages**: English and Ukrainian (Українська) built in, switched live in the settings; the date follows the chosen language. More languages can be added as files (see [Languages](#languages)).
- **Start with Windows** three ways: a Startup folder shortcut, the registry Run key or Task Scheduler. If one doesn't work on your PC (some antivirus programs block one of them), pick another.
- **Updates itself**: checks GitHub for a new release every 12 hours, shows a small card when there is one, and installs it in a few seconds with one click (the download is checked against its SHA-256). Can be turned off in the settings under **General**.
- **Settings window** in the style of Windows 11: click the tray icon.
- **Own taskbar (beta)**, off by default: a dock with the look of the widgets in place of the Windows taskbar, with your pinned and running apps, notification icons, quick settings and the calendar. See [Own taskbar](#own-taskbar-beta).
- **Lightweight**: about 0 % CPU and ~45 MB RAM while idle (the own taskbar, when on, is a second process with memory of its own).

## Install

1. Download the latest zip from [Releases](https://github.com/YevhenVe/win_widgets_oneui/releases):
   - `DesktopWidgets-<version>-win-x64.zip`: self-contained, runs on any Windows 10/11 x64.
   - `DesktopWidgets-<version>-win-x64-net10-runtime.zip`: tiny build for machines with the [.NET 10 Desktop Runtime](https://dotnet.microsoft.com/download/dotnet/10.0).
2. Unzip anywhere, e.g. `%LOCALAPPDATA%\Programs\DesktopWidgets`, and run `DesktopWidgets.exe`.
3. The app isn't code-signed, so SmartScreen may warn on first launch: **More info → Run anyway**.

## Usage

| Where | What |
|---|---|
| Drag a widget | Move it |
| <kbd>Ctrl</kbd> + wheel over a widget | Resize it |
| Click the clock | Open the calendar (arrows or wheel: change month, click the title: back to today, Esc or click elsewhere: close) |
| Click the weather widget | Open the Windows Weather app (weather.com if it is not installed) |
| Right-click a widget | Clock: text size, short format. Weather: refresh, set location. All: scale, lock position, remove widget |
| Click the tray icon | Open the settings: language, start with Windows, updates, widgets, background and shape, weather location, own taskbar |
| Right-click the tray icon | Settings, add clock / weather, refresh background, own taskbar on or off, exit |

Settings are stored in `%LOCALAPPDATA%\DesktopWidgets\settings.json`.

## Own taskbar (beta)

Turn it on in the settings under **Taskbar**. The Windows taskbar is hidden while it is on and comes back when you turn it off or exit the app.

- Drag app icons to reorder them; drag a running app to the left of the line to pin it. Drag notification icons between the dock and the panel above the arrow.
- Right-click the dock for Task Manager, **Lock icons** and the settings; right-click an app to pin or unpin it or close its windows.
- Size, bottom margin, which buttons are shown, the background of the icons and the animation are in the settings. A higher frame rate looks smoother and costs more CPU.
- Good to know: it is on the main monitor only, there are no window thumbnails or badges yet, and a few programs don't send their notification icon again until they restart. Right-click the arrow to open the hidden icons of Windows itself.

If something goes wrong, exit the app from the tray menu or start it again: both bring the Windows taskbar back.

## Languages

Each language is a JSON file in a `languages` folder next to `DesktopWidgets.exe`. The settings list every file found there, each under its own `name`; new files show up the next time you open the **General** page. English and Ukrainian are also built into the exe, so the app works without the folder, and a file with the same code (`en.json`, `uk.json`) replaces the built-in text.

To add a language, copy `en.json` to a new file named after the language code (e.g. `pl.json`) and translate it:

```json
{
  "name": "Polski",
  "culture": "pl-PL",
  "strings": {
    "AddClock": "Dodaj zegar",
    "BlurAmount": "Rozmycie: {0}%",
    ...
  }
}
```

- `name`: how the language appears in the settings.
- `culture`: used for the day and month names on the clock and in the calendar, and for city names in the weather.
- `{0}`: where the app puts a number or name; keep it in the translation.
- Strings you leave out are shown in English; a file that isn't valid JSON is skipped.

## Changelog

See [CHANGELOG.md](CHANGELOG.md) for what changed in each version.

## Build from source

Requires the [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0) on Windows.

```powershell
git clone https://github.com/YevhenVe/win_widgets_oneui.git
cd win_widgets_oneui\src\DesktopWidgets
dotnet run
```

Pass `--preview` (`dotnet run -- --preview`) to show the widgets above all windows while developing.

Publish a self-contained single-file build:

```powershell
dotnet publish -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:DebugType=None -o ..\..\dist\standalone
```

Don't add `EnableCompressionInSingleFile`: the compressed assemblies get unpacked into process memory and nearly double the private footprint. Zip the output instead.

## How it works

- **C# / .NET 10 / WPF**, no third-party packages; Win32 and shell APIs are called via P/Invoke.
- **Blur**: Windows 11's own backdrops don't work here (acrylic turns opaque on inactive windows, the legacy accent blur renders black). Since widgets sit directly on the desktop, the app instead reads every monitor's wallpaper through `IDesktopWallpaper`, composes and blurs it once, and paints the matching slice behind each widget (`Backdrop.cs`). A `FileSystemWatcher` on Windows' transcoded wallpaper copy detects wallpaper changes.
- **Desktop layer**: `WM_WINDOWPOSCHANGING` is intercepted to keep the windows just above `Progman` (`WidgetWindow.cs`).
- **Small footprint**: software rendering (no Direct3D device), conservative GC, and the working set is trimmed after bursts of work (`MemoryTrim.cs`). The tray icon uses `Shell_NotifyIcon` directly instead of WinForms.

| File | Purpose |
|---|---|
| `WidgetWindow.cs` | Base pill window: frost, drag, scale, z-order, context menu, tint |
| `ClockWidget.cs` | Analog clock and date |
| `WeatherWidget.cs`, `WeatherService.cs`, `WeatherIcons.cs` | Weather data, location and icons |
| `Backdrop.cs` | Wallpaper composition and blur |
| `TrayIcon.cs` | Notification-area icon and menu |
| `SettingsWindow.cs`, `SettingsPages.cs`, `SettingsControls.xaml` | Settings window |
| `CardWindow.cs`, `CalendarWindow.cs` | Card that grows out of what was clicked; the calendar |
| `TaskbarHost.cs`, `TaskbarWindow.cs`, `TaskbarTray.cs`, `TaskbarApps.cs` | Own taskbar: its process, the dock, notification icons, apps |
| `TrayArea.cs`, `DockSpace.cs`, `WindowsTaskbar.cs` | Receiving notification icons, room for maximized windows, hiding the Windows taskbar |
| `Settings.cs` | JSON settings |

## Credits

Weather data by [Open-Meteo](https://open-meteo.com/) (CC BY 4.0). IP geolocation by [ipapi.co](https://ipapi.co/) with [ip-api.com](https://ip-api.com/) as a fallback. Design inspired by Samsung One UI; this project isn't affiliated with Samsung.
