using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Microsoft.Win32;

namespace DesktopWidgets;

/// <summary>One taskbar button: a pinned app, a running one, or both.</summary>
internal sealed class TaskbarApp
{
    public required string Key { get; init; }
    public required string Name { get; init; }
    public string? AppId { get; init; }
    public string? Exe { get; init; }
    public string? Shortcut { get; init; }
    public string? Command { get; init; }
    public string? IconFile { get; init; }
    public DockPin? Pin { get; init; }
    public List<IntPtr> Windows { get; } = new();

    public DockPin ToPin() => Pin ?? new DockPin { Key = Key, Name = Name, AppId = AppId, Exe = Exe, Command = Command, Icon = IconFile };

    /// <summary>Same app: the same app id, or the same exe when either side has no app id.</summary>
    public bool Matches(string? appId, string? exe) =>
        AppId is not null && appId is not null
            ? AppId.Equals(appId, StringComparison.OrdinalIgnoreCase)
            : Exe is not null && Exe.Equals(exe, StringComparison.OrdinalIgnoreCase);

    /// <summary>Opens files with the app, as dropping them on its icon does.</summary>
    public void Open(string[] files)
    {
        // A folder's last backslash would otherwise swallow the quote after it.
        var list = string.Join(" ", files.Select(f => $"\"{(f.EndsWith('\\') ? f + "\\" : f)}\""));
        void Start(string file, string arguments) =>
            Process.Start(new ProcessStartInfo(file, arguments) { UseShellExecute = true, WorkingDirectory = Path.GetDirectoryName(files[0]) ?? "" })?.Dispose();
        try
        {
            if (IsExplorer)
                files.Where(Directory.Exists).ToList().ForEach(f => Start("explorer.exe", $"\"{f}\""));
            else if (Shortcut is not null && File.Exists(Shortcut))
                Start(Shortcut, list); // follows what the shortcut has itself
            else if (AppId?.Contains('!') == true && TaskbarApps.InstalledBase(AppId) is { } id)
                TaskbarApps.OpenPackaged(id, files);
            else if (Exe is not null)
                Start(Exe, list);
        }
        catch (Exception)
        {
            // The app doesn't take such files, or is gone.
        }
    }

    public bool IsExplorer => AppId == "Microsoft.Windows.Explorer";

