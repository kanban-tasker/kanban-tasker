using System.Text.Json.Serialization;

namespace KanbanTasker.Shared.Dto;

public static class AuthClientKinds
{
    public const string Web = "web";
    public const string WinUi = "winui";
    public const string Ios = "ios";
    public const string Android = "android";
}

public sealed class AuthSessionRequestDto
{
    public string ClientKind { get; set; } = string.Empty;
    public string DeviceName { get; set; } = string.Empty;
}

public sealed class AuthSessionDto
{
    [JsonIgnore]
    public string SessionKey { get; set; } = string.Empty;
    public string AccessToken { get; set; } = string.Empty;
    public DateTimeOffset AccessTokenExpiresAt { get; set; }
    public string RefreshToken { get; set; } = string.Empty;
    public DateTimeOffset RefreshTokenExpiresAt { get; set; }
    public AuthUserDto User { get; set; } = new();
}

public sealed class BrowserAuthSessionDto
{
    public AuthUserDto User { get; set; } = new();
    public DateTimeOffset ExpiresAt { get; set; }
    public DateTimeOffset AbsoluteExpiresAt { get; set; }
    public string CsrfToken { get; set; } = string.Empty;
    public DateTimeOffset CsrfExpiresAt { get; set; }
}

public sealed class BrowserSessionMigrationRequestDto
{
    public string RefreshToken { get; set; } = string.Empty;
}

public sealed class AuthRefreshRequestDto
{
    public string RefreshToken { get; set; } = string.Empty;
    public string ClientKind { get; set; } = string.Empty;
    public string DeviceName { get; set; } = string.Empty;
}

public sealed class AuthLogoutRequestDto
{
    public string RefreshToken { get; set; } = string.Empty;
}

public sealed class AuthUserDto
{
    public int Id { get; set; }
    public string DisplayName { get; set; } = string.Empty;
    public string Email { get; set; } = string.Empty;
    public string BillingEmail { get; set; } = string.Empty;
    public string BillingDisplayName { get; set; } = string.Empty;
    public DateTimeOffset? BillingEmailUpdatedAt { get; set; }
    public int? CurrentIdentityId { get; set; }
    public IReadOnlyList<UserIdentityDto> Identities { get; set; } = [];
}

public sealed class BillingContactUpdateRequestDto
{
    public string Email { get; set; } = string.Empty;
}

public sealed class UserIdentityDto
{
    public int Id { get; set; }
    public string Provider { get; set; } = string.Empty;
    public string Issuer { get; set; } = string.Empty;
    public string Subject { get; set; } = string.Empty;
    public string TenantId { get; set; } = string.Empty;
    public string Email { get; set; } = string.Empty;
    public bool EmailVerified { get; set; }
    public string DisplayName { get; set; } = string.Empty;
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset LastUsedAt { get; set; }
}

public sealed class IdentityLinkResponseDto
{
    public AuthUserDto User { get; set; } = new();
    public string Result { get; set; } = string.Empty;
}

public sealed class AppleNativeAuthRequestDto
{
    public string IdentityToken { get; set; } = string.Empty;
    public string AuthorizationCode { get; set; } = string.Empty;
    public string Nonce { get; set; } = string.Empty;
    public string ClientKind { get; set; } = "ios";
    public string DeviceName { get; set; } = string.Empty;
}

public sealed class AuthCodeExchangeRequestDto
{
    public string Code { get; set; } = string.Empty;
    public string ClientKind { get; set; } = string.Empty;
    public string DeviceName { get; set; } = string.Empty;
}

public sealed class ProviderAuthorizeUrlDto
{
    public string AuthorizeUrl { get; set; } = string.Empty;
}

public sealed class ProviderConnectRequestDto
{
    public string ReturnUrl { get; set; } = string.Empty;
    public string ClientKind { get; set; } = "web";
}

public sealed class MicrosoftIdentityLinkRequestDto
{
    public string AccessToken { get; set; } = string.Empty;
    public string ClientKind { get; set; } = string.Empty;
    public string DeviceName { get; set; } = string.Empty;
}

public static class GoogleAuthPurposes
{
    public const string Login = "login";
    public const string Link = "link";
    public const string IdentityReauthorization = "identity_reauthorization";
}

public sealed class GoogleChallengeDto
{
    public string Handle { get; set; } = string.Empty;
    public string Nonce { get; set; } = string.Empty;
    public string Purpose { get; set; } = string.Empty;
    public DateTimeOffset ExpiresAt { get; set; }
}

public sealed class GoogleCredentialDto
{
    public string ChallengeHandle { get; set; } = string.Empty;
    public string? IdToken { get; set; }
    public string? AuthorizationCode { get; set; }
    public string ClientKind { get; set; } = string.Empty;
    public string DeviceName { get; set; } = string.Empty;
}

public sealed class IdentityReauthorizationRequestDto
{
    public string AccessToken { get; set; } = string.Empty;
    public string ClientKind { get; set; } = string.Empty;
    public string DeviceName { get; set; } = string.Empty;
}

public sealed class IdentityReauthorizationGrantDto
{
    public string ReauthorizationGrant { get; set; } = string.Empty;
    public DateTimeOffset ExpiresAt { get; set; }
    public int VerifiedIdentityId { get; set; }
}

public sealed class IdentityUnlinkRequestDto
{
    public string ReauthorizationGrant { get; set; } = string.Empty;
    public string ClientKind { get; set; } = string.Empty;
    public string DeviceName { get; set; } = string.Empty;
}
