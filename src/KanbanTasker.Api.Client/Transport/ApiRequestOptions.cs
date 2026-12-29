using System.Net.Http;

namespace KanbanTasker.Api.Client;

internal static class ApiRequestOptions
{
    public static readonly HttpRequestOptionsKey<bool> Anonymous = new("KanbanTasker.Anonymous");
    // A caller that has verified account ownership pins this request's credential.
    // This option is local only; it is never serialized into an API payload.
    public static readonly HttpRequestOptionsKey<string> PinnedAccessToken = new("KanbanTasker.PinnedAccessToken");
    public static readonly HttpRequestOptionsKey<bool> SuppressUnavailableException =
        new("KanbanTasker.SuppressUnavailableException");
}
