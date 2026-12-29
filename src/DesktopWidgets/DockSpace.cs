using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows.Interop;
using System.Windows.Threading;

namespace DesktopWidgets;

/// <summary>
/// Keeps the space under the dock free, so maximized and snapped windows end beside it and follow its size. The dock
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
    private readonly Func<(DockEdge Edge, int End)?> _end; // where windows have to end, in screen pixels: at the edge of the screen itself they get all of it; null: Windows' own taskbar decides
    private DockEdge _edge; // the side registered
    private readonly int _taskbarCreated = RegisterWindowMessage("TaskbarCreated");
    private bool _registered;
    private int _thickness = -1; // of the strip set last; -1: none yet
    private int _tries, _waits, _restarts, _wrong;

    public DockSpace(Func<(DockEdge Edge, int End)?> end)
    {
        _end = end;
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
            if (CardWindow.Moving)
                return; // comes again
            _settle.Stop();
            Apply();
        };
    }

    /// <summary>Follows the dock shortly after its last change: every step moves all maximized windows.</summary>
    public void Update()
    {
        (_tries, _waits, _restarts) = (0, 0, 0);
        Settle(250);
    }

    /// <summary>
    /// Called every second: Windows tells nobody when its taskbar gives its space back late. Once for every time windows
    /// have ended in the wrong place for a while, as another program may insist on it.
    /// </summary>
    public void Watch()
    {
        if (_end() is not var (edge, end) || Beyond(edge, Native.WorkArea(), end) == 0)
            _wrong = 0;
        else if (++_wrong == 5)
            Update();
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
        if (_end() is not var (edge, end))
        {
            Remove();
            RestoreTaskbar();
            return;
        }
        HideTaskbarByItself();
        if (!_registered && TaskbarStays())
        {
            // It keeps its space until it has slid away, and other bars line up on it. Now and then Explorer notes the
            // switch but leaves it where it is; off and on again gets it going.
            if (++_waits <= 15)
            {
                Settle(200);
                return;
            }
            if (File.Exists(Note) && _restarts++ < 3)
            {
                _waits = 0;
                SetState(State() & ~ABS_AUTOHIDE);
                Settle(300);
                return;
            }
        }
        if (Beyond(edge, Native.PrimaryMonitor(), end) <= 0)
        {
            Remove(); // windows get all of the screen: without the switch above, the Windows taskbar would keep its space
            return;
        }
        if (_registered && _edge != edge)
            Remove(); // starts over on the other side
        var data = Data();
        if (!_registered)
        {
            data.Message = CallbackMessage;
            SHAppBarMessage(ABM_NEW, ref data);
            (_registered, _thickness, _edge) = (true, -1, edge);
        }
        // Other app bars take space too, on either side of ours, and Explorer lets go of its taskbar's a moment late.
        // So go by where windows really end, and correct the strip until that is right.
        var error = Beyond(edge, Native.WorkArea(), end);
        if (_thickness >= 0 && error == 0)
            return;
        if (++_tries > 10 || _thickness == 0 && error < 0 && _tries > 3)
        {
            // Others take more than that by themselves. They may have lined up on what is gone by now: all over again.
            if (_restarts++ < 3)
            {
                Remove();
                (_tries, _waits) = (0, 0);
                Settle(400);
            }
            return;
        }
        Settle(400);
        if (_thickness == 0 && error < 0)
            return;
        var screen = Native.PrimaryMonitor();
        data.Edge = edge switch { DockEdge.Left => 0, DockEdge.Top => 1, DockEdge.Right => 2, _ => 3 }; // ABE_LEFT and so on
        data.Rect = Strip(edge, screen, Beyond(edge, screen, end));
        Position(ABM_QUERYPOS, ref data); // moved clear of other app bars there
        _thickness = Math.Clamp(_thickness < 0 ? Beyond(edge, data.Rect, end) : _thickness + error, 0, Beyond(edge, screen, end));
        data.Rect = Strip(edge, data.Rect, _thickness);
        Position(ABM_SETPOS, ref data);
    }

    /// <summary>How far the rectangle reaches past <paramref name="end"/> towards that side of the screen.</summary>
    private static int Beyond(DockEdge edge, Native.RECT r, int end) => edge switch
    {
        DockEdge.Left => end - r.Left,
        DockEdge.Top => end - r.Top,
        DockEdge.Right => r.Right - end,
        _ => r.Bottom - end,
    };

    /// <summary>The outer part of the rectangle, that thick.</summary>
    private static Native.RECT Strip(DockEdge edge, Native.RECT r, int thickness)
    {
        switch (edge)
        {
            case DockEdge.Left: r.Right = r.Left + thickness; break;
            case DockEdge.Top: r.Bottom = r.Top + thickness; break;
            case DockEdge.Right: r.Left = r.Right - thickness; break;
            default: r.Top = r.Bottom - thickness; break;
        }
        return r;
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

    /// <summary>Whether the Windows taskbar still keeps its space: it is on the screen and windows end beside it.</summary>
    private static bool TaskbarStays()
    {
        const int rest = 4; // pixels it leaves at the edge
        return Native.GetWindowRect(WindowsTaskbar.Tray, out var r) && Overlap(r, Native.PrimaryMonitor()) > rest && Overlap(r, Native.WorkArea()) <= 0;
    }

    /// <summary>The smaller side of what two rectangles share; none or less when they don't.</summary>
    private static int Overlap(Native.RECT a, Native.RECT b) =>
        Math.Min(Math.Min(a.Right, b.Right) - Math.Max(a.Left, b.Left), Math.Min(a.Bottom, b.Bottom) - Math.Max(a.Top, b.Top));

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
    private const int ABN_POSCHANGED = 1, ABS_AUTOHIDE = 1;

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
