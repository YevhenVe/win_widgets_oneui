using System;
using System.Globalization;

namespace DesktopWidgets;

/// <summary>A city whose time the calendar shows. The zone is kept, so the clock works without the network.</summary>
/// <param name="Id">The geocoder's number of the place, for its name in another language.</param>
/// <param name="TimeZone">IANA name, such as Europe/Kyiv.</param>
public sealed record WorldCity(int Id, string Name, string TimeZone);

/// <summary>A match of the city search, with what tells it from others of the same name.</summary>
public sealed record FoundCity(WorldCity City, string Region);

internal static class WorldClock
{
    public const int MaxCities = 5;

    /// <summary>The time in the city, or null when Windows does not know its zone.</summary>
    public static DateTimeOffset? TimeIn(WorldCity city, DateTimeOffset now) =>
        TimeZoneInfo.TryFindSystemTimeZoneById(city.TimeZone, out var zone) ? TimeZoneInfo.ConvertTime(now, zone) : null;

    /// <summary>"+7 h", with the day when it is another one there: "+7 h, tomorrow".</summary>
    public static string Difference(DateTimeOffset there, DateTimeOffset here)
    {
        var offset = there.Offset - here.Offset;
        var text = Strings.SameTime;
        if (offset != TimeSpan.Zero)
        {
            var size = offset.Duration();
            var hours = ((int)size.TotalHours).ToString(CultureInfo.InvariantCulture) + (size.Minutes == 0 ? "" : ":" + size.Minutes.ToString("00", CultureInfo.InvariantCulture));
            text = Strings.HoursApart((offset < TimeSpan.Zero ? "\u2212" : "+") + hours);
        }
        return there.Date.CompareTo(here.Date) switch
        {
            > 0 => $"{text}, {Strings.Tomorrow}",
            < 0 => $"{text}, {Strings.Yesterday}",
            _ => text,
        };
    }
}
