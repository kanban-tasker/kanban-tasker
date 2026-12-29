namespace KanbanTasker.Api.Mcp;

public sealed class McpOptions
{
    public const string SectionName = "Mcp";
    public const int DefaultAccessTokenLifetimeSeconds = 600;
    public const int MinimumAccessTokenLifetimeSeconds = 300;
    public const int MaximumAccessTokenLifetimeSeconds = 600;

    public Admission.McpConcurrencyOptions Concurrency { get; set; } = new();
    public bool Enabled { get; set; }
    public bool OAuthEnabled { get; set; }
    public bool EnableInitializeCompatibility { get; set; } = true;
    public int AccessTokenLifetimeSeconds { get; set; } = DefaultAccessTokenLifetimeSeconds;
    public string[] EnabledWriteScopes { get; set; } = [];
    public string Issuer { get; set; } = string.Empty;
    public string Resource { get; set; } = string.Empty;
    public string ReactContinuation { get; set; } = string.Empty;
    public Guid RecoveryEpoch { get; set; }
    public string[] ApprovedClientIds { get; set; } = [];
    public string? CursorDesktopClientId { get; set; }
    public string[] AllowedOrigins { get; set; } = [];
    public Hosting.McpCertificateSource[] SigningCertificates { get; set; } = [];
    public Hosting.McpCertificateSource[] EncryptionCertificates { get; set; } = [];

    public bool HasValidAccessTokenLifetime() =>
        AccessTokenLifetimeSeconds is >= MinimumAccessTokenLifetimeSeconds and <= MaximumAccessTokenLifetimeSeconds;

    public bool HasValidAuthority(bool allowLoopbackDevelopment)
    {
        if (!TryReadEndpoint(Issuer, allowLoopbackDevelopment, out var issuer) ||
            !TryReadEndpoint(Resource, allowLoopbackDevelopment, out var resource) ||
            !TryReadEndpoint(ReactContinuation, allowLoopbackDevelopment, out var continuation))
        {
            return false;
        }

        return issuer!.AbsoluteUri == Issuer && resource!.AbsoluteUri == Resource &&
               continuation!.AbsoluteUri == ReactContinuation &&
               issuer.AbsolutePath == "/" &&
               resource.AbsolutePath == "/mcp" &&
               resource.GetLeftPart(UriPartial.Authority) == issuer.GetLeftPart(UriPartial.Authority) &&
               continuation.AbsolutePath == "/mcp/connect" &&
               RecoveryEpoch != Guid.Empty;
    }

    private static bool TryReadEndpoint(string value, bool allowLoopbackDevelopment, out Uri? uri)
    {
        if (!Uri.TryCreate(value, UriKind.Absolute, out uri) ||
            uri.UserInfo.Length != 0 || uri.Query.Length != 0 || uri.Fragment.Length != 0)
        {
            return false;
        }

        return uri.Scheme == Uri.UriSchemeHttps ||
               (allowLoopbackDevelopment && uri.Scheme == Uri.UriSchemeHttp && uri.IsLoopback);
    }
}
