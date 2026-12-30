using System.Windows;

namespace DesktopWidgets;

internal sealed partial class TaskbarWindow
{
    /// <summary>A card that grows out of a button of the dock: sound, Wi-Fi, battery and the rest. They add only what is on it.</summary>
    private abstract class DockCard : CardWindow
    {
        protected TaskbarWindow Owning { get; }

        protected DockCard(TaskbarWindow dock, FrameworkElement button, string title, Thickness padding) : base(dock, () => dock.ScreenRect(button), 1)
        {
            Owning = dock;
            Title = title;
            FontFamily = dock.FontFamily;
            BodyPadding = padding;
        }
    }
}
