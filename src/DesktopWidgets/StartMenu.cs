using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using System.Windows.Threading;
using Path = System.Windows.Shapes.Path;

namespace DesktopWidgets;

/// <summary>
/// The dock's own Start menu: a glass card with the user, a search that filters while typing, the chosen apps or all
/// of them, and the power menu; the phone from Phone Link on a second card beside it. Windows' own Start stays where
/// it is, on the Windows key.
/// </summary>
internal sealed partial class TaskbarWindow
{
    private StartMenuPanel? _startMenu;  // while it is open
    private StartMenuPanel? _readyMenu;  // the one made ahead; the same one while that is open
    private string? _readyFor;           // the settings it was made for
    private readonly DispatcherTimer _prepare = new(DispatcherPriority.ApplicationIdle) { Interval = TimeSpan.FromMilliseconds(700) };

    /// <summary>What a menu made ahead depends on and does not follow by itself.</summary>
    private static string StartLook()
    {
        var s = SettingsStore.Current;
        return $"{s.Language} {s.Roundness} {s.SmoothCorners} {s.DockEdge} {s.TaskbarSize} {s.TaskbarMargin} {Screens.Primary()} {System.IO.File.Exists(PhoneCard.File)}\n{System.Text.Json.JsonSerializer.Serialize(s.Start)}";
    }

    /// <summary>Reads the apps and the icons it shows first, and makes the menu, so it only has to be shown.</summary>
    private async void WarmStart()
    {
        await StartApps.Read();
        if (SettingsStore.Current.Start.Pins is { } pins)
            foreach (var pin in pins.ToList())
                await StartApps.Icon(pin);
        KeepStartReady();
    }

    /// <summary>After anything it depends on may have changed.</summary>
    private void KeepStartReady()
    {
        if (_startMenu is not null || _readyMenu is not null && _readyFor == StartLook() && SettingsStore.Current.Start.On)
            return;
        _prepare.Stop();
        _prepare.Start();
    }

    private async void PrepareStart()
    {
        _prepare.Stop();
        if (SettingsStore.Current.Start.On && StartApps.All.Count == 0)
            await StartApps.Read();
        if (_startMenu is not null)
            return; // once it is closed
        DropStart();
        if (!SettingsStore.Current.Start.On || !IsLoaded)
            return;
        MakeStart().Prepare();
        MemoryTrim.Schedule();
    }

    private void DropStart()
    {
        var old = _readyMenu;
        _readyMenu = null;
        old?.Close();
    }

    private StartMenuPanel MakeStart()
    {
        var menu = _readyMenu = new StartMenuPanel(this);
        _readyFor = StartLook();
        void Gone()
        {
            if (_startMenu != menu)
                return;
            _startMenu = null;
            var look = StartLook();
            var same = menu == _readyMenu && !menu.Outdated && _readyFor?.Split('\n')[0] == look.Split('\n')[0];
            _readyFor = same ? look : null; // it has followed what was changed in it, but nothing else
            KeepStartReady();
            MemoryTrim.Schedule();
        }
        menu.Resting += Gone;
        menu.Closed += (_, _) =>
        {
            if (_readyMenu == menu)
                _readyMenu = null;
            Gone();
        };
        return menu;
    }

    internal void ToggleStart()
    {
        if (!SettingsStore.Current.Start.On)
        {
            Keys(VK_LWIN);
            return;
        }
        if (_startMenu is not null)
        {
            _startMenu.Dismiss();
            return;
        }
        ClosePreview();
        if (_readyMenu is not null && _readyFor != StartLook())
            DropStart();
        var menu = _startMenu = _readyMenu ?? MakeStart();
        menu.Appear();
        if (!menu.Activate())
            Native.SetForegroundWindow(new WindowInteropHelper(menu).Handle);
        menu.Begin();
    }

    /// <summary>Puts an app in the dock at that place among the pinned ones, or at their end.</summary>
    private void PinApp(StartApp app, int at = int.MaxValue)
    {
        var old = _pins.FindIndex(p => Same(p, app));
        var pin = old >= 0 ? _pins[old] : app.ToPin();
        if (old >= 0)
        {
            _pins.RemoveAt(old);
            if (old < at && at != int.MaxValue)
                at--;
        }
        _pins.Insert(Math.Clamp(at, 0, _pins.Count), pin);
        ListsChanged();
    }

    internal static bool Same(DockPin pin, StartApp app) =>
        app.Id.Equals(pin.AppId, StringComparison.OrdinalIgnoreCase) ||
        pin.AppId is null && app.Exe is not null && app.Exe.Equals(pin.Exe, StringComparison.OrdinalIgnoreCase);

    private static Brush Shade(byte alpha) => new SolidColorBrush(Color.FromArgb(alpha, 0xC8, 0xC8, 0xC8));

