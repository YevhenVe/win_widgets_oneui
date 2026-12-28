using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using Microsoft.Win32;

namespace DesktopWidgets;

/// <summary>
/// Moves the hidden Windows taskbar to the dock's side of the screen, so Start, search and Windows' own panels open
/// there. Windows versions that can move it (2026 on) have a setting for that; only its own handler, the one the
/// Settings app uses, makes the taskbar move at once. Elsewhere nothing happens. A file notes the user's own choice,
/// which is put back when the dock goes, also after a fault.
/// </summary>
internal static class WindowsSide
{
    private const string Side = "SystemSettings_DesktopTaskbar_Lo", Alignment = "SystemSettings_DesktopTaskbar_Al";
    private const string Advanced = @"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Explorer\Advanced";
    private static readonly string Note = Path.Combine(SettingsStore.Dir, "taskbar-side");
    private static readonly object Gate = new();
    private static (DockEdge Edge, DockAlign Align)? _wanted;
    private static bool _ended;

    /// <summary>Moves it in the background, then calls <paramref name="moved"/> there if anything has changed.</summary>
    public static void Follow(DockEdge edge, DockAlign align, Action moved)
    {
        lock (Gate)
            _wanted = (edge, align);
        Task.Run(() =>
        {
            var changed = false;
            lock (Gate)
            {
                if (_ended || _wanted is not var (side, place))
                    return;
                _wanted = null;
                try
                {
                    var now = Current();
                    var own = ReadNote() ?? now;
                    var wanted = (Side: (int)side, Center: place == DockAlign.Start ? 0 : own.Center);
                    if (wanted == now || !CanMove())
                        return;
                    // Without the note it might stay that way.
                    Directory.CreateDirectory(SettingsStore.Dir);
                    File.WriteAllText(Note, $"{own.Side},{own.Center}");
                    changed = Apply(now, wanted);
                }
                catch (Exception)
                {
                    // Not on this version of Windows.
                }
            }
            if (changed)
                moved();
        });
    }

    /// <summary>Puts it back where the user had it, if <see cref="Follow"/> moved it.</summary>
    public static void Restore()
    {
        if (!File.Exists(Note))
            return;
        // The handler wants a thread like this; waiting is bounded, as this runs while closing.
        Task.Run(() =>
        {
            lock (Gate)
            {
                _ended = true;
                try
                {
                    if (ReadNote() is { } own)
                        Apply(Current(), own);
                    File.Delete(Note);
                }
                catch (Exception)
                {
                    // Tried again at the next start.
                }
            }
        }).Wait(1500);
    }

    private static bool Apply((int Side, int Center) now, (int Side, int Center) wanted)
    {
        var changed = false;
        if (wanted.Side != now.Side)
            changed |= Set(Side, wanted.Side);
        if (wanted.Center != now.Center)
            changed |= Set(Alignment, wanted.Center);
        return changed;
    }

    /// <summary>The side in the order of <see cref="DockEdge"/>, as the handler counts too; the registry has its own.</summary>
    private static (int Side, int Center) Current()
    {
        var side = Registry.GetValue(Advanced, "TaskbarLocation", 3) switch { 0 => DockEdge.Left, 1 => DockEdge.Top, 2 => DockEdge.Right, _ => DockEdge.Bottom };
        return ((int)side, Registry.GetValue(Advanced, "TaskbarAl", 1) is 0 ? 0 : 1);
    }

    private static (int Side, int Center)? ReadNote() =>
        File.Exists(Note) && File.ReadAllText(Note).Split(',') is [var a, var b] && int.TryParse(a, out var side) && int.TryParse(b, out var center)
            ? (Math.Clamp(side, 0, 3), Math.Clamp(center, 0, 1))
            : null;

    private static bool CanMove() => Find(Side) is not null;

    private static ISetting? Find(string id)
    {
        if (!NativeLibrary.TryLoad(Path.Combine(Environment.SystemDirectory, "SettingsHandlers_DesktopTaskbar.dll"), out var library) ||
            !NativeLibrary.TryGetExport(library, "GetSetting", out var export))
            return null;
        var name = Text(id);
        try
        {
            if (Marshal.GetDelegateForFunctionPointer<GetSetting>(export)(name, out var found, IntPtr.Zero) != 0 || found == IntPtr.Zero)
                return null;
            var setting = Marshal.GetObjectForIUnknown(found) as ISetting; // asks for the interface, so another version's is not taken for it
            Marshal.Release(found);
            return setting is not null && setting.IsApplicable(out var applies) == 0 && applies != 0 && setting.IsEnabled(out var enabled) == 0 && enabled != 0 ? setting : null;
        }
        finally
        {
            WindowsDeleteString(name);
        }
    }

    private static bool Set(string id, int value)
    {
        if (Find(id) is not { } setting)
            return false;
        IntPtr type = Text("Windows.Foundation.PropertyValue"), name = Text("Value"), boxed = IntPtr.Zero;
        try
        {
            var iid = typeof(IPropertyValueStatics).GUID;
            if (RoGetActivationFactory(type, ref iid, out var factory) != 0)
                return false;
            var values = (IPropertyValueStatics)Marshal.GetObjectForIUnknown(factory);
            Marshal.Release(factory);
            return values.CreateInt32(value, out boxed) == 0 && setting.SetValue(name, boxed) == 0;
        }
        finally
        {
            if (boxed != IntPtr.Zero)
                Marshal.Release(boxed);
            WindowsDeleteString(type);
            WindowsDeleteString(name);
        }
    }

    private static IntPtr Text(string text)
    {
        WindowsCreateString(text, text.Length, out var handle);
        return handle;
    }

    private delegate int GetSetting(IntPtr id, out IntPtr setting, IntPtr none);

    // Both are WinRT interfaces: the first three members are those of IInspectable.
    [ComImport, Guid("40C037CC-D8BF-489E-8697-D66BAA3221BF"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface ISetting
    {
        void GetIids();
        void GetRuntimeClassName();
        void GetTrustLevel();
        [PreserveSig] int Id(out IntPtr id);
        [PreserveSig] int Type(out int type);
        [PreserveSig] int IsSetByGroupPolicy(out byte value);
        [PreserveSig] int IsEnabled(out byte value);
        [PreserveSig] int IsApplicable(out byte value);
        [PreserveSig] int Description(out IntPtr text);
        [PreserveSig] int IsUpdating(out byte value);
        [PreserveSig] int GetValue(IntPtr name, out IntPtr value);
        [PreserveSig] int SetValue(IntPtr name, IntPtr value);
    }

    [ComImport, Guid("629BDBC8-D932-4FF4-96B9-8D96C5C1E858"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IPropertyValueStatics
    {
        void GetIids();
        void GetRuntimeClassName();
        void GetTrustLevel();
        void CreateEmpty();
        void CreateUInt8();
        void CreateInt16();
        void CreateUInt16();
        [PreserveSig] int CreateInt32(int value, out IntPtr boxed);
    }

    [DllImport("combase.dll", CharSet = CharSet.Unicode)]
    private static extern int WindowsCreateString(string text, int length, out IntPtr handle);

    [DllImport("combase.dll")]
    private static extern int WindowsDeleteString(IntPtr handle);

    [DllImport("combase.dll")]
    private static extern int RoGetActivationFactory(IntPtr type, ref Guid iid, out IntPtr factory);
}
