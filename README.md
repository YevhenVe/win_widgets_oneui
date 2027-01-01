# PillsWidgets

Samsung One UI–style clock and weather widgets for the Windows 11 desktop: frosted, translucent pills that sit right on top of your wallpaper, can be dragged anywhere and scaled freely.

![Clock and weather widgets](docs/screenshot.png)

## Features

- **Analog clock** with a One UI "cookie" face, plus the full day and month in your language. Right-click the clock for the text size and a short format; text that doesn't fit ends with an ellipsis.
- **Current weather** from [Open-Meteo](https://open-meteo.com/) (no API key needed). Location is detected by IP or set by city name. Click the widget to open the Windows Weather app (weather.com if the app is not installed).
- **Frosted glass look**: the wallpaper behind each widget is blurred with adjustable strength (0 turns it off), edges are smooth, multiple monitors and every wallpaper fit mode are supported. New wallpapers are picked up in about a second.
- **Soft shadow** under the widgets, can be turned off.
- **Lives on the desktop**: widgets stay below your windows and are hidden from the taskbar and Alt+Tab.
- **Calendar**: click the clock to open a month view; it grows out of the clock like an iOS app. Arrows or the mouse wheel change the month. It also shows the time, and the time in other cities: the additional clocks of Windows and up to five of your own.
- **Corners**: a Roundness slider from a full pill down to slightly rounded corners, and an optional squircle (superellipse) shape. The calendar follows both.
- **Move and scale**: drag to move, <kbd>Ctrl</kbd> + mouse wheel to resize (50–300 %). Positions and sizes are remembered.
- **Tint**: one slider from black 50 % through fully transparent (default) to white 50 %.
- **Menus** follow the Windows light or dark mode.
- **Text color**: picked automatically for the tinted background, or set to dark or white manually.
- **Languages**: English and Ukrainian (Українська) built in, switched live in the settings; the date follows the chosen language. More languages can be added as files (see [Languages](#languages)).
- **Start with Windows** three ways: a Startup folder shortcut, the registry Run key or Task Scheduler. If one doesn't work on your PC (some antivirus programs block one of them), pick another.
- **Updates itself**: checks GitHub for a new release every 12 hours, shows a small card when there is one, and installs it in a few seconds with one click (the download is checked against its SHA-256). Can be turned off in the settings under **General**.
- **Settings window** in the style of Windows 11: click the tray icon.
- **Own taskbar (beta)**, off by default: a dock with the look of the widgets in place of the Windows taskbar, with your pinned and running apps, notification icons, sound, Wi-Fi and battery panels, and the calendar. See [Own taskbar](#own-taskbar-beta).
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
| Click the tray icon | Open the settings: language, start with Windows, updates, widgets, cities in the calendar, background and shape, weather location, own taskbar |
| Right-click the tray icon | Settings, add clock / weather, refresh background, own taskbar on or off, exit |

Settings are stored in `%LOCALAPPDATA%\DesktopWidgets\settings.json`.

## Own taskbar (beta)

Turn it on in the settings under **Taskbar**. The Windows taskbar is hidden while it is on and comes back when you turn it off or exit the app.

- Drag app icons to reorder them; drag a running app to the left of the line to pin it. Drag notification icons between the dock and the panel above the arrow.
- Rest the mouse on an app to see its windows as small live pictures; click one to switch to it.
- Start opens a menu of its own: type to search, drag apps to reorder them or onto the dock, click your picture for the account settings, or right-click it to choose another. With Phone Link connected, the phone is beside it. The Windows key opens it too; the settings can give the key, or the button as well, back to Windows' own Start.
- Drop files on an app's icon to open them in it.
- Right-click Start for the tools Windows has there: Device Manager, Terminal, Shut down and so on.
- **Maximized windows cover it** (right-click the dock, or the settings) gives them the whole screen. The dock slides away while a maximized or snapped window is at its place; rest the mouse there to bring it back.
- The hidden Windows taskbar moves to the dock's side, so Start opens there. This needs a version of Windows with **Settings > Personalization > Taskbar > Taskbar location**; on others Start stays at the bottom. Your own choice comes back when the dock is turned off.
- Right-click the dock for Task Manager, **Lock icons**, the side of the screen and the settings; right-click an app to pin or unpin it or close its windows.
- Click the sound icon for the volume of everything and of each program and to choose the output, the Wi-Fi icon to switch it and pick a network, the battery icon for the charge.
- Click the input language (ENG, УКР…) to choose another of those set in Windows. It is there with more than one language only.
- Windows lists the Wi-Fi networks only for programs that may know your location: turn on **Let desktop apps access your location** in its privacy settings if the list is empty. That setting is for all desktop apps.
- The side of the screen, the place along it, size, distance from the edge, window previews, which buttons are shown, the background of the icons and the animation are in the settings. A higher frame rate looks smoother and costs more CPU.
- The glass follows what moves behind it at the rate set under **Appearance**. Meanwhile the dock may be missing from a screenshot or flicker in a screen recording.
- Good to know: it is on the main monitor only, there are no badges yet, and a few programs don't send their notification icon again until they restart. Right-click the arrow to open the hidden icons of Windows itself.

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

- **C# / .NET 10 / WPF**, no third-party packages; Win32 and shell APIs are called via P/Invoke. The phone's background is enlarged with the weights of [Real-ESRGAN](https://github.com/xinntao/Real-ESRGAN) (`Model\`, BSD 3-Clause, © 2021 Xintao Wang).
- **Blur**: Windows 11's own backdrops don't work here (acrylic turns opaque on inactive windows, the legacy accent blur renders black). Since widgets sit directly on the desktop, the app instead reads every monitor's wallpaper through `IDesktopWallpaper`, composes and blurs it once, and paints the matching slice behind each widget (`Backdrop.cs`). A `FileSystemWatcher` on Windows' transcoded wallpaper copy detects wallpaper changes.
- **Live glass**: the own taskbar and the open panels show what is behind them. The screen is captured and compared on another thread (`LiveBackdrop.cs`), and Direct3D 11 compute shaders blur and bend it (`GpuGlass.cs`), with the processor as a fallback. The device is let go after half a minute without use.
- **Desktop layer**: `WM_WINDOWPOSCHANGING` is intercepted to keep the windows just above `Progman` (`WidgetWindow.cs`).
- **Small footprint**: software rendering, conservative GC, and the working set is trimmed after bursts of work (`MemoryTrim.cs`). The tray icon uses `Shell_NotifyIcon` directly instead of WinForms.

| File | Purpose |
|---|---|
| `WidgetWindow.cs` | Base pill window: frost, drag, scale, z-order, context menu, tint |
| `ClockWidget.cs` | Analog clock and date |
| `WeatherWidget.cs`, `WeatherService.cs`, `WeatherIcons.cs` | Weather data, location and icons |
| `Backdrop.cs` | Wallpaper composition and blur |
| `TrayIcon.cs` | Notification-area icon and menu |
| `SettingsWindow.cs`, `SettingsPages.cs`, `SettingsControls.xaml` | Settings window |
| `CardWindow.cs`, `CalendarWindow.cs` | Card that grows out of what was clicked; the calendar |
| `TaskbarHost.cs`, `TaskbarWindow.cs`, `TaskbarTray.cs`, `TaskbarApps.cs`, `TaskbarPreview.cs`, `TaskbarStart.cs`, `TaskbarCover.cs`, `TaskbarDrop.cs` | Own taskbar: its process, the dock, notification icons, apps, window previews, the menu on Start, making way for maximized windows, dropped files |
| `Glass.cs`, `GlassPopup.cs`, `GlassFrame.cs`, `Plate.cs`, `Motion.cs`, `Menus.cs`, `CardParts.cs`, `DockCard.cs`, `Toggle.cs` | The shared parts: the glass everything is made of, the same for menus and tooltips and for picture frames, the plate under the mouse, all animation, menus, the buttons and lines of cards, the base of the dock's cards, the switch |
| `StartMenu.cs`, `StartApps.cs`, `PhoneCard.cs`, `Enlarger.cs`, `Avatar.cs` | The dock's Start menu: its cards, the installed apps, the phone from Phone Link, the user's picture |
| `TaskbarSound.cs`, `TaskbarWifi.cs`, `TaskbarBattery.cs`, `TaskbarLanguage.cs` with `DockSound.cs`, `DockWifi.cs`, `DockBattery.cs`, `DockLanguage.cs` | Its sound, Wi-Fi and battery panels, the input language, and what they read from Windows |
| `LiquidGlass.cs`, `GpuGlass.cs`, `LiveBackdrop.cs` | The glass, the same on the graphics card, and following what is behind it |
| `WorldClock.cs` | Time in other cities |
| `TrayArea.cs`, `DockSpace.cs`, `WindowsTaskbar.cs`, `WindowsSide.cs` | Receiving notification icons, room for maximized windows, hiding the Windows taskbar and moving it to the dock's side |
| `Settings.cs` | JSON settings |

## Credits

Weather data by [Open-Meteo](https://open-meteo.com/) (CC BY 4.0). IP geolocation by [ipapi.co](https://ipapi.co/) with [ip-api.com](https://ip-api.com/) as a fallback. Design inspired by Samsung One UI; this project isn't affiliated with Samsung.
