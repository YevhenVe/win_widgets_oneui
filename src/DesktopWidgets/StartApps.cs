using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Media;

namespace DesktopWidgets;

/// <summary>An app as Windows lists it in Start.</summary>
internal sealed record StartApp(string Id, string Name, string? Exe, DateTime Added)
{
    public DockPin ToPin() => new() { Key = Id, Name = Name, AppId = Id, Exe = Exe };
}

/// <summary>The apps for the dock's Start menu, read from the shell on a thread of its own.</summary>
internal static class StartApps
{
    private static readonly BlockingCollection<Action> Work = new();
    private static readonly ConcurrentDictionary<string, ImageSource?> Icons = new();

    static StartApps()
    {
        var thread = new Thread(() =>
        {
            foreach (var work in Work.GetConsumingEnumerable())
                work();
        }) { IsBackground = true, Name = "Start apps" };
        thread.SetApartmentState(ApartmentState.STA); // as the shell wants it
        thread.Start();
    }

    /// <summary>What was read last; empty before the first time.</summary>
    public static IReadOnlyList<StartApp> All { get; private set; } = Array.Empty<StartApp>();

    public static Task<IReadOnlyList<StartApp>> Read() => Run<IReadOnlyList<StartApp>>(() => All = List(), All);

    /// <summary>The icon if it is known already.</summary>
    public static ImageSource? KnownIcon(string id) => Icons.GetValueOrDefault(id);

    public static Task<ImageSource?> Icon(string id) =>
        Icons.TryGetValue(id, out var icon) ? Task.FromResult(icon) : Run(() => Icons.GetOrAdd(id, TaskbarApps.InstalledIcon), null);

    /// <summary>Reads the icons not needed yet, one at a time so that any wanted meanwhile come in between.</summary>
    public static async void LoadIcons(IEnumerable<string> ids)
    {
        foreach (var id in ids)
            await Icon(id);
    }

    private static Task<T> Run<T>(Func<T> read, T fallback)
    {
        var done = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        Work.Add(() =>
        {
            try
            {
                done.SetResult(read());
            }
            catch (Exception)
            {
                done.SetResult(fallback);
            }
        });
        return done.Task;
    }

    private static List<StartApp> List()
    {
        var apps = new Dictionary<string, StartApp>(StringComparer.OrdinalIgnoreCase);
        var iid = typeof(IShellItem).GUID;
        if (SHCreateItemFromParsingName("shell:AppsFolder", IntPtr.Zero, ref iid, out var folder) != 0)
            return new List<StartApp>();
        var (handler, wanted) = (new Guid("94F60519-2850-4924-AA5A-D15E84868039"), typeof(IEnumShellItems).GUID); // BHID_EnumItems
        if (folder.BindToHandler(IntPtr.Zero, ref handler, ref wanted, out var items) != 0)
            return new List<StartApp>();
        var dates = ShortcutDates();
        var packages = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Packages");
        var list = (IEnumShellItems)items;
        while (list.Next(1, out var item, out var count) == 0 && count == 1)
        {
            if (Text(item, 0) is { Length: > 0 } name && Text(item, 0x80018001) is { Length: > 0 } id) // by its name, by its id in the folder
            {
                var exe = id.Contains('!') ? null : TaskbarApps.InstalledTarget(id);
                // When it came to this PC: the app's own data folder, or its shortcut in Start.
                var added = id.IndexOf('!') is > 0 and var end && Path.Combine(packages, id[..end]) is var data && Directory.Exists(data)
                    ? Directory.GetCreationTime(data)
                    : dates.GetValueOrDefault(name);
                apps.TryAdd(id, new StartApp(id, name, exe, added));
            }
            Marshal.ReleaseComObject(item);
        }
        Marshal.ReleaseComObject(list);
        Marshal.ReleaseComObject(folder);
        return apps.Values.OrderBy(a => a.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
    }

    private static Dictionary<string, DateTime> ShortcutDates()
    {
        var dates = new Dictionary<string, DateTime>(StringComparer.CurrentCultureIgnoreCase);
        foreach (var place in new[] { Environment.SpecialFolder.CommonPrograms, Environment.SpecialFolder.Programs })
        {
            try
            {
                foreach (var file in new DirectoryInfo(Environment.GetFolderPath(place)).EnumerateFiles("*.lnk", new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true }))
                    dates[Path.GetFileNameWithoutExtension(file.Name)] = file.CreationTime;
            }
            catch (Exception)
            {
                // No such folder.
            }
        }
        return dates;
    }

