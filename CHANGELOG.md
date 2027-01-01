# Changelog

## 1.7.3 — 2027-01-01

### Changed
- Own taskbar: the phone's background in Start is clearer. Phone Link gives only a tiny picture of it, which is now enlarged once on your PC by a small neural network (Real-ESRGAN) and kept until the phone has another background.

### Fixed
- Own taskbar: with more than one input language, pressing the Windows key again to close Start could open Windows' own Start on top of it.

## 1.7.2 — 2027-01-01

### Fixed
- Own taskbar: a card opened while the notification panel or the quick settings of Windows was open, such as the calendar, stayed on the screen however often you clicked elsewhere, until its button was clicked again. Now it closes like any other.

## 1.7.1 — 2026-12-31

### Fixed
- The cards of the taskbar and the calendar of the clock trembled as they opened: they grew a little too large and crept back, with the thin line around them flickering, and then their shadow appeared all at once. Now they stop at their size, the line stays sharp and the shadow fades in.
- Own taskbar: it leaves its other work, such as looking through the open windows and tidying its memory, until a card has opened or closed, as it already did for Start.

## 1.7.0 — 2026-12-30

### Added
- Own taskbar: the input language, such as ENG or УКР, is shown beside the notification icons. Click it to choose another from the languages set in Windows; ones you add or remove there follow by themselves. With one language only it is not shown, and it can be turned off in the settings.

### Changed
- The animation switch in the settings now says what it does, and does it everywhere: it turns all animations on or off, now also those of the widgets. How high and how smoothly the taskbar's icons rise is in a part of its own below it.

## 1.6.2 — 2026-12-29

### Performance
- Own taskbar: it could keep one processor core fully busy (4 to 5 % in Task Manager on a processor with 20 threads) for as long as it ran, with nothing happening on the screen. The part that listens for the Windows key was asked by Windows to repaint its invisible window, never answered, and was asked again without end. In 1.6.0 and 1.6.1.

## 1.6.1 — 2026-12-28

### Performance
Own taskbar: over a window in which something moves, the dock now takes about a third to a half of the processor time it took in 1.6.0 (measured on one PC: 0.3 to 0.5 % of the processor instead of 1.0 to 1.3 %).
- A tiny change under the dock, such as a blinking cursor, had all of its glass drawn again and cost as much as a video. Now only the part of the glass that has changed is drawn, and nothing when the change can't be seen through it.
- Every new picture in the glass had the whole dock drawn again, with its icons, clock and shadow. The moving picture now has a layer of its own below the dock, and the dock is drawn only when it changes itself.
- The processor was kept busy while it waited for the graphics card. It sleeps meanwhile.

### Fixed
- Own taskbar: now and then maximized windows ended too far from the dock after a start, with an empty strip between them, and stayed that way. The dock now waits until the Windows taskbar has given up its space, and puts a wrong distance right by itself.

## 1.6.0 — 2026-12-28

### New
- Own taskbar: a Start menu of its own, on glass. Your picture and name, a search that filters while you type (also in the wrong keyboard layout), Quick Access and all apps. Sort by your own order, name or date; show a grid or a list in three sizes; drag apps to reorder them or to pin them to the dock. Lock, sign out, sleep, hibernate, shut down and restart are behind the power button. Click your picture for the account settings, right-click it to choose another. It starts with what is pinned to Windows' Start. It opens in the middle of the screen, next to the dock. The Windows key opens it too; the settings can give the key, or the button as well, back to Windows' own.
- Own taskbar: the phone from Phone Link beside the Start menu, with its battery, messages, calls, photos and what is recent. Can be turned off.
- Own taskbar: files dropped on an app's icon open in that app. Hold them there for a moment and its window comes to the front.

### Changed
- Menus, their submenus and tooltips are made of the same glass as the widgets, the dock and its cards, and follow the same settings.
- The Roundness slider now also shapes what is inside the cards and the plates under the dock's icons.
- Own taskbar: it waits for windows to change instead of checking them about seven times a second.

### Fixed
- The thin line around the widgets was missing at smooth corners.
- With liquid glass off, the widgets and the dock showed coarse pixels when the blur was low.
- Tooltips and menus showed up as a blur in the glass under them.

## 1.5.1 — 2026-12-28

### Fixed
- Own taskbar: a pinned window of a program with several accounts or profiles (a work account in Teams, for one) opened the Documents folder. It now opens that account, and has its name and icon, as on the Windows taskbar. Apps pinned before are put right as soon as their window is open.

## 1.5.0 — 2026-12-27

### New
- Own taskbar: window previews. Rest the mouse on an app's icon to see its windows as small live pictures; click one to switch to it, or close it with the cross. A click on an app with several windows shows them at once. Can be turned off.
- Own taskbar: it can lie along the bottom, top, left or right side of the screen, and at the start, middle or end of that side. Set it in the settings, or the side with a right click on the dock. Panels, icons and the room kept for maximized windows follow.
- Own taskbar: maximized windows can cover it. They then get the whole screen, the dock slides away, and it comes back when the mouse rests at its place for a moment. Switch it on with a right click on the dock or in the settings, where the delay can be set too.
- Own taskbar: Start, search and Windows' own panels open on the dock's side, on versions of Windows that can move their taskbar (2026 on). The hidden Windows taskbar moves along and goes back when the dock is turned off.
- Own taskbar: a right click on Start opens the tools Windows has in the menu of its own Start button, in a glass panel.

