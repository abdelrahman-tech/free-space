using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;

namespace FreeSpace.Web.Lan;

/// <summary>What the selector needs to know about one network adapter (a plain record, so the choice can be unit-tested).</summary>
public sealed record NetworkAdapterInfo(string Name, NetworkInterfaceType Type, bool IsUp, bool HasGateway, IReadOnlyList<IPAddress> Addresses);

/// <param name="Primary">The address phones should use, or null when the machine has no usable network address.</param>
/// <param name="All">Every usable IPv4 address, best first (all of them go into the HTTPS certificate).</param>
public sealed record LanAddresses(IPAddress? Primary, IReadOnlyList<IPAddress> All);

public static class LanAddressSelector
{
    private static readonly string[] VirtualAdapterMarkers = ["vethernet", "virtualbox", "vmware", "hyper-v", "docker", "wsl", "vpn", "tap", "bluetooth", "loopback", "pseudo"];

    public static LanAddresses Select(IEnumerable<NetworkAdapterInfo> adapters)
    {
        List<IPAddress> ordered = adapters
            .Where(adapter => adapter.IsUp && adapter.Type is not (NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel))
            .Select(adapter => (Adapter: adapter, Usable: adapter.Addresses.Where(IsUsable).ToList()))
            .Where(entry => entry.Usable.Count > 0)
            .OrderByDescending(entry => entry.Adapter.HasGateway)
            .ThenBy(entry => IsVirtual(entry.Adapter.Name))
            .ThenByDescending(entry => entry.Adapter.Type is NetworkInterfaceType.Ethernet or NetworkInterfaceType.Wireless80211)
            .SelectMany(entry => entry.Usable)
            .DistinctBy(address => address.ToString())
            .ToList();
        return new LanAddresses(ordered.FirstOrDefault(), ordered);
    }

    /// <summary>Reads the machine's real adapters.</summary>
    public static IReadOnlyList<NetworkAdapterInfo> Discover()
    {
        List<NetworkAdapterInfo> adapters = [];
        foreach (NetworkInterface adapter in NetworkInterface.GetAllNetworkInterfaces())
        {
            try
            {
                IPInterfaceProperties properties = adapter.GetIPProperties();
                bool hasGateway = properties.GatewayAddresses.Any(gateway => gateway.Address.AddressFamily == AddressFamily.InterNetwork && !gateway.Address.Equals(IPAddress.Any));
                adapters.Add(new NetworkAdapterInfo(adapter.Name + " " + adapter.Description, adapter.NetworkInterfaceType, adapter.OperationalStatus == OperationalStatus.Up, hasGateway,
                    properties.UnicastAddresses.Select(unicast => unicast.Address).ToList()));
            }
            catch (NetworkInformationException)
            {
                // an adapter that cannot be queried (it vanished, or the OS refuses) is simply not a candidate
            }
        }
        return adapters;
    }

    private static bool IsVirtual(string name) => VirtualAdapterMarkers.Any(marker => name.Contains(marker, StringComparison.OrdinalIgnoreCase));

    private static bool IsUsable(IPAddress address)
    {
        if (address.AddressFamily != AddressFamily.InterNetwork || IPAddress.IsLoopback(address) || address.Equals(IPAddress.Any)) return false;
        byte[] bytes = address.GetAddressBytes();
        return !(bytes[0] == 169 && bytes[1] == 254);   // link-local: the adapter has no real address yet
    }
}