    /// <summary>The frame that stands on a card's upper edge, with a picture in it.</summary>
    private static GlassFrame Frame(double width, double height, double radius, ImageSource? picture, string glyph, string tip, Action click) =>
        new(width, height, radius, picture, new TextBlock { Text = glyph, FontFamily = Glyphs, FontSize = 38, Foreground = Brushes.White, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center }, tip, click);

    private sealed class StartMenuPanel : CardWindow
    {
        internal const string AppFormat = "PillsWidgets.StartApp";
        internal const double CardWidth = 600, CardHeight = 656, Above = 52, PhoneGap = 10;
        private const double Inner = CardWidth - 2 * 26;

        private readonly TaskbarWindow _owner;
        private readonly TextBox _search = new() { FontSize = 16, BorderThickness = new Thickness(0), Background = Brushes.Transparent, VerticalContentAlignment = VerticalAlignment.Center, FocusVisualStyle = null };
        private readonly TextBlock _hint = new() { Text = Strings.StartSearch, FontSize = 16, Opacity = 0.65, IsHitTestVisible = false, VerticalAlignment = VerticalAlignment.Center };
        private readonly TextBlock _quick, _all, _sort, _view;
        private readonly Grid _tools;
        private readonly WrapPanel _items = new();
        private readonly ScrollViewer _scroll;
        private readonly Border _thumb = new() { Width = 6, CornerRadius = new CornerRadius(3), Background = Shade(0x90), HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 0, -14, 0), Visibility = Visibility.Collapsed };
        private readonly TextBlock _empty = new() { FontSize = 14, Opacity = 0.7, TextWrapping = TextWrapping.Wrap, TextAlignment = TextAlignment.Center, Margin = new Thickness(40, 50, 40, 0), VerticalAlignment = VerticalAlignment.Top, Visibility = Visibility.Collapsed };
        private readonly List<Tile> _tiles = new();
        private readonly DockPanel _body = new() { Width = Inner, Height = CardHeight, Focusable = true, FocusVisualStyle = null };
        private System.Threading.Tasks.TaskCompletionSource _arrived = new();
        private PhonePanel? _phone;
        private int _chosen = -1;
        private int _busy; // menus, dialogs and drags of ours that are on: losing the focus is part of them
        private string? _dragged;

        private static StartPrefs Prefs => SettingsStore.Current.Start;

        public StartMenuPanel(TaskbarWindow owner) : base(owner, () => owner.ScreenRect(owner._start) ?? owner.ScreenRect(owner._dock), 1)
        {
            _owner = owner;
            Title = Strings.TaskbarStart;
            FontFamily = owner.FontFamily;
            BodyPadding = new Thickness(26, 0, 26, 16);
            SetCrown(AvatarFrame(), Above);

            var name = new TextBlock { Text = Avatar.UserName(), FontSize = 22, FontWeight = FontWeights.Light, HorizontalAlignment = HorizontalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(0, 60, 0, 12) };
            var line = new Grid();
            var box = new Plate { Radius = 22, Rest = 0.12, Edge = true, Height = 44, Child = line };
            var lens = new TextBlock { Text = "\uE721", FontFamily = Glyphs, FontSize = 16, Opacity = 0.8, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(16, 0, 0, 0), IsHitTestVisible = false };
            _hint.Margin = new Thickness(44, 0, 0, 1);
            _search.Margin = new Thickness(40, 0, 14, 0);
            foreach (var property in new[] { Control.ForegroundProperty, TextBoxBase.CaretBrushProperty })
                _search.SetBinding(property, ForegroundOf(box));
            // Without the plate the app's own look draws behind the text.
            var host = new FrameworkElementFactory(typeof(ScrollViewer), "PART_ContentHost");
            host.SetValue(VerticalAlignmentProperty, VerticalAlignment.Center);
            _search.Template = new ControlTemplate(typeof(TextBox)) { VisualTree = host };
            AutomationProperties.SetName(_search, Strings.StartSearch);
            line.Children.Add(lens);
            line.Children.Add(_hint);
            line.Children.Add(_search);
            _search.TextChanged += (_, _) =>
            {
                ShowHint();
                Fill();
            };
            _search.IsKeyboardFocusedChanged += (_, _) => ShowHint();

            _quick = Word(Strings.StartQuick, () => ShowAll(false));
            _all = Word(Strings.StartAll, () => ShowAll(true));
            _sort = Word("", () => Menu(_sort!, SortMenu));
            _view = Word("", () => Menu(_view!, ViewMenu));
            _tools = new Grid { Margin = new Thickness(0, 14, 0, 8) };
            _tools.Children.Add(new StackPanel { Orientation = Orientation.Horizontal, Children = { _quick, _all } });
            _tools.Children.Add(new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Children = { _sort, _view } });

            _scroll = new ScrollViewer { Content = _items, VerticalScrollBarVisibility = ScrollBarVisibility.Hidden, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, Focusable = false };
            _scroll.ScrollChanged += (_, _) =>
            {
                UpdateThumb();
                LoadShown();
            };
            AttachThumb();
            _items.Background = Brushes.Transparent;
            _items.VerticalAlignment = VerticalAlignment.Top;
            _items.AllowDrop = _scroll.AllowDrop = true;
            _scroll.DragOver += OnReorder;
            _scroll.Drop += OnDrop;

