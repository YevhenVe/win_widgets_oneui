using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;

namespace DesktopWidgets;

/// <summary>
/// The PC's volume, through Windows' Core Audio: the output in use, the others, and the programs that play.
/// Everything is called on the dock's thread; only the notifications come on others. Any call can fail when a
/// device goes away, which then reads as "no sound".
/// </summary>
internal sealed class DockSound : IDisposable
{
    /// <summary>The output in use: its name, volume 0..1 and whether it is muted.</summary>
    public sealed record Level(string Device, double Volume, bool Muted);

    public sealed record Output(string Id, string Name, bool Current);

    /// <summary>A program with sound: all its streams on the output in use.</summary>
    public sealed class Program
    {
        internal readonly List<ISimpleAudioVolume> Streams = new();
        public required string Key { get; init; } // the exe, or "" for Windows' own sounds
        public uint Process { get; init; }
        public bool Playing { get; internal set; }
        public double Volume { get; internal set; }
        public bool Muted { get; internal set; }

        public void SetVolume(double volume) => Each(s => s.SetMasterVolume((float)Math.Clamp(volume, 0, 1), Guid.Empty));

        public void SetMuted(bool muted) => Each(s => s.SetMute(muted ? 1 : 0, Guid.Empty));

        private void Each(Func<ISimpleAudioVolume, int> set)
        {
            foreach (var stream in Streams)
                Try(() => set(stream));
        }
    }

    private readonly IMMDeviceEnumerator? _devices;
    private readonly Notifications _notifications;
    private readonly Action _changed;
    private IMMDevice? _device;
    private IAudioEndpointVolume? _volume;
    private string _name = "";

    /// <summary><paramref name="changed"/> is called on another thread after every change of the volume or the output; <see cref="Reconnect"/> belongs after the latter.</summary>
    public DockSound(Action changed, Action outputChanged)
    {
        _changed = changed;
        _notifications = new Notifications(changed, outputChanged);
        try
        {
            _devices = (IMMDeviceEnumerator)new MMDeviceEnumerator();
            _devices.RegisterEndpointNotificationCallback(_notifications);
        }
        catch (Exception)
        {
            _devices = null; // no audio service
        }
        Reconnect();
    }

    /// <summary>Follows the output Windows uses now.</summary>
    public void Reconnect()
    {
        Try(() => _volume?.UnregisterControlChangeNotify(_notifications) ?? 0);
        (_device, _volume, _name) = (null, null, "");
        Try(() =>
        {
            if (_devices is null || _devices.GetDefaultAudioEndpoint(Render, Multimedia, out var device) != 0)
                return 0;
            _volume = Activate<IAudioEndpointVolume>(device);
            _device = device;
            _name = NameOf(device);
            return _volume?.RegisterControlChangeNotify(_notifications) ?? 0;
        });
        _changed();
    }

    /// <summary>Null without an output.</summary>
    public Level? Read()
    {
        Level? level = null;
        Try(() =>
        {
            if (_volume is null || _volume.GetMasterVolumeLevelScalar(out var volume) != 0 || _volume.GetMute(out var muted) != 0)
                return 0;
            level = new Level(_name, volume, muted != 0);
            return 0;
        });
        return level;
    }

    public void SetVolume(double volume) => Try(() => _volume?.SetMasterVolumeLevelScalar((float)Math.Clamp(volume, 0, 1), Guid.Empty) ?? 0);

    public void SetMuted(bool muted) => Try(() => _volume?.SetMute(muted ? 1 : 0, Guid.Empty) ?? 0);

    /// <summary>The outputs that are connected and turned on.</summary>
    public List<Output> Outputs()
    {
        var outputs = new List<Output>();
        Try(() =>
        {
            if (_devices is null || _devices.EnumAudioEndpoints(Render, Active, out var all) != 0 || all.GetCount(out var count) != 0)
                return 0;
            var current = _device is not null && _device.GetId(out var id) == 0 ? id : null;
            for (var i = 0u; i < count; i++)
            {
                if (all.Item(i, out var device) == 0 && device.GetId(out var deviceId) == 0)
                    outputs.Add(new Output(deviceId, NameOf(device), deviceId == current));
            }
            return 0;
        });
        return outputs;
    }

    /// <summary>
    /// Makes an output the default one for everything. Windows has no documented way; this one has been the same
    /// since Windows 7 and every switcher uses it. False when it no longer works.
    /// </summary>
    public static bool Use(Output output)
    {
        var done = false;
        Try(() =>
        {
            var config = (IPolicyConfig)new PolicyConfigClient();
            done = true;
            foreach (var role in new[] { Console, Multimedia, Communications })
                done &= config.SetDefaultEndpoint(output.Id, role) == 0;
            return 0;
        });
        return done;
    }