    /// <summary>What is pinned to Windows' own Start, by the command Windows has for that; empty when it can't be told.</summary>
    public static Task<List<string>> WindowsPins() => Task.Run(() =>
    {
        var pins = new List<string>();
        var file = Path.Combine(Path.GetTempPath(), $"pillswidgets-start-{Environment.ProcessId}.json");
        try
        {
            var powershell = Path.Combine(Environment.SystemDirectory, @"WindowsPowerShell\v1.0\powershell.exe");
            using var process = Process.Start(new ProcessStartInfo(powershell, $"-NoProfile -Command Export-StartLayout -Path '{file.Replace("'", "''")}'") { CreateNoWindow = true, UseShellExecute = false });
            if (process is null || !process.WaitForExit(15000) || !File.Exists(file))
                return pins;
            using var layout = JsonDocument.Parse(File.ReadAllText(file));
            foreach (var pin in layout.RootElement.GetProperty("pinnedList").EnumerateArray())
            {
                string? Value(string name) => pin.TryGetProperty(name, out var value) ? value.GetString() : null;
                var link = Value("desktopAppLink");
                var id = Value("packagedAppId") ?? Value("desktopAppId") ??
                    (link is null ? null : All.FirstOrDefault(a => a.Name.Equals(Path.GetFileNameWithoutExtension(link), StringComparison.CurrentCultureIgnoreCase))?.Id);
                if (id is not null && !pins.Contains(id))
                    pins.Add(id);
            }
        }
        catch (Exception)
        {
            // Another version of Windows: starts empty, or with what is in the dock.
        }
        finally
        {
            try
            {
                File.Delete(file);
            }
            catch (Exception)
            {
                // Left in the temporary folder.
            }
        }
        return pins;
    });

    // Searching

    private const string Latin = "qwertyuiop[]asdfghjkl;'zxcvbnm,.", Cyrillic = "йцукенгшщзхъфывапролджэячсмитьбю", Ukrainian = "йцукенгшщзхїфівапролджєячсмитьбю";

    /// <summary>The apps whose name has the text: first those that start with it, then those with a word that does. Also when typed in the wrong keyboard layout.</summary>
    public static List<StartApp> Find(IEnumerable<StartApp> apps, string text)
    {
        text = text.Trim();
        var other = Swap(text);
        return apps.Select(a => (App: a, Rank: Math.Min(Rank(a.Name, text), other == text ? 9 : Rank(a.Name, other) + 3)))
            .Where(a => a.Rank < 9).OrderBy(a => a.Rank).ThenBy(a => a.App.Name.Length).ThenBy(a => a.App.Name, StringComparer.CurrentCultureIgnoreCase).Select(a => a.App).ToList();
    }

    private static int Rank(string name, string text)
    {
        var at = CultureInfo.CurrentCulture.CompareInfo.IndexOf(name, text, CompareOptions.IgnoreCase | CompareOptions.IgnoreNonSpace);
        if (at < 0)
            return 9;
        if (at == 0)
            return 0;
        return name.Split(' ', '-', '(', '.').Any(w => w.StartsWith(text, StringComparison.CurrentCultureIgnoreCase)) ? 1 : 2;
    }

    private static string Swap(string text) => string.Concat(text.Select(c =>
    {
        var low = char.ToLowerInvariant(c);
        var at = Cyrillic.IndexOf(low);
        if (at < 0)
            at = Ukrainian.IndexOf(low);
        if (at >= 0)
            return Latin[at];
        at = Latin.IndexOf(low);
        return at >= 0 ? Cyrillic[at] : c;
    }));

    // Interop

    private static string? Text(IShellItem item, uint kind) => item.GetDisplayName(kind, out var text) == 0 ? Take(text) : null;

    private static string? Take(IntPtr text)
    {
        var value = Marshal.PtrToStringUni(text);
        Marshal.FreeCoTaskMem(text);
        return string.IsNullOrEmpty(value) ? null : value;
    }

    [ComImport, Guid("43826D1E-E718-42EE-BC55-A1E261C37BFE"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IShellItem
    {
        [PreserveSig] int BindToHandler(IntPtr context, ref Guid handler, ref Guid iid, [MarshalAs(UnmanagedType.IUnknown)] out object result);
        void GetParent();
        [PreserveSig] int GetDisplayName(uint kind, out IntPtr name);
        void GetAttributes();
        void Compare();
    }

    [ComImport, Guid("70629033-E363-4A28-A567-0DB78006E6D7"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IEnumShellItems
    {
        [PreserveSig] int Next(uint wanted, out IShellItem item, out uint count);
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int SHCreateItemFromParsingName(string path, IntPtr context, ref Guid iid, out IShellItem item);
}
