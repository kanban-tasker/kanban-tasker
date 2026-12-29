using System.Security.Claims;

namespace KanbanTasker.Api.Auth;

public static class MicrosoftIdentityReader
{
    public const string Provider = "microsoft";

    public static VerifiedProviderIdentity Read(ClaimsPrincipal principal)
    {
        var subject = principal.FindFirstValue("oid") ??
                      principal.FindFirstValue(ClaimTypes.NameIdentifier) ??
                      principal.FindFirstValue("sub") ??
                      throw new UnauthorizedAccessException("Microsoft token does not include a stable subject.");
        var issuer = principal.FindFirstValue("iss") ?? "https://login.microsoftonline.com/common/v2.0";
        var tenantId = principal.FindFirstValue("tid") ?? string.Empty;
        var email = principal.FindFirstValue("preferred_username") ??
                    principal.FindFirstValue(ClaimTypes.Email) ??
                    principal.FindFirstValue("email") ??
                    principal.Identity?.Name ??
                    string.Empty;
        var name = principal.FindFirstValue("name") ?? email;
        var emailVerified = !string.IsNullOrWhiteSpace(email);

        return new VerifiedProviderIdentity(
            Provider,
            issuer,
            subject,
            tenantId,
            email,
            emailVerified,
            name);
    }
}
