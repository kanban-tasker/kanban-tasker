using System.Net;
using System.Net.Sockets;

namespace KanbanTasker.Api.Hosting;

internal static class PublicDestinationAddresses
{
    private static readonly IPNetwork[] NonPublicV4 =
    [
        IPNetwork.Parse("0.0.0.0/8"), IPNetwork.Parse("10.0.0.0/8"), IPNetwork.Parse("100.64.0.0/10"),
        IPNetwork.Parse("127.0.0.0/8"), IPNetwork.Parse("169.254.0.0/16"), IPNetwork.Parse("172.16.0.0/12"),
        // Azure host/platform virtual IP: not an Internet application destination.
        IPNetwork.Parse("168.63.129.16/32"),
        IPNetwork.Parse("192.0.0.0/24"), IPNetwork.Parse("192.0.2.0/24"), IPNetwork.Parse("192.88.99.0/24"),
        IPNetwork.Parse("192.168.0.0/16"), IPNetwork.Parse("198.18.0.0/15"), IPNetwork.Parse("198.51.100.0/24"),
        IPNetwork.Parse("203.0.113.0/24"), IPNetwork.Parse("224.0.0.0/4"), IPNetwork.Parse("240.0.0.0/4")
    ];

    private static readonly IPNetwork GlobalV6 = IPNetwork.Parse("2000::/3");
    private static readonly IPNetwork[] SpecialV6 =
    [
        IPNetwork.Parse("2001::/23"), IPNetwork.Parse("2001:db8::/32"),
        IPNetwork.Parse("2002::/16"), IPNetwork.Parse("3fff::/20")
    ];

    internal static void RequirePublicAddresses(IPAddress[] addresses)
    {
        if (addresses.Length is 0 or > 16 || addresses.Any(address => !IsPublicAddress(address)))
        {
            throw new HttpRequestException("The destination is not public.");
        }
    }

    internal static bool IsPublicAddress(IPAddress address)
    {
        if (address.IsIPv4MappedToIPv6)
        {
            address = address.MapToIPv4();
        }

        if (address.AddressFamily == AddressFamily.InterNetwork)
        {
            return !NonPublicV4.Any(range => range.Contains(address));
        }

        // Only ordinary global unicast; exclude special, documentation and transition
        // ranges (including 6to4/NAT64) instead of trying to infer an embedded address.
        return address.AddressFamily == AddressFamily.InterNetworkV6 && GlobalV6.Contains(address) &&
            !SpecialV6.Any(range => range.Contains(address));
    }
}