    /// <summary>Programs that have sound on the output in use, those that play first, Windows' own sounds last.</summary>
    public List<Program> Programs()
    {
        var programs = new Dictionary<string, Program>(StringComparer.OrdinalIgnoreCase);
        Try(() =>
        {
            if (_device is null || Activate<IAudioSessionManager2>(_device) is not { } manager || manager.GetSessionEnumerator(out var sessions) != 0 || sessions.GetCount(out var count) != 0)
                return 0;
            for (var i = 0; i < count; i++)
            {
                if (sessions.GetSession(i, out var session) != 0 || session is not IAudioSessionControl2 control || session is not ISimpleAudioVolume stream)
                    continue;
                if (control.GetState(out var state) != 0 || state == Expired)
                    continue;
                var system = control.IsSystemSoundsSession() == 0;
                control.GetProcessId(out var process); // "several processes" is a success code with one of them
                var key = system ? "" : TaskbarApps.ExePath(process);
                if (key is null || stream.GetMasterVolume(out var volume) != 0 || stream.GetMute(out var muted) != 0)
                    continue; // gone meanwhile
                if (!programs.TryGetValue(key, out var program))
                    programs[key] = program = new Program { Key = key, Process = process, Volume = volume, Muted = muted != 0 };
                program.Streams.Add(stream);
                program.Playing |= state == Playing;
                program.Volume = Math.Max(program.Volume, volume);
                program.Muted &= muted != 0;
            }
            return 0;
        });
        return programs.Values.OrderBy(p => p.Key.Length == 0).ThenByDescending(p => p.Playing).ThenBy(p => p.Key, StringComparer.OrdinalIgnoreCase).ToList();
    }

    public void Dispose()
    {
        Try(() => _volume?.UnregisterControlChangeNotify(_notifications) ?? 0);
        Try(() => _devices?.UnregisterEndpointNotificationCallback(_notifications) ?? 0);
    }

    private static T? Activate<T>(IMMDevice device) where T : class =>
        device.Activate(typeof(T).GUID, InProcess, IntPtr.Zero, out var result) == 0 ? result as T : null;

    private static string NameOf(IMMDevice device)
    {
        if (device.OpenPropertyStore(0, out var store) != 0 || store.GetValue(FriendlyName, out var value) != 0)
            return "";
        var name = value.Type == 31 ? Marshal.PtrToStringUni(value.Pointer) : null; // VT_LPWSTR
        PropVariantClear(ref value);
        return name ?? "";
    }

    private static void Try(Func<int> call)
    {
        try
        {
            call();
        }
        catch (Exception e) when (e is COMException or InvalidCastException or InvalidComObjectException or UnauthorizedAccessException or NotImplementedException)
        {
            // The device or the audio service went away.
        }
    }

    // Core Audio

    private const int Render = 0, Console = 0, Multimedia = 1, Communications = 2, Active = 1, InProcess = 1;
    private const int Playing = 1, Expired = 2;
    private static readonly PropertyKey FriendlyName = new() { Format = new Guid("a45c254e-df1c-4efd-8020-67d146a850e0"), Id = 14 };

    [ComVisible(true)]
    private sealed class Notifications(Action changed, Action outputChanged) : IAudioEndpointVolumeCallback, IMMNotificationClient
    {
        public int OnNotify(IntPtr data)
        {
            changed();
            return 0;
        }

        public int OnDeviceStateChanged(string device, int state)
        {
            changed();
            return 0;
        }

        public int OnDeviceAdded(string device) => 0;

        public int OnDeviceRemoved(string device) => 0;

        public int OnDefaultDeviceChanged(int flow, int role, string? device)
        {
            if (flow == Render && role == Multimedia)
                outputChanged();
            return 0;
        }

