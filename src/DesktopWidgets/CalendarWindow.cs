using System;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;

namespace DesktopWidgets;

/// <summary>Month view opened by clicking a clock.</summary>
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
        Body = new StackPanel { Children = { header, _weekdays, _days } };
        MouseWheel += (_, e) => ShowMonth(e.Delta > 0 ? -1 : 1);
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
