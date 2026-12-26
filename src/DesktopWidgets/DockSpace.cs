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
    private int _thickness = -1; // of the strip set last; -1: none yet
    private int _tries;

    public DockSpace(Func<int?> top)
    {
        _top = top;
        _window = new HwndSource(new HwndSourceParameters("PillsWidgetsDockSpace") { Width = 0, Height = 0, WindowStyle = unchecked((int)0x80000000), ExtendedWindowStyle = 0x08000080 });
        _window.AddHook((IntPtr _, int msg, IntPtr wParam, IntPtr _, ref bool _) =>
        {
            if (msg == _taskbarCreated)
                _registered = false; // Explorer restarted and knows no app bars
            if (msg == _taskbarCreated)
                Update();
            else if (msg == CallbackMessage && wParam.ToInt64() == ABN_POSCHANGED)
                Settle(250); // without a new set of tries, or two bars could answer each other forever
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
        _tries = 0;
        Settle(250);
    }

    /// <summary>The main monitor is another one: starts over there, as Explorer keeps app bars by monitor.</summary>
    public void ScreenChanged()
    {
        Remove();
        Update();
    }

    private void Settle(int ms)
    {
        _settle.Stop();
        _settle.Interval = TimeSpan.FromMilliseconds(ms);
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
            (_registered, _thickness) = (true, -1);
        }
        // Other app bars take space too, above or below ours, and Explorer lets go of its taskbar's a moment late.
        // So go by where windows really end, and correct the strip until that is right.
        var error = Native.WorkArea().Bottom - top;
        if (_thickness >= 0 && error == 0 || ++_tries > 10)
            return;
        Settle(400);
        if (_thickness == 0 && error < 0)
            return; // others take more than that by themselves, so far
        var screen = Native.PrimaryMonitor();
        data.Edge = ABE_BOTTOM;
        data.Rect = new Native.RECT { Left = screen.Left, Top = top, Right = screen.Right, Bottom = screen.Bottom };
        Position(ABM_QUERYPOS, ref data);
        _thickness = Math.Clamp(_thickness < 0 ? data.Rect.Bottom - top : _thickness + error, 0, screen.Bottom - top);
        data.Rect.Top = data.Rect.Bottom - _thickness;
        Position(ABM_SETPOS, ref data);
    }

    /// <summary>
    /// SHAppBarMessage for the calls that carry a rectangle, sent straight to Explorer's taskbar. The function itself
    /// would send them to the dock's own stand-in for it (see TrayArea) with a plain pointer, as that is in the same
    /// process, and Explorer can't follow it. The others hold no pointer and are passed on as they are.
    /// </summary>
    private static void Position(int message, ref AppBarData data)
    {
        var tray = WindowsTaskbar.Tray;
        GetWindowThreadProcessId(tray, out var explorer);
        if (tray == IntPtr.Zero || explorer == 0)
            return;
        var bar = new SentAppBar { Size = 40, Window = data.Window.ToInt32(), Message = data.Message, Edge = data.Edge, Rect = data.Rect };
        var block = SHAllocShared(ref bar, bar.Size, explorer);
        if (block == IntPtr.Zero)
            return;
        var body = Marshal.AllocHGlobal(Marshal.SizeOf<SentMessage>());
        try
        {
            Marshal.StructureToPtr(new SentMessage { Bar = bar, Call = message, Block = block, Process = explorer }, body, false);
            var copy = new CopyData { Length = Marshal.SizeOf<SentMessage>(), Data = body };
            SendMessageTimeout(tray, 0x004A, data.Window, ref copy, 2, 3000, out _); // WM_COPYDATA
            var changed = SHLockShared(block, explorer);
            if (changed == IntPtr.Zero)
                return;
            data.Rect = Marshal.PtrToStructure<SentAppBar>(changed).Rect;
            SHUnlockShared(changed);
        }
        finally
        {
            Marshal.FreeHGlobal(body);
            SHFreeShared(block, explorer);
        }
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
            if (!File.Exists(Note) || WindowsTaskbar.Tray == IntPtr.Zero)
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
        var data = new AppBarData { Size = Marshal.SizeOf<AppBarData>(), Window = WindowsTaskbar.Tray, Param = new IntPtr(state) };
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

    [StructLayout(LayoutKind.Sequential)]
    private struct SentAppBar // 40 bytes: APPBARDATA with a 32 bit window
    {
        public int Size, Window, Message, Edge;
        public Native.RECT Rect;
        public long Param;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct SentMessage // 64 bytes
    {
        public SentAppBar Bar;
        public int Call;
        public IntPtr Block;
        public uint Process;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct CopyData
    {
        public IntPtr Kind;
        public int Length;
        public IntPtr Data;
    }

    [DllImport("shlwapi.dll")]
    private static extern IntPtr SHAllocShared(ref SentAppBar data, int size, uint process);

    [DllImport("shlwapi.dll")]
    private static extern IntPtr SHLockShared(IntPtr block, uint process);

    [DllImport("shlwapi.dll")]
    private static extern bool SHUnlockShared(IntPtr data);

    [DllImport("shlwapi.dll")]
    private static extern bool SHFreeShared(IntPtr block, uint process);

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint process);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr SendMessageTimeout(IntPtr hwnd, int message, IntPtr wParam, ref CopyData data, uint flags, uint ms, out IntPtr result);

    [DllImport("shell32.dll")]
    private static extern IntPtr SHAppBarMessage(int message, ref AppBarData data);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int RegisterWindowMessage(string message);
}
