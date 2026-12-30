using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text.Json;

namespace DesktopWidgets;

/// <summary>A language the tray menu can offer: its file code (en, uk, …) and its name in that language.</summary>
public sealed record LanguageInfo(string Code, string Name);

/// <summary>
/// UI text from language files. English and Ukrainian are built in; any <c>languages\xx.json</c> next to the
/// exe adds a language or replaces a built-in one. A missing string falls back to English.
/// </summary>
public static class Strings
{
    private const string Fallback = "en";
    private static readonly string[] BuiltIn = { "en", "uk" };
    private static readonly string Folder = Path.Combine(AppContext.BaseDirectory, "languages");
    private static readonly JsonDocumentOptions JsonOptions = new() { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip };
    private static readonly object Gate = new();
    private static readonly Dictionary<string, Pack?> Packs = new(StringComparer.OrdinalIgnoreCase);
    private static List<LanguageInfo>? _available;

    private sealed record Pack(string Name, CultureInfo Culture, Dictionary<string, string> Text);

    /// <summary>Built-in languages first, then the ones found in the languages folder, by name. Read again by <see cref="Rescan"/>.</summary>
    public static IReadOnlyList<LanguageInfo> Available
    {
        get
        {
            lock (Gate)
            {
                if (_available is null)
                {
                    var files = Directory.Exists(Folder)
                        ? Directory.GetFiles(Folder, "*.json").Select(f => Path.GetFileNameWithoutExtension(f).ToLowerInvariant())
                        : Enumerable.Empty<string>();
                    var extra = files.Except(BuiltIn).Select(Info).OfType<LanguageInfo>()
                        .OrderBy(l => l.Name, StringComparer.CurrentCultureIgnoreCase);
                    _available = BuiltIn.Select(Info).OfType<LanguageInfo>().Concat(extra).ToList();
                }
                return _available;
            }
        }
    }

    private static LanguageInfo? Info(string code) => Load(code) is { } pack ? new LanguageInfo(code, pack.Name) : null;

    /// <summary>Forgets loaded files, so languages added or edited while the app runs show up in the menu.</summary>
    public static void Rescan()
    {
        lock (Gate)
        {
            Packs.Clear();
            _available = null;
        }
    }

    /// <summary>
    /// The saved language when its file exists, else the Windows display language when there is a file for it, else English.
    /// Settings from 0.7.x and older stored names (English, Ukrainian), which map to the new codes.
    /// </summary>
    public static string CurrentCode
    {
        get
        {
            var saved = SettingsStore.Current.Language switch
            {
                "English" => "en",
                "Ukrainian" => "uk",
                "Kharkiv" => "ru",
                var code => code,
            };
            if (saved is not null && Load(saved) is not null)
                return saved.ToLowerInvariant();
            var windows = CultureInfo.CurrentUICulture.TwoLetterISOLanguageName;
            return Load(windows) is not null ? windows : Fallback;
        }
    }

    /// <summary>Culture for dates and numbers, so the clock's day and month match the menus.</summary>
    public static CultureInfo Culture => Load(CurrentCode)?.Culture ?? CultureInfo.GetCultureInfo("en-US");

    /// <summary>Language code for the geocoding API (city names).</summary>
    public static string Code => Culture.TwoLetterISOLanguageName;

    private static Pack? Load(string code)
    {
        lock (Gate)
        {
            if (Packs.TryGetValue(code, out var cached))
                return cached;
            var pack = Parse(ReadFile(code));
            Packs[code] = pack;
            return pack;
        }
    }

