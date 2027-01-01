using System;
using System.Runtime.InteropServices;
using System.Threading;

namespace DesktopWidgets;

/// <summary>
/// The Windows key pressed on its own opens the dock's Start menu. Combinations with it stay Windows' own. Instead of
/// the key's release Windows first gets a key that doesn't exist, so for it this was a combination too; that one is
/// registered as a hotkey here, and an app that is sent its hotkey may take the focus.
///
/// While a window run as administrator is in front, such as Task Manager, Windows keeps the keys from the hook. The
/// Windows key itself is registered as a hotkey for that: it arrives when it goes down, with the right to take the
/// focus. From then on a window of ours is in front and the hook gets the rest; if it turns out to be a combination,
/// the other window is put back in front before the second key gets through.
///
/// Nothing else in this process may register the keyboard for raw input: while a window of ours is in front, Windows
/// then leaves this hook out, and the key that should close the Start menu opens Windows' own.
/// </summary>
internal static class WinKey
{
    private const byte LeftWin = 0x5B, RightWin = 0x5C;
    private static byte Nothing = 0xE8; // a key no keyboard has
    private static readonly IntPtr Mark = new(0x50575354); // on what is sent from here
    private static readonly HookProc Hook = OnKey; // kept, as Windows calls it
    private static Action? _pressed;
    private static bool _alone, _hotkey, _seen;
    private static IntPtr _stand, _covered; // our window that takes the focus, and the one it was taken from
    private static uint _thread;

    /// <summary>Whether the key is ours now; else everything goes on to Windows.</summary>
    public static volatile bool Enabled;

    /// <summary>Shift, Ctrl, Alt or the Windows key was let go. Called within the hook, so it may only pass it on.</summary>
    public static volatile Action? ModifierUp;

    /// <param name="pressed">Called on a thread of its own.</param>
    public static void Start(Action pressed)
    {
        if (_pressed is not null)
            return;
        _pressed = pressed;
        // Every key on the PC waits for the hook, so it must not wait for the dock's drawing.
        new Thread(Listen) { IsBackground = true, Priority = ThreadPriority.Highest, Name = "Windows key" }.Start();
    }

    public static void Stop()
    {
        if (_thread != 0)
            PostThreadMessage(_thread, 0x0012, IntPtr.Zero, IntPtr.Zero); // WM_QUIT
    }

    private static void Listen()
    {
        _thread = GetCurrentThreadId();
        var hook = SetWindowsHookEx(13, Hook, GetModuleHandle(null), 0); // WH_KEYBOARD_LL
        _hotkey = RegisterHotKey(IntPtr.Zero, 1, 0x4008, Nothing); // Windows key, no repeats
        RegisterHotKey(IntPtr.Zero, 2, 0x4008, LeftWin);
        RegisterHotKey(IntPtr.Zero, 3, 0x4008, RightWin);
        // Off the screen and in no list: a tool window that Windows never brings to the front by itself.
        _stand = CreateWindowEx(0x08000080, "Static", "", 0x90000000, -32000, -32000, 1, 1, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero);
        while (GetMessage(out var message, IntPtr.Zero, 0, 0) > 0)
        {
            if (message.Message != 0x0312) // WM_HOTKEY
            {
                // For the window above. Left alone, a request to paint it comes again at once, without end.
                DispatchMessage(ref message);
                continue;
            }
            if (message.First == 1)
                _pressed?.Invoke();
            else if (!_seen && Enabled)
                TakeOver();
            _seen = false;
        }
        for (var id = 1; id <= 3; id++)
            UnregisterHotKey(IntPtr.Zero, id);
        if (_stand != IntPtr.Zero)
            DestroyWindow(_stand);
        if (hook != IntPtr.Zero)
            UnhookWindowsHookEx(hook);
        (_thread, _pressed) = (0, null);
    }

    /// <summary>The key went down where the hook couldn't see it.</summary>
    private static void TakeOver()
    {
        var front = GetForegroundWindow();
        if (_stand == IntPtr.Zero || !SetForegroundWindow(_stand))
            return;
        (_covered, _alone) = (front, true);
    }

