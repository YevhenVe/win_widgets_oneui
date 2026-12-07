using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Threading;

namespace DesktopWidgets;

/// <summary>
/// "A new version is available" card in the corner of the screen. The app's own window rather than a notification
/// area balloon: shells that replace the taskbar often drop those, and Windows 11 may hide them too.
/// </summary>
public sealed class UpdateNotice : Window
{
    private static UpdateNotice? _open;
    private readonly DispatcherTimer _timeout = new() { Interval = TimeSpan.FromMinutes(2) };

    public static void ShowFor(string version)
    {
        _open?.Close();
        _open = new UpdateNotice(version);
        _open.Closed += (_, _) => _open = null;
        _open.Show();
    }

    private UpdateNotice(string version)
    {
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        ResizeMode = ResizeMode.NoResize;
        ShowInTaskbar = false;
        ShowActivated = false;
        Topmost = true;
        SizeToContent = SizeToContent.WidthAndHeight;
        FontFamily = new FontFamily("Segoe UI Variable Text, Segoe UI");
        FontSize = 14;
        SetResourceReference(ForegroundProperty, "Menu.Text");

        var install = new Button { Content = Strings.UpdateInstall, IsDefault = true, MinWidth = 100, Padding = new Thickness(12, 4, 12, 4) };
        install.Click += (_, _) =>
        {
            Close();
            _ = Updater.InstallAsync();
        };
        var later = new Button { Content = Strings.UpdateLater, MinWidth = 80, Padding = new Thickness(12, 4, 12, 4), Margin = new Thickness(8, 0, 0, 0) };
        later.Click += (_, _) => Close();

        var card = new Border
        {
            CornerRadius = new CornerRadius(14),
            BorderThickness = new Thickness(1),
            Padding = new Thickness(18, 16, 18, 16),
            Margin = new Thickness(16), // room for the shadow
            Width = 340,
            Effect = new DropShadowEffect { BlurRadius = 18, ShadowDepth = 3, Opacity = 0.35 },
            Child = new StackPanel
            {
                Children =
                {
                    new StackPanel
                    {
                        Orientation = Orientation.Horizontal,
                        Children =
                        {
                            new Image { Source = AppIcon.Image, Width = 36, Height = 36 },
                            new StackPanel
                            {
                                Margin = new Thickness(12, 0, 0, 0),
                                VerticalAlignment = VerticalAlignment.Center,
                                Children =
                                {
                                    new TextBlock { Text = Strings.UpdateAvailableTitle(version), FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap, MaxWidth = 250 },
                                    new TextBlock { Text = Strings.UpdateNoticeText, Opacity = 0.75, TextWrapping = TextWrapping.Wrap, MaxWidth = 250, Margin = new Thickness(0, 2, 0, 0) },
                                },
                            },
                        },
                    },
                    new StackPanel
                    {
                        Orientation = Orientation.Horizontal,
                        HorizontalAlignment = HorizontalAlignment.Right,
                        Margin = new Thickness(0, 14, 0, 0),
                        Children = { install, later },
                    },
                },
            },
        };
        card.SetResourceReference(Border.BackgroundProperty, "Menu.Background");
        card.SetResourceReference(Border.BorderBrushProperty, "Menu.Border");
        Content = card;

        // Bottom right of the work area, clear of the taskbar wherever it is.
        Loaded += (_, _) =>
        {
            var area = SystemParameters.WorkArea;
            Left = area.Right - ActualWidth - 4;
            Top = area.Bottom - ActualHeight - 4;
        };
        _timeout.Tick += (_, _) => Close();
        _timeout.Start();
        Closed += (_, _) => _timeout.Stop();
    }
}
