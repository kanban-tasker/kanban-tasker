namespace KanbanTasker.Api.Mcp.Transport;

internal static class McpRequestAuthority
{
    public static bool Matches(HttpRequest request, string configuredIssuer)
    {
        if (!Uri.TryCreate(configuredIssuer, UriKind.Absolute, out var issuer) || request.Scheme != issuer.Scheme)
        {
            return false;
        }

        var port = request.Host.Port ?? (request.IsHttps ? 443 : 80);
        return port == issuer.Port && string.Equals(request.Host.Host, issuer.Host, StringComparison.OrdinalIgnoreCase);
    }
}
