using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;

namespace DesktopWidgets;

/// <summary>The dock's sound button, and the panel it opens: the volume, that of each program, and the output.</summary>
internal sealed partial class TaskbarWindow
{
    private const double WheelStep = 0.02; // as Windows' own volume icon
    private DockSound? _audio;
    private SoundPanel? _soundPanel;
    private int _soundPending;

    private Border SoundButton()
    {
        var button = Glyph("\uE74F", Strings.DockSound, ToggleSoundPanel);
        button.MouseWheel += (_, e) =>
        {
            e.Handled = true;
            StepVolume(Math.Sign(e.Delta) * WheelStep);
        };
        return button;
    }

    private void StartSound()
    {
        // The notifications come on other threads, many at once while a slider moves.
        void Queue(Action action) => Dispatcher.InvokeAsync(action, DispatcherPriority.Background);
        _audio = new DockSound(() =>
        {
            if (System.Threading.Interlocked.Exchange(ref _soundPending, 1) == 0)
                Queue(() =>
                {
                    _soundPending = 0;
                    ShowSound();
                });
        }, () => Queue(() =>
        {
            _audio?.Reconnect();
            _soundPanel?.Refresh();
        }));
    }

    private void StopSound()
    {
        _soundPanel?.Close();
        _audio?.Dispose();
        _audio = null;
    }

    private void ShowSound()
    {
        var level = _audio?.Read();
        ((TextBlock)_sound.Child).Text = SoundGlyph(level);
        _sound.ToolTip = level is null ? Strings.SoundNone : $"{level.Device}: {(level.Muted ? Strings.SoundMuted : Percent(level.Volume))}";
        _soundPanel?.ShowLevel(level);
    }

    private static string SoundGlyph(DockSound.Level? level) => level switch
    {
        null or { Muted: true } => "\uE74F",
        { Volume: < 0.005 } => "\uE992",
        { Volume: < 0.34 } => "\uE993",
        { Volume: < 0.67 } => "\uE994",
        _ => "\uE995",
    };

    private static string Percent(double volume) => Math.Round(volume * 100) + "%";

    private void StepVolume(double by)
    {
        if (_audio?.Read() is { } level)
            ChangeVolume(Math.Round((level.Volume + by) * 100) / 100, level.Muted);
    }

    /// <summary>Turning the volume up or down also ends the mute, except at 0.</summary>
    private void ChangeVolume(double volume, bool muted)
    {
        _audio?.SetVolume(volume);
        if (muted && volume > 0)
            _audio?.SetMuted(false);
    }

    private void ToggleSoundPanel()
    {
        if (_soundPanel is not null)
        {
            _soundPanel.Dismiss();
            return;
        }
        _soundPanel = new SoundPanel(this);
        _soundPanel.Closed += (_, _) =>
        {
            _soundPanel = null;
            MemoryTrim.Schedule();
        };
        _soundPanel.Show();
        if (!_soundPanel.Activate())
            Native.SetForegroundWindow(new WindowInteropHelper(_soundPanel).Handle);
    }

    private sealed class SoundPanel : CardWindow
    {
        private const double PanelWidth = 300;
        private const int MaxPrograms = 8;
        private readonly TaskbarWindow _owner;
        private readonly TextBlock _device = new() { FontSize = 13, Opacity = 0.75, TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(4, 0, 4, 6) };
        private readonly TextBlock _glyph = new() { FontFamily = Glyphs, FontSize = 20, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        private readonly VolumeSlider _slider = new(10, 20);
        private readonly TextBlock _percent = PercentText(15);
        private readonly Grid _master;
        private readonly StackPanel _programs = new(), _outputs = new();
        private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromSeconds(1) };
        private List<ProgramRow> _rows = new();
        private List<DockSound.Output> _known = new();

        public SoundPanel(TaskbarWindow owner) : base(owner, () => owner.ScreenRect(owner._sound), 1)
        {
            _owner = owner;
            Title = "Sound";
            FontFamily = owner.FontFamily;
            BodyPadding = new Thickness(14, 14, 14, 12);
            AutomationProperties.SetName(_slider, Strings.DockSound);
            _slider.Changed += v => owner.ChangeVolume(v, owner._audio?.Read()?.Muted == true);
            var mute = Hover(_glyph, ToggleMute);
            mute.ToolTip = Strings.SoundMute;
            _master = Line(mute, _slider, _percent, 44);
            var settings = Hover(new TextBlock { Text = Strings.SoundSettings, FontSize = 13, Margin = new Thickness(10, 0, 10, 0), VerticalAlignment = VerticalAlignment.Center }, () =>
            {
                OpenUri("ms-settings:sound");
                Dismiss();
            });
            settings.Height = 34;
            Body = new StackPanel { Width = PanelWidth, Children = { _device, _master, _programs, _outputs, Separator(), settings } };

            KeyDown += (_, e) =>
            {
                var step = e.Key switch { Key.Up or Key.Right => WheelStep, Key.Down or Key.Left => -WheelStep, _ => 0 };
                if (step != 0)
                    owner.StepVolume(step);
                else if (e.Key == Key.M)
                    ToggleMute();
                else
                    return;
                e.Handled = true;
            };
            Refresh();
            // Programs that start or stop playing, and changes made elsewhere.
            _timer.Tick += (_, _) => Refresh();
            _timer.Start();
            Closed += (_, _) => _timer.Stop();
        }

