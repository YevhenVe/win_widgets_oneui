using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace DesktopWidgets;

public sealed class WidgetConfig
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Type { get; set; } = "clock";
    public double Left { get; set; }
    public double Top { get; set; }
    public double Scale { get; set; } = 1.0;
    public bool Locked { get; set; }

    // Clock only. Each format keeps its own text size: full names need a smaller one to fit.
    public bool ShortDate { get; set; }
    public double FullDateSize { get; set; } = 18;
    public double ShortDateSize { get; set; } = 27;
}

/// <summary>The typed city as found by the geocoder; reused while <see cref="Query"/> matches the city setting.</summary>
public sealed record CityPlace(string Query, int Id, double Latitude, double Longitude);

/// <summary>
/// Last fetched weather. <see cref="Temperature"/> is in Celsius when <see cref="Celsius"/> is set (0.8.1+);
/// older versions stored it in the unit chosen at the time.
/// </summary>
public sealed record WeatherSnapshot(double Temperature, int Code, bool IsDay, string City, DateTime FetchedAt,
    double Latitude = 0, double Longitude = 0, bool Celsius = false)
{
    /// <summary>The temperature in the unit chosen now, so switching units needs no new download.</summary>
    public double Display(bool fahrenheit) => Celsius && fahrenheit ? Temperature * 9 / 5 + 32 : Temperature;
}

public enum DockEdge { Bottom, Top, Left, Right }

public enum DockAlign { Center, Start, End }

/// <summary>Replaced by <see cref="AppSettings.Tint"/>; only read from old settings files.</summary>
public enum Theme
{
    Auto,
    Light,
    Dark,
}

/// <summary>Manual override of the text colour the theme would pick.</summary>
public enum TextColor
{
    Auto, // follows the brightness of the tinted backdrop
    Dark,
    White,
}

/// <summary>An app pinned to the dock.</summary>
public sealed class DockPin
{
    public string Key { get; set; } = "";
    public string Name { get; set; } = "";
    public string? AppId { get; set; }
    public string? Exe { get; set; }
    public string? Shortcut { get; set; }
    public string? Command { get; set; } // how the app's window says it is started again, e.g. for one of several accounts
    public string? Icon { get; set; }    // and the picture that goes with it
}

/// <summary>How the dock's Start menu orders its apps.</summary>
public enum StartSort
{
    Own,
    Name,
    Date,
}

/// <summary>The dock's own Start menu, see StartMenu.cs.</summary>
public sealed class StartPrefs
{
    public bool On { get; set; } = true; // else the button opens Windows' Start
    public bool WinKey { get; set; } = true; // the Windows key opens it too
    public bool Phone { get; set; } = true; // the phone from Phone Link beside it
    public List<string>? Pins { get; set; } // Quick Access: ids of apps in order; null: not yet taken over from Windows
    public bool AllApps { get; set; }
    public StartSort Sort { get; set; }
    public bool List { get; set; }
    public int Size { get; set; } = 3; // of the icons, 1 .. 3
}

/// <summary>The dock's height and distance from the edge on one size of monitor; null: in proportion to the screen.</summary>
public sealed record DockFit(int? Size = null, int? Margin = null);

