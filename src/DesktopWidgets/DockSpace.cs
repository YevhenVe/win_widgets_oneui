using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows.Interop;
using System.Windows.Threading;

namespace DesktopWidgets;

/// <summary>
/// Keeps the space under the dock free, so maximized and snapped windows end above it and follow its size. The dock
/// registers as an app bar, the way Windows offers for this. App bars only add to the Windows taskbar's own space,
/// so that one is set to hide by itself meanwhile and takes none. Windows remembers that switch over a restart; a
/// file notes that it is ours to undo, also when both processes were killed.
/// </summary>
internal sealed class DockSpace : IDisposable
{
    private const int CallbackMessage = 0x8001; // WM_APP + 1
    private static readonly string Note = Path.Combine(SettingsStore.Dir, "taskbar-autohide");

    private readonly HwndSource _window;
    private readonly DispatcherTimer _settle = new() { Interval = TimeSpan.FromMilliseconds(250) };
    private readonly Func<int?> _top; // where windows have to end, in screen pixels; null: no space is kept
    private readonly int _taskbarCreated = RegisterWindowMessage("TaskbarCreated");
    private bool _registered;
    private Native.RECT _rect;

    public DockSpace(Func<int?> top)
    {
        _top = top;
        _window = new HwndSource(new HwndSourceParameters("PillsWidgetsDockSpace") { Width = 0, Height = 0, WindowStyle = unchecked((int)0x80000000), ExtendedWindowStyle = 0x08000080 });
        _window.AddHook((IntPtr _, int msg, IntPtr wParam, IntPtr _, ref bool _) =>
        {
            if (msg == _taskbarCreated)
                _registered = false; // Explorer restarted and knows no app bars
            if (msg == _taskbarCreated || msg == CallbackMessage && wParam.ToInt64() == ABN_POSCHANGED)
                Update();
            return IntPtr.Zero;
        });
        _settle.Tick += (_, _) =>
        {
            _settle.Stop();
            Apply();
        };
    }

    /// <summary>Follows the dock shortly after its last change: every step moves all maximized windows.</summary>
    public void Update()
    {
        _settle.Stop();
        _settle.Interval = TimeSpan.FromMilliseconds(250);
        _settle.Start();
    }

    private void Apply()
    {
        if (_top() is not { } top)
        {
            Remove();
            RestoreTaskbar();
            return;
        }
        HideTaskbarByItself();
        var data = Data();
        if (!_registered)
        {
            data.Message = CallbackMessage;
            SHAppBarMessage(ABM_NEW, ref data);
            (_registered, _rect) = (true, default);
        }
        // Other app bars may already take some of the space; ours goes on top of them.
        var screen = Native.PrimaryMonitor();
        data.Edge = ABE_BOTTOM;
        data.Rect = new Native.RECT { Left = screen.Left, Top = top, Right = screen.Right, Bottom = screen.Bottom };
        SHAppBarMessage(ABM_QUERYPOS, ref data);
        data.Rect.Top = Math.Min(top, data.Rect.Bottom);
        if (data.Rect.Equals(_rect))
            return; // setting it notifies all other app bars, which would answer in turn
        _rect = data.Rect;
        SHAppBarMessage(ABM_SETPOS, ref data);
        // Explorer lets go of its taskbar's space a moment later, so look again until nothing changes.
        _settle.Interval = TimeSpan.FromMilliseconds(600);
        _settle.Start();
    }

    private void Remove()
    {
        if (!_registered)
            return;
        var data = Data();
        SHAppBarMessage(ABM_REMOVE, ref data);
        _registered = false;
    }

    public void Dispose()
    {
        _settle.Stop();
        Remove();
        RestoreTaskbar();
        _window.Dispose();
    }

    private AppBarData Data() => new() { Size = Marshal.SizeOf<AppBarData>(), Window = _window.Handle };

    private static void HideTaskbarByItself()
    {
        var state = State();
        if ((state & ABS_AUTOHIDE) != 0)
            return; // done already, or the user's own choice
        try
        {
            Directory.CreateDirectory(SettingsStore.Dir);
            File.WriteAllText(Note, "The Windows taskbar was set to hide by itself while the PillsWidgets dock is on.");
        }
        catch (Exception)
        {
            return; // without the note it might stay that way
        }
        SetState(state | ABS_AUTOHIDE);
    }

    /// <summary>Undoes the switch if the dock made it.</summary>
    public static void RestoreTaskbar()
    {
        try
        {
            if (!File.Exists(Note) || Native.FindWindow("Shell_TrayWnd", null) == IntPtr.Zero)
                return;
            SetState(State() & ~ABS_AUTOHIDE);
            File.Delete(Note);
        }
        catch (Exception)
        {
            // Tried again at the next start.
        }
    }

    private static int State()
    {
        var data = new AppBarData { Size = Marshal.SizeOf<AppBarData>() };
        return (int)SHAppBarMessage(ABM_GETSTATE, ref data);
    }

    private static void SetState(int state)
    {
        var data = new AppBarData { Size = Marshal.SizeOf<AppBarData>(), Window = Native.FindWindow("Shell_TrayWnd", null), Param = new IntPtr(state) };
        SHAppBarMessage(ABM_SETSTATE, ref data);
    }

    private const int ABM_NEW = 0, ABM_REMOVE = 1, ABM_QUERYPOS = 2, ABM_SETPOS = 3, ABM_GETSTATE = 4, ABM_SETSTATE = 10;
    private const int ABN_POSCHANGED = 1, ABS_AUTOHIDE = 1, ABE_BOTTOM = 3;

    [StructLayout(LayoutKind.Sequential)]
    private struct AppBarData
    {
        public int Size;
        public IntPtr Window;
        public int Message;
        public int Edge;
        public Native.RECT Rect;
        public IntPtr Param;
    }

    [DllImport("shell32.dll")]
    private static extern IntPtr SHAppBarMessage(int message, ref AppBarData data);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int RegisterWindowMessage(string message);
}
