namespace KanbanTasker.Api.Client;

public static class BackendAddressResolver
{
    public const string LocalHttpBaseUrl = "http://localhost:5002";
    public const string LocalHttpsBaseUrl = "https://localhost:7002";

    public static string Resolve(string? configuredBaseUrl, bool useHttpsForLocalApi)
    {
        var baseUrl = configuredBaseUrl?.Trim();
        if (useHttpsForLocalApi && (string.IsNullOrWhiteSpace(baseUrl) || IsLocalDefault(baseUrl)))
        {
            return LocalHttpsBaseUrl;
        }

        return string.IsNullOrWhiteSpace(baseUrl) ? LocalHttpBaseUrl : baseUrl;
    }

    private static bool IsLocalDefault(string baseUrl)
    {
        if (!Uri.TryCreate(baseUrl, UriKind.Absolute, out var uri))
        {
            return false;
        }

        return uri.Host.Equals("localhost", StringComparison.OrdinalIgnoreCase) &&
               (uri.Port is 5002 or 7002);
    }
}
