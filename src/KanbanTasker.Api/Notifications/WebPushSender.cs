using WebPush;
using KanbanTasker.Application.Notifications;

namespace KanbanTasker.Api.Notifications;

public interface IWebPushSender
{
    Task SendAsync(
        PushSubscription subscription,
        string payload,
        VapidDetails vapidDetails,
        int timeToLiveSeconds,
        CancellationToken cancellationToken);
}

public sealed class WebPushSender : IWebPushSender
{
    private readonly Func<HttpClient> createClient;

    public WebPushSender() : this(WebPushNetwork.CreateClient) { }

    internal WebPushSender(Func<HttpClient> createClient) => this.createClient = createClient;

    public async Task SendAsync(
        PushSubscription subscription,
        string payload,
        VapidDetails vapidDetails,
        int timeToLiveSeconds,
        CancellationToken cancellationToken)
    {
        WebPushEndpointPolicy.RequireEndpoint(subscription.Endpoint);
        using var http = createClient();
        using var client = new WebPushClient(http);
        try
        {
            await client.SendNotificationAsync(
                subscription,
                payload,
                new Dictionary<string, object>
                {
                    ["vapidDetails"] = vapidDetails,
                    ["TTL"] = timeToLiveSeconds
                },
                cancellationToken);
        }
        catch (HttpRequestException error) when (IsRejectedDestination(error))
        {
            // SocketsHttpHandler can wrap callback failures with the request URI.
            // Keep the policy classification without propagating a capability URL.
            throw new WebPushDestinationRejectedException();
        }
    }

    private static bool IsRejectedDestination(Exception error)
    {
        for (Exception? current = error; current is not null; current = current.InnerException)
            if (current is WebPushDestinationRejectedException) return true;
        return false;
    }
}
