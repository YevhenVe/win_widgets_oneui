using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;

namespace DesktopWidgets;

/// <summary>Small live pictures of an app's windows, shown while the mouse rests on its icon in the dock.</summary>
internal sealed partial class TaskbarWindow
{
    private const int PreviewDelay = 400, PreviewGrace = 300; // ms before it opens, and after the mouse has left
    private readonly DispatcherTimer _previewOpen = new() { Interval = TimeSpan.FromMilliseconds(PreviewDelay) };
    private readonly DispatcherTimer _previewWatch = new() { Interval = TimeSpan.FromMilliseconds(100) };
    private PreviewPanel? _preview;
    private AppButton? _previewed; // the icon the mouse is on or came from
    private int _previewAway; // ms the mouse has been elsewhere

    /// <summary>Where the mouse is, in screen pixels. Replaced in tests.</summary>
    internal static Func<(int X, int Y)> MouseAt = () => GetCursorPos(out var p) ? (p.X, p.Y) : (int.MinValue, int.MinValue);

    private void HoverApp(AppButton button)
    {
        _previewOpen.Stop();
        if (!SettingsStore.Current.DockPreviews || _dragged is not null || _trayDrag is not null || Mouse.LeftButton == MouseButtonState.Pressed)
            return;
        if (button.App.Windows.Count == 0)
        {
            ClosePreview();
            return;
        }
        if (_preview is not null)
        {
            ShowPreview(button); // from one icon to the next without waiting
            return;
        }
        _previewed = button;
        _previewOpen.Tick -= OpenPreview;
        _previewOpen.Tick += OpenPreview;
        _previewOpen.Start();
    }

    private void OpenPreview(object? sender, EventArgs e)
    {
        _previewOpen.Stop();
        if (_previewed is { } button && ScreenRect(button) is { } place && Holds(place, 0))
            ShowPreview(button);
    }

    private void ShowPreview(AppButton button)
    {
        _previewOpen.Stop();
        (_previewed, _previewAway) = (button, 0);
        if (_preview is not null)
        {
            _preview.Fill(button.App);
            return;
        }
        var panel = _preview = new PreviewPanel(this);
        panel.Closed += (_, _) =>
        {
            if (_preview == panel)
                _preview = null;
            MemoryTrim.Schedule();
        };
        panel.Fill(button.App);
        _previewWatch.Tick -= WatchPreview;
        _previewWatch.Tick += WatchPreview;
        _previewWatch.Start();
        panel.Show();
    }

    /// <summary>Closes it once the mouse has been neither on it nor on its icon for a moment.</summary>
    private void WatchPreview(object? sender, EventArgs e)
    {
        if (_preview is null || _previewed is not { } button)
        {
            _previewWatch.Stop();
            return;
        }
        var gap = (int)(14 * VisualTreeHelper.GetDpi(this).DpiScaleX); // between the icon and the panel
        var near = ScreenRect(button) is { } place && Holds(place, 2) || _preview.Place is { } card && Holds(card, gap);
        _previewAway = near ? 0 : _previewAway + (int)_previewWatch.Interval.TotalMilliseconds;
        if (_previewAway >= PreviewGrace)
            ClosePreview();
    }

    private static bool Holds(Native.RECT r, int around)
    {
        var (x, y) = MouseAt();
        return x >= r.Left - around && x < r.Right + around && y >= r.Top - around && y < r.Bottom + around;
    }

    /// <summary>The app's windows or their titles may have changed.</summary>
    private void UpdatePreview()
    {
        if (_preview is null || _previewed is not { } button)
            return;
        if (button.App.Windows.Count == 0)
            ClosePreview();
        else
            _preview.Fill(button.App);
    }

    private void ClosePreview()
    {
        _previewOpen.Stop();
        _previewWatch.Stop();
        var panel = _preview;
        (_preview, _previewed) = (null, null);
        panel?.Close();
    }

    /// <summary>Where the panel points to: the icon, with the room it rises into.</summary>
    private Native.RECT? PreviewAnchor()
    {
        if (_previewed is not { } button || ScreenRect(button) is not { } r)
            return null;
        var rise = (int)Math.Round(Math.Max(0, Raised - 8) * _size.ScaleY * VisualTreeHelper.GetDpi(this).DpiScaleX);
        switch (_edge)
        {
            case DockEdge.Left: r.Right += rise; break;
            case DockEdge.Top: r.Bottom += rise; break;
            case DockEdge.Right: r.Left -= rise; break;
            default: r.Top -= rise; break;
        }
        return r;
    }

    private sealed class PreviewPanel : CardWindow
    {
        private readonly TaskbarWindow _owner;
        private readonly WrapPanel _items = new();
        private bool _closed;

