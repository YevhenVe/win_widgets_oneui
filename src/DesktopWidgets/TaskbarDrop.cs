using System;
using System.Linq;
using System.Windows;
using System.Windows.Threading;

namespace DesktopWidgets;

/// <summary>Things dropped on the dock: files on an app's icon open in it, an app from the Start menu is pinned where it falls.</summary>
internal sealed partial class TaskbarWindow
{
    private const int OpenDelay = 700; // ms files rest on an icon before its window comes to the front, to drop them there
    private readonly DispatcherTimer _dropWait = new() { Interval = TimeSpan.FromMilliseconds(OpenDelay) };
    private AppButton? _dropOn;
    private bool _dropping;

    private void AttachDrops()
    {
        _dock.AllowDrop = true;
        _dock.DragEnter += OnDockDrag;
        _dock.DragOver += OnDockDrag;
        _dock.DragLeave += (_, _) => EndDrop();
        _dock.Drop += (_, e) =>
        {
            e.Handled = true;
            var (button, at) = (ButtonAt(e), PinPlace(e));
            EndDrop();
            if (Carried(e) is { } app)
                PinApp(app, at);
            else if (button is not null && e.Data.GetData(DataFormats.FileDrop) is string[] { Length: > 0 } files && Takes(button, files))
                button.App.Open(files);
        };
        _dropWait.Tick += (_, _) =>
        {
            _dropWait.Stop();
            if (_dropOn?.App.Windows.FirstOrDefault() is { } window && window != IntPtr.Zero)
                TaskbarApps.Activate(window);
        };
    }

    private void OnDockDrag(object sender, DragEventArgs e)
    {
        e.Handled = true;
        e.Effects = DragDropEffects.None;
        _dropping = true;
        if (Carried(e) is not null)
        {
            e.Effects = DragDropEffects.Copy;
            var at = PinPlace(e);
            var buttons = _apps.Children.OfType<AppButton>().ToList();
            for (var i = 0; i < buttons.Count; i++)
                buttons[i].Nudge(i < at ? -Cell / 4 : Cell / 4);
            return;
        }
        var button = ButtonAt(e);
        if (button is not null && e.Data.GetDataPresent(DataFormats.FileDrop) && e.Data.GetData(DataFormats.FileDrop) is string[] files && Takes(button, files))
            e.Effects = e.AllowedEffects.HasFlag(DragDropEffects.Link) ? DragDropEffects.Link : e.AllowedEffects & DragDropEffects.Copy;
        if (button == _dropOn)
            return;
        _dropOn?.Rise(0);
        _dropWait.Stop();
        _dropOn = button;
        button?.Rise(Raised);
        if (button is not null)
            _dropWait.Start();
    }

    /// <summary>What was held over the dock is gone or dropped.</summary>
    private void EndDrop()
    {
        _dropWait.Stop();
        _dropOn?.Rise(0);
        (_dropOn, _dropping) = (null, false);
        foreach (var button in _apps.Children.OfType<AppButton>())
            button.Nudge(0);
    }

    private static bool Takes(AppButton button, string[] files) => !button.App.IsExplorer || files.Any(System.IO.Directory.Exists);

    private static StartApp? Carried(DragEventArgs e) =>
        e.Data.GetDataPresent(StartMenuPanel.AppFormat) && e.Data.GetData(StartMenuPanel.AppFormat) is string id ? StartApps.All.FirstOrDefault(a => a.Id == id) : null;

    private AppButton? ButtonAt(DragEventArgs e) =>
        _apps.Children.OfType<AppButton>().FirstOrDefault(b => new Rect(b.RenderSize).Contains(e.GetPosition(b)));

    /// <summary>Its place among the pinned apps.</summary>
    private int PinPlace(DragEventArgs e)
    {
        var along = Along(e.GetPosition(_apps));
        return _apps.Children.OfType<AppButton>().Count(b => b.App.Pin is not null && b.Home(_apps) + Cell / 2 < along);
    }
}
