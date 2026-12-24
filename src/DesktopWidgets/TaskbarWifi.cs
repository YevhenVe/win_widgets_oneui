using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;

namespace DesktopWidgets;

/// <summary>The panel of the dock's network button: Wi-Fi on or off, and the networks around.</summary>
internal sealed partial class TaskbarWindow
{
    private WifiPanel? _wifiPanel;

    private void ToggleWifiPanel()
    {
        if (_wifiPanel is not null)
        {
            _wifiPanel.Dismiss();
            return;
        }
        var panel = _wifiPanel = new WifiPanel(this);
        panel.Closed += (_, _) =>
        {
            _wifiPanel = null;
            MemoryTrim.Schedule();
        };
        panel.Show();
        if (!panel.Activate())
            Native.SetForegroundWindow(new WindowInteropHelper(panel).Handle);
        panel.Start();
    }

    private sealed class WifiPanel : CardWindow
    {
        private const double PanelWidth = 300, RowHeight = 46;
        private const int MaxNetworks = 20;
        private readonly TaskbarWindow _owner;
        private readonly Toggle _switch = new();
        private readonly TextBlock _note = new() { FontSize = 13, Opacity = 0.8, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(6, 4, 6, 4) };
        private readonly StackPanel _denied = new() { Margin = new Thickness(0, 4, 0, 0) };
        private readonly StackPanel _list = new();
        private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromSeconds(5) };
        private List<NetworkRow> _rows = new();
        private DockWifi? _wifi; // only used by what Run runs
        private Task _queue = Task.CompletedTask;
        private bool _answered, _closed;
        private int _ticks;
        private bool _switching;
        private string? _open;       // the network whose details are open, by SSID
        private string? _connecting; // and the one being connected to
        private int _pending;

        public WifiPanel(TaskbarWindow owner) : base(owner, () => owner.ScreenRect(owner._network), 1)
        {
            _owner = owner;
            Title = "Wi-Fi";
            FontFamily = owner.FontFamily;
            BodyPadding = new Thickness(14, 12, 14, 12);
            AutomationProperties.SetName(_switch, Strings.NetworkWiFi);
            _switch.Clicked += SwitchRadio;
            var title = new TextBlock { Text = Strings.NetworkWiFi, FontSize = 19, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center };
            DockPanel.SetDock(_switch, Dock.Right);
            _denied.Children.Add(Link(Strings.WifiAllow, "ms-settings:privacy-location"));
            _denied.Children.Add(Link(Strings.WifiWindowsList, "ms-availablenetworks:"));
            Body = new StackPanel
            {
                Width = PanelWidth,
                Children =
                {
                    new DockPanel { Height = 36, Margin = new Thickness(6, 0, 6, 4), Children = { _switch, title } },
                    _note,
                    _denied,
                    new ScrollViewer { Content = _list, MaxHeight = RowHeight * 7.5, VerticalScrollBarVisibility = ScrollBarVisibility.Hidden, Focusable = false },
                    CardLine(),
                    Link(Strings.WifiSettings, "ms-settings:network-wifi"),
                },
            };
            _note.Text = Strings.WifiSearching;
            _denied.Visibility = Visibility.Collapsed;
            _switch.Set(false, false);
            _timer.Tick += (_, _) =>
            {
                if (!_answered)
                {
                    // The service keeps us waiting: offer Windows' own list meanwhile.
                    _note.Text = Strings.WifiNoAnswer;
                    _denied.Visibility = Visibility.Visible;
                    _denied.Children[0].Visibility = Visibility.Collapsed;
                    return;
                }
                if (_ticks++ % 2 == 0)
                    _ = Run(wifi => wifi.Scan());
                Refresh(); // not every change is told
            };
            Closed += (_, _) =>
            {
                _closed = true;
                _timer.Stop();
                Run(wifi => wifi.Dispose());
            };
        }