## 1.4.3 — 2026-12-27

### Fixed
- Own taskbar: the notification icons of some programs (Muse, for one) were missing. They show their icon by its number alone, without naming their window, and the dock did not follow that.

## 1.4.2 — 2026-12-25

### New
- Widgets and the own taskbar follow your monitors. When one is unplugged, they move to the one that is left and fit its size, and everything is back in its place once the monitor returns. Each set of monitors keeps its own arrangement.

### Fixed
- Own taskbar: it could slip below the edge of the screen when the main monitor changed.
- Widgets: a place Windows had moved them to while monitors changed was kept as if you had chosen it.
- Own taskbar: notification icons were blurred. They are now drawn pixel for pixel.
- Own taskbar: the size slider moved the bottom margin too.

## 1.4.1 — 2026-12-25

### Fixed
- Own taskbar: while it was on, some programs crashed at the start (Muse, for one) and others could not show progress or a badge on their taskbar icon. Windows looks for its list of windows on the first taskbar it finds, which was the dock's stand-in without one.
- Own taskbar: questions about the taskbar's position asked from within the dock itself got an empty answer.

## 1.4.0 — 2026-12-24

### New
- Calendar: the time and date on top, and the time in up to five other cities below. The additional clocks set in Windows show up by themselves. New Calendar page in the settings.
- Own taskbar: panels in the style of the calendar instead of those of Windows:
  - Sound: the volume, each program on its own, mute, and which speakers or headphones play.
  - Wi-Fi: on and off, the networks around, connecting with a password.
  - Battery (on laptops): the charge and the time left. The percentage next to the icon can be turned on in the settings.
- The glass of the own taskbar and of the open panels follows what moves behind it up to 60 times a second instead of 3–4. The rate is in the settings under Appearance (20 by default); when nothing moves, nothing is drawn.
- That glass is drawn on the graphics card, which takes most of the load off the processor. Can be turned off; without a suitable card the processor does it, as before.

### Fixed
- Own taskbar: it stayed over full-screen video when the browser had been maximized before.

### Good to know
- Windows shows the Wi-Fi networks around only to programs that may know your location. If the list stays empty, turn on **Let desktop apps access your location** in the Windows privacy settings, or open Windows' own list from the panel. That setting is for all desktop apps.
- While something moves behind the taskbar or a panel, it may be missing from a screenshot or flicker in a screen recording: it hides from capture for the moments it takes its own picture of what is behind it.

## 1.3.1 — 2026-12-23

### Fixed
- Own taskbar: app icons had torn, too bright edges.
- Own taskbar: the calendar and the hidden icons panel opened with a jerk. They now move at the screen's own rate; the frame rate setting is for the icons and the dock.

## 1.3.0 — 2026-12-23

### New
- Settings window: pages on the left, cards on the right, every change applied at once. It has everything the tray menu had, plus scale, text size, short format and lock for each widget. Click the tray icon to open it; a right click now shows a short menu. It follows the Windows light or dark mode and accent color.
- Own taskbar (beta), off by default: a dock in the style of the widgets in place of the Windows taskbar, with the same glass, tint and corners. It has Start, search, Task view, your apps (pinned ones are taken over from Windows; drag to reorder or pin), notification icons, Wi-Fi, quick settings, notifications and the clock with the calendar. Size, bottom margin, buttons, the squircle behind each icon and the hover animation (height, frame rate, on or off) can be set, maximized windows make room for it, and icons can be locked in place. It runs as a separate process, so a fault there leaves the widgets alone; turning it off brings the Windows taskbar back. It is shown on the main monitor only.

### Changed
- About is a page of the settings window.

## 1.2.0 — 2026-12-07

### New
- Updates itself: every 12 hours it looks for a newer release on GitHub and says so with a small card in the corner of the screen (its own window, so it shows up with any taskbar). "Install" on the card, or "Update to …" at the top of the tray menu, downloads the right zip, checks its SHA-256, replaces the files and restarts in a few seconds; settings and extra language files stay. Tray menu → Updates has "Check for updates…" and a switch for the automatic checks. If the folder is not writable (Program Files), it opens the releases page instead.
- The calendar opens like an app in iOS 26: it grows out of the clock on a spring, its corners flowing from the clock's round ends to the card's, with the glass bending along the moving edge, and folds back into the clock when it closes. With Windows animations turned off it opens at once, as before.
- Squircle corners option under Background: superellipse corners, squarer in the middle and easing longer into the edges than circle arcs, for the widgets and the calendar, with liquid glass following the new edge.
- Roundness slider in the tray menu under Background: from a full pill (100 %) down to slightly rounded corners (0 %). The calendar follows it, and liquid glass keeps its bent edge at any setting.

