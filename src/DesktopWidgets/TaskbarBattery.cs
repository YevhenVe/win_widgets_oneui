using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;

namespace DesktopWidgets;

/// <summary>The dock's battery button, on laptops only, and the panel it opens.</summary>
internal sealed partial class TaskbarWindow
{
    private const int LowBattery = 20;
    private readonly TextBlock _batteryGlyph = new() { FontFamily = Glyphs, FontSize = 20, VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock _batteryPercent = new() { FontSize = 13, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(5, 0, 0, 1) };
    private readonly StackPanel _batteryRow = new();
    private DockBattery? _power;
    private DockBattery.Status? _charge;
    private BatteryPanel? _batteryPanel;

    private Border BatteryButton()
    {
        _batteryRow.Children.Add(_batteryGlyph);
        _batteryRow.Children.Add(_batteryPercent);
        return Button(_batteryRow, null, ToggleBatteryPanel);
    }

    private void StartBattery() => _power = new DockBattery(status => Dispatcher.InvokeAsync(() => ShowBattery(status)));

    private void StopBattery()
    {
        _batteryPanel?.Close();
        _power?.Dispose();
    }

    private void ShowBattery(DockBattery.Status? status)
    {
        _charge = status;
        ShowButtons();
        if (status is null)
        {
            _batteryPanel?.Close(); // taken out
            return;
        }
        _batteryGlyph.Text = BatteryGlyph(status);
        _batteryPercent.Text = status.Percent + "%";
        _battery.ToolTip = $"{status.Percent}%, {BatteryText(status)}";
        _batteryPanel?.Show(status);
    }

    /// <summary>The icon font has eleven levels of each kind, the last ones apart from the rest.</summary>
    private static string BatteryGlyph(DockBattery.Status status)
    {
        var level = (int)Math.Round(status.Percent / 10.0);
        var (first, nine, ten) = status switch
        {
            { PluggedIn: true } => (0xE85A, 0xE83E, 0xEA93),
            { Saver: true } => (0xE863, 0xEA94, 0xEA95),
            _ => (0xE850, 0xE859, 0xE83F),
        };
        return ((char)(level switch { 10 => ten, 9 => nine, _ => first + level })).ToString();
    }

    private static string BatteryText(DockBattery.Status status) => status switch
    {
        { Charging: true } => Strings.BatteryCharging,
        { PluggedIn: true, Percent: >= 99 } => Strings.BatteryFull,
        { PluggedIn: true } => Strings.BatteryPluggedIn,
        { Left: { TotalHours: >= 1 } left } => Strings.BatteryLeftHours((int)left.TotalHours, left.Minutes),
        { Left: { } left } => Strings.BatteryLeftMinutes(Math.Max(1, left.Minutes)),
        _ => Strings.BatteryOn,
    };

    private void ToggleBatteryPanel()
    {
        if (_batteryPanel is not null)
        {
            _batteryPanel.Dismiss();
            return;
        }
        if (_charge is null)
            return;
        _batteryPanel = new BatteryPanel(this, DockBattery.Read() ?? _charge);
        _batteryPanel.Closed += (_, _) =>
        {
            _batteryPanel = null;
            MemoryTrim.Schedule();
        };
        _batteryPanel.Show();
        if (!_batteryPanel.Activate())
            Native.SetForegroundWindow(new WindowInteropHelper(_batteryPanel).Handle);
    }

    private sealed class BatteryPanel : CardWindow
    {
        private const double PanelWidth = 250;
        private static readonly Brush Green = App.Brush(0xFF34C759), Red = App.Brush(0xFFFF453A);
        private readonly TextBlock _percent = new() { FontSize = 38 };
        private readonly TextBlock _glyph = new() { FontFamily = Glyphs, FontSize = 34, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center };
        private readonly TextBlock _state = new() { FontSize = 14, Opacity = 0.8, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 10, 0, 0) };
        private readonly TextBlock _saver = new() { Text = Strings.BatterySaver, FontSize = 12, Opacity = 0.65, Margin = new Thickness(0, 2, 0, 0) };
        private readonly Border _level = new() { CornerRadius = new CornerRadius(5), HorizontalAlignment = HorizontalAlignment.Left };
        private DockBattery.Status _status;

        public BatteryPanel(TaskbarWindow owner, DockBattery.Status status) : base(owner, () => owner.ScreenRect(owner._battery), 1)
        {
            _status = status;
            Title = "Battery";
            FontFamily = owner.FontFamily;
            BodyPadding = new Thickness(14, 10, 14, 12);
            var rest = new Border { CornerRadius = new CornerRadius(5), Opacity = 0.22 };
            rest.SetBinding(Border.BackgroundProperty, ForegroundOf(rest));
            var settings = CardButton(new TextBlock { Text = Strings.BatterySettings, FontSize = 13, Margin = new Thickness(10, 0, 10, 0), VerticalAlignment = VerticalAlignment.Center }, () =>
            {
                OpenUri("ms-settings:powersleep");
                Dismiss();
            });
            settings.Height = 34;
            Body = new StackPanel
            {
                Width = PanelWidth,
                Children =
                {
                    new StackPanel
                    {
                        Margin = new Thickness(6, 0, 6, 2),
                        Children = { new Grid { Children = { _percent, _glyph } }, new Grid { Height = 10, Margin = new Thickness(0, 6, 0, 0), Children = { rest, _level } }, _state, _saver },
                    },
                    CardLine(),
                    settings,
                },
            };
            Show(status);
        }

        public void Show(DockBattery.Status status)
        {
            _status = status;
            _percent.Text = status.Percent + "%";
            _glyph.Text = BatteryGlyph(status);
            _state.Text = BatteryText(status);
            _saver.Visibility = status.Saver ? Visibility.Visible : Visibility.Collapsed;
            _level.Width = Math.Max(10, (PanelWidth - 12) * status.Percent / 100);
            Render();
        }

        protected override void Render() => _level.Background = _status switch
        {
            { PluggedIn: true } => Green,
            { Percent: <= LowBattery } => Red,
            _ => Foreground,
        };
    }
}
