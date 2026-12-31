namespace KanbanTasker.Api.Auth;

public sealed class KanbanTokenOptions
{
    public string Issuer { get; set; } = "KanbanTasker.Api";
    public string Audience { get; set; } = "KanbanTasker.Clients";
    public string SigningKey { get; set; } = string.Empty;
    public int AccessTokenMinutes { get; set; } = 15;
    public int RefreshTokenDays { get; set; } = 30;
}

public sealed class BrowserSessionOptions
{
    public const string SectionName = "Authentication:BrowserSessions";
    public const string ClientKind = "web-cookie";

    public string ProductionCookieName { get; set; } = "__Host-kanban_session";
    public string DevelopmentCookieName { get; set; } = "kanban_session_dev";
    public int IdleDays { get; set; } = 30;
    public int AbsoluteDays { get; set; } = 180;
    public int ActivityTouchHours { get; set; } = 24;
    public int CsrfHours { get; set; } = 12;
    public string CsrfSigningKey { get; set; } = string.Empty;
    public string[] AllowedOrigins { get; set; } = [];
}

public sealed class AppleSignInOptions
{
    internal bool IndependentRegistration { get; set; }
    public bool Enabled { get; set; }
    public string TeamId { get; set; } = string.Empty;
    public string ClientId { get; set; } = string.Empty;
    public string BundleId { get; set; } = string.Empty;
    public string KeyId { get; set; } = string.Empty;
    public string PrivateKey { get; set; } = string.Empty;
    public string CallbackUrl { get; set; } = string.Empty;
    public string DefaultReactReturnUrl { get; set; } = "http://localhost:5173/auth/callback";
    public string WinUiReturnUrl { get; set; } = PackageDefaults.Scheme + "://auth/apple";
    public string[] AllowedReturnUrls { get; set; } = [];
    public string[] AllowedReturnUrlPrefixes { get; set; } = [];
}

public sealed class GoogleSignInOptions
{
    public const string SectionName = "Authentication:Google";

    public bool Enabled { get; set; }
    public string ServerClientId { get; set; } = string.Empty;
    public string ServerClientSecret { get; set; } = string.Empty;
    public string CallbackUrl { get; set; } = string.Empty;
    public string DefaultReactReturnUrl { get; set; } = "http://localhost:5173/auth/callback";
    public string WinUiReturnUrl { get; set; } = PackageDefaults.Scheme + "://auth/google";
    public string[] AllowedAuthorizedPartyClientIds { get; set; } = [];
    public string[] AllowedReturnUrls { get; set; } = [];
}

public sealed record VerifiedProviderIdentity(
    string Provider,
    string Issuer,
    string Subject,
    string TenantId,
    string Email,
    bool EmailVerified,
    string DisplayName);
