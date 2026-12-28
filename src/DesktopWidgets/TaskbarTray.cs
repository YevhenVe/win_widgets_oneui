using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;

namespace DesktopWidgets;

/// <summary>The dock's notification icons: some in the dock, the rest in a panel above the arrow; dragging moves them.</summary>
internal sealed partial class TaskbarWindow
{
    private readonly TrayArea _area = new();
    private readonly StackPanel _tray = new() { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
    private List<string>? _trayShown = SettingsStore.Current.DockTray; // keys, in order; null: as Windows has them
    private readonly Dictionary<string, bool> _promoted = new();
    private TrayPanel? _panel;
    private DateTime _panelClosed;
    private int _trayPending;
    private (string Key, int Index)? _trayDrag; // the icon being dragged and its place in the dock, -1 outside

    private void StartTray()
    {
        _area.Changed += () =>
        {
            if (System.Threading.Interlocked.Exchange(ref _trayPending, 1) == 0)
                Dispatcher.InvokeAsync(() =>
                {
                    _trayPending = 0;
                    UpdateTray();
                }, DispatcherPriority.Background);
        };
        _area.Start();
    }

    private List<string> ShownKeys(List<TrayItem> items)
    {
        if (_trayShown is not null)
            return _trayShown;
        foreach (var item in items.Where(i => !_promoted.ContainsKey(i.Key)))
            _promoted[item.Key] = item.IsSystem || TrayArea.IsPromoted(item);
        return items.Where(i => _promoted[i.Key]).Select(i => i.Key).Distinct().ToList();
    }

    /// <summary>The icons to show. Sound, network and battery have buttons of their own, so Windows' icons for them would be second ones.</summary>
    private List<TrayItem> TrayItems() =>
        _area.Items().Where(i => !i.IsNetwork && !i.IsSound && !i.IsBattery).ToList();

    private void UpdateTray()
    {
        var items = TrayItems();
        var keys = ShownKeys(items);
        var shown = items.Where(i => keys.Contains(i.Key)).OrderBy(i => keys.IndexOf(i.Key)).ToList();
        if (_trayDrag is { } drag && items.FirstOrDefault(i => i.Key == drag.Key) is { } moving)
        {
            shown.RemoveAll(i => i.Key == drag.Key);
            if (drag.Index >= 0)
                shown.Insert(Math.Min(drag.Index, shown.Count), moving);
        }
        Fill(_tray, shown, 30, _size.ScaleX, _bar);
        _panel?.Fill(items.Where(i => !shown.Contains(i)).ToList());
        Dispatcher.InvokeAsync(NoteTrayPlaces, DispatcherPriority.Loaded);
    }

    private void NoteTrayPlaces()
    {
        _area.Places.Clear();
        if (ScreenRect(_arrow) is { } arrow)
            _area.Places[""] = arrow;
        foreach (var view in _tray.Children.OfType<TrayButton>())
            if (ScreenRect(view) is { } place)
                _area.Places[view.Item.Key] = place;
    }

    /// <summary>Shows the icons in a panel, keeping the views of those that stay.</summary>
    private void Fill(Panel panel, List<TrayItem> items, double cell, double scale, FrameworkElement root)
    {
        var old = panel.Children.OfType<TrayButton>().ToList();
        var views = items.Select(item => old.FirstOrDefault(v => v.Item == item) ?? new TrayButton(this, item, cell, root)).ToList();
        foreach (var view in views)
        {
            view.Refresh(scale, _screen?.Scale ?? 1);
            view.Opacity = _trayDrag?.Key == view.Item.Key ? 0.35 : 1;
        }
        if (views.SequenceEqual(old))
            return;
        panel.Children.Clear();
        views.ForEach(v => panel.Children.Add(v));
    }

    /// <summary>
    /// How many screen pixels wide to draw an icon. Programs make them for 16 units, and any stretching blurs so few
    /// pixels: they are shown as they are, unless that is far from the size wanted.
    /// </summary>
    internal static int IconPixels(int pixels, double scale, double dpi)
    {
        var wanted = 16 * dpi * (Math.Abs(scale - 1) < 0.3 ? 1 : scale);
        return pixels > wanted * 0.7 && pixels < wanted * 1.3 ? pixels : (int)Math.Round(wanted);
    }

    /// <summary>Gives an image element that size; <paramref name="scale"/> is what the element itself is scaled by.</summary>
    private static void SizeIcon(Image image, ImageSource? source, double scale, double dpi)
    {
        image.Source = source;
        if (source is not System.Windows.Media.Imaging.BitmapSource bitmap)
            return;
        var pixels = IconPixels(bitmap.PixelWidth, scale, dpi);
        image.Width = image.Height = pixels / (scale * dpi);
        // The centred dock and its scale leave icons between two pixels: this draws them on whole ones.
        image.SnapsToDevicePixels = true;
        RenderOptions.SetBitmapScalingMode(image, pixels == bitmap.PixelWidth ? BitmapScalingMode.NearestNeighbor : BitmapScalingMode.HighQuality);
    }

    private sealed class TrayButton : Border
    {
        private readonly Image _image;

        public TrayItem Item { get; }

        public TrayButton(TaskbarWindow owner, TrayItem item, double cell, FrameworkElement root)
        {
            Item = item;
            (Width, Height) = (cell, Math.Max(cell, 34));
            CornerRadius = new CornerRadius(9);
            Background = Brushes.Transparent;
            Child = _image = new Image { HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
            MouseEnter += (_, _) => Background = new SolidColorBrush(Color.FromArgb(0x2C, 0x90, 0x90, 0x90));
            MouseLeave += (_, _) => Background = Brushes.Transparent;
            MouseRightButtonUp += (_, e) =>
            {
                e.Handled = true;
                Click(TrayArea.Click.Right);
            };
            Dragging.Attach(this, root, count => Click(count == 2 ? TrayArea.Click.Double : TrayArea.Click.Left),
                () => owner.StartTrayDrag(this), owner.MoveTrayDrag, owner.EndTrayDrag);
        }

        private void Click(TrayArea.Click click)
        {
            if (!Item.IsSystem)
                TrayArea.Send(Item, click);
            else if (click != TrayArea.Click.Double)
                Keys(VK_LWIN, 'A');
        }

        public void Refresh(double scale, double dpi)
        {
            SizeIcon(_image, Item.Icon, scale, dpi);
            ToolTip = Item.Tip.Length > 0 ? Item.Tip : null;
        }
    }

    // Dragging

    private Window? _ghost;

    private void StartTrayDrag(TrayButton button)
    {
        _trayShown = ShownKeys(_area.Items()).ToList();
        _trayDrag = (button.Item.Key, _trayShown.IndexOf(button.Item.Key));
        var picture = new Image { HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        SizeIcon(picture, button.Item.Icon, 1, _screen?.Scale ?? 1);
        _ghost = new Window
        {
            WindowStyle = WindowStyle.None,
            AllowsTransparency = true,
            Background = Brushes.Transparent,
            ShowInTaskbar = false,
            ShowActivated = false,
            Topmost = true,
            IsHitTestVisible = false,
            ResizeMode = ResizeMode.NoResize,
            Width = 28,
            Height = 28,
            Content = picture,
        };
        MoveTrayDrag();
        _ghost.Show();
        Native.SetToolWindow(new WindowInteropHelper(_ghost).Handle);
        UpdateTray();
    }

    private void MoveTrayDrag()
    {
        if (_trayDrag is not { } drag || _ghost is null || ScreenRect(_dock) is not { } dock)
            return;
        GetCursorPos(out var mouse);
        var dpi = VisualTreeHelper.GetDpi(this).DpiScaleX;
        (_ghost.Left, _ghost.Top) = (mouse.X / dpi - 14, mouse.Y / dpi - 14);
        var index = -1;
        if (OverDock(dock, mouse.X, mouse.Y))
            index = _tray.Children.OfType<TrayButton>().Count(v => v.Item.Key != drag.Key && ScreenRect(v) is { } r && (Upright ? mouse.Y > (r.Top + r.Bottom) / 2 : mouse.X > (r.Left + r.Right) / 2));
        if (index == drag.Index)
            return;
        _trayDrag = (drag.Key, index);
        UpdateTray();
    }

    /// <summary>Whether a point is on the dock, or between it and its side of the screen.</summary>
    private bool OverDock(Native.RECT dock, int x, int y) => _edge switch
    {
        DockEdge.Left => x <= dock.Right + 6 && y >= dock.Top && y <= dock.Bottom,
        DockEdge.Right => x >= dock.Left - 6 && y >= dock.Top && y <= dock.Bottom,
        DockEdge.Top => y <= dock.Bottom + 6 && x >= dock.Left && x <= dock.Right,
        _ => y >= dock.Top - 6 && x >= dock.Left && x <= dock.Right,
    };

    private void EndTrayDrag()
    {
        _ghost?.Close();
        _ghost = null;
        if (_trayDrag is not { } drag)
            return;
        _trayDrag = null;
        // The index counts the icons that are there now; those of programs not running keep their places around them.
        var present = TrayItems().Select(i => i.Key).ToHashSet();
        _trayShown!.Remove(drag.Key);
        if (drag.Index >= 0)
        {
            var next = _trayShown.Where(present.Contains).ElementAtOrDefault(drag.Index);
            _trayShown.Insert(next is null ? _trayShown.Count : _trayShown.IndexOf(next), drag.Key);
        }
        UpdateTray();
        SaveLists();
    }

    // The panel

    /// <summary>Windows' own panel, for the few programs that don't send their icons again when the dock starts.</summary>
    private void OpenWindowsIcons()
    {
        if (ScreenRect(_arrow) is not { } arrow || ScreenRect(_dock) is not { } dock)
            return;
        if (Upright)
            (arrow.Left, arrow.Right) = (dock.Left, dock.Right);
        else
            (arrow.Top, arrow.Bottom) = (dock.Top, dock.Bottom);
        WindowsTaskbar.ToggleHiddenIcons(arrow, (int)(8 * VisualTreeHelper.GetDpi(this).DpiScaleX), _edge);
    }

    private void ToggleTrayPanel()
    {
        if (_panel is not null)
        {
            _panel.Dismiss();
            return;
        }
        if (DateTime.UtcNow - _panelClosed < TimeSpan.FromMilliseconds(250))
            return; // this very click has just closed it
        _panel = new TrayPanel(this);
        _panel.Closed += (_, _) =>
        {
            (_panel, _panelClosed) = (null, DateTime.UtcNow);
            MemoryTrim.Schedule();
        };
        UpdateTray();
        _panel.Show();
        if (!_panel.Activate())
            Native.SetForegroundWindow(new WindowInteropHelper(_panel).Handle);
    }

    private sealed class TrayPanel : CardWindow
    {
        private const double CellSize = 40;
        private const int Columns = 6;
        private readonly TaskbarWindow _owner;
        private readonly WrapPanel _icons = new() { MaxWidth = Columns * CellSize, Margin = new Thickness(0, 0, 0, 8), HorizontalAlignment = HorizontalAlignment.Center };

        public TrayPanel(TaskbarWindow owner) : base(owner, () => owner.ScreenRect(owner._arrow), 1)
        {
            _owner = owner;
            Title = "Hidden icons";
            FontFamily = owner.FontFamily;
            BodyPadding = new Thickness(12);
            Body = new StackPanel
            {
                MinWidth = 180,
                Children =
                {
                    _icons,
                    new TextBlock { Text = SettingsStore.Current.DockLocked ? Strings.TrayHintLocked : Strings.TrayHint, FontSize = 11.5, Opacity = 0.75, TextWrapping = TextWrapping.Wrap, MaxWidth = 220, TextAlignment = TextAlignment.Center },
                },
            };
        }

        // Dragging an icon to the dock takes the focus away.
        protected override bool StaysOpen => _owner._trayDrag is not null;

        public void Fill(List<TrayItem> items)
        {
            _owner.Fill(_icons, items, CellSize, 1, (FrameworkElement)Content);
            // Icons in the dock move the arrow, even when the panel keeps its size.
            Dispatcher.InvokeAsync(Reposition, DispatcherPriority.Loaded);
        }
    }
}

/// <summary>Tells a click from a drag; with the dock's icons locked there are only clicks. The root of the window takes the mouse, as the element itself may move about in it.</summary>
internal static class Dragging
{
    [StructLayout(LayoutKind.Sequential)]
    private struct POINT
    {
        public int X, Y;
    }

    [DllImport("user32.dll")]
    private static extern bool GetCursorPos(out POINT point);

    public static void Attach(FrameworkElement element, FrameworkElement root, Action<int> click, Action start, Action move, Action end)
    {
        element.MouseLeftButtonDown += (_, down) =>
        {
            down.Handled = true;
            var count = down.ClickCount;
            var (dragging, done) = (false, false);
            GetCursorPos(out var from);

            void Finish(bool released)
            {
                if (done)
                    return;
                done = true;
                root.PreviewMouseMove -= Move;
                root.PreviewMouseLeftButtonUp -= Up;
                root.LostMouseCapture -= Lost;
                root.ReleaseMouseCapture();
                if (dragging)
                    end();
                else if (released && new Rect(element.RenderSize).Contains(Mouse.GetPosition(element)))
                    click(count);
            }

            void Move(object sender, MouseEventArgs e)
            {
                GetCursorPos(out var now);
                if (!dragging)
                {
                    if (SettingsStore.Current.DockLocked || Math.Abs(now.X - from.X) < 6 && Math.Abs(now.Y - from.Y) < 6)
                        return;
                    dragging = true;
                    start();
                }
                move();
            }

            void Up(object sender, MouseButtonEventArgs e)
            {
                e.Handled = true;
                Finish(true);
            }

            void Lost(object sender, MouseEventArgs e)
            {
                if (Mouse.Captured != root)
                    Finish(false);
            }

            if (!Mouse.Capture(root, CaptureMode.SubTree))
                return;
            root.PreviewMouseMove += Move;
            root.PreviewMouseLeftButtonUp += Up;
            root.LostMouseCapture += Lost;
        };
    }
}
