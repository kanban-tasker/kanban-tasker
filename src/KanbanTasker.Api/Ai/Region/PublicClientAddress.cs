using System.Net;
using System.Net.Sockets;

namespace KanbanTasker.Api.Ai.Region;

public static class PublicClientAddress
{
    private static readonly System.Net.IPNetwork GlobalIpv6 = System.Net.IPNetwork.Parse("2000::/3");
    private static readonly System.Net.IPNetwork[] Reserved =
    [
        System.Net.IPNetwork.Parse("0.0.0.0/8"),
        System.Net.IPNetwork.Parse("10.0.0.0/8"),
        System.Net.IPNetwork.Parse("100.64.0.0/10"),
        System.Net.IPNetwork.Parse("127.0.0.0/8"),
        System.Net.IPNetwork.Parse("169.254.0.0/16"),
        System.Net.IPNetwork.Parse("172.16.0.0/12"),
        System.Net.IPNetwork.Parse("192.0.0.0/24"),
        System.Net.IPNetwork.Parse("192.0.2.0/24"),
        System.Net.IPNetwork.Parse("192.168.0.0/16"),
        System.Net.IPNetwork.Parse("198.18.0.0/15"),
        System.Net.IPNetwork.Parse("198.51.100.0/24"),
        System.Net.IPNetwork.Parse("203.0.113.0/24"),
        System.Net.IPNetwork.Parse("224.0.0.0/3"),
        System.Net.IPNetwork.Parse("2001::/23"),
        System.Net.IPNetwork.Parse("2001:db8::/32"),
        System.Net.IPNetwork.Parse("2002::/16")
    ];

    public static IPAddress? Normalize(IPAddress? address)
    {
        if (address is null)
        {
            return null;
        }

        if (address.IsIPv4MappedToIPv6)
        {
            address = address.MapToIPv4();
        }

        if (address.AddressFamily == AddressFamily.InterNetworkV6
            && !GlobalIpv6.Contains(address))
        {
            return null;
        }

        return Reserved.Any(network => network.Contains(address)) ? null : address;
    }
}
