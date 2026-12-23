using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using Microsoft.Win32;

namespace DesktopWidgets;

/// <summary>
/// The settings, laid out like PowerToys: pages on the left, cards on the right. Every change applies at once.
/// This file has the window and the building blocks; the pages are in SettingsPages.cs.
/// </summary>
public sealed partial class SettingsWindow : Window
{
    private const double SliderWidth = 220;

    private static SettingsWindow? _open;

    private readonly ListBox _nav = new() { Background = Brushes.Transparent, BorderThickness = new Thickness(0), Margin = new Thickness(8, 6, 8, 8) };
    private readonly ScrollViewer _scroll = new() { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Focusable = false };

    // Bring the controls of the open page in line with the settings, which other menus and the dock change too.
    private readonly List<Action> _sync = new();
    private bool _syncing;
    private bool _syncQueued;
    private bool _filling;

    /// <summary>Opens the window, or brings the open one to the front.</summary>
    public static void ShowOnce()
    {
        if (_open is null)
        {
            _open = new SettingsWindow();
            _open.Show();
        }
        if (_open.WindowState == WindowState.Minimized)
            _open.WindowState = WindowState.Normal;
        _open.Activate();
    }

    /// <summary>Windows switched between light and dark.</summary>
    public static void ThemeChanged() => _open?.ApplyTheme();

