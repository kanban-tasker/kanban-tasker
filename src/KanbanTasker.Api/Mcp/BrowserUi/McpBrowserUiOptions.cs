using System.Text.Json;

namespace KanbanTasker.Api.Mcp.BrowserUi;

internal sealed class McpBrowserUiOptions
{
    public const string SectionName = "Mcp:BrowserUi";
    public bool Enabled { get; set; }
    public string ManifestSha256 { get; set; } = string.Empty;
    public string ClientId { get; set; } = string.Empty;
    public string TenantId { get; set; } = string.Empty;
    public string ApiScope { get; set; } = string.Empty;

    public bool IsValid(McpOptions mcp, IConfiguration configuration)
    {
        var apiClient = configuration["AzureAd:ClientId"];
        var audience = configuration["AzureAd:Audience"];
        return Enabled && McpBrowserUiBundle.IsHash(ManifestSha256) &&
            Guid.TryParseExact(ClientId, "D", out var client) && client != Guid.Empty &&
            Guid.TryParseExact(apiClient, "D", out var api) && api != Guid.Empty &&
            TenantId == configuration["AzureAd:TenantId"] && IsTenant(TenantId) &&
            ApiScope == $"api://{apiClient}/access_as_user" && audience == $"api://{apiClient}" &&
            mcp.Enabled && mcp.OAuthEnabled && mcp.HasValidAuthority(false) &&
            mcp.ReactContinuation == new Uri(new Uri(mcp.Issuer), "/mcp/connect").AbsoluteUri;
    }

    private static bool IsTenant(string value) =>
        value is "common" or "organizations" or "consumers" ||
        Guid.TryParseExact(value, "D", out var tenant) && tenant != Guid.Empty;

    public byte[] CreateConfiguration(string issuer, string revision) =>
        System.Text.Encoding.UTF8.GetBytes("window._env_ = " + JsonSerializer.Serialize(new Dictionary<string, string>
        {
            ["VITE_USE_HTTPS_FOR_LOCAL_API"] = "true",
            ["VITE_API_BASE_URL"] = issuer.TrimEnd('/'),
            ["VITE_ENTRA_CLIENT_ID"] = ClientId,
            ["VITE_ENTRA_TENANT_ID"] = TenantId,
            ["VITE_API_SCOPE"] = ApiScope,
            ["VITE_GOOGLE_SIGN_IN_ENABLED"] = "false",
            ["VITE_GOOGLE_CLIENT_ID"] = string.Empty,
            ["VITE_AUTH_MODE"] = string.Empty,
            ["VITE_LOCAL_DEV_USER"] = string.Empty,
            ["VITE_KANBAN_SURFACE"] = "custom",
            ["VITE_DEPLOYMENT_ENVIRONMENT"] = "development",
            ["VITE_APP_VERSION"] = revision
        }) + ";\n");
}
