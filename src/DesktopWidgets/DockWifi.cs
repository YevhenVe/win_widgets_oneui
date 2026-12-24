using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security;
using System.Text;

namespace DesktopWidgets;

/// <summary>
/// Wi-Fi through Windows' own WLAN service, only while the panel is open. Since Windows 11 24H2 the names of the
/// networks around count as a location, so without that permission Windows lists none (<see cref="State.Denied"/>).
/// Any call may keep its caller waiting, so none belongs on the dock's thread.
/// </summary>
internal sealed class DockWifi : IDisposable
{
    public enum Security
    {
        Open,
        Password,
        Other, // a company's sign-in, WEP: left to Windows
    }

    /// <param name="Ssid">The name's bytes in hex, which tell networks apart; <paramref name="Name"/> is for people.</param>
    /// <param name="Profile">What Windows saved it as, or null.</param>
    public sealed record Network(string Ssid, string Name, int Signal, Security Security, bool Connected, string? Profile, int Authentication, int Cipher);

    /// <param name="Blocked">Turned off by a switch on the PC, which no program can undo.</param>
    public sealed record State(bool On, bool Blocked, bool Denied, IReadOnlyList<Network> Networks);

    private readonly IntPtr _handle;
    private readonly Guid _adapter;
    private readonly NotificationCallback _callback; // kept: Windows calls it
    private readonly Action _changed;
    private readonly Action<string, bool> _finished;
    private readonly object _gate = new();
    private string? _created; // the profile made for the connection under way

    private DockWifi(IntPtr handle, Guid adapter, Action changed, Action<string, bool> finished)
    {
        (_handle, _adapter, _changed, _finished) = (handle, adapter, changed, finished);
        _callback = OnNotification;
        // Without the location permission Windows refuses those about the radio, and with them all of a request.
        if (WlanRegisterNotification(handle, SourceAcm | SourceMsm, true, _callback, IntPtr.Zero, IntPtr.Zero, out _) != 0)
            WlanRegisterNotification(handle, SourceAcm, true, _callback, IntPtr.Zero, IntPtr.Zero, out _);
    }

    /// <summary>
    /// Null on a PC without Wi-Fi. Both actions are called on another thread: <paramref name="changed"/> when there is
    /// something new to read, <paramref name="finished"/> with the profile and whether connecting to it worked.
    /// </summary>
    public static DockWifi? Open(Action changed, Action<string, bool> finished)
    {
        try
        {
            if (WlanOpenHandle(2, IntPtr.Zero, out _, out var handle) != 0)
                return null;
            if (WlanEnumInterfaces(handle, IntPtr.Zero, out var list) == 0)
            {
                Guid? adapter = Marshal.ReadInt32(list) > 0 ? Marshal.PtrToStructure<Guid>(list + 8) : null;
                WlanFreeMemory(list);
                if (adapter is { } found)
                    return new DockWifi(handle, found, changed, finished);
            }
            WlanCloseHandle(handle, IntPtr.Zero);
        }
        catch (Exception e) when (e is DllNotFoundException or EntryPointNotFoundException)
        {
            // Windows without the WLAN service.
        }
        return null;
    }

    public State Read()
    {
        var radios = Radios();
        // The adapter is on when one of its radios is on both ways.
        var on = radios.Exists(r => r is { Software: RadioOn, Hardware: RadioOn });
        var blocked = radios.Count > 0 && radios.TrueForAll(r => r.Hardware != RadioOn);
        if (!on)
            return new State(false, blocked, false, Array.Empty<Network>());
        var error = WlanGetAvailableNetworkList(_handle, _adapter, 0, IntPtr.Zero, out var list);
        if (error != 0)
            return new State(true, false, error == AccessDenied, Array.Empty<Network>());
        var networks = Networks(list);
        WlanFreeMemory(list);
        return new State(true, false, false, networks);
    }

    /// <summary>Asks for a fresh look around; the result comes as a change a few seconds later.</summary>
    public void Scan() => WlanScan(_handle, _adapter, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero);

    /// <summary>Turns every radio of the adapter on or off.</summary>
    public bool SetRadio(bool on)
    {
        var done = true;
        foreach (var radio in Radios())
        {
            var wanted = radio with { Software = on ? RadioOn : RadioOff };
            done &= WlanSetInterface(_handle, _adapter, OpcodeRadioState, Marshal.SizeOf<Radio>(), wanted, IntPtr.Zero) == 0;
        }
        return done;
    }

