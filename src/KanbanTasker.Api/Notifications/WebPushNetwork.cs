using System.Net;
using System.Net.Sockets;
using System.Runtime.ExceptionServices;
using KanbanTasker.Api.Hosting;
using KanbanTasker.Application.Notifications;

namespace KanbanTasker.Api.Notifications;

internal sealed class WebPushDestinationRejectedException() : HttpRequestException("Web Push destination is not permitted.");

internal static class WebPushNetwork
{
    internal static HttpClient CreateClient() => new(CreateHandler())
    {
        // Preserve the default WebPushClient transport deadline.
        Timeout = TimeSpan.FromSeconds(100),
        MaxResponseContentBufferSize = 65536
    };

    internal static SocketsHttpHandler CreateHandler() => new()
    {
        AllowAutoRedirect = false,
        UseCookies = false,
        UseProxy = false,
        Credentials = null,
        PreAuthenticate = false,
        AutomaticDecompression = DecompressionMethods.None,
        MaxResponseHeadersLength = 16,
        PooledConnectionLifetime = TimeSpan.Zero,
        ConnectCallback = (context, cancellation) => ConnectAsync(context.DnsEndPoint,
            (host, token) => Dns.GetHostAddressesAsync(host, token), ConnectSocketAsync, cancellation)
    };

    internal static async ValueTask<Stream> ConnectAsync(DnsEndPoint endpoint,
        Func<string, CancellationToken, Task<IPAddress[]>> resolve,
        Func<IPEndPoint, CancellationToken, ValueTask<Stream>> connect, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (endpoint.Port != 443) throw new WebPushDestinationRejectedException();
        WebPushEndpointPolicy.RequireEndpoint("https://" + endpoint.Host + "/");
        var addresses = await resolve(endpoint.Host, cancellationToken);
        try { PublicDestinationAddresses.RequirePublicAddresses(addresses); }
        catch (HttpRequestException) { throw new WebPushDestinationRejectedException(); }
        if (addresses.Any(address => address.AddressFamily == AddressFamily.InterNetworkV6 && address.ScopeId != 0))
            throw new WebPushDestinationRejectedException();
        cancellationToken.ThrowIfCancellationRequested();
        // This callback supplies a TCP stream only. SocketsHttpHandler retains its
        // ordinary TLS handshake and validates the original endpoint hostname.
        return await ConnectAddressesAsync(addresses, connect, cancellationToken);
    }

    private static async ValueTask<Stream> ConnectAddressesAsync(IPAddress[] addresses,
        Func<IPEndPoint, CancellationToken, ValueTask<Stream>> connect, CancellationToken cancellationToken)
    {
        ExceptionDispatchInfo? firstFailure = null;
        foreach (var address in addresses.Select(value => value.IsIPv4MappedToIPv6 ? value.MapToIPv4() : value).Distinct())
        {
            cancellationToken.ThrowIfCancellationRequested();
            try { return await connect(new IPEndPoint(address, 443), cancellationToken); }
            catch (SocketException error) { firstFailure ??= ExceptionDispatchInfo.Capture(error); }
        }
        // TCP fallback only, before any HTTP bytes are sent. Never resolve again,
        // retry a request, extend the caller deadline, or replace the first failure.
        firstFailure!.Throw();
        throw new InvalidOperationException("No public destination was available.");
    }

    private static async ValueTask<Stream> ConnectSocketAsync(IPEndPoint endpoint, CancellationToken cancellationToken)
    {
        var socket = new Socket(endpoint.AddressFamily, SocketType.Stream, ProtocolType.Tcp);
        try
        {
            await socket.ConnectAsync(endpoint, cancellationToken);
            return new NetworkStream(socket, ownsSocket: true);
        }
        catch
        {
            socket.Dispose();
            throw;
        }
    }
}
