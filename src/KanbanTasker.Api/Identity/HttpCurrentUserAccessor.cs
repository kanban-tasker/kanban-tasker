using System.Security.Claims;
using KanbanTasker.Api.Auth;
using KanbanTasker.Application.Identity;

namespace KanbanTasker.Api.Identity;

public sealed class HttpCurrentUserAccessor(IHttpContextAccessor httpContextAccessor) : ICurrentUserAccessor
{
    public CurrentUser GetCurrentUser()
    {
        var user = httpContextAccessor.HttpContext?.User;
        if (user?.Identity?.IsAuthenticated != true)
        {
            throw new UnauthorizedAccessException("An authenticated user is required.");
        }

        var userProfileIdClaim = user.FindFirstValue("kt_uid");
        if (int.TryParse(userProfileIdClaim, out var userProfileId) && userProfileId > 0)
        {
            var sessionEmail = user.FindFirstValue("email") ??
                        user.FindFirstValue(ClaimTypes.Email) ??
                        user.Identity.Name ??
                        string.Empty;
            var sessionName = user.FindFirstValue("name") ?? sessionEmail;
            var sessionKey = user.FindFirstValue("sid") ??
                             user.FindFirstValue(ClaimTypes.Sid) ??
                             user.FindFirstValue(BrowserSessionAuthenticationHandler.SessionKeyClaim);
            return new CurrentUser(
                "KanbanSession",
                userProfileId.ToString(),
                sessionName,
                sessionEmail,
                userProfileId,
                sessionKey);
        }

        if (user.Identity.AuthenticationType != LocalDevelopmentAuthenticationHandler.SchemeName)
        {
            throw new UnauthorizedAccessException("A Kanban session is required. Exchange the provider token through sign-in first.");
        }

        var subject = user.FindFirstValue("oid") ??
                      user.FindFirstValue("http://schemas.microsoft.com/identity/claims/objectidentifier") ??
                      user.FindFirstValue(ClaimTypes.NameIdentifier) ??
                      user.FindFirstValue("sub") ??
                      throw new UnauthorizedAccessException("The authenticated token does not contain a stable subject claim.");

        var email = user.FindFirstValue("preferred_username") ??
                    user.FindFirstValue(ClaimTypes.Email) ??
                    user.Identity.Name ??
                    string.Empty;
        var name = user.FindFirstValue("name") ?? email;
        return new CurrentUser(LocalDevelopmentAuthenticationHandler.SchemeName, subject, name, email);
    }
}
