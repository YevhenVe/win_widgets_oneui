using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32;

namespace DesktopWidgets;

/// <summary>The input languages set in Windows, the one in use, and switching between them.</summary>
internal static class DockLanguage
{
    /// <summary>A keyboard layout of a language, as Windows numbers them.</summary>
    public sealed record Layout(IntPtr Handle)
    {
        private int Language => (int)(Handle.ToInt64() & 0xFFFF);

        private CultureInfo? Culture
        {
            get
            {
                try
                {
                    return CultureInfo.GetCultureInfo(Language);
                }
                catch (CultureNotFoundException)
                {
                    return null; // one that has no number of its own
                }
            }
        }

        /// <summary>Three letters, as on the Windows taskbar: of the language's own name, or of its code where that has no such letters.</summary>
        public string Short
        {
            get
            {
                if (Culture is not { } culture)
                    return "?";
                var name = (culture.IsNeutralCulture ? culture : culture.Parent).NativeName;
                var own = name.Length >= 3 && name.Take(3).All(c => char.IsLetter(c) && c < 0x0530); // Latin, Greek, Cyrillic
                return own ? name[..3].ToUpper(culture) : culture.ThreeLetterISOLanguageName.ToUpperInvariant();
            }
        }

        public string Name => Culture is { NativeName: { Length: > 0 } name } culture ? char.ToUpper(name[0], culture) + name[1..] : KeyboardName ?? "?";

        /// <summary>Of the keyboard, which tells two layouts of one language apart.</summary>
        public string? KeyboardName
        {
            get
            {
                try
                {
                    using var all = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\Keyboard Layouts");
                    var id = (int)(Handle.ToInt64() >> 16 & 0xFFFF);
                    // F… stands for a variant, which has that number in its key.
                    var key = id >> 12 == 0xF
                        ? all?.GetSubKeyNames().FirstOrDefault(name =>
                        {
                            using var layout = all.OpenSubKey(name);
                            return layout?.GetValue("Layout Id") is string text && int.TryParse(text, NumberStyles.HexNumber, null, out var number) && number == (id & 0xFFF);
                        })
                        : id.ToString("x8");
                    using var found = key is null ? null : all?.OpenSubKey(key);
                    var shown = new StringBuilder(260);
                    return found?.GetValue("Layout Display Name") is string resource && SHLoadIndirectString(resource, shown, shown.Capacity, IntPtr.Zero) == 0
                        ? shown.ToString()
                        : found?.GetValue("Layout Text") as string;
                }
                catch (Exception)
                {
                    return null; // not readable: the language alone has to do
                }
            }
        }
    }

    /// <summary>All that are set in Windows now, so one added there is in the next answer.</summary>
    public static List<Layout> All()
    {
        var handles = new IntPtr[GetKeyboardLayoutList(0, null)];
        var count = GetKeyboardLayoutList(handles.Length, handles);
        return handles.Take(count).Distinct().Select(h => new Layout(h)).ToList();
    }

    /// <summary>The window that gets the keys.</summary>
    public static IntPtr Target()
    {
        var info = new ThreadInfo { Size = Marshal.SizeOf<ThreadInfo>() };
        return GetGUIThreadInfo(0, ref info) && info.Focus != IntPtr.Zero ? info.Focus : Native.GetForegroundWindow();
    }

    /// <summary>The one in use in that window; none while Windows doesn't say.</summary>
    public static Layout? Of(IntPtr window)
    {
        if (window == IntPtr.Zero)
            return null;
        var layout = GetKeyboardLayout(GetWindowThreadProcessId(window, IntPtr.Zero));
        if (layout == IntPtr.Zero) // a console: its window counts as the program's in it, its input window doesn't
            layout = GetKeyboardLayout(GetWindowThreadProcessId(ImmGetDefaultIMEWnd(window), IntPtr.Zero));
        return layout == IntPtr.Zero ? null : new Layout(layout);
    }

    /// <summary>Asks that window to switch, as Windows' own shortcut does. A window run as administrator can't be asked.</summary>
    public static void Use(Layout layout, IntPtr window) => PostMessage(window, 0x0050, IntPtr.Zero, layout.Handle); // WM_INPUTLANGCHANGEREQUEST

    [StructLayout(LayoutKind.Sequential)]
    private struct ThreadInfo
    {
        public int Size;
        public uint Flags;
        public IntPtr Active, Focus, Capture, MenuOwner, MoveSize, Caret;
        public Native.RECT CaretPlace;
    }

    [DllImport("user32.dll")]
    private static extern int GetKeyboardLayoutList(int count, [Out] IntPtr[]? layouts);

    [DllImport("user32.dll")]
    private static extern IntPtr GetKeyboardLayout(uint thread);

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr hwnd, IntPtr process);

    [DllImport("user32.dll")]
    private static extern bool GetGUIThreadInfo(uint thread, ref ThreadInfo info);

    [DllImport("imm32.dll")]
    private static extern IntPtr ImmGetDefaultIMEWnd(IntPtr hwnd);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern bool PostMessage(IntPtr hwnd, int message, IntPtr wParam, IntPtr lParam);

    [DllImport("shlwapi.dll", CharSet = CharSet.Unicode)]
    private static extern int SHLoadIndirectString(string source, StringBuilder text, int size, IntPtr reserved);
}
