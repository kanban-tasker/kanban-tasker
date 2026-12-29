using System.Security.Claims;
using KanbanTasker.Api.Auth;
using KanbanTasker.Api.Mcp.Authentication;
using KanbanTasker.Application.Identity;
using KanbanTasker.Shared.Dto;

namespace KanbanTasker.Api.Identity;

internal sealed class ActivityPlatformAccessor(IHttpContextAccessor accessor) : IActivityPlatformAccessor
{
    internal const string PlatformClaim = "kt_platform";

    public string? ForProfile(int userProfileId)
    {
        var http = accessor.HttpContext;
        if (http is null) return null;
        if (http.GetEndpoint()?.Metadata.GetMetadata<McpEndpointMetadata>() is not null)
            return http.Features.Get<McpRequestIdentity>()?.Context.UserProfileId == userProfileId
                ? AccountPlatforms.Mcp : null;

        if (http.User.Identity is not ClaimsIdentity { IsAuthenticated: true } identity ||
            !int.TryParse(identity.FindFirst("kt_uid")?.Value, out var actor) || actor != userProfileId)
            return null;

        if (identity.AuthenticationType == BrowserSessionAuthenticationHandler.SchemeName &&
            identity.HasClaim(c => c.Type == BrowserSessionAuthenticationHandler.SessionKeyClaim))
            return AccountPlatforms.Web;

        // Older tokens acquire the hint at their next refresh. Never guess from a user agent or a prior login.
        var platform = identity.FindFirst(PlatformClaim)?.Value;
        return platform is not (null or AccountPlatforms.Unknown or AccountPlatforms.Mcp) && AccountPlatforms.All.Contains(platform)
            ? platform : null;
    }
}
