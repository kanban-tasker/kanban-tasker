using System.Net;
using System.Net.Http.Headers;

namespace KanbanTasker.Api.Notifications;

internal static class PushRetryAfter
{
    // The reminder policy bounds the actual next attempt by backoff and freshness.
    public static TimeSpan? Read(HttpStatusCode status, HttpResponseHeaders? headers, DateTimeOffset now)
    {
        var retry = headers?.RetryAfter;
        var delay = retry?.Delta ?? (retry?.Date - now);
        if (delay is { } requested)
            return requested <= TimeSpan.Zero ? TimeSpan.FromSeconds(1) : requested;
        return status == HttpStatusCode.TooManyRequests ? TimeSpan.FromMinutes(1) : null;
    }
}
