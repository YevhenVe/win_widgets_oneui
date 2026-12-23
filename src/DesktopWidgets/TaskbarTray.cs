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

    /// <summary>The icons to show. The network has a button of its own, so Windows' icon for it would be a second one.</summary>
    private List<TrayItem> TrayItems() =>
        _area.Items().Where(i => !i.IsNetwork && (!i.IsSound || SettingsStore.Current.DockSound)).ToList();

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
        Fill(_tray, shown, 30, 18, _bar);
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
    private void Fill(Panel panel, List<TrayItem> items, double cell, double icon, FrameworkElement root)
    {
        var old = panel.Children.OfType<TrayButton>().ToList();
        var views = items.Select(item => old.FirstOrDefault(v => v.Item == item) ?? new TrayButton(this, item, cell, icon, root)).ToList();
        foreach (var view in views)
        {
            view.Refresh();
            view.Opacity = _trayDrag?.Key == view.Item.Key ? 0.35 : 1;
        }
        if (views.SequenceEqual(old))
            return;
        panel.Children.Clear();
        views.ForEach(v => panel.Children.Add(v));
    }

    private sealed class TrayButton : Border
    {
        private readonly Image _image;

        public TrayItem Item { get; }

        public TrayButton(TaskbarWindow owner, TrayItem item, double cell, double icon, FrameworkElement root)
        {
            Item = item;
            (Width, Height) = (cell, Math.Max(cell, 34));
            CornerRadius = new CornerRadius(9);
            Background = Brushes.Transparent;
            Child = _image = new Image { Width = icon, Height = icon, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
            RenderOptions.SetBitmapScalingMode(_image, BitmapScalingMode.HighQuality);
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

        public void Refresh()
        {
            _image.Source = Item.Icon;
            ToolTip = Item.Tip.Length > 0 ? Item.Tip : null;
        }
    }

    // Dragging

    private Window? _ghost;

    private void StartTrayDrag(TrayButton button)
    {
        _trayShown = ShownKeys(_area.Items()).ToList();
        _trayDrag = (button.Item.Key, _trayShown.IndexOf(button.Item.Key));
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
            Content = new Image { Source = button.Item.Icon },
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
        if (mouse.Y >= dock.Top - 6 && mouse.X >= dock.Left && mouse.X <= dock.Right)
            index = _tray.Children.OfType<TrayButton>().Count(v => v.Item.Key != drag.Key && ScreenRect(v) is { } r && mouse.X > (r.Left + r.Right) / 2);
        if (index == drag.Index)
            return;
        _trayDrag = (drag.Key, index);
        UpdateTray();
    }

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
        arrow.Top = dock.Top;
        WindowsTaskbar.ToggleHiddenIcons(arrow, (int)(8 * VisualTreeHelper.GetDpi(this).DpiScaleX));
    }

    private void ToggleTrayPanel()
    {
        if (_panel is not null)
        {
            _panel.Close();
            return;
        }
        if (DateTime.UtcNow - _panelClosed < TimeSpan.FromMilliseconds(250))
            return; // this very click has just closed it
        _panel = new TrayPanel(this);
        _panel.Closed += (_, _) => (_panel, _panelClosed) = (null, DateTime.UtcNow);
        UpdateTray();
        _panel.Open();
    }

    private sealed class TrayPanel : Window
    {
        private const double Room = 20, CellSize = 40;
        private const int Columns = 6;
        private readonly TaskbarWindow _owner;
        private readonly GlassPill _glass = new(HorizontalAlignment.Center) { VerticalAlignment = VerticalAlignment.Center, MinWidth = 180, MinHeight = 60 };
        private readonly WrapPanel _icons = new() { MaxWidth = Columns * CellSize, Margin = new Thickness(0, 9, 0, 9) };
        private readonly TextBlock _hint = new() { Text = Strings.TrayHint, FontSize = 11.5, Opacity = 0.75, TextWrapping = TextWrapping.Wrap, MaxWidth = 220, TextAlignment = TextAlignment.Center, Margin = new Thickness(6, 8, 6, 10) };
        private LiquidGlass.Source? _behind;
        private bool _closing;

        public TrayPanel(TaskbarWindow owner)
        {
            _owner = owner;
            WindowStyle = WindowStyle.None;
            AllowsTransparency = true;
            Background = Brushes.Transparent;
            ResizeMode = ResizeMode.NoResize;
            ShowInTaskbar = false;
            Topmost = true;
            SizeToContent = SizeToContent.WidthAndHeight;
            WindowStartupLocation = WindowStartupLocation.Manual;
            FontFamily = owner.FontFamily;
            _glass.Margin = new Thickness(Room);
            _icons.HorizontalAlignment = HorizontalAlignment.Center;
            _glass.Child = new StackPanel { Children = { _icons, _hint } };
            Content = new Grid { Children = { _glass } };
            SizeChanged += (_, _) => Place();
            Closing += (_, _) => _closing = true;
            Deactivated += (_, _) =>
            {
                if (!_closing && _owner._trayDrag is null)
                    Close();
            };
            KeyDown += (_, e) =>
            {
                if (e.Key == Key.Escape)
                    Close();
            };
        }

        public void Fill(List<TrayItem> items) => _owner.Fill(_icons, items, CellSize, 20, (FrameworkElement)Content);

        public void Open()
        {
            Opacity = 0;
            Show();
            var hwnd = new WindowInteropHelper(this).Handle;
            Native.SetToolWindow(hwnd);
            Place();
            Opacity = 1;
            if (!Activate())
                Native.SetForegroundWindow(hwnd);
        }

        /// <summary>Centred above the arrow, growing upwards.</summary>
        private void Place()
        {
            if (!IsLoaded || _owner.ScreenRect(_owner._arrow) is not { } arrow || _owner.ScreenRect(_owner._dock) is not { } dock)
                return;
            var dpi = VisualTreeHelper.GetDpi(this).DpiScaleX;
            Left = Math.Clamp((arrow.Left + arrow.Right) / 2.0 / dpi - ActualWidth / 2, -Room, SystemParameters.PrimaryScreenWidth - ActualWidth + Room);
            Top = dock.Top / dpi - 8 - ActualHeight + Room;
            UpdateLayout();
            var a = _glass.PointToScreen(new Point(0, 0));
            var b = _glass.PointToScreen(new Point(_glass.ActualWidth, _glass.ActualHeight));
            var rect = new Native.RECT { Left = (int)Math.Round(a.X), Top = (int)Math.Round(a.Y), Right = (int)Math.Round(b.X), Bottom = (int)Math.Round(b.Y) };
            _behind = Native.AnyAppWindowOver(new List<Native.RECT> { rect }) ? _owner.Capture(rect, new WindowInteropHelper(this).Handle) : null;
            _glass.UpdateLook(rect, _behind, 22);
        }
    }
}

/// <summary>Tells a click from a drag. The root of the window takes the mouse, as the element itself may move about in it.</summary>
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
                else if (released)
                    click(count);
            }

            void Move(object sender, MouseEventArgs e)
            {
                GetCursorPos(out var now);
                if (!dragging)
                {
                    if (Math.Abs(now.X - from.X) < 6 && Math.Abs(now.Y - from.Y) < 6)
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