        /// <summary>Calls the WLAN service one after the other on another thread, as any call may take its time.</summary>
        private Task Run(Action<DockWifi> action) => _queue = _queue.ContinueWith(_ =>
        {
            if (_wifi is { } wifi)
                action(wifi);
        }, TaskScheduler.Default);

        public void Start()
        {
            _timer.Start();
            _queue = _queue.ContinueWith(_ => _wifi = DockWifi.Open(
                () =>
                {
                    if (System.Threading.Interlocked.Exchange(ref _pending, 1) == 0)
                        Dispatcher.InvokeAsync(() =>
                        {
                            _pending = 0;
                            Refresh();
                        }, DispatcherPriority.Background);
                },
                (profile, worked) => Dispatcher.InvokeAsync(() => Finished(profile, worked))), TaskScheduler.Default);
            _queue = _queue.ContinueWith(_ =>
            {
                if (_wifi is null)
                    Dispatcher.InvokeAsync(() =>
                    {
                        if (_closed)
                            return;
                        OpenNetworks(); // no Wi-Fi in this PC
                        Dismiss();
                    });
            }, TaskScheduler.Default);
            _ = Run(wifi => wifi.Scan());
            Refresh();
        }

        private void Refresh() => Run(wifi =>
        {
            var state = wifi.Read();
            Dispatcher.InvokeAsync(() =>
            {
                if (!_closed)
                    Show(state);
            });
        });

        public void Show(DockWifi.State state)
        {
            _answered = true;
            _denied.Children[0].Visibility = Visibility.Visible;
            if (!_switching)
                _switch.Set(state.On, !state.Blocked);
            var note = state switch
            {
                { Blocked: true } => Strings.WifiBlocked,
                { On: false } => Strings.WifiOff,
                { Denied: true } => Strings.WifiDenied,
                { Networks.Count: 0 } => Strings.WifiSearching,
                _ => "",
            };
            _note.Text = note;
            _note.Visibility = note.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
            _denied.Visibility = state.Denied ? Visibility.Visible : Visibility.Collapsed;

            var networks = state.Networks.Take(MaxNetworks).ToList();
            if (_open is not null && _rows.Find(r => r.Network.Ssid == _open) is { } typing && networks.All(n => n.Ssid != _open) && state.On)
                networks.Add(typing.Network); // out of sight for a moment: don't take the password box away
            if (_open is not null)
            {
                // Rows must not move while someone types into one.
                var order = _rows.Select(r => r.Network.Ssid).ToList();
                networks = networks.OrderBy(n => order.IndexOf(n.Ssid) is >= 0 and var i ? i : int.MaxValue).ToList();
            }
            var rows = networks.Select(n => _rows.Find(r => r.Network.Ssid == n.Ssid) ?? new NetworkRow(this, n)).ToList();
            if (!rows.SequenceEqual(_rows))
            {
                _list.Children.Clear();
                rows.ForEach(r => _list.Children.Add(r));
                _rows = rows;
            }
            foreach (var (row, network) in rows.Zip(networks))
                row.Show(network, _open == network.Ssid, _connecting == network.Ssid);
        }

        private async void SwitchRadio()
        {
            if (_switching)
                return;
            var on = !_switch.On;
            _switching = true;
            _switch.Set(on, true);
            _open = null;
            var done = true;
            await Run(wifi => done = wifi.SetRadio(on));
            _switching = false;
            if (!done)
                OpenUri("ms-settings:network-wifi"); // not allowed on this PC: Windows' own switch
            Refresh();
            if (on)
                _ = Run(wifi => wifi.Scan());
        }

        private void Toggled(NetworkRow row)
        {
            _open = _open == row.Network.Ssid ? null : row.Network.Ssid;
            foreach (var other in _rows)
                other.Show(other.Network, _open == other.Network.Ssid, _connecting == other.Network.Ssid);
        }