public sealed class AppSettings
{
    public List<WidgetConfig> Widgets { get; set; } = new();
    public List<WidgetLayout> WidgetLayouts { get; set; } = new(); // their places on each set of monitors, the latest first
    public string? City { get; set; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public CityPlace? CityPlace { get; set; }
    public bool Fahrenheit { get; set; }
    public List<WorldCity> WorldCities { get; set; } = new(); // their time is under the calendar, see WorldClock.cs
    public bool WindowsClocks { get; set; } = true; // the additional clocks set in Windows too
    public int BlurAmount { get; set; } = 35; // 0 (off, the wallpaper shows as is) .. 100

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public BlurMode? Blur { get; set; }
    public bool WidgetShadow { get; set; } = true;
    public int Tint { get; set; } // -50 (black) .. 0 (none) .. +50 (white), in percent
    public bool LiquidGlass { get; set; } // the wallpaper bent at the pill's rim (LiquidGlass.cs) instead of plain frost
    public int Refraction { get; set; } = 70; // liquid glass bending, 0 .. 100 %
    public int GlassFps { get; set; } = 20; // how often the glass follows what moves behind it, see LiveBackdrop.cs
    public bool GlassOnGpu { get; set; } = true; // see GpuGlass.cs
    public bool SmoothCorners { get; set; } // squircle (superellipse) corners instead of circle arcs, see Corners.cs
    public int Roundness { get; set; } = 100; // corner rounding of the widgets and the calendar: 0 (8 px) .. 100 % (a pill)

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public Theme? Theme { get; set; }
    public TextColor TextColor { get; set; } = TextColor.Auto;
    public bool TaskbarDemo { get; set; } // the demo taskbar (TaskbarWindow.cs), in its own process
    public int? TaskbarSize { get; set; } // the dock's height; null: fitted to the Windows taskbar's space
    public int? TaskbarMargin { get; set; } // from the bottom of the screen; null: centred in that space
    public string? TaskbarScreen { get; set; } // the size of the main monitor those two were set on ("2560x1440", in units)
    public Dictionary<string, DockFit> DockFits { get; set; } = new(); // the same two, set on main monitors of other sizes
    public List<DockPin>? DockPins { get; set; } // the dock's pinned apps in order; null: not yet taken over from Windows
    public List<string>? DockTray { get; set; } // notification icons shown in the dock; null: as Windows has them
    public bool TaskbarReserve { get; set; } = true; // maximized windows end above the dock and follow its size
    public StartPrefs Start { get; set; } = new();
    public bool DockCovered { get; set; } // maximized windows get the dock's place too, see TaskbarCover.cs
    public int DockDelay { get; set; } = 500; // ms the mouse has to rest there for the dock to come back
    public DockEdge DockEdge { get; set; } // the side of the screen it lies along
    public DockAlign DockAlign { get; set; } // its place along that side
    public bool DockPreviews { get; set; } = true; // small live pictures of an app's windows under the mouse, see TaskbarPreview.cs
    public bool DockLocked { get; set; } // icons can't be dragged
    public bool TaskbarAnimation { get; set; } = true; // all of it, in the widgets too; the name is from when it was only the dock's icons
    public int TaskbarLift { get; set; } = 8; // how far they rise, 0 .. TaskbarWindow.MaxLift
    public int TaskbarFps { get; set; } = 60; // of those animations; 0: they jump without moving
    public bool DockSearch { get; set; } = true; // the dock's buttons
    public bool DockTaskView { get; set; } = true;
    public bool DockSound { get; set; } = true;
    public bool DockNetwork { get; set; } = true;
    public bool DockBattery { get; set; } = true; // only with a battery
    public bool DockBatteryPercent { get; set; } // next to its icon
    public bool DockLanguage { get; set; } = true; // only with more than one input language
    public bool DockQuickSettings { get; set; } = true;
    public bool DockNotifications { get; set; } = true;
    public PlateColor PlateColor { get; set; } = PlateColor.White; // the squircle under each dock icon
    public int PlateHue { get; set; } = 210; // PlateColor.Custom, 0 .. 360
    public int PlateLightness { get; set; } = 80; // PlateColor.Custom, 0 (black) .. 100 % (white)
    public int PlateOpacity { get; set; } = 100;
    public bool CheckUpdates { get; set; } = true; // look for a newer GitHub release every 12 hours, see Updater.cs
    public string? NotifiedUpdate { get; set; } // the version the notification area already told about
    public string? Language { get; set; } // language file code (en, uk, …); null: follow the Windows display language
    public WeatherSnapshot? LastWeather { get; set; }
}

public static class SettingsStore
{
    internal static readonly string Dir =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "DesktopWidgets");

    private static readonly string FilePath = Path.Combine(Dir, "settings.json");

    private static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() },
    };

    public static AppSettings Current { get; private set; } = new();

    /// <summary>Raised on every save with the settings as one line of JSON, for the demo taskbar's process.</summary>
    public static event Action<string>? Saved;

    /// <summary>In the demo taskbar's process: settings come from the widgets and are never written.</summary>
    public static bool ReadOnly { get; private set; }

    public static string ToLine() => JsonSerializer.Serialize(Current, LineOptions);

    public static void LoadLine(string json)
    {
        ReadOnly = true;
        Current = JsonSerializer.Deserialize<AppSettings>(json, LineOptions) ?? Current;
    }

    private static readonly JsonSerializerOptions LineOptions = new() { Converters = { new JsonStringEnumConverter() } };

    public static void Load()
    {
        try
        {
            if (File.Exists(FilePath))
            {
                Current = JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(FilePath), Options) ?? new();
                if (Current.Theme == Theme.Dark)
                    Current.Tint = -50; // the old Dark theme's plate
                Current.Theme = null;
                if (Current.Blur == BlurMode.None)
                    Current.BlurAmount = 0;
                Current.Blur = null;
            }
        }
        catch
        {
            Current = new();
        }
    }

    public static void Save()
    {
        if (ReadOnly)
            return;
        Saved?.Invoke(ToLine());
        try
        {
            Directory.CreateDirectory(Dir);
            var tmp = FilePath + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(Current, Options));
            File.Move(tmp, FilePath, overwrite: true);
        }
        catch
        {
            // Settings are best-effort; never crash the widget over them.
        }
    }
}