    private static void GiveBack()
    {
        if (_covered != IntPtr.Zero && GetForegroundWindow() == _stand)
            SetForegroundWindow(_covered);
        _covered = IntPtr.Zero;
    }

    private static IntPtr OnKey(int code, IntPtr message, ref KeyInfo info)
    {
        if (code == 0 && info.Extra != Mark)
        {
            var down = message is 0x0100 or 0x0104; // WM_KEYDOWN, WM_SYSKEYDOWN
            if (!down && info.Key is LeftWin or RightWin or >= 0x10 and <= 0x12 or >= 0xA0 and <= 0xA5)
                ModifierUp?.Invoke();
            if (info.Key is LeftWin or RightWin)
            {
                if (down)
                {
                    _seen = true;
                    // Asked anew each time: after Win+L the release never comes.
                    if (!IsDown((int)info.Key))
                        _alone = Enabled && !IsDown(0x10) && !IsDown(0x11) && !IsDown(0x12); // Shift, Ctrl, Alt
                }
                else if (_alone)
                {
                    _alone = false;
                    _covered = IntPtr.Zero; // the menu takes over from here
                    Send(Nothing, 0);
                    Send(Nothing, 2);
                    Send((byte)info.Key, 3); // the release this one stood for
                    if (!_hotkey)
                        _pressed?.Invoke();
                    return 1;
                }
            }
            else if (down)
            {
                _alone = false;
                GiveBack();
            }
        }
        return CallNextHookEx(IntPtr.Zero, code, message, ref info);
    }

    private static bool IsDown(int key) => (GetAsyncKeyState(key) & 0x8000) != 0;

    private static void Send(byte key, uint flags) => keybd_event(key, 0, flags, Mark);

    private delegate IntPtr HookProc(int code, IntPtr message, ref KeyInfo info);

    [StructLayout(LayoutKind.Sequential)]
    private struct KeyInfo
    {
        public uint Key, Scan, Flags, Time;
        public IntPtr Extra;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct WindowMessage
    {
        public IntPtr Window;
        public uint Message;
        public IntPtr First, Second;
        public uint Time;
        public int X, Y;
        public uint Private;
    }

    [DllImport("user32.dll")]
    private static extern IntPtr SetWindowsHookEx(int kind, HookProc proc, IntPtr module, uint thread);

    [DllImport("user32.dll")]
    private static extern bool UnhookWindowsHookEx(IntPtr hook);

    [DllImport("user32.dll")]
    private static extern IntPtr CallNextHookEx(IntPtr hook, int code, IntPtr message, ref KeyInfo info);

    [DllImport("user32.dll")]
    private static extern bool RegisterHotKey(IntPtr hwnd, int id, uint modifiers, uint key);

    [DllImport("user32.dll")]
    private static extern bool UnregisterHotKey(IntPtr hwnd, int id);

    [DllImport("user32.dll")]
    private static extern int GetMessage(out WindowMessage message, IntPtr hwnd, uint from, uint to);

    [DllImport("user32.dll")]
    private static extern IntPtr DispatchMessage(ref WindowMessage message);

    [DllImport("user32.dll")]
    private static extern bool PostThreadMessage(uint thread, uint message, IntPtr first, IntPtr second);

    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll")]
    private static extern bool SetForegroundWindow(IntPtr hwnd);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, EntryPoint = "CreateWindowExW")]
    private static extern IntPtr CreateWindowEx(uint kind, string type, string name, uint style, int x, int y, int width, int height, IntPtr parent, IntPtr menu, IntPtr module, IntPtr argument);

    [DllImport("user32.dll")]
    private static extern bool DestroyWindow(IntPtr hwnd);

    [DllImport("user32.dll")]
    private static extern short GetAsyncKeyState(int key);

    [DllImport("user32.dll")]
    private static extern void keybd_event(byte key, byte scan, uint flags, IntPtr extra);

    [DllImport("kernel32.dll")]
    private static extern uint GetCurrentThreadId();

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr GetModuleHandle(string? name);
}
