namespace KanbanTasker.Api.Auth;

internal static class BrowserSessionBootstrapOriginPolicy
{
    public static bool Allows(HttpContext context, BrowserOriginValidator origins)
    {
        var request = context.Request;
        return HttpMethods.IsGet(request.Method) &&
               BrowserAuthRouteClassifier.IsSessionOnly(request) &&
               context.GetEndpoint()?.Metadata.GetMetadata<BrowserSessionBootstrapAttribute>() is not null &&
               !request.Headers.ContainsKey("Origin") &&
               HasSingleValue(request, "Sec-Fetch-Site", "same-origin") &&
               HasSingleValue(request, "Sec-Fetch-Mode", "cors") &&
               HasSingleValue(request, "Sec-Fetch-Dest", "empty") &&
               HasAllowedAuthority(request, origins);
    }

    private static bool HasSingleValue(HttpRequest request, string name, string expected) =>
        request.Headers.TryGetValue(name, out var values) && values.Count == 1 &&
        string.Equals(values[0], expected, StringComparison.Ordinal);

    private static bool HasAllowedAuthority(HttpRequest request, BrowserOriginValidator origins)
    {
        var supplied = $"{request.Scheme}://{request.Host.Value}";
        if (!Uri.TryCreate(supplied, UriKind.Absolute, out var authority) ||
            (authority.Scheme != Uri.UriSchemeHttps &&
             !(authority.Scheme == Uri.UriSchemeHttp && authority.IsLoopback)) ||
            authority.UserInfo.Length != 0 || authority.AbsolutePath != "/" ||
            authority.Query.Length != 0 || authority.Fragment.Length != 0 || authority.Port <= 0)
        {
            return false;
        }

        // Reject host/port aliases and parser repairs; never infer an allowed origin
        // from Fetch Metadata, forwarded headers or the fact that a page is hosted here.
        var canonical = authority.GetLeftPart(UriPartial.Authority);
        return string.Equals(supplied, canonical, StringComparison.OrdinalIgnoreCase) &&
               origins.IsAllowed(canonical);
    }
}
