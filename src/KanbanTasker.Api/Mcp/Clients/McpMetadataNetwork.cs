using KanbanTasker.Api.Hosting;
using System.Net;
using System.Net.Sockets;

namespace KanbanTasker.Api.Mcp.Clients;

internal static class McpMetadataNetwork
{
    public static HttpClient CreateClient()
    {
        var handler = new SocketsHttpHandler
        {
            AllowAutoRedirect = false,
            UseCookies = false,
            UseProxy = false,
            Credentials = null,
            PreAuthenticate = false,
            AutomaticDecompression = DecompressionMethods.None,
            ConnectTimeout = TimeSpan.FromSeconds(3),
            MaxResponseHeadersLength = 16,
            PooledConnectionLifetime = TimeSpan.Zero,
            ConnectCallback = ConnectAsync
        };

        return new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(5) };
    }

    private static async ValueTask<Stream> ConnectAsync(SocketsHttpConnectionContext context, CancellationToken cancellationToken)
    {
        if (context.DnsEndPoint.Port != 443)
        {
            throw new HttpRequestException("Metadata requires the standard HTTPS port.");
        }

        var addresses = await Dns.GetHostAddressesAsync(context.DnsEndPoint.Host, cancellationToken);
        RequirePublicAddresses(addresses);

        // Connect to the exact inspected address. Never resolve the hostname a second
        // time through Socket.ConnectAsync(hostname), which permits DNS rebinding.
        var socket = new Socket(addresses[0].AddressFamily, SocketType.Stream, ProtocolType.Tcp);
        try
        {
            await socket.ConnectAsync(new IPEndPoint(addresses[0], 443), cancellationToken);
            return new NetworkStream(socket, ownsSocket: true);
        }
        catch
        {
            socket.Dispose();
            throw;
        }
    }

    internal static void RequirePublicAddresses(IPAddress[] addresses) => PublicDestinationAddresses.RequirePublicAddresses(addresses);

    internal static bool IsPublicAddress(IPAddress address) => PublicDestinationAddresses.IsPublicAddress(address);
}
