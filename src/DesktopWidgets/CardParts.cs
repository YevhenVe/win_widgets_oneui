using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Shapes;

namespace DesktopWidgets;

/// <summary>
/// The parts every card and the dock are put together from. A new panel takes these; what two panels need goes here
/// rather than into both.
/// </summary>
internal static class CardParts
{
    public const double RowHeight = 34;

    public static readonly FontFamily Glyphs = new("Segoe Fluent Icons, Segoe MDL2 Assets");

    /// <summary>A symbol of Windows' icon font.</summary>
    public static TextBlock Icon(string glyph, double size) => new()
    {
        Text = glyph,
        FontFamily = Glyphs,
        FontSize = size,
        HorizontalAlignment = HorizontalAlignment.Center,
        VerticalAlignment = VerticalAlignment.Center,
    };

    /// <summary>A button of the dock with anything on it.</summary>
    public static Plate PlateButton(UIElement content, string? tip, Action click, double width = double.NaN) =>
        new() { Child = content, Width = width, MaxHeight = 42, MinHeight = 34, ToolTip = tip, Click = click };

    /// <summary>A button with a symbol on it.</summary>
    public static Plate IconButton(string glyph, string tip, Action click, double size = 17) => PlateButton(Icon(glyph, size), tip, click, 42);

    /// <summary>Anything in a card that can be clicked.</summary>
    public static Plate CardButton(UIElement content, Action click)
    {
        var button = PlateButton(content, null, click);
        button.MinHeight = 0;
        return button;
    }

    public static TextBlock CardLabel(string text) => new() { Text = text, FontSize = 13, VerticalAlignment = VerticalAlignment.Center };

    /// <summary>A line of a card that closes it and then does its thing.</summary>
    public static Plate CardEntry(CardWindow card, string text, Action run, double height = RowHeight, double indent = 10)
    {
        var label = CardLabel(text);
        label.Margin = new Thickness(indent, 0, 10, 0);
        var entry = CardButton(label, () =>
        {
            card.Dismiss();
            run();
        });
        entry.Height = height;
        return entry;
    }

    /// <summary>A line of a card that opens a page of Windows.</summary>
    public static Plate CardLink(CardWindow card, string text, string uri) => CardEntry(card, text, () => Shell.Open(uri));

    /// <summary>One of several things to choose from in a card, with a check mark on the one in use.</summary>
    public static Plate CardChoice(string text, bool chosen, Action click)
    {
        var check = new TextBlock { Text = chosen ? "\uE73E" : "", FontFamily = Glyphs, FontSize = 13, Width = 28, TextAlignment = TextAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        var name = CardLabel(text);
        name.TextTrimming = TextTrimming.CharacterEllipsis;
        name.FontWeight = chosen ? FontWeights.SemiBold : FontWeights.Normal;
        DockPanel.SetDock(check, Dock.Left);
        var row = CardButton(new DockPanel { Children = { check, name }, Margin = new Thickness(4, 0, 8, 0) }, click);
        row.Height = RowHeight;
        return row;
    }

    /// <summary>The line between two parts of a card.</summary>
    public static Rectangle CardLine(Thickness? margin = null)
    {
        var line = new Rectangle { Height = 1, Opacity = 0.18, Margin = margin ?? new Thickness(4, 7, 4, 7) };
        line.SetBinding(Shape.FillProperty, ForegroundOf(line));
        return line;
    }

    /// <summary>The colour of the text there, which follows what is behind the glass.</summary>
    public static Binding ForegroundOf(DependencyObject element) => new()
    {
        Path = new PropertyPath(TextElement.ForegroundProperty),
        Source = element,
    };
}
