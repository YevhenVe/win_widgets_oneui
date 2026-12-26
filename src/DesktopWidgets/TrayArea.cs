using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Microsoft.Win32;

namespace DesktopWidgets;

/// <summary>A program's notification icon.</summary>
internal sealed class TrayItem
{
    public required string Key { get; init; } // stays the same over restarts and updates of the program
    public required IntPtr Window { get; init; }
    public required uint Id { get; init; }
    public required string Exe { get; init; }
    public Guid Guid { get; init; }
    public int Callback { get; set; }
    public uint Version { get; set; }
    public string Tip { get; set; } = "";
    public ImageSource? Icon { get; set; }
    public bool Hidden { get; set; } // by the program itself

    /// <summary>Windows' own volume, network and battery: shown unless hidden here, and they belong to the quick settings.</summary>
    public bool IsSystem => IsSound || IsNetwork || IsBattery;
    public bool IsBattery => Guid.ToString() == "7820ae75-23e3-4229-82c1-e41cb67d5b9c";
    public bool IsSound => Guid.ToString() == "7820ae73-23e3-4229-82c1-e41cb67d5b9c";
    public bool IsNetwork => Guid.ToString() == "7820ae74-23e3-4229-82c1-e41cb67d5b9c";
}

/// <summary>
/// The dock's own notification area. Programs send their icons to the first window of class Shell_TrayWnd, so an
/// invisible one is kept in front of the taskbar's. Every message goes on to Explorer, which therefore stays
/// complete: when this window goes away, for whatever reason, nothing has to be put back. It has its own thread,
/// as programs wait for the answer.
/// </summary>
internal sealed class TrayArea : IDisposable
{
    public const string WindowTitle = "PillsWidgetsTrayArea";
    private const string ClassName = "Shell_TrayWnd";

    private readonly List<TrayItem> _items = new();
    private readonly WndProc _proc; // kept alive for the window
    private readonly Thread _thread;
    private IntPtr _window;

    /// <summary>Icons came, went or changed. Raised on the area's own thread.</summary>
    public event Action? Changed;

    /// <summary>Where each icon is on screen, for programs that open something next to theirs.</summary>
    public ConcurrentDictionary<string, Native.RECT> Places { get; } = new();

    public TrayArea()
    {
        _proc = Handle;
        _thread = new Thread(Run) { IsBackground = true, Name = "Tray area" };
        _thread.SetApartmentState(ApartmentState.STA);
    }

    public void Start() => _thread.Start();

    public List<TrayItem> Items()
    {
        lock (_items)
            return _items.Where(i => !i.Hidden && i.Icon is not null).ToList();
    }

    public void Dispose()
    {
        if (_window != IntPtr.Zero)
            PostMessage(_window, WM_CLOSE, IntPtr.Zero, IntPtr.Zero);
        if (_thread.IsAlive)
            _thread.Join(1500);
    }

    private void Run()
    {
        var instance = GetModuleHandle(null);
        var type = new WNDCLASS { lpfnWndProc = Marshal.GetFunctionPointerForDelegate(_proc), hInstance = instance, lpszClassName = ClassName };
        RegisterClass(ref type);
        _window = CreateWindowEx(WS_EX_TOPMOST | WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE, ClassName, WindowTitle, WS_POPUP, 0, 0, 0, 0, IntPtr.Zero, IntPtr.Zero, instance, IntPtr.Zero);
        if (_window == IntPtr.Zero)
            return;
        ChangeWindowMessageFilterEx(_window, WM_COPYDATA, 1, IntPtr.Zero);
        WindowsTaskbar.MarkBand(_window);
        KeepFirst();
        SetTimer(_window, new IntPtr(1), 250, IntPtr.Zero);
        // Programs add their icons again on this message, as after a restart of Explorer.
        PostMessage(new IntPtr(0xFFFF), RegisterWindowMessage("TaskbarCreated"), IntPtr.Zero, IntPtr.Zero);
        while (GetMessage(out var msg, IntPtr.Zero, 0, 0) > 0)
            DispatchMessage(ref msg);
    }

    private int _ticks;