        private void ToggleMute()
        {
            if (_owner._audio?.Read() is { } level)
                _owner._audio.SetMuted(!level.Muted);
        }

        public void ShowLevel(DockSound.Level? level)
        {
            _device.Text = level is null ? Strings.SoundNone : level.Device;
            _glyph.Text = SoundGlyph(level);
            _master.Visibility = level is null ? Visibility.Collapsed : Visibility.Visible;
            if (level is null)
                return;
            _percent.Text = Percent(level.Volume);
            _slider.Show(level.Volume, level.Muted);
        }

        public void Refresh()
        {
            ShowLevel(_owner._audio?.Read());
            if (_rows.Exists(r => r.Slider.IsMouseCaptured))
                return; // rows must not move under the mouse
            var programs = (_owner._audio?.Programs() ?? new()).Take(MaxPrograms).ToList();
            // One that stops playing keeps its place while the panel is open.
            var order = _rows.Select(r => r.Program.Key).ToList();
            programs = programs.OrderBy(p => p.Key.Length == 0).ThenBy(p => order.IndexOf(p.Key) is >= 0 and var i ? i : int.MaxValue).ToList();
            if (!programs.Select(p => p.Key).SequenceEqual(order))
            {
                _rows = programs.Select(p => _rows.Find(r => r.Program.Key == p.Key) ?? new ProgramRow(p)).ToList();
                _programs.Children.Clear();
                if (_rows.Count > 0)
                    _programs.Children.Add(Separator());
                _rows.ForEach(r => _programs.Children.Add(r));
            }
            foreach (var (row, program) in _rows.Zip(programs))
                row.Show(program);

            var outputs = _owner._audio?.Outputs() ?? new();
            if (outputs.SequenceEqual(_known))
                return;
            _known = outputs;
            _outputs.Children.Clear();
            if (outputs.Count < 2)
                return; // nothing to choose
            _outputs.Children.Add(Separator());
            foreach (var output in outputs)
                _outputs.Children.Add(OutputRow(output));
        }

        private Border OutputRow(DockSound.Output output)
        {
            var check = new TextBlock { Text = output.Current ? "\uE73E" : "", FontFamily = Glyphs, FontSize = 13, Width = 28, TextAlignment = TextAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
            var name = new TextBlock { Text = output.Name, FontSize = 13, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center, FontWeight = output.Current ? FontWeights.SemiBold : FontWeights.Normal };
            DockPanel.SetDock(check, Dock.Left);
            var row = Hover(new DockPanel { Children = { check, name }, Margin = new Thickness(4, 0, 8, 0) }, () =>
            {
                // Windows tells when it has switched, which redraws the list. Should this way stop working, its own page still does.
                if (!output.Current && !DockSound.Use(output))
                    OpenUri("ms-settings:sound");
            });
            row.Height = 34;
            return row;
        }

        private static TextBlock PercentText(double size) => new() { FontSize = size, Width = 44, TextAlignment = TextAlignment.Right, VerticalAlignment = VerticalAlignment.Center };

        private static Grid Line(FrameworkElement icon, FrameworkElement slider, FrameworkElement percent, double height)
        {
            var line = new Grid { Height = height };
            line.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(40) });
            line.ColumnDefinitions.Add(new ColumnDefinition());
            line.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            slider.Margin = new Thickness(6, 0, 0, 0);
            (icon.Width, icon.Height) = (36, 36);
            Grid.SetColumn(slider, 1);
            Grid.SetColumn(percent, 2);
            line.Children.Add(icon);
            line.Children.Add(slider);
            line.Children.Add(percent);
            return line;
        }

        private static Rectangle Separator()
        {
            var line = new Rectangle { Height = 1, Opacity = 0.18, Margin = new Thickness(4, 7, 4, 7) };
            line.SetBinding(Shape.FillProperty, ForegroundOf(line));
            return line;
        }

        private static Border Hover(UIElement content, Action click)
        {
            var button = Button(content, null, click);
            button.MinHeight = 0;
            return button;
        }

        private sealed class ProgramRow : StackPanel
        {
            public DockSound.Program Program { get; private set; }
            public VolumeSlider Slider { get; } = new(5, 14);
            private readonly TextBlock _percent = PercentText(13);
            private readonly UIElement _icon;