    /// <summary>The languages folder wins over the built-in copy, so a built-in language can be corrected without a new build.</summary>
    private static string? ReadFile(string code)
    {
        if (code.Length == 0 || code.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
            return null;
        try
        {
            var path = Path.Combine(Folder, code + ".json");
            if (File.Exists(path))
                return File.ReadAllText(path);
        }
        catch (Exception)
        {
            // Unreadable file: use the built-in copy, if any.
        }
        using var stream = typeof(Strings).Assembly.GetManifestResourceStream($"lang.{code.ToLowerInvariant()}.json");
        return stream is null ? null : new StreamReader(stream).ReadToEnd();
    }

    private static Pack? Parse(string? json)
    {
        if (json is null)
            return null;
        try
        {
            using var doc = JsonDocument.Parse(json, JsonOptions);
            var root = doc.RootElement;
            var name = root.TryGetProperty("name", out var n) ? n.GetString() : null;
            if (string.IsNullOrWhiteSpace(name))
                return null;
            CultureInfo culture;
            try
            {
                culture = CultureInfo.GetCultureInfo(root.TryGetProperty("culture", out var c) ? c.GetString() ?? "en-US" : "en-US");
            }
            catch (CultureNotFoundException)
            {
                culture = CultureInfo.GetCultureInfo("en-US");
            }
            var text = new Dictionary<string, string>();
            if (root.TryGetProperty("strings", out var strings) && strings.ValueKind == JsonValueKind.Object)
            {
                foreach (var p in strings.EnumerateObject())
                {
                    if (p.Value.ValueKind == JsonValueKind.String)
                        text[p.Name] = p.Value.GetString()!;
                }
            }
            return new Pack(name.Trim(), culture, text);
        }
        catch (JsonException)
        {
            return null; // a broken file is skipped rather than breaking the menu
        }
    }

    /// <summary>The string in the current language, else English, else the key itself.</summary>
    private static string S([CallerMemberName] string key = "")
    {
        if (Load(CurrentCode)?.Text.TryGetValue(key, out var text) == true)
            return text;
        return Load(Fallback)?.Text.TryGetValue(key, out var english) == true ? english : key;
    }

    /// <summary>A string with {0}, {1}… filled in; a translation with a broken placeholder falls back to English.</summary>
    private static string F(string key, params object[] values)
    {
        try
        {
            return string.Format(Culture, S(key), values);
        }
        catch (FormatException)
        {
            var english = Load(Fallback)?.Text.GetValueOrDefault(key) ?? key;
            try
            {
                return string.Format(Culture, english, values);
            }
            catch (FormatException)
            {
                return english;
            }
        }
    }

    // Tray menu
    public static string AddClock => S();
    public static string AddWeather => S();
    public static string Background => S();
    public static string BlurAmount(int percent) => percent == 0 ? S("BlurOff") : F("BlurAmount", percent);
    public static string RefreshBackground => S();
    public static string WidgetShadow => S();
    public static string Tint(int percent) => percent switch
    {
        0 => S("TintNone"),
        < 0 => F("TintBlack", -percent),
        _ => F("TintWhite", percent),
    };
    public static string Roundness(int percent) => F("Roundness", percent);
    public static string SmoothCorners => S();
    public static string LiquidGlass => S();
    public static string Refraction(int percent) => F("Refraction", percent);
    public static string TextColorHeader => S();
    public static string TextAuto => S();
    public static string TextDark => S();
    public static string TextWhite => S();
    public static string LanguageMenu => S();
    public static string WeatherLocationMenu => S();
    public static string UseFahrenheit => S();
    public static string StartWithWindows => S();
    public static string AutostartOff => S();
    public static string AutostartShortcut => S();
    public static string AutostartRegistry => S();
    public static string AutostartTask => S();
    public static string Exit => S();
    public static string UpdatesMenu => S();
    public static string CheckForUpdates => S();
    public static string CheckAutomatically => S();
    public static string UpdateTo(string version) => F("UpdateTo", version);

    // Settings window
    public static string SettingsMenu => S();
    public static string PageGeneral => S();
    public static string PageWidgets => S();
    public static string PageAppearance => S();
    public static string PageWeather => S();
    public static string PageTaskbar => S();
    public static string LanguageHint => S();
    public static string AutostartHint => S();
    public static string CheckAutomaticallyHint => S();
    public static string AddWidgetTitle => S();
    public static string AddWidgetHint => S();
    public static string ClockName => S();
    public static string ScaleName => S();
    public static string ShortDateHint => S();
    public static string LockPositionHint => S();
    public static string RemoveButton => S();
    public static string BlurHint => S();
    public static string TintHint => S();
    public static string LiquidGlassHint => S();
    public static string RefreshBackgroundHint => S();
    public static string RefreshButton => S();
    public static string ShapeHeader => S();
    public static string RoundnessHint => S();
    public static string SmoothCornersHint => S();
    public static string TextColorHint => S();
    public static string CityHint => S();
    public static string CityNow(string city) => F("CityNow", city);
    public static string SaveButton => S();
    public static string TaskbarOnHint => S();
    public static string SizeHeader => S();
    public static string TaskbarReserveHint => S();
    public static string PlateCustomHint => S();
    public static string TaskManager => S();
    public static string DockLocked => S();
    public static string DockLockedHint => S();
    public static string TrayHintLocked => S();
    public static string TaskbarAnimation => S();
    public static string TaskbarAnimationHint => S();
    public static string AnimationAll => S();
    public static string IconAnimationHeader => S();
    public static string DockButtonsHeader => S();
    public static string DockSound => S();
    public static string NetworkWiFi => S();
    public static string NetworkWired => S();
    public static string NetworkNone => S();
    public static string TaskbarLift(int value) => F("TaskbarLift", value);
    public static string TaskbarLiftHint => S();
    public static string TaskbarFps(int value) => F("TaskbarFps", value);
    public static string TaskbarFpsHint => S();

    // Demo taskbar
    public static string TaskbarDemo => S();
    public static string TaskbarTurnOff => S();
    public static string TaskbarOn => S();
    public static string TaskbarSize(int value) => F("TaskbarSize", value);
    public static string TaskbarMargin(int value) => F("TaskbarMargin", value);
    public static string DockEdge => S();
    public static string EdgeBottom => S();
    public static string EdgeTop => S();
    public static string EdgeLeft => S();
    public static string EdgeRight => S();
    public static string DockAlign => S();
    public static string AlignStart => S();
    public static string AlignCenter => S();
    public static string AlignEnd => S();
    public static string DockPreviews => S();
    public static string DockPreviewsHint => S();
    public static string StartApps => S();
    public static string StartMobility => S();
    public static string StartPower => S();
    public static string StartEvents => S();
    public static string StartSystem => S();
    public static string StartDevices => S();
    public static string StartNetwork => S();
    public static string StartDisks => S();
    public static string StartComputer => S();
    public static string StartTerminal => S();
    public static string StartTerminalAdmin => S();
    public static string StartSettings => S();
    public static string StartExplorer => S();
    public static string StartRun => S();
    public static string StartShutDown => S();
    public static string StartDesktop => S();
    public static string PowerSignOut => S();
    public static string PowerSleep => S();
    public static string PowerHibernate => S();
    public static string PowerShutDown => S();
    public static string PowerRestart => S();
    public static string TaskbarPin => S();
    public static string TaskbarUnpin => S();
    public static string TrayHint => S();
    public static string TrayWindows => S();
    public static string StartSearch => S();
    public static string StartQuick => S();
    public static string StartAll => S();
    public static string SortOwn => S();
    public static string SortName => S();
    public static string SortDate => S();
    public static string ViewGrid => S();
    public static string ViewList => S();
    public static string SizeSmall => S();
    public static string SizeMedium => S();
    public static string SizeLarge => S();
    public static string StartFiles => S();
    public static string StartReading => S();
    public static string StartEmpty => S();
    public static string StartOpen => S();
    public static string StartAdmin => S();
    public static string QuickAdd => S();
    public static string QuickRemove => S();
    public static string StartPowerMenu => S();
    public static string PowerLock => S();
    public static string AvatarTip => S();
    public static string AvatarChoose => S();
    public static string AvatarReset => S();
    public static string AvatarFiles => S();
    public static string PhoneMore => S();
    public static string PhoneHide => S();
    public static string StartOwn => S();
    public static string StartOwnHint => S();
    public static string StartWinKey => S();
    public static string StartWinKeyHint => S();
    public static string StartPhone => S();
    public static string StartPhoneHint => S();
    public static string DockCovered => S();
    public static string DockCoveredHint => S();
    public static string DockDelay(int value) => F("DockDelay", value);
    public static string TaskbarReserve => S();
    public static string PlateHeader => S();
    public static string PlateOff => S();
    public static string PlateWhite => S();
    public static string PlateDark => S();
    public static string PlateAccent => S();
    public static string PlateIcon => S();
    public static string PlateCustom => S();
    public static string PlateHue(int value) => F("PlateHue", value);
    public static string PlateLightness(int value) => F("PlateLightness", value);
    public static string PlateOpacity(int value) => F("PlateOpacity", value);
    public static string TaskbarTray => S();
    public static string TaskbarSettings => S();
    public static string TaskbarStart => S();
    public static string TaskbarSearch => S();
    public static string TaskbarTaskView => S();
    public static string TaskbarQuickSettings => S();
    public static string TaskbarNotifications => S();
    public static string TaskbarClose => S();
    public static string TaskbarCloseAll => S();

    // Updates
    public static string UpdateAvailableTitle(string version) => F("UpdateAvailableTitle", version);
    public static string UpdateNoticeText => S();
    public static string UpdateInstall => S();
    public static string UpdateLater => S();
    public static string UpToDate(string version) => F("UpToDate", version);
    public static string UpdateCheckError(string error) => F("UpdateCheckError", error);
    public static string UpdateError(string error) => F("UpdateError", error);
    public static string UpdateNoAccess(string folder) => F("UpdateNoAccess", folder);
    public static string UpdateDownloading(string version) => F("UpdateDownloading", version);
    public static string InstallUpdatePrompt(string version, string notes) => F("InstallUpdatePrompt", version, notes);

    // Widget menu
    public static string RefreshWeather => S();
    public static string SetLocation => S();
    public static string Scale(double scale) => F("Scale", scale.ToString("P0", Culture));
    public static string ShortDate => S();
    public static string DateTextSize(int size) => F("DateTextSize", size);
    public static string LockPosition => S();
    public static string RemoveWidget => S();

    // Location dialog
    public static string WeatherLocationTitle => S();
    public static string CityPrompt => S();
    public static string AutoIp => S();

    // Calendar and its cities
    public static string PageCalendar => S();
    public static string WorldClockHeader => S();
    public static string AddCity => S();
    public static string AddCityHint => S();
    public static string CitiesFull(int most) => F("CitiesFull", most);
    public static string SearchButton => S();
    public static string AddButton => S();
    public static string MoveUp => S();
    public static string MoveDown => S();
    public static string CitySearchError(string error) => F("CitySearchError", error);
    public static string SameTime => S();
    public static string HoursApart(string hours) => F("HoursApart", hours);
    public static string Tomorrow => S();
    public static string Yesterday => S();

    public static string WindowsClocks => S();
    public static string WindowsClocksSet => S();
    public static string WindowsClocksNone => S();
    public static string ChangeButton => S();

    // Sound panel
    public static string SoundMuted => S();
    public static string SoundMute => S();
    public static string SoundNone => S();
    public static string SoundSystem => S();
    public static string SoundSettings => S();

    // Input language
    public static string DockLanguage => S();
    public static string DockLanguageHint => S();
    public static string LanguageSettings => S();

    // Battery panel
    public static string DockBatteryPercent => S();
    public static string DockBatteryPercentHint => S();
    public static string DockBattery => S();
    public static string DockBatteryHint => S();
    public static string BatteryCharging => S();
    public static string BatteryFull => S();
    public static string BatteryPluggedIn => S();
    public static string BatteryOn => S();
    public static string BatteryLeftHours(int hours, int minutes) => F("BatteryLeftHours", hours, minutes);
    public static string BatteryLeftMinutes(int minutes) => F("BatteryLeftMinutes", minutes);
    public static string BatterySaver => S();
    public static string BatterySettings => S();

    // Wi-Fi panel
    public static string WifiNoAnswer => S();
    public static string WifiOff => S();
    public static string WifiBlocked => S();
    public static string WifiDenied => S();
    public static string WifiAllow => S();
    public static string WifiWindowsList => S();
    public static string WifiSearching => S();
    public static string WifiSettings => S();
    public static string WifiPassword => S();
    public static string WifiConnect => S();
    public static string WifiDisconnect => S();
    public static string WifiConnecting => S();
    public static string WifiConnected => S();
    public static string WifiSaved => S();
    public static string WifiOpen => S();
    public static string WifiFailed => S();
    public static string WifiFailedPassword => S();

    // Live glass
    public static string GlassFps(int value) => F("GlassFps", value);
    public static string GlassFpsHint => S();
    public static string GlassOnGpu => S();
    public static string GlassOnGpuHint => S();

    // Weather widget
    public static string Loading => S();
    public static string NoData => S();
    public static string Updated(DateTime time) => F("Updated", time.ToString("t", Culture));
    public static string UpdateFailed(string error) => F("UpdateFailed", error);
    public static string CityNotFound(string city) => F("CityNotFound", city);
}
