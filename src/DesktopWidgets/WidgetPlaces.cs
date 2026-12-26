using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows.Threading;
using Microsoft.Win32;

namespace DesktopWidgets;

/// <summary>Where a widget's pill is: from the corner of its monitor, in units, and its size.</summary>
public sealed record WidgetPlace(int Screen, double Left, double Top, double Scale);

/// <summary>The widgets' places on one set of monitors.</summary>
public sealed class WidgetLayout
{
    public List<ScreenSpot> Screens { get; set; } = new();
    public Dictionary<string, WidgetPlace> Places { get; set; } = new(); // by WidgetConfig.Id
}

/// <summary>
/// Keeps the widgets in place when monitors come and go. Every set of monitors has its own layout, so all is as it was
/// once a monitor is back. For a new set the last layout is carried over: a widget whose monitor is gone moves to the
/// main one, as far from the nearest edges as before and as big, both in proportion to the screen.
/// </summary>
internal sealed class WidgetPlaces : IDisposable
{
    private const int MaxLayouts = 12;
    private const double Gap = 12; // between widgets that would land on each other

    private readonly Func<IReadOnlyList<WidgetWindow>> _widgets;
    private readonly DispatcherTimer _settle = new();
    private int _checks;

    public WidgetPlaces(Func<IReadOnlyList<WidgetWindow>> widgets)
    {
        _widgets = widgets;
        _settle.Tick += (_, _) => Settled();
        SystemEvents.DisplaySettingsChanged += OnDisplayChanged;
    }

    public void Dispose()
    {
        _settle.Stop();
        SystemEvents.DisplaySettingsChanged -= OnDisplayChanged;
    }

    private static List<WidgetLayout> Layouts => SettingsStore.Current.WidgetLayouts;

    private void OnDisplayChanged(object? sender, EventArgs e) => _settle.Dispatcher.InvokeAsync(Schedule);

    /// <summary>Waits for the monitors to settle: Windows reports several steps, and moves windows itself meanwhile.</summary>
    public void Schedule()
    {
        _checks = 0;
        Wait(400);
    }

    private void Wait(int ms)
    {
        _settle.Stop();
        _settle.Interval = TimeSpan.FromMilliseconds(ms);
        _settle.Start();
    }

    private void Settled()
    {
        _settle.Stop();
        if (_widgets().Any(w => w.IsDragged))
        {
            Wait(400);
            return;
        }
        Apply();
        if (++_checks < 3)
            Wait(1500); // Windows moves windows late now and then
    }

    /// <summary>Puts all widgets where they belong on the monitors there are now.</summary>
    public void Apply()
    {
        var screens = Screens.All();
        if (screens.Count == 0)
            return; // all are off for the moment
        var ids = SettingsStore.Current.Widgets.Select(w => w.Id).ToList();
        var layout = Choose(Layouts, screens, ids);
        foreach (var widget in _widgets())
            if (layout.Places.TryGetValue(widget.Config.Id, out var place))
                widget.MoveTo(layout.Screens[place.Screen], place);
            else
                Keep(widget);
        SettingsStore.Save();
    }

    /// <summary>Notes where the user has put a widget, or how big.</summary>
    public void Keep(WidgetWindow widget)
    {
        // Between a change of monitors and Apply the widgets are where Windows has put them.
        if (Layouts.FirstOrDefault() is not { } layout || !Same(layout.Screens, Screens.All()) || widget.PlaceOn(layout.Screens) is not { } place)
            return;
        layout.Places[widget.Config.Id] = place;
    }

    /// <summary>The layout for these monitors, put first in the list: the one they had last, or one made from the latest.</summary>
    internal static WidgetLayout Choose(List<WidgetLayout> layouts, List<ScreenSpot> screens, List<string> ids)
    {
        var latest = layouts.FirstOrDefault();
        var layout = layouts.FirstOrDefault(l => Same(l.Screens, screens)) ?? new WidgetLayout();
        layout.Screens = screens;
        foreach (var gone in layout.Places.Where(p => !ids.Contains(p.Key) || p.Value.Screen < 0 || p.Value.Screen >= screens.Count).Select(p => p.Key).ToList())
            layout.Places.Remove(gone);
        if (latest is not null && latest != layout)
            Carry(latest, layout, ids);
        layouts.Remove(layout);
        layouts.Insert(0, layout);
        if (layouts.Count > MaxLayouts)
            layouts.RemoveRange(MaxLayouts, layouts.Count - MaxLayouts);
        return layout;
    }

