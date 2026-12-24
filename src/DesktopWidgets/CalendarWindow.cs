using System;
using System.Collections.Generic;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;

namespace DesktopWidgets;

/// <summary>The time, a month and the time in other cities, opened by clicking a clock.</summary>
internal sealed class CalendarWindow : CardWindow
{
    private const double CellWidth = 40;
    private const double CellHeight = 36;

    private readonly TextBlock _title = new()
    {
        FontSize = 19,
        FontWeight = FontWeights.SemiBold,
        VerticalAlignment = VerticalAlignment.Center,
        HorizontalAlignment = HorizontalAlignment.Center,
        Cursor = Cursors.Hand,
    };
    private readonly UniformGrid _weekdays = new() { Columns = 7, Rows = 1, Height = 28 };
    private readonly UniformGrid _days = new() { Columns = 7, Rows = 6 };
    private DateTime _month = new(DateTime.Today.Year, DateTime.Today.Month, 1);
    private DateTime _today = DateTime.Today;

    private readonly TextBlock _time = new() { FontSize = 38, HorizontalAlignment = HorizontalAlignment.Center };
    private readonly TextBlock _date = new() { FontSize = 14, Opacity = 0.75, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 0, 0, 8) };
    private readonly List<(WorldCity City, TextBlock Time, TextBlock Difference)> _cities = new();
    private readonly DispatcherTimer _timer = new();

    public CalendarWindow(WidgetWindow anchor) : this(anchor, anchor.PillScreenRect, anchor.Config.Scale)
    {
    }

    public CalendarWindow(Window anchor, Func<Native.RECT?> anchorRect, double scale) : base(anchor, anchorRect, scale)
    {
        Title = "Calendar";
        _title.MouseLeftButtonUp += (_, _) =>
        {
            _month = new DateTime(DateTime.Today.Year, DateTime.Today.Month, 1);
            Render();
        };

        var header = new Grid { Height = 40, Margin = new Thickness(0, 0, 0, 4) };
        header.Children.Add(_title);
        header.Children.Add(NavButton("M5,0 L0,5 L5,10", -1, HorizontalAlignment.Left));
        header.Children.Add(NavButton("M0,0 L5,5 L0,10", 1, HorizontalAlignment.Right));

        _days.Width = CellWidth * 7;
        _days.Height = CellHeight * 6;
        var body = new StackPanel { Children = { _time, _date, header, _weekdays, _days } };
        AddCities(body);
        Body = body;
        MouseWheel += (_, e) => ShowMonth(e.Delta > 0 ? -1 : 1);

        Typography.SetNumeralAlignment(_time, FontNumeralAlignment.Tabular); // digits of one width: the time doesn't wobble
        UpdateTimes();
        _timer.Tick += (_, _) => UpdateTimes();
        Closed += (_, _) => _timer.Stop();
    }

    private void AddCities(StackPanel body)
    {
        foreach (var city in SettingsStore.Current.WorldCities)
        {
            if (WorldClock.TimeIn(city, DateTimeOffset.Now) is null)
                continue;
            if (_cities.Count == 0)
            {
                var line = new Rectangle { Height = 1, Opacity = 0.18, Margin = new Thickness(6, 8, 6, 6) };
                line.SetBinding(Shape.FillProperty, new System.Windows.Data.Binding(nameof(Foreground)) { Source = this });
                body.Children.Add(line);
            }
            var time = new TextBlock { FontSize = 20, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(12, 0, 0, 0) };
            Typography.SetNumeralAlignment(time, FontNumeralAlignment.Tabular);
            var difference = new TextBlock { FontSize = 12, Opacity = 0.65 };
            var name = new TextBlock { Text = city.Name, FontSize = 15, TextTrimming = TextTrimming.CharacterEllipsis };
            DockPanel.SetDock(time, Dock.Right);
            body.Children.Add(new DockPanel
            {
                Width = CellWidth * 7 - 12, // a long name is cut off instead of widening the card
                Height = 42,
                Children = { time, new StackPanel { VerticalAlignment = VerticalAlignment.Center, Children = { name, difference } } },
            });
            _cities.Add((city, time, difference));
        }
    }

    private void UpdateTimes()
    {
        var now = DateTimeOffset.Now;
        var culture = Strings.Culture;
        _time.Text = now.ToString("T", culture);
        var date = now.ToString("dddd, " + culture.DateTimeFormat.MonthDayPattern, culture);
        _date.Text = char.ToUpper(date[0], culture) + date[1..];
        foreach (var (city, time, difference) in _cities)
        {
            if (WorldClock.TimeIn(city, now) is not { } there)
                continue;
            time.Text = there.ToString("t", culture);
            difference.Text = WorldClock.Difference(there, now);
        }
        if (now.Date != _today)
        {
            // Midnight: the circle moves on, and the month with it if it was the current one.
            if (_month.Year == _today.Year && _month.Month == _today.Month)
                _month = new DateTime(now.Year, now.Month, 1);
            _today = now.Date;
            Render();
        }
        _timer.Stop();
        _timer.Interval = TimeSpan.FromMilliseconds(1000 - now.Millisecond + 5); // the next full second
        _timer.Start();
    }

    private Border NavButton(string chevron, int months, HorizontalAlignment side)
    {
        var button = new Border
        {
            Width = 36,
            Height = 36,
            CornerRadius = new CornerRadius(18),
            Background = Brushes.Transparent,
            HorizontalAlignment = side,
            Cursor = Cursors.Hand,
            Child = new Path
            {
                Data = Geometry.Parse(chevron),
                StrokeThickness = 1.8,
                StrokeStartLineCap = PenLineCap.Round,
                StrokeEndLineCap = PenLineCap.Round,
                StrokeLineJoin = PenLineJoin.Round,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
            },
        };
        ((Path)button.Child).SetBinding(Shape.StrokeProperty, new System.Windows.Data.Binding(nameof(Foreground)) { Source = this });
        button.MouseEnter += (_, _) => button.Background = new SolidColorBrush(Color.FromArgb(0x26, TextColor.R, TextColor.G, TextColor.B));
        button.MouseLeave += (_, _) => button.Background = Brushes.Transparent;
        button.MouseLeftButtonUp += (_, _) => ShowMonth(months);
        return button;
    }

    private Color TextColor => ((SolidColorBrush)Foreground).Color;

    private void ShowMonth(int delta)
    {
        _month = _month.AddMonths(delta);
        Render();
    }

    protected override void Render()
    {
        var culture = Strings.Culture;
        _title.Text = culture.TextInfo.ToTitleCase(_month.ToString("MMMM yyyy", culture));

        // The first day of the week follows the Windows region, not the UI language.
        var firstDay = CultureInfo.CurrentCulture.DateTimeFormat.FirstDayOfWeek;
        _weekdays.Children.Clear();
        for (var i = 0; i < 7; i++)
        {
            _weekdays.Children.Add(new TextBlock
            {
                Text = culture.TextInfo.ToTitleCase(culture.DateTimeFormat.GetShortestDayName((DayOfWeek)(((int)firstDay + i) % 7))),
                FontSize = 13,
                Opacity = 0.65,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
            });
        }

        var offset = ((int)_month.DayOfWeek - (int)firstDay + 7) % 7;
        var day = _month.AddDays(-offset);
        _days.Children.Clear();
        for (var i = 0; i < 42; i++, day = day.AddDays(1))
            _days.Children.Add(DayCell(day));
    }

    private FrameworkElement DayCell(DateTime day)
    {
        var text = new TextBlock
        {
            Text = day.Day.ToString(CultureInfo.InvariantCulture),
            FontSize = 15,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
        };
        if (day.Month != _month.Month)
            text.Opacity = 0.35;
        if (day != DateTime.Today)
            return text;

        // Today: a filled circle in the text colour, with the number knocked out.
        text.FontWeight = FontWeights.SemiBold;
        text.Foreground = TextColor.R < 128 ? WidgetWindow.LightText : WidgetWindow.DarkText;
        return new Grid
        {
            Children =
            {
                new Ellipse { Width = 32, Height = 32, Fill = Foreground, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center },
                text,
            },
        };
    }
}