            Border power = null!;
            power = Button(new TextBlock { Text = "\uE7E8", FontFamily = Glyphs, FontSize = 19, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center }, Strings.StartPowerMenu, () => Menu(power, PowerMenu, PlacementMode.Top), 42);
            power.HorizontalAlignment = HorizontalAlignment.Right;
            power.Margin = new Thickness(0, 6, -8, 0);

            foreach (var part in new FrameworkElement[] { name, box, _tools })
            {
                DockPanel.SetDock(part, Dock.Top);
                _body.Children.Add(part);
            }
            DockPanel.SetDock(power, Dock.Bottom);
            _body.Children.Add(power);
            _body.Children.Add(new Grid { Children = { _scroll, _empty, _thumb } });
            Body = _body;

            PreviewKeyDown += OnKey;
            PreviewTextInput += OnType;
            Fill();
            if (Prefs.Phone && PhoneCard.Read() is { } card)
                _phone = new PhonePanel(owner, this, card);
            Closed += (_, _) => _phone?.Close();
        }

        protected override bool StaysOpen => _busy > 0;

        protected override bool Keeps => _owner._readyMenu == this;

        /// <summary>The phone has come or gone since it was made.</summary>
        public bool Outdated => Prefs.Phone && (PhoneCard.Read() is not null) != (_phone is not null);

        public override void Prepare()
        {
            base.Prepare();
            _phone?.Prepare();
        }

        protected override void OnResting()
        {
            (_busy, _arrived) = (0, new System.Threading.Tasks.TaskCompletionSource());
            _search.Text = "";
            _scroll.ScrollToTop();
            Choose(-1);
            _body.Focus();
        }

        /// <summary>The phone's card is hidden along with this one, not closed.</summary>
        public bool Has(PhonePanel phone) => Keeps && _phone == phone;

        protected override bool Slides => true;

        protected override bool Centred => true;

        // Hidden windows may be refused the focus.
        protected override void OnAppearing()
        {
            if (ShowActivated && !IsActive)
                Activate();
            _body.Focus();
        }

        protected override void OnArrived()
        {
            _arrived.TrySetResult();
            LoadShown();
        }

        protected override double Companion => _phone is null ? 0 : PhonePanel.CardWidth + PhoneGap;

        protected override void OnDismissing() => _phone?.Dismiss();

        /// <summary>Once it is on screen: the phone beside it, and the apps read anew.</summary>
        public async void Begin()
        {
            _phone?.Appear();
            _body.Focus(); // typing goes to the search from there, see OnType
            if (Motion.On)
                await _arrived.Task; // nothing may be drawn anew on the way
            var before = StartApps.All;
            await StartApps.Read();
            var changed = Prefs.Pins is null || !before.SequenceEqual(StartApps.All);
            if (Prefs.Pins is null)
            {
                var pins = await StartApps.WindowsPins();
                Prefs.Pins ??= pins.Count > 0 ? pins : StartApps.All.Where(a => _owner._pins.Any(p => Same(p, a))).Select(a => a.Id).ToList();
                _owner.SaveLists();
            }
            if (IsVisible && changed)
                Fill();
            StartApps.LoadIcons(StartApps.All.Select(a => a.Id).ToList());
        }

        public Native.RECT Place => CardOnScreen();

        public double Scale => CardScale;

        // What is shown

        private bool Searching => _search.Text.Trim().Length > 0;

        private void ShowAll(bool all)
        {
            if (Prefs.AllApps == all && !Searching)
                return;
            _search.Text = "";
            Change(p => p.AllApps = all);
            _scroll.ScrollToTop();
        }

        private void Change(Action<StartPrefs> change)
        {
            change(Prefs);
            _owner.SaveLists();
            Fill();
        }

        private List<StartApp> QuickAccess() =>
            (Prefs.Pins ?? new List<string>()).Select(id => StartApps.All.FirstOrDefault(a => a.Id.Equals(id, StringComparison.OrdinalIgnoreCase))).OfType<StartApp>().ToList();

        private StartSort Sorting => Prefs.AllApps && Prefs.Sort == StartSort.Own ? StartSort.Name : Prefs.Sort;

        private List<StartApp> Shown()
        {
            if (Searching)
                return StartApps.Find(StartApps.All, _search.Text).Take(30).ToList();
            var apps = Prefs.AllApps ? StartApps.All.ToList() : QuickAccess();
            return Sorting switch
            {
                StartSort.Name => apps.OrderBy(a => a.Name, StringComparer.CurrentCultureIgnoreCase).ToList(),
                StartSort.Date => apps.OrderByDescending(a => a.Added).ToList(),
                _ => apps,
            };
        }

        private void Fill()
        {
            var (searching, prefs) = (Searching, Prefs);
            _quick.Opacity = !searching && !prefs.AllApps ? 1 : 0.55;
            _all.Opacity = !searching && prefs.AllApps ? 1 : 0.55;
            _sort.Text = Sorting switch { StartSort.Name => Strings.SortName, StartSort.Date => Strings.SortDate, _ => Strings.SortOwn } + " ⌄";
            _view.Text = (prefs.List ? Strings.ViewList : Strings.ViewGrid) + " ⌄";
            _sort.Visibility = _view.Visibility = searching ? Visibility.Hidden : Visibility.Visible;

            _tiles.Clear();
            _items.Children.Clear();
            var list = prefs.List || searching;
            foreach (var app in Shown())
                _tiles.Add(new Tile(this, app, list, searching ? 2 : prefs.Size));
            if (searching)
                _tiles.Add(new Tile(this, null, true, 2)); // the way to files
            _tiles.ForEach(t => _items.Children.Add(t));
            _empty.Text = prefs.AllApps ? Strings.StartReading : prefs.Pins is null || StartApps.All.Count == 0 ? Strings.StartReading : Strings.StartEmpty;
            _empty.Visibility = _tiles.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            Choose(searching ? 0 : -1);
            if (searching)
                _scroll.ScrollToTop();
            Dispatcher.InvokeAsync(LoadShown, DispatcherPriority.Loaded); // once they have their places
        }

        private void LoadShown()
        {
            if (Moving)
                return; // on arrival
            foreach (var tile in _tiles)
            {
                var top = tile.TranslatePoint(default, _scroll).Y;
                if (top < _scroll.ViewportHeight + 200 && top + tile.Height > -200)
                    tile.Load();
            }
        }

        private void Choose(int at)
        {
            if (_chosen >= 0 && _chosen < _tiles.Count)
                _tiles[_chosen].Chosen = false;
            _chosen = _tiles.Count == 0 ? -1 : Math.Min(at, _tiles.Count - 1);
            if (_chosen < 0)
                return;
            _tiles[_chosen].Chosen = true;
            _tiles[_chosen].BringIntoView();
        }

        /// <summary>The hint makes way for the cursor.</summary>
        private void ShowHint() => _hint.Visibility = _search.Text.Length == 0 && !_search.IsKeyboardFocused ? Visibility.Visible : Visibility.Hidden;

        /// <summary>The menu opens with the hint in the search; the first letter goes there all the same.</summary>
        private void OnType(object sender, TextCompositionEventArgs e)
        {
            if (_search.IsKeyboardFocused || e.Text.Length == 0 || char.IsControl(e.Text[0]))
                return;
            e.Handled = true;
            _search.Focus();
            _search.AppendText(e.Text);
            _search.CaretIndex = _search.Text.Length;
        }

        private void OnKey(object sender, KeyEventArgs e)
        {
            if (!_search.IsKeyboardFocused && (e.Key == Key.Back || e.Key == Key.V && Keyboard.Modifiers == ModifierKeys.Control))
                _search.Focus(); // which then gets the key
            var columns = _tiles.Count > 0 && !Searching && !Prefs.List ? Tile.Columns(Prefs.Size) : 1;
            int? to = e.Key switch
            {
                Key.Down => _chosen < 0 ? 0 : _chosen + columns < _tiles.Count ? _chosen + columns : _chosen,
                Key.Up => _chosen - columns >= 0 ? _chosen - columns : _chosen,
                Key.Right when columns > 1 && _chosen >= 0 => _chosen + 1,
                Key.Left when columns > 1 && _chosen > 0 => _chosen - 1,
                _ => null,
            };
            if (to is { } at)
                Choose(at);
            else if (e.Key == Key.Enter && _chosen >= 0 && _chosen < _tiles.Count)
                _tiles[_chosen].Open(Keyboard.Modifiers == (ModifierKeys.Control | ModifierKeys.Shift));
            else if (e.Key == Key.Escape && _search.Text.Length > 0)
            {
                _search.Text = "";
                _body.Focus();
            }
            else
                return;
            e.Handled = true;
        }

        private void Launch(StartApp? app, bool admin = false)
        {
            var text = _search.Text.Trim();
            Dismiss();
            try
            {
                if (app is null)
                    OpenUri("search-ms:query=" + Uri.EscapeDataString(text));
                else if (admin)
                    System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("shell:AppsFolder\\" + app.Id) { UseShellExecute = true, Verb = "runas" })?.Dispose();
                else
                    new TaskbarApp { Key = app.Id, Name = app.Name, AppId = app.Id, Exe = app.Exe }.Launch();
            }
            catch (Exception)
            {
                // Declined.
            }
        }

        // Menus

        private void Menu(UIElement at, Action<ContextMenu> fill, PlacementMode where = PlacementMode.Bottom)
        {
            var menu = Menus.New(fill, at, where);
            _busy++;
            menu.Closed += (_, _) => Dispatcher.InvokeAsync(EndBusy, DispatcherPriority.Background);
            Menus.Open(menu);
        }

        /// <summary>Back to closing with the focus; at once if it is gone already.</summary>
        private void EndBusy()
        {
            if (--_busy == 0 && !IsActive && IsVisible)
                Dismiss();
        }

        private void SortMenu(ContextMenu menu)
        {
            if (!Prefs.AllApps)
                Menus.Item(menu, Strings.SortOwn, () => Change(p => p.Sort = StartSort.Own), Sorting == StartSort.Own);
            Menus.Item(menu, Strings.SortName, () => Change(p => p.Sort = StartSort.Name), Sorting == StartSort.Name);
            Menus.Item(menu, Strings.SortDate, () => Change(p => p.Sort = StartSort.Date), Sorting == StartSort.Date);
        }

        private void ViewMenu(ContextMenu menu)
        {
            Menus.Item(menu, Strings.ViewGrid, () => Change(p => p.List = false), !Prefs.List);
            Menus.Item(menu, Strings.ViewList, () => Change(p => p.List = true), Prefs.List);
            menu.Items.Add(new Separator());
            foreach (var (size, name) in new[] { (1, Strings.SizeSmall), (2, Strings.SizeMedium), (3, Strings.SizeLarge) })
                Menus.Item(menu, name, () => Change(p => p.Size = size), Prefs.Size == size);
        }

        private void PowerMenu(ContextMenu menu)
        {
            foreach (var (name, run) in StartPanel.PowerItems(lockToo: true))
            {
                Menus.Item(menu, name, () =>
                {
                    Dismiss();
                    run();
                });
            }
        }

        private void AppMenu(ContextMenu menu, StartApp app)
        {
            Menus.Item(menu, Strings.StartOpen, () => Launch(app));
            Menus.Item(menu, Strings.StartAdmin, () => Launch(app, admin: true));
            menu.Items.Add(new Separator());
            var quick = Prefs.Pins?.Contains(app.Id, StringComparer.OrdinalIgnoreCase) == true;
            Menus.Item(menu, quick ? Strings.QuickRemove : Strings.QuickAdd, () => Change(p =>
            {
                p.Pins ??= new List<string>();
                if (p.Pins.RemoveAll(id => id.Equals(app.Id, StringComparison.OrdinalIgnoreCase)) == 0)
                    p.Pins.Add(app.Id);
            }));
            var pinned = _owner._pins.Any(p => Same(p, app));
            Menus.Item(menu, pinned ? Strings.TaskbarUnpin : Strings.TaskbarPin, () =>
            {
                if (!pinned)
                {
                    _owner.PinApp(app);
                    return;
                }
                _owner._pins.RemoveAll(p => Same(p, app));
                _owner.ListsChanged();
            });
        }

        public void MenuFor(UIElement at, Action<ContextMenu> fill) => Menu(at, fill, PlacementMode.Top);

        public void HidePhone()
        {
            Prefs.Phone = false;
            _owner.SaveLists();
            var phone = _phone;
            _phone = null;
            phone?.Dismiss();
            Reposition();
        }

        // The user's picture

        private GlassFrame AvatarFrame()
        {
            var frame = Frame(104, 104, 34, Avatar.Picture(), "\uE77B", Strings.AvatarTip, () =>
            {
                Dismiss();
                OpenUri("ms-settings:yourinfo");
            });
            frame.MouseRightButtonUp += (_, e) =>
            {
                e.Handled = true;
                Menu(frame, AvatarMenu);
            };
            return frame;
        }

        private void AvatarMenu(ContextMenu menu)
        {
            Menus.Item(menu, Strings.AvatarChoose, ChooseAvatar);
            if (Avatar.IsOwn)
            {
                Menus.Item(menu, Strings.AvatarReset, () =>
                {
                    Avatar.Reset();
                    SetCrown(AvatarFrame(), Above);
                });
            }
        }

        private void ChooseAvatar()
        {
            _busy++; // now: the menu this came from is about to let go
            Dispatcher.InvokeAsync(PickAvatar, DispatcherPriority.Background);
        }

        private void PickAvatar()
        {
            var dialog = new Microsoft.Win32.OpenFileDialog { Title = Strings.AvatarChoose, Filter = Strings.AvatarFiles + "|*.png;*.jpg;*.jpeg;*.bmp;*.gif;*.webp;*.tif;*.tiff" };
            if (dialog.ShowDialog(this) == true && Avatar.Choose(dialog.FileName))
                SetCrown(AvatarFrame(), Above);
            Activate();
            EndBusy();
        }

        // Dragging: to another place here, to the dock, or out as a shortcut

        private void Drag(Tile tile)
        {
            if (tile.App is not { } app)
                return;
            _busy++;
            _dragged = app.Id;
            tile.Opacity = 0.4;
            try
            {
                DragDrop.DoDragDrop(tile, new DataObject(AppFormat, app.Id), DragDropEffects.Copy | DragDropEffects.Move);
            }
            catch (Exception)
            {
                // Broken off.
            }
            _dragged = null;
            _owner.EndDrop();
            Fill();
            EndBusy();
        }

        private bool Reorders => _dragged is not null && !Searching && !Prefs.AllApps;

        private void OnReorder(object sender, DragEventArgs e)
        {
            e.Handled = true;
            e.Effects = Reorders ? DragDropEffects.Move : DragDropEffects.None;
            var y = e.GetPosition(_scroll).Y;
            if (y < 30)
                _scroll.ScrollToVerticalOffset(_scroll.VerticalOffset - 14);
            else if (y > _scroll.ActualHeight - 30)
                _scroll.ScrollToVerticalOffset(_scroll.VerticalOffset + 14);
            if (!Reorders || _tiles.Find(t => t.App?.Id == _dragged) is not { ActualWidth: > 0 } tile)
                return;
            var p = e.GetPosition(_items);
            var columns = Prefs.List ? 1 : Tile.Columns(Prefs.Size);
            var (w, h) = (tile.ActualWidth + tile.Margin.Left + tile.Margin.Right, tile.ActualHeight + tile.Margin.Top + tile.Margin.Bottom);
            var at = Math.Clamp((int)(p.Y / h) * columns + Math.Clamp((int)(p.X / w), 0, columns - 1), 0, _tiles.Count - 1);
            if (_tiles.IndexOf(tile) == at)
                return;
            _tiles.Remove(tile);
            _tiles.Insert(at, tile);
            _items.Children.Remove(tile);
            _items.Children.Insert(at, tile);
        }

        private void OnDrop(object sender, DragEventArgs e)
        {
            e.Handled = true;
            if (!Reorders)
                return;
            // The order as it stands is the user's own from now on; pins that aren't installed just now keep their place at the end.
            var order = _tiles.Select(t => t.App?.Id).OfType<string>().ToList();
            Prefs.Pins = order.Concat((Prefs.Pins ?? new List<string>()).Where(id => !order.Contains(id, StringComparer.OrdinalIgnoreCase))).ToList();
            Prefs.Sort = StartSort.Own;
            _owner.SaveLists();
        }

        // The scroll bar

        private void UpdateThumb()
        {
            var (view, all) = (_scroll.ViewportHeight, _scroll.ExtentHeight);
            _thumb.Visibility = all > view + 1 ? Visibility.Visible : Visibility.Collapsed;
            if (all <= view + 1)
                return;
            _thumb.Height = Math.Max(36, view * view / all);
            _thumb.Margin = new Thickness(0, (view - _thumb.Height) * _scroll.VerticalOffset / (all - view), -14, 0);
        }

        private void AttachThumb()
        {
            double from = 0, offset = 0;
            _thumb.MouseLeftButtonDown += (_, e) =>
            {
                (from, offset) = (e.GetPosition(_scroll).Y, _scroll.VerticalOffset);
                _thumb.CaptureMouse();
                e.Handled = true;
            };
            _thumb.MouseMove += (_, e) =>
            {
                if (_thumb.IsMouseCaptured)
                    _scroll.ScrollToVerticalOffset(offset + (e.GetPosition(_scroll).Y - from) * (_scroll.ExtentHeight - _scroll.ViewportHeight) / Math.Max(1, _scroll.ViewportHeight - _thumb.Height));
            };
            _thumb.MouseLeftButtonUp += (_, _) => _thumb.ReleaseMouseCapture();
        }

        private static TextBlock Word(string text, Action click)
        {
            var word = new TextBlock { Text = text, FontSize = 14, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 0, 18, 0), Padding = new Thickness(0, 4, 0, 4), Background = Brushes.Transparent, Cursor = Cursors.Hand };
            word.MouseLeftButtonUp += (_, e) =>
            {
                e.Handled = true;
                click();
            };
            return word;
        }

        /// <summary>One app, as a plate in the grid or a line in the list; without an app, the search for files.</summary>
        private sealed class Tile : Grid
        {
            private const double Space = 12;
            private readonly StartMenuPanel _menu;
            private readonly Plate _plate;
            private readonly Image? _image;
            private bool _asked;

            public StartApp? App { get; }

            public static int Columns(int size) => size switch { 1 => 6, 2 => 5, _ => 4 };

            public Tile(StartMenuPanel menu, StartApp? app, bool list, int size)
            {
                (_menu, App, Background) = (menu, app, Brushes.Transparent);
                var name = new TextBlock { Text = app?.Name ?? string.Format(Strings.StartFiles, menu._search.Text.Trim()), TextTrimming = TextTrimming.CharacterEllipsis };
                FrameworkElement icon;
                if (app is null)
                    icon = new TextBlock { Text = "\uE8B7", FontFamily = Glyphs, FontSize = 18, TextAlignment = TextAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
                else
                {
                    var image = new Image();
                    RenderOptions.SetBitmapScalingMode(image, BitmapScalingMode.HighQuality);
                    icon = image;
                    _image = image;
                    image.Source = StartApps.KnownIcon(app.Id);
                }
                if (list)
                {
                    (Width, Height) = (Inner, size switch { 1 => 34, 2 => 44, _ => 54 });
                    icon.Width = icon.Height = size switch { 1 => 20, 2 => 28, _ => 36 };
                    icon.Margin = new Thickness(12, 0, 14, 0);
                    name.FontSize = size == 3 ? 15 : 14;
                    name.VerticalAlignment = VerticalAlignment.Center;
                    var row = new DockPanel { Children = { icon } };
                    if (app is { Added.Year: > 1980 } && menu.Sorting == StartSort.Date && !menu.Searching)
                    {
                        var date = new TextBlock { Text = app.Added.ToString("d", Strings.Culture), FontSize = 12, Opacity = 0.65, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(10, 0, 14, 0) };
                        DockPanel.SetDock(date, Dock.Right);
                        row.Children.Add(date);
                    }
                    row.Children.Add(name);
                    Children.Add(_plate = new Plate { Child = row });
                }
                else
                {
                    var columns = Columns(size);
                    Width = Height = Math.Floor((Inner - Space * (columns - 1)) / columns);
                    // The gaps add up to more than the row by one, which the panel's own width takes in.
                    Margin = new Thickness(0, 0, Space, Space);
                    var face = new Grid();
                    _plate = new Plate { Radius = size switch { 1 => 20, 2 => 24, _ => 28 }, Rest = 0.12, Edge = true, Child = face };
                    icon.Width = icon.Height = size switch { 1 => 32, 2 => 40, _ => 48 };
                    icon.VerticalAlignment = VerticalAlignment.Center;
                    name.FontSize = size switch { 1 => 10.5, 2 => 11.5, _ => 12.5 };
                    name.HorizontalAlignment = HorizontalAlignment.Center;
                    name.VerticalAlignment = VerticalAlignment.Bottom;
                    name.Margin = new Thickness(8, 0, 8, size == 1 ? 7 : 11);
                    icon.Margin = new Thickness(0, 0, 0, size == 1 ? 14 : 18);
                    face.Children.Add(icon);
                    face.Children.Add(name);
                    Children.Add(_plate);
                }
                menu._items.Width = list ? Inner : Inner + Space;
                menu._items.HorizontalAlignment = HorizontalAlignment.Left;
                ToolTip = app?.Name;
                AutomationProperties.SetName(this, name.Text);

                Point? down = null;
                MouseLeftButtonDown += (_, e) => down = e.GetPosition(this);
                MouseMove += (_, e) =>
                {
                    if (e.LeftButton != MouseButtonState.Pressed)
                        down = null;
                    if (down is not { } from || (e.GetPosition(this) - from).Length < 6)
                        return;
                    down = null;
                    menu.Drag(this);
                };
                MouseLeftButtonUp += (_, _) =>
                {
                    if (down is not null)
                        Open(false);
                    down = null;
                };
                MouseRightButtonUp += (_, e) =>
                {
                    e.Handled = true;
                    if (app is not null)
                        menu.Menu(this, m => menu.AppMenu(m, app), PlacementMode.MousePoint);
                };
            }

            public bool Chosen
            {
                set => _plate.Chosen = value;
            }

            public void Open(bool admin) => _menu.Launch(App, admin);

            /// <summary>Reads its icon, the first time it comes into view.</summary>
            public async void Load()
            {
                if (_asked || _image is null || _image.Source is not null || App is null)
                    return;
                _asked = true;
                _image.Source = await StartApps.Icon(App.Id);
            }
        }
    }

    /// <summary>The phone, on a card of its own beside the menu. It takes no focus, so a click there leaves the menu open.</summary>
    private sealed class PhonePanel : CardWindow
    {
        internal const double CardWidth = 236;
        private readonly StartMenuPanel _menu;
        private readonly FileSystemWatcher? _watcher;
        private readonly DispatcherTimer _changed = new() { Interval = TimeSpan.FromMilliseconds(400) };
        private readonly StackPanel _list = new();
        private PhoneCard _card;

        public PhonePanel(TaskbarWindow owner, StartMenuPanel menu, PhoneCard card) : base(owner, () => owner.ScreenRect(owner._start) ?? owner.ScreenRect(owner._dock), menu.Scale)
        {
            (_menu, _card) = (menu, card);
            Title = Strings.StartPhone;
            FontFamily = owner.FontFamily;
            ShowActivated = false;
            BodyPadding = new Thickness(14, 0, 14, 16);
            Border more = null!;
            more = Button(new TextBlock { Text = "\uE712", FontFamily = Glyphs, FontSize = 17, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center }, Strings.PhoneMore, () => More(more), 42);
            more.HorizontalAlignment = HorizontalAlignment.Right;
            DockPanel.SetDock(more, Dock.Bottom);
            Body = new DockPanel
            {
                Width = CardWidth - 28,
                Height = StartMenuPanel.CardHeight,
                Children = { more, new ScrollViewer { Content = _list, VerticalScrollBarVisibility = ScrollBarVisibility.Hidden, Focusable = false } },
            };
            Fill();
            _changed.Tick += (_, _) =>
            {
                _changed.Stop();
                if (PhoneCard.Read() is not { } now)
                    return; // being written, or the phone is gone; the last state stays
                _card = now;
                Fill();
            };
            try
            {
                _watcher = new FileSystemWatcher(System.IO.Path.GetDirectoryName(PhoneCard.File)!, "*.json");
                FileSystemEventHandler again = (_, _) => Dispatcher.InvokeAsync(() =>
                {
                    _changed.Stop();
                    _changed.Start();
                });
                _watcher.Changed += again;
                _watcher.Created += again;
                _watcher.Renamed += (_, _) => again(this, null!);
                _watcher.EnableRaisingEvents = true;
            }
            catch (Exception)
            {
                // Stays as it was when it opened.
            }
            Closed += (_, _) =>
            {
                _changed.Stop();
                _watcher?.Dispose();
            };
        }

        protected override bool Slides => true;

        protected override CardWindow Leader => _menu;

        protected override bool Keeps => _menu.Has(this);

        protected override (Native.RECT Card, double Gap)? NextTo => (_menu.Place, StartMenuPanel.PhoneGap);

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

        private void Open(string? link)
        {
            if (link is null)
                return;
            _menu.Dismiss();
            OpenUri(link);
        }

        private void More(UIElement at) => _menu.MenuFor(at, menu =>
        {
            foreach (var (title, link) in _card.More)
                Menus.Item(menu, title, () => Open(link));
            if (_card.More.Count == 0)
                Menus.Item(menu, "Phone Link", () => Open("ms-phone:"));
            menu.Items.Add(new Separator());
            Menus.Item(menu, Strings.PhoneHide, _menu.HidePhone);
        });

        private void Fill()
        {
            SetCrown(Frame(86, 150, 28, _card.Wallpaper, "\uE8EA", _card.Name ?? Strings.StartPhone, () => Open(_card.Link)), StartMenuPanel.Above);
            _list.Children.Clear();
            _list.Children.Add(new TextBlock { Text = _card.Name, FontSize = 15, FontWeight = FontWeights.SemiBold, TextAlignment = TextAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(0, 110, 0, 6) });
            var status = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 0, 0, 14) };
            foreach (var (picture, text, tip) in _card.Status)
            {
                FrameworkElement part = text is not null ? new TextBlock { Text = text, FontSize = 12.5, VerticalAlignment = VerticalAlignment.Center } : Symbol(picture, 17);
                part.Margin = new Thickness(5, 0, 5, 0);
                part.ToolTip = tip;
                status.Children.Add(part);
            }
            _list.Children.Add(status);
            foreach (var line in _card.Lines)
            {
                if (line is string heading)
                {
                    _list.Children.Add(new TextBlock { Text = heading, FontSize = 14, FontWeight = FontWeights.SemiBold, Margin = new Thickness(12, 20, 0, 6) });
                    continue;
                }
                var row = (PhoneCard.Row)line;
                FrameworkElement picture = row.Large && !PhoneCard.IsSymbol(row.Picture)
                    ? new Plate { Width = 34, Height = 34, Radius = 11, Follows = false, Rest = row.Picture is null ? 0.16 : 0, Background = row.Picture is null ? null : new ImageBrush(row.Picture) { Stretch = Stretch.UniformToFill } }
                    : Symbol(row.Picture, row.Large ? 30 : 18);
                picture.Margin = new Thickness(12, 0, 12, 0);
                DockPanel.SetDock(picture, Dock.Left);
                var texts = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Children = { new TextBlock { Text = row.Title.Trim().Split('\n', '\r')[0], FontSize = 13.5, TextTrimming = TextTrimming.CharacterEllipsis } } };
                if (row.Detail is not null)
                    texts.Children.Add(new TextBlock { Text = row.Detail.Trim().Split('\n', '\r')[0], FontSize = 12, Opacity = 0.75, TextTrimming = TextTrimming.CharacterEllipsis });
                var button = CardButton(new DockPanel { Children = { picture, texts } }, () => Open(row.Link));
                button.Height = button.MaxHeight = row.Large ? 50 : 40;
                AutomationProperties.SetName(button, row.Title);
                _list.Children.Add(button);
            }
        }

        /// <summary>Phone Link's symbols are drawn for its own background: here they take the colour of the text.</summary>
        private static FrameworkElement Symbol(ImageSource? picture, double size)
        {
            if (picture is null)
                return new Grid { Width = size, Height = size };
            if (!PhoneCard.IsSymbol(picture))
                return new Image { Source = picture, Width = size, Height = size };
            var shape = new Rectangle { Width = size, Height = size, OpacityMask = new ImageBrush(picture) { Stretch = Stretch.Uniform } };
            shape.SetBinding(Shape.FillProperty, ForegroundOf(shape));
            return shape;
        }
    }
}