        public PreviewPanel(TaskbarWindow owner) : base(owner, owner.PreviewAnchor, 1)
        {
            _owner = owner;
            Title = "Window previews";
            FontFamily = owner.FontFamily;
            ShowActivated = false; // the window in front stays in front
            BodyPadding = new Thickness(6);
            Body = _items;
            LayoutUpdated += (_, _) =>
            {
                foreach (var item in _items.Children.OfType<PreviewItem>())
                    item.Draw(this);
            };
            Closed += (_, _) =>
            {
                _closed = true;
                foreach (var item in _items.Children.OfType<PreviewItem>())
                    item.Release();
            };
        }

        protected override bool Grows => false; // Windows draws the pictures, which can't follow the growing shape

        /// <summary>The panel in screen pixels.</summary>
        public Native.RECT? Place => IsLoaded && !_closed ? CardOnScreen() : null;

        protected override void OnSourceInitialized(EventArgs e)
        {
            var hwnd = new WindowInteropHelper(this).Handle;
            Native.SetNoActivate(hwnd, true);
            HwndSource.FromHwnd(hwnd)!.AddHook((IntPtr _, int msg, IntPtr _, IntPtr _, ref bool handled) =>
            {
                if (msg != Native.WM_MOUSEACTIVATE)
                    return IntPtr.Zero;
                handled = true;
                return new IntPtr(Native.MA_NOACTIVATE);
            });
            base.OnSourceInitialized(e);
        }

        public void Fill(TaskbarApp app)
        {
            var old = _items.Children.OfType<PreviewItem>().ToList();
            // By age, so they don't change places when one comes to the front.
            var windows = app.Windows.OrderBy(h => old.FindIndex(i => i.Window == h) is var at && at < 0 ? int.MaxValue : at).ThenBy(h => h.ToInt64()).ToList();
            var items = windows.Select(h => old.Find(i => i.Window == h) ?? new PreviewItem(_owner, h)).ToList();
            foreach (var item in items)
                item.Update(app);
            var work = Native.WorkArea();
            var dpi = VisualTreeHelper.GetDpi(_owner).DpiScaleX;
            // In a row along the dock, in more of them when there are many.
            var columns = _owner.Upright
                ? (int)Math.Ceiling(items.Count / Math.Max(1, Math.Floor((work.Bottom - work.Top) / dpi / PreviewItem.FullHeight - 0.2)))
                : (int)Math.Max(1, Math.Floor((work.Right - work.Left) / dpi / PreviewItem.FullWidth - 0.2));
            _items.MaxWidth = columns * PreviewItem.FullWidth;
            if (!items.SequenceEqual(old))
            {
                foreach (var gone in old.Except(items))
                    gone.Release();
                _items.Children.Clear();
                items.ForEach(i => _items.Children.Add(i));
            }
            if (IsLoaded)
                Dispatcher.InvokeAsync(Reposition, DispatcherPriority.Loaded); // over another icon, maybe in the same size
        }
    }

    /// <summary>One window: its icon, title and a button to close it, above the picture.</summary>
    private sealed class PreviewItem : Border
    {
        private const double PictureWidth = 208, PictureHeight = 124, Inset = 8, Head = 28;
        public const double FullWidth = PictureWidth + 2 * Inset, FullHeight = PictureHeight + Head + 2 * Inset;