    private IntPtr Handle(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam)
    {
        switch (msg)
        {
            case WM_COPYDATA:
                return CopyData(wParam, lParam);
            case WM_TIMER:
                WindowsTaskbar.MarkBand(hwnd);
                KeepFirst();
                if (++_ticks % 8 == 0)
                    RemoveDead();
                return IntPtr.Zero;
            case WM_CLOSE:
                DestroyWindow(hwnd);
                return IntPtr.Zero;
            case WM_DESTROY:
                _window = IntPtr.Zero;
                PostQuitMessage(0);
                return IntPtr.Zero;
        }
        // The rest that programs send to the taskbar is for the real one.
        if (msg >= WM_USER && WindowsTaskbar.Tray is var tray && tray != IntPtr.Zero)
            return Forward(tray, msg, wParam, lParam);
        return DefWindowProc(hwnd, msg, wParam, lParam);
    }

    private void KeepFirst()
    {
        if (_window != IntPtr.Zero && Native.FindWindow(ClassName, null) != _window)
            Native.SetWindowPos(_window, new IntPtr(-1), 0, 0, 0, 0, Native.SWP_NOSIZE | Native.SWP_NOMOVE | Native.SWP_NOACTIVATE);
    }

    private IntPtr CopyData(IntPtr wParam, IntPtr lParam)
    {
        var added = false;
        try
        {
            var data = Marshal.PtrToStructure<COPYDATASTRUCT>(lParam);
            if (data.dwData == new IntPtr(1) && data.cbData >= 8 + 24)
            {
                var bytes = new byte[data.cbData];
                Marshal.Copy(data.lpData, bytes, 0, bytes.Length);
                added = Notify(bytes);
            }
            else if (data.dwData == IntPtr.Zero && data.cbData >= 64)
            {
                // SHAppBarMessage: shell32 sends it to the first Shell_TrayWnd, which is this stand-in.
                // Calls that answer through shared memory (ABM_GETTASKBARPOS, ABM_QUERYPOS, ABM_SETPOS)
                // carry a block allocated for this process. Explorer can't follow it when the call comes
                // from this process itself, where it is a plain pointer. Proxy it with a block allocated
                // for Explorer, the same way DockSpace.Position sends the dock's own calls.
                var bytes = new byte[data.cbData];
                Marshal.Copy(data.lpData, bytes, 0, bytes.Length);
                if (AppBar(wParam, bytes) is { } proxied)
                    return proxied;
            }
            else if (data.dwData == new IntPtr(3) && data.cbData >= 40)
            {
                var bytes = new byte[data.cbData];
                Marshal.Copy(data.lpData, bytes, 0, bytes.Length);
                if (Place(bytes) is { } place)
                    return place;
            }
        }
        catch (Exception)
        {
            // Whatever a program sends must not take the area down; Explorer still gets it.
        }
        var answer = WindowsTaskbar.Tray is var tray && tray != IntPtr.Zero ? Forward(tray, WM_COPYDATA, wParam, lParam) : IntPtr.Zero;
        // Explorer refuses an icon it still has. It is new here, and some programs would give up on a no.
        return added ? new IntPtr(1) : answer;
    }

    private static IntPtr Forward(IntPtr tray, int msg, IntPtr wParam, IntPtr lParam) =>
        SendMessageTimeout(tray, msg, wParam, lParam, SMTO_ABORTIFHUNG, 3000, out var result) == IntPtr.Zero ? IntPtr.Zero : result;