    public void Launch()
    {
        try
        {
            if (Shortcut is not null && File.Exists(Shortcut))
                Process.Start(new ProcessStartInfo(Shortcut) { UseShellExecute = true })?.Dispose();
            else if (AppId is not null && TaskbarApps.IsInstalled(AppId)) // a web app's exe is just the browser
                Process.Start(new ProcessStartInfo("explorer.exe", $"shell:AppsFolder\\{AppId}") { UseShellExecute = true })?.Dispose();
            else if (Command is not null && TaskbarApps.SplitCommand(Command) is var (file, arguments))
                Process.Start(new ProcessStartInfo(file, arguments) { UseShellExecute = true })?.Dispose();
            else if (Exe is not null && !Exe.Contains(@"\WindowsApps\", StringComparison.OrdinalIgnoreCase) && !Exe.EndsWith("ApplicationFrameHost.exe", StringComparison.OrdinalIgnoreCase))
                Process.Start(new ProcessStartInfo(Exe) { UseShellExecute = true })?.Dispose();
            else if (AppId is not null && TaskbarApps.InstalledBase(AppId) is { } id) // for an id it doesn't know, Explorer would open Documents
                Process.Start(new ProcessStartInfo("explorer.exe", $"shell:AppsFolder\\{id}") { UseShellExecute = true })?.Dispose();
        }
        catch (Exception)
        {
            // Missing target or a cancelled elevation prompt.
        }
    }
}

/// <summary>What the dock lists: its pinned apps, then the other running ones, grouped by app.</summary>
internal static class TaskbarApps
{
    private const string ExplorerId = "Microsoft.Windows.Explorer";
    private static readonly string PinnedFolder = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
        @"Microsoft\Internet Explorer\Quick Launch\User Pinned\TaskBar");
    private static readonly Dictionary<string, ImageSource?> Icons = new(StringComparer.OrdinalIgnoreCase);
    private static List<string> _order = new(); // keys of unpinned apps, in the order they were first seen

    public static List<TaskbarApp> Read(List<DockPin> pins)
    {
        // Fresh objects each time: the window lists are filled in per read.
        var apps = pins.Select(p => new TaskbarApp { Key = p.Key, Name = p.Name, AppId = p.AppId, Exe = p.Exe, Shortcut = p.Shortcut, Command = p.Command, IconFile = p.Icon, Pin = p }).ToList();
        var running = new List<TaskbarApp>();
        foreach (var hwnd in AppWindows())
        {
            var (appId, exe) = Identify(hwnd);
            if (appId is null && exe is null)
                continue;
            var app = apps.Concat(running).FirstOrDefault(a => a.Matches(appId, exe));
            if (app is null)
            {
                var (command, name, icon) = Relaunch(hwnd);
                app = new TaskbarApp { Key = appId ?? exe!, Name = name ?? ExeName(exe) ?? Title(hwnd), AppId = appId, Exe = exe, Command = command, IconFile = icon };
                running.Add(app);
            }
            else if (app.Pin is { Command: null, Shortcut: null } pin && Relaunch(hwnd) is { Command: { } known } own)
            {
                // Pinned before the dock knew about these; in use from the next read on.
                (pin.Command, pin.Name, pin.Icon) = (known, own.Name ?? pin.Name, own.Icon);
                Icons.Remove(pin.Key);
                PinsChanged = true;
            }
            app.Windows.Add(hwnd);
        }
        // EnumWindows goes by z-order, which changes with every click; buttons and windows must not jump around.
        _order = _order.Where(k => running.Any(a => a.Key == k)).ToList();
        _order.AddRange(running.Select(a => a.Key).Where(k => !_order.Contains(k)).Distinct().ToList());
        apps.AddRange(running.OrderBy(a => _order.IndexOf(a.Key)));
        foreach (var app in apps)
            app.Windows.Sort((a, b) => a.ToInt64().CompareTo(b.ToInt64()));
        return apps;
    }

    /// <summary>Set when reading has completed a pin, for the dock to save it.</summary>
    public static bool PinsChanged { get; set; }

    /// <summary>The order of the apps that run without being pinned.</summary>
    public static void SetOrder(IEnumerable<string> keys) => _order = keys.ToList();

    /// <summary>
    /// What is pinned to the Windows taskbar, to start from. The shortcuts are copied, as Windows deletes its own
    /// when an app is unpinned there. Pinned Store apps have no shortcut and are not found.
    /// </summary>
    public static List<DockPin> Import()
    {
        var pins = new List<DockPin>();
        try
        {
            var order = Registry.GetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Explorer\Taskband", "Favorites", null) as byte[] ?? Array.Empty<byte>();
            var copies = Path.Combine(SettingsStore.Dir, "pinned");
            Directory.CreateDirectory(copies);
            foreach (var file in Directory.GetFiles(PinnedFolder, "*.lnk").OrderBy(f => Position(order, Path.GetFileName(f))))
            {
                var (appId, target) = ReadShortcut(file);
                var copy = Path.Combine(copies, Path.GetFileName(file));
                File.Copy(file, copy, overwrite: true);
                pins.Add(new DockPin { Key = copy, Name = Path.GetFileNameWithoutExtension(file), AppId = appId, Exe = target, Shortcut = copy });
            }
        }
        catch (Exception)
        {
            // Nothing pinned, or no access: apps can be pinned here.
        }
        return pins;
    }

    /// <summary>Whether Windows can start the app by its id.</summary>
    public static bool IsInstalled(string appId)
    {
        var id = typeof(IShellItemImageFactory).GUID;
        if (SHCreateItemFromParsingName("shell:AppsFolder\\" + appId, IntPtr.Zero, ref id, out var item) != 0)
            return false;
        Marshal.ReleaseComObject(item);
        return true;
    }

    /// <summary>The app itself for an id one of its windows made up from it: "...!MSTeams" for "...!MSTeams.Work". Null when it isn't installed.</summary>
    public static string? InstalledBase(string appId)
    {
        for (var id = appId; ; id = id[..id.LastIndexOf('.')])
        {
            if (IsInstalled(id))
                return id;
            if (id.LastIndexOf('.') <= id.IndexOf('!') || !id.Contains('!'))
                return null;
        }
    }

    /// <summary>The program and what follows it. Paths with spaces should be in quotes, but not every program does that.</summary>
    public static (string File, string Arguments) SplitCommand(string command)
    {
        command = Environment.ExpandEnvironmentVariables(command).Trim();
        if (command.StartsWith('"') && command.IndexOf('"', 1) is > 0 and var quote)
            return (command[1..quote], command[(quote + 1)..].Trim());
        for (var space = command.IndexOf(' '); space > 0; space = command.IndexOf(' ', space + 1))
        {
            if (File.Exists(command[..space]))
                return (command[..space], command[(space + 1)..].Trim());
        }
        var first = command.IndexOf(' ');
        return first < 0 || File.Exists(command) ? (command, "") : (command[..first], command[(first + 1)..].Trim());
    }

    public static string? ExePath(uint pid)
    {
        var process = OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, false, pid);
        if (process == IntPtr.Zero)
            return null;
        var buffer = new StringBuilder(1024);
        var size = (uint)buffer.Capacity;
        var path = QueryFullProcessImageName(process, 0, buffer, ref size) ? buffer.ToString() : null;
        CloseHandle(process);
        return path;
    }