### Changed
- The calendar shows up in screenshots again, while its glass still follows windows moving behind it: it hides from screen capture only for the few milliseconds of its own capture.

## 1.1.1 — 2026-12-06

### Fixed
- With liquid glass on, the widgets kept showing the old wallpaper after it was changed.

## 1.1.0 — 2026-12-06

### New
- Liquid glass: the wallpaper under the widgets bends at their rounded edges like thick glass, with a faint colour fringe. Turn it on in the tray menu under Background; the Refraction slider sets how strongly the edges bend.
- The calendar shows what is behind it, windows included, blurred and with the same liquid glass rim, and follows windows that move behind it. It is left out of screenshots while it is open.

## 1.0.2 — 2026-11-29

### Changed
- About shows Rascal Dev Labs LLC, with a link to rascaldevlabs.com.

### Fixed
- Widgets could still stay on top of all windows while Bambu Studio (or another app with hidden helper windows) was open. The check that keeps them under your windows now looks at the whole list of windows at once, so hidden system windows can no longer mislead it.

## 1.0.1 — 2026-11-16

### Fixed
- Widgets no longer jump above all windows while some apps are open. Apps that keep hidden always-on-top windows (Bambu Studio, for example) made Windows put the widgets on top instead of just above the desktop.
- A newly added widget no longer appears on top of all windows; it goes under your windows right away, like the others.

## 1.0.0 — 2026-11-13

### New
- The app is now called PillsWidgets and has its own icon (a two-tone capsule), shown in the tray, in Explorer and in Task Manager.
- About in the tray menu: version, links to GitHub, releases and the changelog, and data credits.

### Fixed
- A city set by hand keeps working after switching the language. It used to be searched again by name in the new language, where it could be missing or match a different town with a similar name. The city is now looked up once and kept by its location; only its name follows the language.
- The weather icon and text are centred vertically in the widget. Rain, snow and storm icons sat low, and the text sat a little below the middle.
- Use Fahrenheit switches the temperature at once, even when the weather can't be downloaded at that moment. Before, the widget kept the old number if the new download failed.

## 0.8.0 — 2026-11-12

### New
- Languages are files: every `languages\xx.json` next to the exe appears in the Language menu under its own name. English and Ukrainian stay built in. See README for the file format.
- Start with Windows is a submenu with three methods: Startup folder shortcut, registry (Run key) or Task Scheduler. If one doesn't work on your PC, for example because an antivirus blocks it, pick another.

### Changed
- The saved language from earlier versions is kept.

## 0.7.1 — 2026-11-12

### Fixed
- Start with Windows works reliably. It now uses a shortcut in the Startup folder, because Windows sometimes skipped the old registry entry at sign-in. Existing setups switch over automatically on first start.
- After moving or updating the app, Start with Windows points to the copy you run.

## 0.7.0 — 2026-11-07

### New
- Clicking the weather widget opens the Windows Weather app (weather.com if the app is not installed).
- The calendar opens centred under the clock; it only shifts when it would leave the screen.

### Fixed
- Widgets stay visible on Win+D (Show desktop) and go back under your windows when you leave it.
- Clicking the clock or opening a widget menu no longer lifts the widgets above other windows.
- The calendar no longer closes right after opening.
- After an Explorer restart the widgets reattach to the desktop and reopen if Windows closed them.

## 0.6.1 — 2026-11-04

### Fixed
- Widgets no longer close on Alt+F4 after the last open window is closed. Only Remove widget and Exit close them.

## 0.6.0 — 2026-11-04

### New
- The clock shows the full day and month names, capitalized, in English and Ukrainian.
- Text size slider in the clock's right-click menu; text that doesn't fit ends with an ellipsis.
- Short format option in the same menu (Wed, 4 Nov).

## 0.5.0 — 2026-11-04

### New
- Click the clock to open a month calendar in the widget style.
- Tint slider instead of themes: black 50 % – transparent – white 50 %. Widgets are transparent by default.
- Blur amount 0 turns the blur off completely; the separate blur buttons are gone.
- Both sliders move in 1 % steps, and the mouse wheel changes them by one.
- Auto text colour follows the actual background under the widget.
- Menus and the location window follow the Windows light or dark mode.

## 0.4.0 — 2026-10-29

### New
- Dark theme with a translucent dark plate under the widgets.
- Modern rounded menus for the tray and the widgets.
- Text colour can be set manually (dark or white).

### Fixed
- Menu colours after switching the theme.

## 0.3.0 — 2026-10-29

### New
- Language selection: English and Ukrainian, switched live from the tray.
- City names are shown in Ukrainian where a translation exists.

## 0.2.1 — 2026-10-27

### Fixed
- The frosted background was shifted on portrait and square wallpapers.

## 0.2.0 — 2026-10-27

### New
- Blur amount slider.
- Soft widget shadow that can be turned off.
- New wallpapers are picked up in about a second; Refresh background in the tray menu.

## 0.1.0 — 2026-10-26

- First release: One UI-style analog clock and current weather widgets with a frosted wallpaper background, free placement and scaling, light and dark text, tray menu and start with Windows.