    /// <summary>
    /// Starts connecting; false when Windows refuses at once. A network that isn't saved yet gets a profile, which is
    /// removed again when the connection fails, so that a wrong password isn't kept.
    /// </summary>
    public bool Connect(Network network, string password)
    {
        var profile = network.Profile;
        lock (_gate)
            _created = null;
        if (profile is null)
        {
            profile = network.Name;
            var xml = ProfileXml(network, password);
            // For all users as Windows does it, or for this one where that is not allowed. Never over one that exists.
            if (WlanSetProfile(_handle, _adapter, 0, xml, null, false, IntPtr.Zero, out _) != 0 &&
                WlanSetProfile(_handle, _adapter, UserProfile, xml, null, false, IntPtr.Zero, out _) != 0)
                return false;
            lock (_gate)
                _created = profile;
        }
        var name = Marshal.StringToHGlobalUni(profile);
        var error = WlanConnect(_handle, _adapter, new ConnectionParameters { Profile = name, BssType = 1 }, IntPtr.Zero);
        Marshal.FreeHGlobal(name);
        if (error != 0)
            Forget(profile);
        return error == 0;
    }

    public void Disconnect() => WlanDisconnect(_handle, _adapter, IntPtr.Zero);

    /// <summary>Removes the profile if it is the one made here just now; saved networks are never touched.</summary>
    private void Forget(string profile)
    {
        lock (_gate)
        {
            if (_created != profile)
                return;
            _created = null;
        }
        WlanDeleteProfile(_handle, _adapter, profile, IntPtr.Zero);
    }

    private void OnNotification(ref Notification data, IntPtr context)
    {
        if (data.Source == SourceAcm && data.Code is ConnectionComplete or ConnectionFailed && data.Data != IntPtr.Zero && data.Size >= ReasonOffset + 4)
        {
            // Mode, profile name (256 characters), SSID, network type, whether it is secured, and the reason: 0 is success.
            var profile = Marshal.PtrToStringUni(data.Data + 4) ?? "";
            var worked = data.Code == ConnectionComplete && Marshal.ReadInt32(data.Data + ReasonOffset) == 0;
            System.Threading.Tasks.Task.Run(() => // no calls to the service from inside its own
            {
                if (worked)
                    lock (_gate)
                        _created = null;
                else
                    Forget(profile);
                _finished(profile, worked);
            });
        }
        if (data.Source == SourceMsm && data.Code != RadioChanged)
            return; // the steps of a connection and every change of the signal
        _changed();
    }

    /// <summary>
    /// Ends the notifications too, so a connection under way is waited for first: it tells whether the new password
    /// may stay.
    /// </summary>
    public void Dispose()
    {
        for (var i = 0; i < 100; i++)
        {
            lock (_gate)
            {
                if (_created is null)
                    break;
            }
            System.Threading.Thread.Sleep(300);
        }
        WlanCloseHandle(_handle, IntPtr.Zero);
    }

    private List<Radio> Radios()
    {
        var radios = new List<Radio>();
        if (WlanQueryInterface(_handle, _adapter, OpcodeRadioState, IntPtr.Zero, out _, out var data, IntPtr.Zero) != 0)
            return radios;
        for (var i = 0; i < Math.Min(64, Marshal.ReadInt32(data)); i++)
            radios.Add(Marshal.PtrToStructure<Radio>(data + 4 + i * Marshal.SizeOf<Radio>()));
        WlanFreeMemory(data);
        return radios;
    }

    /// <summary>One entry per name: Windows lists a saved network twice, and hidden ones without a name.</summary>
    internal static List<Network> Networks(IntPtr list)
    {
        var all = new List<Network>();
        for (var i = 0; i < Marshal.ReadInt32(list); i++)
        {
            var entry = Marshal.PtrToStructure<AvailableNetwork>(list + 8 + i * Marshal.SizeOf<AvailableNetwork>());
            var ssid = entry.Ssid.AsSpan(0, Math.Clamp(entry.SsidLength, 0, 32)).ToArray();
            if (ssid.All(b => b == 0))
                continue;
            var security = entry.Authentication switch
            {
                10 => Security.Open, // encrypted without a password
                1 when entry.Secured == 0 => Security.Open,
                4 or 7 or 9 => Security.Password, // WPA, WPA2 and WPA3 for homes
                _ => Security.Other,
            };
            all.Add(new Network(Convert.ToHexString(ssid), Encoding.UTF8.GetString(ssid), entry.Signal, security,
                (entry.Flags & 1) != 0, (entry.Flags & 2) != 0 && entry.Profile.Length > 0 ? entry.Profile : null, entry.Authentication, entry.Cipher));
        }
        return all.GroupBy(n => n.Ssid)
            .Select(same => same.OrderByDescending(n => n.Connected).ThenByDescending(n => n.Profile is not null).First() with { Signal = same.Max(n => n.Signal) })
            .OrderByDescending(n => n.Connected).ThenByDescending(n => n.Profile is not null).ThenByDescending(n => n.Signal).ToList();
    }

    public static bool IsPassword(string text) =>
        text.Length is >= 8 and <= 63 && text.All(c => c is >= ' ' and <= '~') || IsKey(text);

    private static bool IsKey(string text) => text.Length == 64 && text.All(Uri.IsHexDigit);

