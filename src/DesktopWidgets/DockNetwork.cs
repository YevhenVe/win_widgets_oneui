using System;
using System.Linq;
using System.Net.NetworkInformation;
using System.Runtime.InteropServices;
using System.Threading.Tasks;

namespace DesktopWidgets;

/// <summary>What the PC is connected with, for the dock's network button. Only asks Windows; nothing is sent.</summary>
internal sealed class DockNetwork : IDisposable
{
    public enum Kind
    {
        None,
        WiFi,
        Wired,
    }

    private readonly Action<Kind> _changed;

    /// <summary><paramref name="changed"/> gets the state now and after every change, on a background thread.</summary>
    public DockNetwork(Action<Kind> changed)
    {
        _changed = changed;
        NetworkChange.NetworkAddressChanged += OnChanged;
        NetworkChange.NetworkAvailabilityChanged += OnChanged;
        OnChanged(null, EventArgs.Empty);
    }

    private void OnChanged(object? sender, EventArgs e) => Task.Run(() => _changed(Read()));

    public static Kind Read()
    {
        try
        {
            // A gateway tells real connections from the virtual adapters of WSL, Hyper-V and the like.
            var up = NetworkInterface.GetAllNetworkInterfaces()
                .Where(n => n.OperationalStatus == OperationalStatus.Up
                    && n.NetworkInterfaceType is not (NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel or NetworkInterfaceType.Ppp)
                    && n.GetIPProperties().GatewayAddresses.Count > 0)
                .ToList();
            if (up.Count == 0)
                return Kind.None;
            // With both, the one Windows sends internet traffic through (looks at the route for 1.1.1.1 only).
            var best = GetBestInterface(0x01010101, out var index) == 0
                ? up.FirstOrDefault(n => n.Supports(NetworkInterfaceComponent.IPv4) && n.GetIPProperties().GetIPv4Properties()?.Index == index)
                : null;
            return (best ?? up[0]).NetworkInterfaceType == NetworkInterfaceType.Wireless80211 ? Kind.WiFi : Kind.Wired;
        }
        catch (Exception)
        {
            return Kind.None; // adapters coming and going
        }
    }

    public void Dispose()
    {
        NetworkChange.NetworkAddressChanged -= OnChanged;
        NetworkChange.NetworkAvailabilityChanged -= OnChanged;
    }

    [DllImport("iphlpapi.dll")]
    private static extern int GetBestInterface(uint address, out int index);
}
