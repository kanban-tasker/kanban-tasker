namespace KanbanTasker.Api.Auth;

/// <summary>
/// Opt-in metadata for an API-hosted first-party browser page. It permits only the
/// configured origin at that endpoint; normal session-bound CSRF checks still apply.
/// </summary>
public sealed class BrowserSameOriginEndpoint
{
    private readonly Uri origin;

    public BrowserSameOriginEndpoint(string configuredOrigin)
    {
        if (!Uri.TryCreate(configuredOrigin, UriKind.Absolute, out var parsed) ||
            (parsed.Scheme != Uri.UriSchemeHttps && !(parsed.Scheme == Uri.UriSchemeHttp && parsed.IsLoopback)) ||
            parsed.UserInfo.Length != 0 || parsed.AbsolutePath != "/" ||
            parsed.Query.Length != 0 || parsed.Fragment.Length != 0)
        {
            throw new ArgumentException("A fixed HTTPS or development-loopback origin is required.", nameof(configuredOrigin));
        }

        origin = parsed;
    }

    public bool Allows(HttpRequest request)
    {
        var supplied = request.Headers.Origin.ToString();
        var port = request.Host.Port ?? (request.IsHttps ? 443 : 80);
        return supplied == origin.GetLeftPart(UriPartial.Authority) &&
               request.Scheme == origin.Scheme && port == origin.Port &&
               string.Equals(request.Host.Host, origin.Host, StringComparison.OrdinalIgnoreCase);
    }
}