    internal static string ProfileXml(Network network, string password)
    {
        var (authentication, encryption) = network.Authentication switch
        {
            4 => ("WPAPSK", network.Cipher == 2 ? "TKIP" : "AES"),
            7 => ("WPA2PSK", network.Cipher == 2 ? "TKIP" : "AES"),
            9 => ("WPA3SAE", "AES"),
            10 => ("OWE", "AES"),
            _ => ("open", "none"),
        };
        var name = SecurityElement.Escape(network.Name);
        var key = network.Security != Security.Password ? ""
            : $"<sharedKey><keyType>{(IsKey(password) ? "networkKey" : "passPhrase")}</keyType><protected>false</protected><keyMaterial>{SecurityElement.Escape(password)}</keyMaterial></sharedKey>";
        return $"""
            <?xml version="1.0"?>
            <WLANProfile xmlns="http://www.microsoft.com/networking/WLAN/profile/v1"><name>{name}</name>
            <SSIDConfig><SSID><hex>{network.Ssid}</hex><name>{name}</name></SSID></SSIDConfig>
            <connectionType>ESS</connectionType><connectionMode>auto</connectionMode>
            <MSM><security><authEncryption><authentication>{authentication}</authentication><encryption>{encryption}</encryption><useOneX>false</useOneX></authEncryption>{key}</security></MSM></WLANProfile>
            """;
    }

    // The WLAN service

    private const int AccessDenied = 5, UserProfile = 2, OpcodeRadioState = 4, RadioOn = 1, RadioOff = 2;
    private const int SourceAcm = 8, SourceMsm = 16, ConnectionComplete = 10, ConnectionFailed = 11, RadioChanged = 7;
    private const int ReasonOffset = 4 + 512 + 36 + 4 + 4;

    [StructLayout(LayoutKind.Sequential)]
    private record struct Radio(int Index, int Software, int Hardware);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    internal struct AvailableNetwork
    {
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)] public string Profile;
        public int SsidLength;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 32)] public byte[] Ssid;
        public int BssType, BssCount, Connectable, Reason, PhyCount;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 8)] public int[] PhyTypes;
        public int MorePhys, Signal, Secured, Authentication, Cipher, Flags, Reserved;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ConnectionParameters
    {
        public int Mode; // 0: a saved profile
        public IntPtr Profile, Ssid, Bssids;
        public int BssType, Flags;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Notification
    {
        public int Source, Code;
        public Guid Adapter;
        public int Size;
        public IntPtr Data;
    }

    private delegate void NotificationCallback(ref Notification data, IntPtr context);

    [DllImport("wlanapi.dll")]
    private static extern int WlanOpenHandle(int version, IntPtr reserved, out int negotiated, out IntPtr handle);

    [DllImport("wlanapi.dll")]
    private static extern int WlanCloseHandle(IntPtr handle, IntPtr reserved);

    [DllImport("wlanapi.dll")]
    private static extern void WlanFreeMemory(IntPtr memory);

    [DllImport("wlanapi.dll")]
    private static extern int WlanEnumInterfaces(IntPtr handle, IntPtr reserved, out IntPtr list);

    [DllImport("wlanapi.dll")]
    private static extern int WlanRegisterNotification(IntPtr handle, int source, bool ignoreDuplicates, NotificationCallback callback, IntPtr context, IntPtr reserved, out int previous);

    [DllImport("wlanapi.dll")]
    private static extern int WlanGetAvailableNetworkList(IntPtr handle, in Guid adapter, int flags, IntPtr reserved, out IntPtr list);

    [DllImport("wlanapi.dll")]
    private static extern int WlanScan(IntPtr handle, in Guid adapter, IntPtr ssid, IntPtr data, IntPtr reserved);

    [DllImport("wlanapi.dll")]
    private static extern int WlanQueryInterface(IntPtr handle, in Guid adapter, int opcode, IntPtr reserved, out int size, out IntPtr data, IntPtr type);

    [DllImport("wlanapi.dll")]
    private static extern int WlanSetInterface(IntPtr handle, in Guid adapter, int opcode, int size, in Radio data, IntPtr reserved);

    [DllImport("wlanapi.dll", CharSet = CharSet.Unicode)]
    private static extern int WlanSetProfile(IntPtr handle, in Guid adapter, int flags, string xml, string? security, bool overwrite, IntPtr reserved, out int reason);

    [DllImport("wlanapi.dll", CharSet = CharSet.Unicode)]
    private static extern int WlanDeleteProfile(IntPtr handle, in Guid adapter, string profile, IntPtr reserved);

    [DllImport("wlanapi.dll")]
    private static extern int WlanConnect(IntPtr handle, in Guid adapter, in ConnectionParameters parameters, IntPtr reserved);

    [DllImport("wlanapi.dll")]
    private static extern int WlanDisconnect(IntPtr handle, in Guid adapter, IntPtr reserved);
}