            public ProgramRow(DockSound.Program program)
            {
                Program = program;
                var (name, image) = program.Key.Length == 0 ? (Strings.SoundSystem, null) : TaskbarApps.Look(program.Key, program.Process);
                _icon = image is null
                    ? new TextBlock { Text = program.Key.Length == 0 ? "\uE770" : "\uE8D6", FontFamily = Glyphs, FontSize = 18, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center }
                    : new Image { Source = image, Width = 22, Height = 22, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
                RenderOptions.SetBitmapScalingMode(_icon, BitmapScalingMode.HighQuality);
                var mute = Hover(_icon, () => Change(Program.Volume, !Program.Muted));
                mute.ToolTip = Strings.SoundMute;
                AutomationProperties.SetName(Slider, name);
                Slider.Changed += v => Change(v, Program.Muted && v <= 0);
                Margin = new Thickness(0, 2, 0, 2);
                Children.Add(new TextBlock { Text = name, FontSize = 12, Opacity = 0.75, TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(46, 0, 0, -6) });
                Children.Add(Line(mute, Slider, _percent, 34));
            }

            private void Change(double volume, bool muted)
            {
                if (volume != Program.Volume)
                    Program.SetVolume(volume);
                if (muted != Program.Muted)
                    Program.SetMuted(muted);
                (Program.Volume, Program.Muted) = (volume, muted);
                Show(Program);
            }

            public void Show(DockSound.Program program)
            {
                Program = program;
                _icon.Opacity = program.Muted ? 0.35 : 1;
                _percent.Text = program.Muted ? "" : Percent(program.Volume);
                Slider.Show(program.Volume, program.Muted);
            }
        }
    }

    private static System.Windows.Data.Binding ForegroundOf(DependencyObject element) => new()
    {
        Path = new PropertyPath(System.Windows.Documents.TextElement.ForegroundProperty),
        Source = element,
    };

    private static void OpenUri(string uri)
    {
        try
        {
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(uri) { UseShellExecute = true })?.Dispose();
        }
        catch (Exception)
        {
            // Nothing to open it with.
        }
    }
}

/// <summary>A thin slider in the text colour of the card, from 0 to 1. Drag, click or turn the wheel over it.</summary>
internal sealed class VolumeSlider : FrameworkElement
{
    private readonly double _track, _knob;
    private double _value;
    private bool _dim;

    /// <summary>Moved by the user.</summary>
    public event Action<double>? Changed;

    public double Value => _value;

    public VolumeSlider(double track, double knob)
    {
        (_track, _knob) = (track, knob);
        Cursor = Cursors.Hand;
    }

    /// <summary>Shows a value set elsewhere; not while the user is dragging.</summary>
    public void Show(double value, bool dim)
    {
        if (IsMouseCaptured)
            value = _value;
        if (value == _value && dim == _dim)
            return;
        (_value, _dim) = (value, dim);
        InvalidateVisual();
    }

    private void Set(double value)
    {
        value = Math.Round(Math.Clamp(value, 0, 1), 2);
        if (value == _value)
            return;
        _value = value;
        InvalidateVisual();
        Changed?.Invoke(value);
    }

    private void Follow(MouseEventArgs e) => Set((e.GetPosition(this).X - _knob / 2) / Math.Max(1, ActualWidth - _knob));

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        e.Handled = true;
        CaptureMouse();
        Follow(e);
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        if (IsMouseCaptured)
            Follow(e);
    }

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        e.Handled = true;
        ReleaseMouseCapture();
    }

    protected override void OnMouseWheel(MouseWheelEventArgs e)
    {
        e.Handled = true;
        Set(_value + Math.Sign(e.Delta) * 0.02);
    }

    protected override void OnPropertyChanged(DependencyPropertyChangedEventArgs e)
    {
        base.OnPropertyChanged(e);
        if (e.Property == System.Windows.Documents.TextElement.ForegroundProperty)
            InvalidateVisual();
    }

    protected override void OnRender(DrawingContext dc)
    {
        var brush = System.Windows.Documents.TextElement.GetForeground(this);
        dc.DrawRectangle(Brushes.Transparent, null, new Rect(RenderSize)); // takes the mouse everywhere
        var (y, x) = (ActualHeight / 2, _knob / 2 + _value * Math.Max(0, ActualWidth - _knob));
        Rect Bar(double to) => new(0, y - _track / 2, Math.Max(_track, to), _track);
        dc.PushOpacity(0.22);
        dc.DrawRoundedRectangle(brush, null, Bar(ActualWidth), _track / 2, _track / 2);
        dc.Pop();
        if (_dim)
            dc.PushOpacity(0.4);
        dc.DrawRoundedRectangle(brush, null, Bar(x), _track / 2, _track / 2);
        dc.DrawEllipse(brush, null, new Point(x, y), _knob / 2, _knob / 2);
        if (_dim)
            dc.Pop();
    }
}