    private static bool Same(List<ScreenSpot> a, List<ScreenSpot> b) => a.Count == b.Count && a.Zip(b).All(p => p.First.SamePlace(p.Second));

    private static void Carry(WidgetLayout from, WidgetLayout to, List<string> ids)
    {
        var strangers = new List<(string Id, WidgetPlace Place, int From)>();
        foreach (var id in ids)
        {
            if (to.Places.ContainsKey(id) || !from.Places.TryGetValue(id, out var place) || place.Screen < 0 || place.Screen >= from.Screens.Count)
                continue;
            var old = from.Screens[place.Screen];
            var screen = to.Screens.FindIndex(s => s.Id == old.Id);
            if (screen >= 0)
                to.Places[id] = Fit(place, old, to.Screens[screen], screen);
            else
                strangers.Add((id, Fit(place, old, to.Screens[0], 0), place.Screen));
        }
        // Those that keep each other's company also keep their distances; only the ones already there can be in the way.
        foreach (var group in strangers.GroupBy(s => s.From))
        {
            var there = to.Places.Values.Where(p => p.Screen == 0).ToList();
            foreach (var (id, place, _) in group)
            {
                if (there.TrueForAll(o => !Covers(place, o)))
                {
                    to.Places[id] = place;
                    continue;
                }
                var moved = Free(place, there.Concat(group.Where(g => g.Id != id).Select(g => g.Place)).ToList(), to.Screens[0]);
                to.Places[id] = moved;
                there.Add(moved);
            }
        }
    }

    /// <summary>The same place on another screen: as far from the nearest edges, in proportion.</summary>
    internal static WidgetPlace Fit(WidgetPlace place, ScreenSpot from, ScreenSpot to, int screen)
    {
        var factor = to.FactorFrom(from.Width, from.Height);
        var scale = Math.Round(Math.Clamp(place.Scale * factor, WidgetWindow.MinScale, WidgetWindow.MaxScale), 2);
        return new WidgetPlace(screen,
            Along(place.Left, WidgetWindow.PillWidth * place.Scale, from.Width, WidgetWindow.PillWidth * scale, to.Width),
            Along(place.Top, WidgetWindow.PillHeight * place.Scale, from.Height, WidgetWindow.PillHeight * scale, to.Height), scale);

        double Along(double start, double size, double all, double newSize, double newAll)
        {
            var after = all - start - size;
            var at = start <= after ? start * factor : newAll - newSize - after * factor;
            return Math.Round(Math.Clamp(at, 0, Math.Max(0, newAll - newSize)), 1);
        }
    }

    private static bool Covers(WidgetPlace a, WidgetPlace b) =>
        a.Left < b.Left + WidgetWindow.PillWidth * b.Scale && b.Left < a.Left + WidgetWindow.PillWidth * a.Scale &&
        a.Top < b.Top + WidgetWindow.PillHeight * b.Scale && b.Top < a.Top + WidgetWindow.PillHeight * a.Scale;

    /// <summary>The nearest place below, then above, then beside, that covers none of the others.</summary>
    private static WidgetPlace Free(WidgetPlace place, List<WidgetPlace> others, ScreenSpot screen)
    {
        double w = WidgetWindow.PillWidth * place.Scale, h = WidgetWindow.PillHeight * place.Scale;
        bool Clear(double x, double y) => x >= 0 && y >= 0 && x + w <= screen.Width && y + h <= screen.Height &&
            others.TrueForAll(o => !Covers(place with { Left = x, Top = y }, o));
        var xs = others.SelectMany(o => new[] { o.Left - w - Gap, o.Left + WidgetWindow.PillWidth * o.Scale + Gap }).Prepend(place.Left);
        var ys = others.SelectMany(o => new[] { o.Top + WidgetWindow.PillHeight * o.Scale + Gap, o.Top - h - Gap }).Append(place.Top).ToList();
        foreach (var (x, y) in xs.SelectMany(x => ys.Select(y => (x, y))).OrderBy(p => Math.Abs(p.x - place.Left) * 2 + Math.Abs(p.y - place.Top)))
            if (Clear(x, y))
                return place with { Left = Math.Round(x, 1), Top = Math.Round(y, 1) };
        return place; // the screen is full
    }
}