        private async void Connect(NetworkRow row, string password)
        {
            _connecting = row.Network.Ssid;
            row.Failed = false;
            row.Show(row.Network, true, true);
            var (network, started) = (row.Network, false);
            await Run(wifi => started = wifi.Connect(network, password));
            if (started)
                return; // Finished tells how it went
            _connecting = null;
            row.Failed = true;
            row.Show(row.Network, true, false);
        }

        private void Finished(string profile, bool worked)
        {
            var row = _rows.Find(r => r.Network.Ssid == _connecting && (r.Network.Profile ?? r.Network.Name) == profile);
            if (row is null)
                return; // Windows connecting by itself
            _connecting = null;
            row.Failed = !worked;
            if (worked)
                _open = null;
            row.Show(row.Network, _open == row.Network.Ssid, false);
            Refresh();
        }

        private Border Link(string text, string uri)
        {
            var link = CardButton(new TextBlock { Text = text, FontSize = 13, Margin = new Thickness(10, 0, 10, 0), VerticalAlignment = VerticalAlignment.Center }, () =>
            {
                OpenUri(uri);
                Dismiss();
            });
            link.Height = 34;
            return link;
        }

        private sealed class NetworkRow : StackPanel
        {
            private readonly WifiPanel _panel;
            private readonly TextBlock _signal = new() { FontFamily = Glyphs, FontSize = 18, Width = 34, TextAlignment = TextAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
            private readonly TextBlock _name = new() { FontSize = 14, TextTrimming = TextTrimming.CharacterEllipsis };
            private readonly TextBlock _state = new() { FontSize = 11.5, Opacity = 0.7, TextTrimming = TextTrimming.CharacterEllipsis };
            private readonly TextBlock _lock = new() { Text = "\uE72E", FontFamily = Glyphs, FontSize = 12, Opacity = 0.6, Margin = new Thickness(8, 0, 10, 0), VerticalAlignment = VerticalAlignment.Center };
            private readonly DockPanel _details = new() { Margin = new Thickness(38, 0, 8, 8), Height = 32 };
            private readonly PasswordBox _password = new() { FontSize = 14, VerticalContentAlignment = VerticalAlignment.Center, Padding = new Thickness(8, 0, 8, 0), BorderThickness = new Thickness(0), Background = Brushes.Transparent };
            private readonly Border _box;
            private readonly TextBlock _action = new() { FontSize = 13, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(12, 0, 12, 0) };
            private bool _open;

            public DockWifi.Network Network { get; private set; }
            public bool Failed { get; set; }

            public NetworkRow(WifiPanel panel, DockWifi.Network network)
            {
                (_panel, Network) = (panel, network);
                DockPanel.SetDock(_signal, Dock.Left);
                DockPanel.SetDock(_lock, Dock.Right);
                var line = CardButton(new DockPanel { Children = { _signal, _lock, new StackPanel { VerticalAlignment = VerticalAlignment.Center, Children = { _name, _state } } } }, Click);
                line.Height = line.MaxHeight = RowHeight;
                AutomationProperties.SetName(line, network.Name);

                AutomationProperties.SetName(_password, Strings.WifiPassword);
                _password.SetBinding(Control.ForegroundProperty, ForegroundOf(this));
                _password.SetBinding(PasswordBox.CaretBrushProperty, ForegroundOf(this));
                _password.PasswordChanged += (_, _) => UpdateAction();
                _password.KeyDown += (_, e) =>
                {
                    if (e.Key != Key.Enter)
                        return;
                    e.Handled = true;
                    Act();
                };
                _box = new Border { CornerRadius = new CornerRadius(9), Background = new SolidColorBrush(Color.FromArgb(0x38, 0x90, 0x90, 0x90)), Margin = new Thickness(0, 0, 6, 0), Child = _password };
                var action = CardButton(_action, Act);
                action.Background = new SolidColorBrush(Color.FromArgb(0x2C, 0x90, 0x90, 0x90));
                action.MouseLeave += (_, _) => action.Background = new SolidColorBrush(Color.FromArgb(0x2C, 0x90, 0x90, 0x90));
                DockPanel.SetDock(action, Dock.Right);
                _details.LastChildFill = true;
                _details.Children.Add(action);
                _details.Children.Add(_box);
                Children.Add(line);
                Children.Add(_details);
            }

            private bool NeedsPassword => Network is { Connected: false, Profile: null, Security: DockWifi.Security.Password };

            private void Click()
            {
                // A company's sign-in and the like: Windows asks for what it needs.
                if (Network is { Connected: false, Profile: null, Security: DockWifi.Security.Other })
                {
                    OpenUri("ms-availablenetworks:");
                    _panel.Dismiss();
                    return;
                }
                Failed = false;
                _panel.Toggled(this);
            }

            private void Act()
            {
                if (_panel._connecting is not null)
                    return;
                if (Network.Connected)
                {
                    _panel._open = null;
                    _panel.Run(wifi => wifi.Disconnect());
                }
                else if (!NeedsPassword || DockWifi.IsPassword(_password.Password))
                    _panel.Connect(this, NeedsPassword ? _password.Password : "");
            }

            private void UpdateAction() => ((UIElement)_action.Parent).Opacity = _panel._connecting is null && (!NeedsPassword || DockWifi.IsPassword(_password.Password)) ? 1 : 0.45;

            public void Show(DockWifi.Network network, bool open, bool connecting)
            {
                Network = network;
                _name.Text = network.Name;
                _name.FontWeight = network.Connected ? FontWeights.SemiBold : FontWeights.Normal;
                _signal.Text = network.Signal switch { < 25 => "\uE872", < 50 => "\uE873", < 75 => "\uE874", _ => "\uE701" };
                _lock.Visibility = network.Security == DockWifi.Security.Open ? Visibility.Collapsed : Visibility.Visible;
                _state.Text = connecting ? Strings.WifiConnecting
                    : Failed ? NeedsPassword ? Strings.WifiFailedPassword : Strings.WifiFailed
                    : network.Connected ? Strings.WifiConnected
                    : network.Profile is not null ? Strings.WifiSaved
                    : network.Security == DockWifi.Security.Open ? Strings.WifiOpen : "";
                _state.Visibility = _state.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
                _action.Text = network.Connected ? Strings.WifiDisconnect : Strings.WifiConnect;
                _box.Visibility = NeedsPassword ? Visibility.Visible : Visibility.Hidden;
                _password.IsEnabled = !connecting;
                _details.Visibility = open ? Visibility.Visible : Visibility.Collapsed;
                if (open && !_open && NeedsPassword)
                    Dispatcher.InvokeAsync(() => _password.Focus(), DispatcherPriority.Input);
                if (!open)
                    _password.Clear();
                _open = open;
                UpdateAction();
            }
        }
    }

    /// <summary>An on/off switch in the style of the cards.</summary>
    private sealed class Toggle : Border
    {
        private static readonly Brush OnBrush = App.Brush(0xFF34C759), OffBrush = App.Brush(0x66909090);
        private readonly Ellipse _knob = new() { Width = 20, Height = 20, Fill = Brushes.White, Margin = new Thickness(3) };

        public bool On { get; private set; }
        public event Action? Clicked;

        public Toggle()
        {
            (Width, Height) = (46, 26);
            CornerRadius = new CornerRadius(13);
            VerticalAlignment = VerticalAlignment.Center;
            Cursor = Cursors.Hand;
            Child = _knob;
            Set(false, true);
            MouseLeftButtonUp += (_, e) =>
            {
                e.Handled = true;
                Clicked?.Invoke();
            };
        }

        public void Set(bool on, bool enabled)
        {
            On = on;
            Background = on ? OnBrush : OffBrush;
            _knob.HorizontalAlignment = on ? HorizontalAlignment.Right : HorizontalAlignment.Left;
            (IsEnabled, Opacity) = (enabled, enabled ? 1 : 0.4);
        }
    }
}