    /// <summary>
    /// An SHAppBarMessage call that arrived at the stand-in, proxied to Explorer. The buffer is the
    /// 64 byte form shell32 sends: a 40 byte APPBARDATA, the call at 40, a shared block handle at 48
    /// and the caller's process at 56. Null when there is no shared block to proxy, so the caller
    /// forwards the message as it is.
    /// </summary>
    private static IntPtr? AppBar(IntPtr wParam, byte[] bytes)
    {
        var block = new IntPtr(BitConverter.ToInt64(bytes, 48));
        var caller = BitConverter.ToUInt32(bytes, 56);
        var tray = WindowsTaskbar.Tray;
        if (block == IntPtr.Zero || caller == 0 || tray == IntPtr.Zero)
            return null;
        GetWindowThreadProcessId(tray, out var explorer);
        if (explorer == 0)
            return null;
        var bar = new byte[40];
        var old = SHLockShared(block, caller);
        if (old == IntPtr.Zero)
            return null;
        Marshal.Copy(old, bar, 0, bar.Length);
        SHUnlockShared(old);
        var pinned = GCHandle.Alloc(bar, GCHandleType.Pinned);
        IntPtr shared;
        try
        {
            shared = SHAllocShared(pinned.AddrOfPinnedObject(), bar.Length, explorer);
        }
        finally
        {
            pinned.Free();
        }
        if (shared == IntPtr.Zero)
            return null;
        try
        {
            var sent = (byte[])bytes.Clone();
            BitConverter.GetBytes(shared.ToInt64()).CopyTo(sent, 48);
            BitConverter.GetBytes(explorer).CopyTo(sent, 56);
            var body = Marshal.AllocHGlobal(sent.Length);
            try
            {
                Marshal.Copy(sent, 0, body, sent.Length);
                var copy = new COPYDATASTRUCT { dwData = IntPtr.Zero, cbData = sent.Length, lpData = body };
                var copyPtr = Marshal.AllocHGlobal(Marshal.SizeOf<COPYDATASTRUCT>());
                try
                {
                    Marshal.StructureToPtr(copy, copyPtr, false);
                    var answer = Forward(tray, WM_COPYDATA, wParam, copyPtr);
                    var changed = SHLockShared(shared, explorer);
                    if (changed != IntPtr.Zero)
                    {
                        Marshal.Copy(changed, bar, 0, bar.Length);
                        SHUnlockShared(changed);
                        var back = SHLockShared(block, caller);
                        if (back != IntPtr.Zero)
                        {
                            Marshal.Copy(bar, 0, back, bar.Length);
                            SHUnlockShared(back);
                        }
                    }
                    return answer;
                }
                finally
                {
                    Marshal.FreeHGlobal(copyPtr);
                }
            }
            finally
            {
                Marshal.FreeHGlobal(body);
            }
        }
        finally
        {
            SHFreeShared(shared, explorer);
        }
    }

    [DllImport("shlwapi.dll")]
    private static extern IntPtr SHAllocShared(IntPtr data, int size, uint process);

    [DllImport("shlwapi.dll")]
    private static extern IntPtr SHLockShared(IntPtr block, uint process);

    [DllImport("shlwapi.dll")]
    private static extern bool SHUnlockShared(IntPtr data);

    [DllImport("shlwapi.dll")]
    private static extern bool SHFreeShared(IntPtr block, uint process);

    /// <summary>Shell_NotifyIcon: an 8 byte header, then NOTIFYICONDATA with 32 bit handles. True when an icon was added.</summary>
    private bool Notify(byte[] d)
    {
        const int at = 8;
        uint U(int offset) => at + offset + 4 <= d.Length ? BitConverter.ToUInt32(d, at + offset) : 0;
        if (BitConverter.ToUInt32(d, 0) != 0x34753423)
            return false;
        var action = BitConverter.ToUInt32(d, 4);
        var window = new IntPtr((int)U(4));
        var (id, flags) = (U(8), U(12));
        var guid = (flags & NIF_GUID) != 0 && at + 952 <= d.Length ? new Guid(d.AsSpan(at + 936, 16)) : Guid.Empty;
        lock (_items)
        {
            var item = _items.FirstOrDefault(i => guid != Guid.Empty ? i.Guid == guid : i.Window == window && i.Id == id);
            if (action == NIM_DELETE)
            {
                if (item is not null)
                    _items.Remove(item);
            }
            else if (action == NIM_SETVERSION)
            {
                if (item is not null)
                    item.Version = U(800);
                return false;
            }
            else if (action is NIM_ADD or NIM_MODIFY)
            {
                // An icon with a GUID may be changed by that alone, without its window (Muse shows its icon this way).
                if (window == IntPtr.Zero && item is not null)
                    window = item.Window;
                var isNew = item is null || item.Window != window;
                if (isNew)
                {
                    if (!IsWindow(window))
                        return false;
                    var old = item;
                    if (old is not null)
                        _items.Remove(old);
                    var exe = ExeOf(window);
                    item = new TrayItem { Key = $"{Path.GetFileName(exe)}|{(guid != Guid.Empty ? guid.ToString() : id)}".ToLowerInvariant(), Window = window, Id = id, Exe = exe, Guid = guid };
                    _items.Add(item);
                }
                if ((flags & NIF_MESSAGE) != 0)
                    item!.Callback = (int)U(16);
                if ((flags & NIF_ICON) != 0)
                    item!.Icon = Picture(new IntPtr((int)U(20)));
                if ((flags & NIF_TIP) != 0 && at + 280 <= d.Length)
                    item!.Tip = Encoding.Unicode.GetString(d, at + 24, 256).Split('\0')[0];
                if ((flags & NIF_STATE) != 0 && (U(284) & NIS_HIDDEN) != 0)
                    item!.Hidden = (U(280) & NIS_HIDDEN) != 0;
                Changed?.Invoke();
                return isNew && action == NIM_ADD;
            }
            else
            {
                return false;
            }
        }
        Changed?.Invoke();
        return false;
    }

