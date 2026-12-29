namespace KanbanTasker.Api.Mcp.Authentication;

internal static class McpProtocolSurface
{
    public const string ResourceMetadata = "/.well-known/oauth-protected-resource/mcp";
    public const string AuthorizationMetadata = "/.well-known/oauth-authorization-server";
    public const string JsonWebKeys = "/.well-known/mcp-jwks";
    public const string Authorize = "/connect/authorize";
    public const string Token = "/connect/token";
    public const string Revocation = "/connect/revocation";
    public const string ConsentWorkspaces = "/mcp/consent/workspaces";
    public const string Connections = "/mcp/connections";
    public const string ConnectionsList = "/mcp/connections/list";
    public const string ConnectionsAvailability = "/mcp/connections/availability";
    public const string Disconnect = "/mcp/connections/disconnect";

    public static bool IsOwnedPath(PathString path)
    {
        return path.Value is ResourceMetadata or AuthorizationMetadata or JsonWebKeys or Authorize or Token or Revocation or
            ConsentWorkspaces or Connections or ConnectionsList or ConnectionsAvailability or Disconnect;
    }

    public static bool AllowsMethod(HttpRequest request)
    {
        return request.Path.Value switch
        {
            ResourceMetadata or AuthorizationMetadata or JsonWebKeys or ConsentWorkspaces or Connections or ConnectionsList or ConnectionsAvailability => HttpMethods.IsGet(request.Method),
            Authorize => HttpMethods.IsGet(request.Method) || HttpMethods.IsPost(request.Method),
            Token or Revocation or Disconnect => HttpMethods.IsPost(request.Method),
            _ => false
        };
    }

    public static bool AllowsRemovalWhenStopped(PathString path)
        => path.Value is Revocation or Connections or ConnectionsList or ConnectionsAvailability or Disconnect;
}

internal sealed record McpProtocolAdmission(string Path, string Method);