    private SettingsWindow()
    {
        (Width, Height, MinWidth, MinHeight) = (980, 700, 720, 420);
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        FontFamily = new FontFamily("Segoe UI Variable Text, Segoe UI");
        FontSize = 14;
        UseLayoutRounding = true;
        Icon = AppIcon.Image;
        Resources.MergedDictionaries.Add(new ResourceDictionary { Source = new Uri("/DesktopWidgets;component/SettingsControls.xaml", UriKind.Relative) });
        SetResourceReference(BackgroundProperty, "Settings.Page");
        SetResourceReference(ForegroundProperty, "Settings.Text");

        _nav.SetValue(ScrollViewer.HorizontalScrollBarVisibilityProperty, ScrollBarVisibility.Disabled);
        _nav.ItemContainerStyle = (Style)FindResource("NavItem");
        _nav.SelectionChanged += (_, _) =>
        {
            if (!_filling)
                ShowPage(top: true);
        };
        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(250) });
        grid.ColumnDefinitions.Add(new ColumnDefinition());
        Grid.SetColumn(_scroll, 1);
        grid.Children.Add(_nav);
        grid.Children.Add(_scroll);
        Content = grid;

        ApplyTheme();
        Fill();
        SourceInitialized += (_, _) => ApplyTheme();
        Activated += (_, _) =>
        {
            ApplyTheme(); // the accent colour may have changed
            Sync();
        };
        SettingsStore.Saved += OnSaved;
        Closed += (_, _) =>
        {
            SettingsStore.Saved -= OnSaved;
            _open = null;
            MemoryTrim.Schedule();
        };
    }

    /// <summary>Builds the page list and the open page, again after a language switch.</summary>
    private void Fill()
    {
        var selected = Math.Max(0, _nav.SelectedIndex);
        _filling = true;
        Title = Strings.TaskbarSettings;
        _nav.Items.Clear();
        foreach (var (glyph, name, badge, build) in Pages())
        {
            var line = new DockPanel();
            if (badge is not null)
            {
                var text = new TextBlock { Text = badge, FontSize = 10, FontWeight = FontWeights.SemiBold };
                text.SetResourceReference(TextBlock.ForegroundProperty, "Settings.OnAccent");
                var pill = new Border { Child = text, CornerRadius = new CornerRadius(8), Padding = new Thickness(7, 1, 7, 2), VerticalAlignment = VerticalAlignment.Center };
                pill.SetResourceReference(Border.BackgroundProperty, "Settings.Accent");
                DockPanel.SetDock(pill, Dock.Right);
                line.Children.Add(pill);
            }
            line.Children.Add(Glyph(glyph, 16, new Thickness(0, 0, 15, 0)));
            line.Children.Add(new TextBlock { Text = name, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis });
            var item = new ListBoxItem { Content = line, Tag = build };
            AutomationProperties.SetName(item, name);
            _nav.Items.Add(item);
        }
        _nav.SelectedIndex = selected;
        _filling = false;
        ShowPage(top: false);
    }

    private void ShowPage(bool top)
    {
        if (_nav.SelectedItem is not ListBoxItem { Tag: Action<StackPanel> build } item)
            return;
        _sync.Clear();
        var page = new StackPanel { Margin = new Thickness(22, 8, 26, 28), MaxWidth = 1000 };
        page.Children.Add(new TextBlock
        {
            Text = AutomationProperties.GetName(item),
            FontFamily = new FontFamily("Segoe UI Variable Display, Segoe UI"),
            FontSize = 28,
            FontWeight = FontWeights.SemiBold,
        });
        build(page);
        _scroll.Content = page;
        if (top)
            _scroll.ScrollToTop();
        Sync();
    }

    private void OnSaved(string json)
    {
        // A slider saves on every step; one pass afterwards is enough.
        if (_syncQueued)
            return;
        _syncQueued = true;
        Dispatcher.InvokeAsync(() =>
        {
            _syncQueued = false;
            Sync();
        }, System.Windows.Threading.DispatcherPriority.Background);
    }

    private void Sync()
    {
        if (_syncing)
            return;
        _syncing = true;
        try
        {
            foreach (var action in _sync.ToArray())
                action();
        }
        finally
        {
            _syncing = false;
        }
    }

    // ---- Building blocks ----

    private static TextBlock Glyph(string glyph, double size, Thickness margin) => new()
    {
        Text = glyph,
        FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"),
        FontSize = size,
        Margin = margin,
        VerticalAlignment = VerticalAlignment.Center,
    };

    private static TextBlock Header(string text) => new() { Text = text, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 22, 0, 8) };

    /// <summary>A card with one or more rows, a line between them.</summary>
    private static Border Card(params UIElement[] rows)
    {
        var stack = new StackPanel();
        foreach (var row in rows)
        {
            if (stack.Children.Count > 0)
            {
                var line = new Border { Height = 1 };
                line.SetResourceReference(Border.BackgroundProperty, "Settings.Border");
                stack.Children.Add(line);
            }
            stack.Children.Add(row);
        }
        var card = new Border { Child = stack, CornerRadius = new CornerRadius(6), BorderThickness = new Thickness(1), Margin = new Thickness(0, 0, 0, 4) };
        card.SetResourceReference(Border.BackgroundProperty, "Settings.Card");
        card.SetResourceReference(Border.BorderBrushProperty, "Settings.Border");
        return card;
    }

    /// <summary>Icon, title with an optional explanation, and the control on the right.</summary>
    private static Grid Row(string? glyph, string title, string? hint, FrameworkElement? control) => Row(glyph, title, hint, control, out _);

    private static Grid Row(string? glyph, string title, string? hint, FrameworkElement? control, out TextBlock hintText)
    {
        var row = new Grid { MinHeight = 64 };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(56) });
        row.ColumnDefinitions.Add(new ColumnDefinition());
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        if (glyph is not null)
        {
            var icon = Glyph(glyph, 20, default);
            icon.HorizontalAlignment = HorizontalAlignment.Center;
            row.Children.Add(icon);
        }
        hintText = new TextBlock { FontSize = 12, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 1, 0, 0) };
        hintText.SetResourceReference(TextBlock.ForegroundProperty, "Settings.Dim");
        SetHint(hintText, hint);
        var text = new StackPanel
        {
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 10, 16, 10),
            Children = { new TextBlock { Text = title, TextWrapping = TextWrapping.Wrap }, hintText },
        };
        Grid.SetColumn(text, 1);
        row.Children.Add(text);
        if (control is not null)
        {
            control.Margin = new Thickness(0, 0, 16, 0);
            if (AutomationProperties.GetName(control).Length == 0)
                AutomationProperties.SetName(control, title);
            Grid.SetColumn(control, 2);
            row.Children.Add(control);
        }
        return row;
    }

    private static void SetHint(TextBlock block, string? hint)
    {
        block.Text = hint ?? "";
        block.Visibility = string.IsNullOrEmpty(hint) ? Visibility.Collapsed : Visibility.Visible;
    }

    private CheckBox Switch(Func<bool> get, Action<bool> set)
    {
        var box = new CheckBox();
        _sync.Add(() => box.IsChecked = get());
        box.Click += (_, _) => set(box.IsChecked == true);
        return box;
    }

    private Grid SwitchRow(string? glyph, string title, string? hint, Func<bool> get, Action<bool> set) => Row(glyph, title, hint, Switch(get, set));

    /// <summary>
    /// A row with a slider and its value. The texts are those of the menus' sliders, "Blur: 35%": what is before the
    /// colon is the title. A translation without a colon keeps the whole text as the title, without a separate value.
    /// </summary>
    private Grid SliderRow(string? glyph, Func<int, string> text, string? hint, int min, int max, Func<int> get, Action<int> set, int step = 1, Func<bool>? enabled = null)
    {
        static (string Title, string Value) Split(string s)
        {
            var colon = s.IndexOf(':');
            return colon < 0 ? (s, "") : (s[..colon].TrimEnd(), s[(colon + 1)..].Trim());
        }
        var (title, _) = Split(text(get()));
        var value = new TextBlock { VerticalAlignment = VerticalAlignment.Center, TextAlignment = TextAlignment.Right, MinWidth = 64, Margin = new Thickness(0, 0, 12, 0) };
        var slider = new Slider
        {
            Minimum = min,
            Maximum = max,
            Width = SliderWidth,
            TickFrequency = step,
            SmallChange = step,
            LargeChange = step * 10,
            IsSnapToTickEnabled = true,
            IsMoveToPointEnabled = true,
        };
        AutomationProperties.SetName(slider, title);
        var row = Row(glyph, title, hint, new StackPanel { Orientation = Orientation.Horizontal, Children = { value, slider } });
        slider.ValueChanged += (_, e) =>
        {
            value.Text = Split(text((int)Math.Round(e.NewValue))).Value;
            if (!_syncing)
                set((int)Math.Round(e.NewValue));
        };
        _sync.Add(() =>
        {
            // Not under the mouse: a pass queued by an earlier step would pull the knob back.
            if (!slider.IsMouseCaptureWithin)
                slider.Value = get();
            value.Text = Split(text((int)Math.Round(slider.Value))).Value;
            slider.IsEnabled = enabled?.Invoke() ?? true;
        });
        return row;
    }

    private Grid ChoiceRow<T>(string? glyph, string title, string? hint, IReadOnlyList<(T Value, string Text)> choices, Func<T> get, Action<T> set)
    {
        var box = new ComboBox { Width = 240 };
        foreach (var (_, text) in choices)
            box.Items.Add(text);
        void Show()
        {
            var now = get();
            for (var i = 0; i < choices.Count; i++)
            {
                if (EqualityComparer<T>.Default.Equals(choices[i].Value, now))
                    box.SelectedIndex = i;
            }
        }
        _sync.Add(Show);
        box.SelectionChanged += (_, _) =>
        {
            if (!_syncing && box.SelectedIndex >= 0)
                set(choices[box.SelectedIndex].Value);
        };
        // The wheel scrolls the page; on a closed list it would quietly change the setting.
        box.PreviewMouseWheel += (_, e) =>
        {
            if (box.IsDropDownOpen)
                return;
            e.Handled = true;
            _scroll.ScrollToVerticalOffset(_scroll.VerticalOffset - e.Delta / 2.0);
        };
        return Row(glyph, title, hint, box);
    }

    private Button Button(string text, Action action, bool accent = false)
    {
        var button = new Button { Content = text };
        if (accent)
            button.Style = (Style)FindResource("AccentButton");
        AutomationProperties.SetName(button, text);
        button.Click += (_, _) => action();
        return button;
    }

    private static StackPanel Side(params FrameworkElement[] controls)
    {
        var panel = new StackPanel { Orientation = Orientation.Horizontal };
        foreach (var control in controls)
        {
            if (panel.Children.Count > 0)
                control.Margin = new Thickness(8, 0, 0, 0);
            panel.Children.Add(control);
        }
        return panel;
    }

    // ---- Colours ----

    private void ApplyTheme() => ApplyTheme(App.WindowsUsesDarkApps());

    private void ApplyTheme(bool dark)
    {
        var page = App.Brush(dark ? 0xFF202020 : 0xFFF3F3F3);
        var handle = new WindowInteropHelper(this).Handle;
        if (handle != IntPtr.Zero)
        {
            Native.SetDarkTitleBar(handle, dark);
            Native.SetTitleBarColor(handle, page.Color);
        }
        void Set(string name, uint argb) => Resources["Settings." + name] = App.Brush(argb);
        Resources["Settings.Page"] = page;
        Set("Text", dark ? 0xFFFFFFFF : 0xFF1B1B1B);
        Set("Dim", dark ? 0xC8FFFFFF : 0x9E000000);
        Set("Card", dark ? 0x0DFFFFFFu : 0xB3FFFFFF);
        Set("Border", dark ? 0x33000000u : 0x17000000u);
        Set("Hover", dark ? 0x0FFFFFFFu : 0x0A000000u);
        Set("Selected", dark ? 0x17FFFFFFu : 0x0F000000u);
        Set("Control", dark ? 0x12FFFFFFu : 0xC0FFFFFF);
        Set("Strong", dark ? 0x99FFFFFF : 0x99000000);
        Set("Track", dark ? 0x66FFFFFFu : 0x55000000u);
        Set("Knob", dark ? 0xFF454545 : 0xFFFFFFFF);
        Set("Popup", dark ? 0xFF2C2C2C : 0xFFFCFCFC);
        Set("OnAccent", dark ? 0xFF000000 : 0xFFFFFFFF);
        Set("Accent", Accent(dark));
    }

    /// <summary>The shade of the Windows accent colour its own switches use: a light one on dark, a dark one on light.</summary>
    private static uint Accent(bool dark)
    {
        // Eight RGBA colours: three lighter shades, the accent, three darker ones and a spare.
        using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Explorer\Accent");
        if (key?.GetValue("AccentPalette") is not byte[] { Length: >= 32 } palette)
            return dark ? 0xFF60CDFF : 0xFF005FB8;
        var i = (dark ? 1 : 4) * 4;
        return 0xFF000000 | (uint)palette[i] << 16 | (uint)palette[i + 1] << 8 | palette[i + 2];
    }
}