    /// <summary>Shell_NotifyIconGetRect: asks for one corner at a time.</summary>
    private IntPtr? Place(byte[] d)
    {
        var part = BitConverter.ToInt32(d, 4);
        var window = new IntPtr(BitConverter.ToInt32(d, 16));
        var id = BitConverter.ToUInt32(d, 20);
        var guid = new Guid(d.AsSpan(24, 16));
        string? key;
        lock (_items)
            key = _items.FirstOrDefault(i => guid != Guid.Empty ? i.Guid == guid : i.Window == window && i.Id == id)?.Key;
        if (key is null || !(Places.TryGetValue(key, out var r) || Places.TryGetValue("", out r)))
            return null;
        return part switch
        {
            1 => Pair(r.Left, r.Top),
            2 => Pair(r.Right - r.Left, r.Bottom - r.Top),
            _ => null,
        };
    }

    private void RemoveDead()
    {
        int removed;
        lock (_items)
            removed = _items.RemoveAll(i => !IsWindow(i.Window));
        if (removed > 0)
            Changed?.Invoke();
    }

    private static ImageSource? Picture(IntPtr icon)
    {
        if (icon == IntPtr.Zero)
            return null;
        try
        {
            var image = Imaging.CreateBitmapSourceFromHIcon(icon, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
            image.Freeze();
            return image;
        }
        catch (Exception)
        {
            return null; // the program has already destroyed it
        }
    }

    // Clicks

    public enum Click
    {
        Left,
        Double,
        Right,
    }

    /// <summary>Tells the icon's program about a click, the way the taskbar does.</summary>
    public static void Send(TrayItem item, Click click)
    {
        GetWindowThreadProcessId(item.Window, out var pid);
        AllowSetForegroundWindow((int)pid); // or its menu would open behind and not close
        foreach (var msg in click switch
        {
            Click.Left => new[] { 0x0201, 0x0202 }, // button down, up
            Click.Double => new[] { 0x0203, 0x0202 },
            _ => new[] { 0x0204, 0x0205 },
        })
            Post(item, msg);
        if (item.Version >= 3 && click != Click.Double)
            Post(item, click == Click.Right ? 0x007B : 0x0400); // WM_CONTEXTMENU, NIN_SELECT
    }

    private static void Post(TrayItem item, int msg)
    {
        if (item.Callback == 0)
            return;
        GetCursorPos(out var mouse);
        if (item.Version >= 4)
            SendNotifyMessage(item.Window, item.Callback, Pair(mouse.X, mouse.Y), Pair(msg, (int)item.Id));
        else
            SendNotifyMessage(item.Window, item.Callback, new IntPtr(item.Id), new IntPtr(msg));
    }

    private static IntPtr Pair(int low, int high) => new(unchecked((int)((uint)(ushort)low | (uint)(ushort)high << 16)));

    // Names

    /// <summary>Whether Windows itself shows this icon outside its hidden ones: where to start from.</summary>
    public static bool IsPromoted(TrayItem item)
    {
        try
        {
            using var root = Registry.CurrentUser.OpenSubKey(@"Control Panel\NotifyIconSettings");
            foreach (var name in root?.GetSubKeyNames() ?? Array.Empty<string>())
            {
                using var entry = root!.OpenSubKey(name);
                if (entry?.GetValue("IsPromoted") is not 1 || entry.GetValue("ExecutablePath") is not string path)
                    continue;
                var same = item.Guid != Guid.Empty
                    ? Guid.TryParse(entry.GetValue("IconGuid") as string, out var guid) && guid == item.Guid
                    : entry.GetValue("UID") is int uid && unchecked((uint)uid) == item.Id;
                if (same && Path.GetFileName(path).Equals(Path.GetFileName(item.Exe), StringComparison.OrdinalIgnoreCase))
                    return true;
            }
        }
        catch (Exception)
        {
            // Then it starts among the hidden ones.
        }
        return false;
    }

    private static string ExeOf(IntPtr window)
    {
        GetWindowThreadProcessId(window, out var pid);
        return TaskbarApps.ExePath(pid) ?? "";
    }

    // Interop

    private const int WM_DESTROY = 0x0002, WM_CLOSE = 0x0010, WM_COPYDATA = 0x004A, WM_TIMER = 0x0113, WM_USER = 0x0400;
    private const uint NIM_ADD = 0, NIM_MODIFY = 1, NIM_DELETE = 2, NIM_SETVERSION = 4;
    private const uint NIF_MESSAGE = 1, NIF_ICON = 2, NIF_TIP = 4, NIF_STATE = 8, NIF_GUID = 0x20, NIS_HIDDEN = 1;
    private const uint WS_POPUP = 0x80000000, WS_EX_TOPMOST = 0x8, WS_EX_TOOLWINDOW = 0x80, WS_EX_NOACTIVATE = 0x08000000, SMTO_ABORTIFHUNG = 2;

    private delegate IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam);

