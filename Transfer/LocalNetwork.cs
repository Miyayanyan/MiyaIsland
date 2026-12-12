using System.Buffers.Binary;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;

namespace MiyaIsland.Transfer;

// The VPN can own the default route. Decide from each adapter's own address and
// gateway, without contacting an external host or requesting Wi-Fi location access.
internal sealed record LocalNetwork(string Id, string Name, string Description,
    NetworkInterfaceType Type, IPAddress Address, int Prefix, IPAddress[] Gateways, bool Dhcp)
{
    internal bool Wifi => Type == NetworkInterfaceType.Wireless80211;
    internal string Label => $"{Name} · {Address}";
    internal bool SameBinding(LocalNetwork other) => Id == other.Id && Address.Equals(other.Address)
        && Type == other.Type && Prefix == other.Prefix && Gateways.SequenceEqual(other.Gateways);

    private static readonly string[] VirtualMarkers =
    [
        "virtual", "虚拟", "隧道", "wi-fi direct", "wifi direct", "hosted network",
        "vpn", "tap-windows", "wintun", "wireguard", "tailscale", "zerotier", "hamachi",
        "vEthernet", "hyper-v", "vmware", "virtualbox", "docker", "npcap", "loopback",
        "clash", "mihomo", "sing-box", "singbox", "tap adapter", "tap0901", "tun adapter", "tun2socks", "anyconnect", "fortinet", "cloudflare",
        "openconnect", "cisco secure", "nordlynx", "warp tunnel", "surge tun", "utun"
    ];

    private bool IsVirtual => VirtualMarkers.Any(m =>
        Description.Contains(m, StringComparison.OrdinalIgnoreCase) ||
        Name.Contains(m, StringComparison.OrdinalIgnoreCase));

    private bool OnLink => Prefix is > 0 and <= 30 && Gateways.Any(g =>
        g.AddressFamily == AddressFamily.InterNetwork && !g.Equals(IPAddress.Any)
        && !g.Equals(Address) && (BinaryPrimitives.ReadUInt32BigEndian(Address.GetAddressBytes()) >> (32 - Prefix)) ==
           (BinaryPrimitives.ReadUInt32BigEndian(g.GetAddressBytes()) >> (32 - Prefix)));

    internal static LocalNetwork[] Rank(IEnumerable<LocalNetwork> adapters) => adapters
        .Where(n => (n.Wifi || n.Type is NetworkInterfaceType.Ethernet or NetworkInterfaceType.GigabitEthernet
                                      or NetworkInterfaceType.FastEthernetFx or NetworkInterfaceType.FastEthernetT)
            && n.Prefix is > 0 and <= 30 && NearbySession.IsPrivate(n.Address) && !n.IsVirtual)
        .OrderByDescending(n => n.Wifi)
        .ThenByDescending(n => n.OnLink)
        .ThenByDescending(n => n.Dhcp)
        .ThenBy(n => n.Id, StringComparer.Ordinal)
        .ThenBy(n => n.Address.ToString(), StringComparer.Ordinal)
        .ToArray();

    internal static LocalNetwork? Automatic(LocalNetwork[] ranked)
    {
        // Never silently switch to Ethernet (including a tunnel posing as Ethernet).
        var best = ranked.FirstOrDefault();
        if (best == null || !best.Wifi || !best.OnLink) return null;
        if (ranked.Skip(1).Any(n => n.Wifi && n.OnLink && n.Dhcp == best.Dhcp)) return null;
        return best;
    }

    internal static LocalNetwork[] Scan()
    {
        var found = new List<LocalNetwork>();
        foreach (var adapter in NetworkInterface.GetAllNetworkInterfaces())
        {
            if (adapter.OperationalStatus != OperationalStatus.Up) continue;
            try
            {
                var props = adapter.GetIPProperties();
                var gateways = props.GatewayAddresses.Select(g => g.Address)
                    .Where(g => g.AddressFamily == AddressFamily.InterNetwork)
                    .OrderBy(g => g.ToString(), StringComparer.Ordinal).ToArray();
                foreach (var ip in props.UnicastAddresses)
                {
                    if (ip.Address.AddressFamily != AddressFamily.InterNetwork) continue;
                    if (DesktopCompat.IsWindows && ip.DuplicateAddressDetectionState != DuplicateAddressDetectionState.Preferred)
                        continue;
                    found.Add(new(adapter.Id, adapter.Name, adapter.Description, adapter.NetworkInterfaceType,
                        ip.Address, ip.PrefixLength, gateways, DesktopCompat.IsWindows && ip.PrefixOrigin == PrefixOrigin.Dhcp));
                }
            }
            catch (NetworkInformationException) { /* Adapter removed while reading. */ }
        }
        return Rank(found);
    }
}