        private readonly Image _icon = new() { Width = 16, Height = 16, Margin = new Thickness(2, 0, 7, 0) };
        private readonly Image _bigIcon = new() { Width = 48, Height = 48, Visibility = Visibility.Collapsed };
        private readonly TextBlock _title = new() { FontSize = 12.5, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
        private readonly Border _picture = new() { HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        private IntPtr _thumbnail;
        private SIZE _source;
        private Native.RECT _drawn;

        public IntPtr Window { get; }

        public PreviewItem(TaskbarWindow owner, IntPtr window)
        {
            Window = window;
            (Width, Height) = (FullWidth, FullHeight);
            Padding = new Thickness(Inset);
            CornerRadius = new CornerRadius(12);
            Background = Brushes.Transparent;
            RenderOptions.SetBitmapScalingMode(_icon, BitmapScalingMode.HighQuality);
            RenderOptions.SetBitmapScalingMode(_bigIcon, BitmapScalingMode.HighQuality);
            var cross = new Border
            {
                Width = 24,
                Height = 24,
                CornerRadius = new CornerRadius(7),
                Background = Brushes.Transparent,
                ToolTip = Strings.TaskbarClose,
                Child = new TextBlock { Text = "\uE8BB", FontFamily = Glyphs, FontSize = 9, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center },
            };
            cross.MouseEnter += (_, _) => cross.Background = new SolidColorBrush(Color.FromRgb(0xC4, 0x2B, 0x1C));
            cross.MouseLeave += (_, _) => cross.Background = Brushes.Transparent;
            cross.MouseLeftButtonUp += (_, e) =>
            {
                e.Handled = true;
                TaskbarApps.Close(window);
            };
            var head = new DockPanel { Height = Head - 4, Margin = new Thickness(0, 0, 0, 4), Children = { cross, _icon, _title } };
            DockPanel.SetDock(cross, Dock.Right);
            DockPanel.SetDock(head, Dock.Top);
            Child = new DockPanel { Children = { head, new Grid { Children = { _picture, _bigIcon } } } };
            MouseEnter += (_, _) => Background = new SolidColorBrush(Color.FromArgb(0x38, 0x90, 0x90, 0x90));
            MouseLeave += (_, _) => Background = Brushes.Transparent;
            MouseLeftButtonUp += (_, _) =>
            {
                owner.ClosePreview();
                TaskbarApps.Activate(window);
            };
            MouseUp += (_, e) =>
            {
                if (e.ChangedButton == MouseButton.Middle)
                    TaskbarApps.Close(window);
            };
        }

        public void Update(TaskbarApp app)
        {
            _title.Text = TaskbarApps.Title(Window);
            _icon.Source = _bigIcon.Source = TaskbarApps.Icon(app);
        }

        /// <summary>Has Windows draw the picture into its place in the panel, if that has changed.</summary>
        public void Draw(Window panel)
        {
            if (PresentationSource.FromVisual(this) is not HwndSource { CompositionTarget: { } target } source || !_picture.IsArrangeValid)
                return;
            if (_thumbnail == IntPtr.Zero && DwmRegisterThumbnail(source.Handle, Window, out _thumbnail) != 0)
                _thumbnail = IntPtr.Zero;
            var size = default(SIZE);
            var has = _thumbnail != IntPtr.Zero && DwmQueryThumbnailSourceSize(_thumbnail, out size) == 0 && size.cx > 0 && size.cy > 40; // a minimized one may have only its title bar
            _bigIcon.Visibility = has ? Visibility.Collapsed : Visibility.Visible;
            if (!has)
                return;
            if (size.cx != _source.cx || size.cy != _source.cy)
            {
                _source = size;
                var scale = Math.Min(1, Math.Min(PictureWidth / size.cx, PictureHeight / size.cy));
                (_picture.Width, _picture.Height) = (Math.Max(1, size.cx * scale), Math.Max(1, size.cy * scale));
                return; // laid out again, which comes back here
            }
            var place = _picture.TransformToAncestor(source.RootVisual).TransformBounds(new Rect(_picture.RenderSize));
            place.Transform(target.TransformToDevice);
            var r = new Native.RECT { Left = (int)Math.Round(place.Left), Top = (int)Math.Round(place.Top), Right = (int)Math.Round(place.Right), Bottom = (int)Math.Round(place.Bottom) };
            if (r.Equals(_drawn))
                return;
            _drawn = r;
            var look = new ThumbnailLook { Flags = 1 | 4 | 8, Place = r, Opacity = 255, Visible = 1 }; // DWM_TNP_RECTDESTINATION, OPACITY, VISIBLE
            DwmUpdateThumbnailProperties(_thumbnail, ref look);
        }

        public void Release()
        {
            if (_thumbnail != IntPtr.Zero)
                DwmUnregisterThumbnail(_thumbnail);
            (_thumbnail, _drawn, _source) = (IntPtr.Zero, default, default);
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct SIZE
        {
            public int cx, cy;
        }

        [StructLayout(LayoutKind.Sequential, Pack = 1)]
        private struct ThumbnailLook // DWM_THUMBNAIL_PROPERTIES
        {
            public int Flags;
            public Native.RECT Place, Source;
            public byte Opacity;
            public int Visible, ClientAreaOnly;
        }

        [DllImport("dwmapi.dll")]
        private static extern int DwmRegisterThumbnail(IntPtr target, IntPtr source, out IntPtr thumbnail);

        [DllImport("dwmapi.dll")]
        private static extern int DwmUnregisterThumbnail(IntPtr thumbnail);

        [DllImport("dwmapi.dll")]
        private static extern int DwmQueryThumbnailSourceSize(IntPtr thumbnail, out SIZE size);

        [DllImport("dwmapi.dll")]
        private static extern int DwmUpdateThumbnailProperties(IntPtr thumbnail, ref ThumbnailLook look);
    }
}