    [StructLayout(LayoutKind.Sequential)]
    private struct COPYDATASTRUCT
    {
        public IntPtr dwData;
        public int cbData;
        public IntPtr lpData;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct WNDCLASS
    {
        public uint style;
        public IntPtr lpfnWndProc;
        public int cbClsExtra, cbWndExtra;
        public IntPtr hInstance, hIcon, hCursor, hbrBackground;
        public string? lpszMenuName;
        public string lpszClassName;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct POINT
    {
        public int X, Y;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MSG
    {
        public IntPtr hwnd;
        public int message;
        public IntPtr wParam, lParam;
        public int time;
        public POINT pt;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr GetModuleHandle(string? name);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern ushort RegisterClass(ref WNDCLASS type);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr CreateWindowEx(uint exStyle, string type, string title, uint style, int x, int y, int w, int h, IntPtr parent, IntPtr menu, IntPtr instance, IntPtr param);

    [DllImport("user32.dll")]
    private static extern bool DestroyWindow(IntPtr hwnd);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr DefWindowProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetMessage(out MSG msg, IntPtr hwnd, int min, int max);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr DispatchMessage(ref MSG msg);

    [DllImport("user32.dll")]
    private static extern void PostQuitMessage(int code);

    [DllImport("user32.dll")]
    private static extern IntPtr SetTimer(IntPtr hwnd, IntPtr id, uint ms, IntPtr proc);

    [DllImport("user32.dll")]
    private static extern bool IsWindow(IntPtr hwnd);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern bool PostMessage(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern bool SendNotifyMessage(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr SendMessageTimeout(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, uint flags, uint ms, out IntPtr result);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int RegisterWindowMessage(string message);

    [DllImport("user32.dll")]
    private static extern bool ChangeWindowMessageFilterEx(IntPtr hwnd, int msg, uint action, IntPtr result);

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint pid);

    [DllImport("user32.dll")]
    private static extern bool AllowSetForegroundWindow(int process);

    [DllImport("user32.dll")]
    private static extern bool GetCursorPos(out POINT point);
}
