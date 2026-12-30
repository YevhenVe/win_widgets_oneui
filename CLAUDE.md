# CLAUDE.md

This file provides guidance to Claude Code (claude.ai/code) when working with code in this repository.

PillsWidgets: clock and weather "glass pills" on the Windows 11 desktop, plus an optional taskbar of its own (the "dock") with a Start menu. C# / .NET 10 / WPF, one project in `src/DesktopWidgets`, no third-party packages; Windows APIs are called through P/Invoke and COM. The product is PillsWidgets, but the exe, process, namespace and settings folder are all `DesktopWidgets`.

## Commands

Windows with the .NET 10 SDK, from `src\DesktopWidgets` (from WSL, call `dotnet` through `powershell.exe` and use `git.exe`):

```powershell
dotnet build -c Release                 # must stay at 0 warnings
dotnet run -- --preview                 # widgets above all windows, log in %TEMP%\DesktopWidgets.log
dotnet publish -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:DebugType=None -o ..\..\dist\standalone
```

- Only one copy of the app runs at a time; a second one exits at once.
- A build for the user to try goes to `dist\taskbar-beta<N>`, N one above the highest there: `.screens\beta.ps1 <N>` if it exists, else the `publish` line above with that folder. Replace an installed copy only when asked; its `languages` folder wins over the texts built into the exe, so replace that too.
- Don't add `EnableCompressionInSingleFile`: unpacked assemblies nearly double the private memory.
- `tools\measure.ps1 <exe>` prints memory and CPU, but first stops **every** running `DesktopWidgets`, including the one in daily use.
- There is no test project in the repository. If the git-ignored `.screens\` folder exists, it holds local test programs: run `check.ps1` first (builds the app they link to), then `edge.ps1 <mode> [<mode> …]`, e.g. `edge.ps1 start` for the Start menu alone; other modes include `kit card cover look over edge pin space page mem`. They print `ok` / `FAIL` lines and `failures: N`. `space` needs a running dock beside it (`withdock.ps1 space`).

## Architecture

**Two processes from one exe.** The widgets process (`App.OnStartup`) owns the settings, tray icon, updater and widgets. With the dock on, `TaskbarHost` starts the same exe with `--taskbar` (`App.StartTaskbar`), so a fault there cannot take the widgets down.
- Settings go to the dock as JSON lines on its standard input; when that closes, the dock exits.
- In the dock `SettingsStore.ReadOnly` is true: it never writes the settings file. What it changes (pins, tray order, side, Start) goes back as a `DockLists` line on standard output and is saved by `TaskbarHost.Keep`. Something new that can be changed in the dock needs that way back too.

**Windows' own state must always be restored.** While the dock runs, the Windows taskbar is made invisible (`WindowsTaskbar`), set to auto-hide so that the dock can reserve its space as an app bar (`DockSpace`), and moved to the dock's side (`WindowsSide`). Files or marks note what has to be undone, so either process can do it after a crash. Any new change to Windows needs the same.

**Everything visual is a shared component.** Extend these instead of writing a second version of a look, menu or animation:
- `Glass`: the one material of widgets, dock, cards, menus and tips. It alone reads the look settings, and `Glass.SettingsChanged` is the one way a change reaches the screen. `GlassPopup` and `GlassFrame` build on it.
- `Plate`: the highlight under anything that can be pointed at or chosen.
- `Motion`: all animation, its curves, and whether animations are on. `Motion.On` (Windows' setting and the "All animations" switch, `TaskbarAnimation`) counts in both processes; the rise and frame rate settings are for `Motion.Shift` only, that is the dock's icons and its hiding, not for cards.
- `Menus.cs` with `Menus.xaml`: every menu and tooltip.
- `CardWindow`: panels that grow out of what was clicked; large ones, such as Start, slide in instead (`Slides`, in `CardSlide.cs`).
- `DockCard`: the base of every card that grows out of a dock button. Open and close it with `CardWindow.OpenOrClose`; a left click opens a card, menus are for the right click.
- `CardParts`: what cards and the dock are put together from (`Icon`, `IconButton`, `CardButton`, `CardEntry`, `CardLink`, `CardChoice`, `CardLine`, `ForegroundOf`), and `Toggle`. What two panels need goes there, not into both.
- `Shell.Open`: opens Windows' pages, web addresses and programs.
- `Corners` / `ShapeLayer`: round and squircle shapes.

**Where the glass gets its picture.** Over the desktop it is the wallpaper, composed and blurred by `Backdrop` (Windows' own acrylic does not work for these windows). Over other windows `LiveBackdrop` captures the screen on another thread, and `LiquidGlass` bends it on the processor or `GpuGlass` with Direct3D 11 compute shaders; both must give the same picture. The dock's moving picture is shown by `GlassPane`, a separate window right below it, so that WPF does not redraw the whole dock for each frame.

**Widgets.** `WidgetWindow` is the base (glass, drag, scale, staying on the desktop layer); subclasses add only content. `WidgetPlaces` handles monitors that come and go.

**Dock.** `TaskbarWindow` is the dock itself. The `Taskbar*` files are its parts and panels, and the `Dock*` files read sound, Wi-Fi, battery, network and input language from Windows. `TrayArea` receives the notification icons, `WinKey` the Windows key.

## Pitfalls

- **Idle must cost about 0 % CPU.** Rendering is software only on purpose, for memory. Prefer Windows events to polling, stop timers and `CompositionTarget.Rendering` handlers when nothing moves, and measure the CPU of both processes after touching a loop. A thread with its own message loop must dispatch every message: an unanswered `WM_PAINT` once kept a whole core busy.
- The keyboard hook in `WinKey` holds up every key press on the PC, so nothing slow may run in it.
- Sizes mix WPF units and physical pixels, and monitors can differ in scale: check at more than 100 % and with a second monitor.
- Windows tells other programs nothing when the input language changes. `DockLanguage` therefore looks after a modifier key goes up (raw input), when another window comes to the front, and on the dock's one-second tick.
- Settings are saved by a switch's `Click`. UI Automation's `Toggle()` only moves the picture, so a test has to focus it and press Space.
- Programs started from the Claude desktop app's own tools see a private copy of `%LOCALAPPDATA%\DesktopWidgets`. Read the real settings, and start the installed app, through the user's terminal.
- Texts live in `Languages/en.json` and `uk.json` with a property in `Strings.cs`; add every string to both files. The About page is in English on purpose.
- `Autostart` has three methods (shortcut, registry, Task Scheduler), and each stores the exe's path.

## Changes and releases

- User-visible changes go into `CHANGELOG.md` under `## Unreleased`, in plain words for users, not developers. Update the README when a feature changes.
- A release is a commit that raises `<Version>` in the csproj and dates the changelog section, a tag `vX.Y.Z`, and a GitHub release with two archives: `DesktopWidgets-X.Y.Z-win-x64.zip` (self-contained) and `DesktopWidgets-X.Y.Z-win-x64-net10-runtime.zip`. `Updater` finds them by name in the latest release and checks their SHA-256, so keep the names.