    /// <summary>The taskbar's own order list holds the shortcut names as UTF-16; where a name is in it is its place.</summary>
    private static int Position(byte[] order, string file)
    {
        var at = order.AsSpan().IndexOf(Encoding.Unicode.GetBytes(file));
        return at < 0 ? int.MaxValue : at;
    }

    private static string? ExeName(string? exe)
    {
        if (exe is null || exe.EndsWith("ApplicationFrameHost.exe", StringComparison.OrdinalIgnoreCase))
            return null;
        try
        {
            var description = FileVersionInfo.GetVersionInfo(exe).FileDescription;
            return string.IsNullOrWhiteSpace(description) ? Path.GetFileNameWithoutExtension(exe) : description.Trim();
        }
        catch (Exception)
        {
            return Path.GetFileNameWithoutExtension(exe);
        }
    }

    // Windows

    private static List<IntPtr> AppWindows() => Native.TopToBottom().Where(IsTaskbarWindow).ToList();

    /// <summary>The taskbar's rule: visible on this desktop, and either unowned and not a tool window, or marked as an app window.</summary>
    private static bool IsTaskbarWindow(IntPtr h)
    {
        if (!Native.IsWindowVisible(h) || Native.IsCloaked(h) || GetWindowTextLength(h) == 0)
            return false;
        var ex = Native.GetWindowLongPtr(h, Native.GWL_EXSTYLE).ToInt64();
        if ((ex & Native.WS_EX_APPWINDOW) != 0)
            return true;
        return (ex & (Native.WS_EX_TOOLWINDOW | Native.WS_EX_NOACTIVATE)) == 0 && Native.GetWindow(h, GW_OWNER) == IntPtr.Zero;
    }

