using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Interop;

namespace DesktopWidgets;

/// <summary>How every menu of the program is made and opened; what they look like is in Menus.xaml.</summary>
internal static class Menus
{
    /// <summary>A menu at the mouse, or at that element.</summary>
    public static ContextMenu New(Action<ContextMenu> fill, UIElement? at = null, PlacementMode where = PlacementMode.MousePoint)
    {
        var menu = new ContextMenu { PlacementTarget = at, Placement = where };
        fill(menu);
        return menu;
    }

    public static void Open(ContextMenu menu)
    {
        menu.IsOpen = true;
        // Without foreground the menu would not close when clicking elsewhere. One that belongs to an open card has it.
        if (menu.PlacementTarget is null && PresentationSource.FromVisual(menu) is HwndSource popup)
            Native.SetForegroundWindow(popup.Handle);
    }

    public static void Item(ItemsControl menu, string text, Action click, bool isChecked = false)
    {
        // A TextBlock, as an underscore in a plain header would become an access key.
        var item = new MenuItem { Header = new TextBlock { Text = text }, IsChecked = isChecked };
        item.Click += (_, _) => click();
        menu.Items.Add(item);
    }
}