        public int OnPropertyValueChanged(string device, PropertyKey key) => 0;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct PropertyKey
    {
        public Guid Format;
        public int Id;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct PropVariant
    {
        public ushort Type;
        private readonly ushort _a, _b, _c;
        public IntPtr Pointer;
        private readonly IntPtr _rest;
    }

    [DllImport("ole32.dll")]
    private static extern int PropVariantClear(ref PropVariant value);

    [ComImport, Guid("BCDE0395-E52F-467C-8E3D-C4579291692E")]
    private class MMDeviceEnumerator;

    [ComImport, Guid("870AF99C-171D-4F9E-AF0D-E63DF40C2BC9")]
    private class PolicyConfigClient;

    // The methods must stay in the order of the Windows headers; those never called have no parameters here.

    [ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMDeviceEnumerator
    {
        [PreserveSig] int EnumAudioEndpoints(int flow, int states, out IMMDeviceCollection devices);
        [PreserveSig] int GetDefaultAudioEndpoint(int flow, int role, out IMMDevice device);
        [PreserveSig] int GetDevice([MarshalAs(UnmanagedType.LPWStr)] string id, out IMMDevice device);
        [PreserveSig] int RegisterEndpointNotificationCallback(IMMNotificationClient client);
        [PreserveSig] int UnregisterEndpointNotificationCallback(IMMNotificationClient client);
    }

    [ComImport, Guid("0BD7A1BE-7A1A-44DB-8397-CC5392387B5E"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMDeviceCollection
    {
        [PreserveSig] int GetCount(out uint count);
        [PreserveSig] int Item(uint index, out IMMDevice device);
    }

    [ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMDevice
    {
        [PreserveSig] int Activate(in Guid type, int context, IntPtr parameters, [MarshalAs(UnmanagedType.IUnknown)] out object result);
        [PreserveSig] int OpenPropertyStore(int access, out IPropertyStore store);
        [PreserveSig] int GetId([MarshalAs(UnmanagedType.LPWStr)] out string id);
    }

    [ComImport, Guid("886D8EEB-8CF2-4446-8D02-CDBA1DBDCF99"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IPropertyStore
    {
        void GetCount();
        void GetAt();
        [PreserveSig] int GetValue(in PropertyKey key, out PropVariant value);
    }

    [ComImport, Guid("5CDF2C82-841E-4546-9722-0CF74078229A"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioEndpointVolume
    {
        [PreserveSig] int RegisterControlChangeNotify(IAudioEndpointVolumeCallback callback);
        [PreserveSig] int UnregisterControlChangeNotify(IAudioEndpointVolumeCallback callback);
        void GetChannelCount();
        void SetMasterVolumeLevel();
        [PreserveSig] int SetMasterVolumeLevelScalar(float level, in Guid context);
        void GetMasterVolumeLevel();
        [PreserveSig] int GetMasterVolumeLevelScalar(out float level);
        void SetChannelVolumeLevel();
        void SetChannelVolumeLevelScalar();
        void GetChannelVolumeLevel();
        void GetChannelVolumeLevelScalar();
        [PreserveSig] int SetMute(int muted, in Guid context);
        [PreserveSig] int GetMute(out int muted);
    }

    [ComImport, Guid("77AA99A0-1BD6-484F-8BC7-2C654C9A9B6F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioSessionManager2
    {
        void GetAudioSessionControl();
        void GetSimpleAudioVolume();
        [PreserveSig] int GetSessionEnumerator(out IAudioSessionEnumerator sessions);
    }

    [ComImport, Guid("E2F5BB11-0570-40CA-ACDD-3AA01277DEE8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioSessionEnumerator
    {
        [PreserveSig] int GetCount(out int count);
        [PreserveSig] int GetSession(int index, [MarshalAs(UnmanagedType.IUnknown)] out object session);
    }

    [ComImport, Guid("BFB7FF88-7239-4FC9-8FA2-07C950BE9C6D"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioSessionControl2
    {
        [PreserveSig] int GetState(out int state);
        void GetDisplayName();
        void SetDisplayName();
        void GetIconPath();
        void SetIconPath();
        void GetGroupingParam();
        void SetGroupingParam();
        void RegisterAudioSessionNotification();
        void UnregisterAudioSessionNotification();
        void GetSessionIdentifier();
        void GetSessionInstanceIdentifier();
        [PreserveSig] int GetProcessId(out uint process);
        [PreserveSig] int IsSystemSoundsSession(); // 0: yes
    }

    [ComImport, Guid("F8679F50-850A-41CF-9C72-430F290290C8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IPolicyConfig
    {
        void GetMixFormat();
        void GetDeviceFormat();
        void ResetDeviceFormat();
        void SetDeviceFormat();
        void GetProcessingPeriod();
        void SetProcessingPeriod();
        void GetShareMode();
        void SetShareMode();
        void GetPropertyValue();
        void SetPropertyValue();
        [PreserveSig] int SetDefaultEndpoint([MarshalAs(UnmanagedType.LPWStr)] string id, int role);
    }
}

[ComImport, Guid("87CE5498-68D6-44E5-9215-6DA47EF883D8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface ISimpleAudioVolume
{
    [PreserveSig] int SetMasterVolume(float level, in Guid context);
    [PreserveSig] int GetMasterVolume(out float level);
    [PreserveSig] int SetMute(int muted, in Guid context);
    [PreserveSig] int GetMute(out int muted);
}

[ComImport, Guid("657804FA-D6AD-4496-8A60-352752AF4F89"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown), ComVisible(true)]
internal interface IAudioEndpointVolumeCallback
{
    [PreserveSig] int OnNotify(IntPtr data);
}

[ComImport, Guid("7991EEC9-7E89-4D85-8390-6C703CEC60C0"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown), ComVisible(true)]
internal interface IMMNotificationClient
{
    [PreserveSig] int OnDeviceStateChanged([MarshalAs(UnmanagedType.LPWStr)] string device, int state);
    [PreserveSig] int OnDeviceAdded([MarshalAs(UnmanagedType.LPWStr)] string device);
    [PreserveSig] int OnDeviceRemoved([MarshalAs(UnmanagedType.LPWStr)] string device);
    [PreserveSig] int OnDefaultDeviceChanged(int flow, int role, [MarshalAs(UnmanagedType.LPWStr)] string? device);
    [PreserveSig] int OnPropertyValueChanged([MarshalAs(UnmanagedType.LPWStr)] string device, DockSound.PropertyKey key);
}