    private static (string? AppId, string? Exe) Identify(IntPtr hwnd)
    {
        string? exe = null, appId = null;
        GetWindowThreadProcessId(hwnd, out var pid);
        var process = OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, false, pid);
        if (process != IntPtr.Zero)
        {
            var buffer = new StringBuilder(1024);
            var size = (uint)buffer.Capacity;
            if (QueryFullProcessImageName(process, 0, buffer, ref size))
                exe = buffer.ToString();
            size = 256;
            buffer.Clear();
            if (GetApplicationUserModelId(process, ref size, buffer) == 0)
                appId = buffer.ToString();
            CloseHandle(process);
        }
        var id = typeof(IPropertyStore).GUID;
        if (SHGetPropertyStoreForWindow(hwnd, ref id, out var store) == 0)
            appId = ReadString(store, AppIdKey) ?? appId;
        if (appId is null && Native.ClassName(hwnd) == "CabinetWClass")
            appId = ExplorerId;
        return (appId, exe);
    }

    /// <summary>What a window tells the taskbar about pinning it: the command that opens it again, and the name and icon for that.</summary>
    private static (string? Command, string? Name, string? Icon) Relaunch(IntPtr hwnd)
    {
        var id = typeof(IPropertyStore).GUID;
        if (SHGetPropertyStoreForWindow(hwnd, ref id, out var store) != 0)
            return default;
        try
        {
            string? Read(uint pid) => ReadString(store, AppIdKey with { pid = pid }, release: false);
            if (Read(5) is null || Read(2) is not { } command) // they only count together with an id of the window's own
                return default;
            var name = Read(4);
            if (name is not null && name.StartsWith('@')) // a text in one of the program's files
            {
                var text = new StringBuilder(260);
                name = SHLoadIndirectString(name, text, text.Capacity, IntPtr.Zero) == 0 ? text.ToString() : null;
            }
            return (command, name, Read(3));
        }
        finally
        {
            Marshal.ReleaseComObject(store);
        }
    }

    private static (string? AppId, string? Target) ReadShortcut(string file)
    {
        var id = typeof(IPropertyStore).GUID;
        if (SHGetPropertyStoreFromParsingName(file, IntPtr.Zero, 0, ref id, out var store) != 0)
            return (null, null);
        var target = ReadString(store, LinkTargetKey, release: false);
        var appId = ReadString(store, AppIdKey);
        if (appId is null && Path.GetFileNameWithoutExtension(file) == "File Explorer")
            appId = ExplorerId;
        return (appId, target);
    }

    public static string Title(IntPtr hwnd)
    {
        var text = new StringBuilder(GetWindowTextLength(hwnd) + 1);
        GetWindowText(hwnd, text, text.Capacity);
        return text.ToString();
    }

    public static void Activate(IntPtr hwnd)
    {
        if (Native.IsIconic(hwnd))
            ShowWindowAsync(hwnd, SW_RESTORE);
        Native.SetForegroundWindow(hwnd);
    }

    public static void Minimize(IntPtr hwnd) => ShowWindowAsync(hwnd, SW_MINIMIZE);

    public static void Close(IntPtr hwnd) => PostMessage(hwnd, WM_SYSCOMMAND, new IntPtr(SC_CLOSE), IntPtr.Zero);

    // Icons

    public static ImageSource? Icon(TaskbarApp app)
    {
        if (Icons.TryGetValue(app.Key, out var icon))
            return icon;
        icon = (app.Shortcut is not null ? ShellIcon(app.Shortcut) : null)
            ?? (app.AppId is not null ? ShellIcon("shell:AppsFolder\\" + app.AppId) : null)
            ?? (app.IconFile is not null ? FileIcon(app.IconFile) : null)
            ?? (app.Exe is not null ? ShellIcon(app.Exe) : null);
        return Icons[app.Key] = icon;
    }

    /// <summary>From "file" or "file,0". Others in a file can't be had this way; the program's own icon has to do then.</summary>
    private static ImageSource? FileIcon(string file)
    {
        file = Environment.ExpandEnvironmentVariables(file);
        var comma = file.LastIndexOf(',');
        if (comma > 0 && int.TryParse(file[(comma + 1)..], out var index))
            file = index == 0 ? file[..comma] : "";
        file = file.Trim().Trim('"');
        return File.Exists(file) ? ShellIcon(file) : null;
    }

    /// <summary>The name and icon of a running program, for the sound panel. Kept, as reading them takes a while.</summary>
    public static (string Name, ImageSource? Icon) Look(string exe, uint pid)
    {
        if (Looks.TryGetValue(exe, out var look))
            return look;
        string? appId = null; // a Store app has its icon there rather than in the exe
        var process = OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, false, pid);
        if (process != IntPtr.Zero)
        {
            var buffer = new StringBuilder(256);
            var size = 256u;
            if (GetApplicationUserModelId(process, ref size, buffer) == 0)
                appId = buffer.ToString();
            CloseHandle(process);
        }
        var icon = (appId is null ? null : ShellIcon("shell:AppsFolder\\" + appId)) ?? ShellIcon(exe);
        return Looks[exe] = (ExeName(exe) ?? exe, icon);
    }

    private static readonly Dictionary<string, (string Name, ImageSource? Icon)> Looks = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>The program behind an app in Windows' own list, when it is one.</summary>
    public static string? InstalledTarget(string appId)
    {
        var id = typeof(IPropertyStore).GUID;
        return SHGetPropertyStoreFromParsingName("shell:AppsFolder\\" + appId, IntPtr.Zero, 0, ref id, out var store) == 0 ? ReadString(store, LinkTargetKey) : null;
    }

    /// <summary>The icon of an app in Windows' own list.</summary>
    public static ImageSource? InstalledIcon(string appId) => ShellIcon("shell:AppsFolder\\" + appId);

    private static ImageSource? ShellIcon(string path)
    {
        var id = typeof(IShellItemImageFactory).GUID;
        if (SHCreateItemFromParsingName(path, IntPtr.Zero, ref id, out var factory) != 0)
            return null;
        try
        {
            foreach (var size in new[] { 64, 48, 32 })
            {
                if (factory.GetImage(new SIZE { cx = size, cy = size }, SIIGBF_ICONONLY, out var bitmap) != 0)
                    continue;
                try
                {
                    if (Native.BitmapPixels(bitmap, size, size) is not { } pixels || IsFramed(pixels, size))
                        continue;
                    // Read the wrong way, half-transparent edge pixels come out too bright and the edge looks torn.
                    var image = BitmapSource.Create(size, size, 96, 96, IsPremultiplied(pixels) ? PixelFormats.Pbgra32 : PixelFormats.Bgra32, null, pixels, size * 4);
                    if (image.Format != PixelFormats.Pbgra32)
                        image = new FormatConvertedBitmap(image, PixelFormats.Pbgra32, null, 0);
                    image.Freeze();
                    return image;
                }
                finally
                {
                    Native.DeleteBitmap(bitmap);
                }
            }
            return null;
        }
        finally
        {
            Marshal.ReleaseComObject(factory);
        }
    }

    /// <summary>Whether the colours are already multiplied by the alpha. Windows returns either kind; no colour can exceed the alpha then.</summary>
    private static bool IsPremultiplied(byte[] pixels)
    {
        for (var i = 0; i < pixels.Length; i += 4)
        {
            if (Math.Max(pixels[i], Math.Max(pixels[i + 1], pixels[i + 2])) > pixels[i + 3])
                return false;
        }
        return true;
    }

    /// <summary>
    /// Whether Windows put a smaller icon into a square frame because the app has none of this size: a line along
    /// the edges, and nothing at all right inside it.
    /// </summary>
    private static bool IsFramed(byte[] pixels, int size)
    {
        byte Alpha(int x, int y) => pixels[(y * size + x) * 4 + 3];
        const int inside = 3;
        for (var i = inside; i < size - inside; i++)
        {
            if (Alpha(i, 0) == 0 && Alpha(i, 1) == 0 || Alpha(0, i) == 0 && Alpha(1, i) == 0)
                return false;
            if (Alpha(i, inside) != 0 || Alpha(i, size - 1 - inside) != 0 || Alpha(inside, i) != 0 || Alpha(size - 1 - inside, i) != 0)
                return false;
        }
        return true;
    }

    /// <summary>A Store app is no program to call with a file name; Windows hands it the files.</summary>
    public static void OpenPackaged(string appId, string[] files)
    {
        var manager = (IApplicationActivationManager)Activator.CreateInstance(Type.GetTypeFromCLSID(new Guid("45BA127D-10A8-46EA-8AB7-56EA9078943C"))!)!;
        foreach (var file in files)
        {
            Guid item = new("43826D1E-E718-42EE-BC55-A1E261C37BFE"), array = new("B63EA76D-1F85-456F-A19C-48159EFA858B");
            if (ItemPointer(file, IntPtr.Zero, ref item, out var one) != 0)
                continue;
            if (SHCreateShellItemArrayFromShellItem(one, ref array, out var list) == 0)
            {
                manager.ActivateForFile(appId, list, "open", out _);
                Marshal.Release(list);
            }
            Marshal.Release(one);
        }
        Marshal.ReleaseComObject(manager);
    }

    // Interop

    [ComImport, Guid("2E941141-7F97-4756-BA1D-9DECDE894A3D"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IApplicationActivationManager
    {
        void ActivateApplication();
        [PreserveSig] int ActivateForFile([MarshalAs(UnmanagedType.LPWStr)] string appId, IntPtr items, [MarshalAs(UnmanagedType.LPWStr)] string verb, out uint process);
    }

    [DllImport("shell32.dll")]
    private static extern int SHCreateShellItemArrayFromShellItem(IntPtr item, ref Guid iid, out IntPtr array);

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, EntryPoint = "SHCreateItemFromParsingName")]
    private static extern int ItemPointer(string path, IntPtr context, ref Guid iid, out IntPtr item);

    private const uint GW_OWNER = 4;
    private const uint PROCESS_QUERY_LIMITED_INFORMATION = 0x1000;
    private const int SW_MINIMIZE = 6, SW_RESTORE = 9;
    private const int WM_SYSCOMMAND = 0x0112, SC_CLOSE = 0xF060;
    private const int SIIGBF_ICONONLY = 0x4;
    private static readonly PROPERTYKEY AppIdKey = new() { fmtid = new Guid("9F4C2855-9F79-4B39-A8D0-E1D42DE1D5F3"), pid = 5 };
    private static readonly PROPERTYKEY LinkTargetKey = new() { fmtid = new Guid("B9B4B3FC-2B51-4A42-B5D8-324146AFCF25"), pid = 2 };

    private static string? ReadString(IPropertyStore store, PROPERTYKEY key, bool release = true)
    {
        try
        {
            if (store.GetValue(ref key, out var value) != 0)
                return null;
            var text = value.vt == 31 ? Marshal.PtrToStringUni(value.pointer) : null; // VT_LPWSTR
            PropVariantClear(ref value);
            return string.IsNullOrEmpty(text) ? null : text;
        }
        finally
        {
            if (release)
                Marshal.ReleaseComObject(store);
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct PROPERTYKEY
    {
        public Guid fmtid;
        public uint pid;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct PROPVARIANT
    {
        public ushort vt, r1, r2, r3;
        public IntPtr pointer, pointer2;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct SIZE
    {
        public int cx, cy;
    }

    [ComImport, Guid("886D8EEB-8CF2-4446-8D02-CDBA1DBDCF99"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IPropertyStore
    {
        [PreserveSig] int GetCount(out uint count);
        [PreserveSig] int GetAt(uint index, out PROPERTYKEY key);
        [PreserveSig] int GetValue(ref PROPERTYKEY key, out PROPVARIANT value);
    }

    [ComImport, Guid("BCC18B79-BA16-442F-80C4-8A59C30C463B"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IShellItemImageFactory
    {
        [PreserveSig] int GetImage(SIZE size, int flags, out IntPtr bitmap);
    }

    [DllImport("shlwapi.dll", CharSet = CharSet.Unicode)]
    private static extern int SHLoadIndirectString(string source, StringBuilder text, int size, IntPtr reserved);

    [DllImport("ole32.dll")]
    private static extern int PropVariantClear(ref PROPVARIANT value);

    [DllImport("shell32.dll")]
    private static extern int SHGetPropertyStoreForWindow(IntPtr hwnd, ref Guid iid, out IPropertyStore store);

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int SHGetPropertyStoreFromParsingName(string path, IntPtr context, int flags, ref Guid iid, out IPropertyStore store);

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int SHCreateItemFromParsingName(string path, IntPtr context, ref Guid iid, out IShellItemImageFactory item);

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint pid);

    [DllImport("kernel32.dll")]
    private static extern IntPtr OpenProcess(uint access, bool inherit, uint pid);

    [DllImport("kernel32.dll")]
    private static extern bool CloseHandle(IntPtr handle);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, EntryPoint = "QueryFullProcessImageNameW")]
    private static extern bool QueryFullProcessImageName(IntPtr process, uint flags, StringBuilder name, ref uint size);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetApplicationUserModelId(IntPtr process, ref uint length, StringBuilder id);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetWindowText(IntPtr hwnd, StringBuilder text, int max);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetWindowTextLength(IntPtr hwnd);

    [DllImport("user32.dll")]
    private static extern bool ShowWindowAsync(IntPtr hwnd, int command);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern bool PostMessage(IntPtr hwnd, int message, IntPtr wParam, IntPtr lParam);
}
