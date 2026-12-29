using KanbanTasker.Api.Auth;
using KanbanTasker.Api.Mcp.Authentication;
using KanbanTasker.Application.DelegatedAccess;
using Microsoft.Extensions.Options;

namespace KanbanTasker.Api.Mcp.Consent;

public sealed class McpConnectionsEndpoint(
    McpBrowserSessionGuard browserSessions,
    ConnectedAppManagement management,
    EnvironmentAccessPolicy environment,
    BrowserCsrfService csrf,
    IOptionsMonitor<McpOptions> options)
{
    public async Task HandleAsync(HttpContext http)
    {
        McpConsentPage.SetPrivacyHeaders(http.Response);
        var isPost = HttpMethods.IsPost(http.Request.Method);
        var session = await browserSessions.AuthenticateAsync(http, requireCsrf: isPost);
        if (session is null || http.Features.Get<McpProtocolAdmission>() is null)
        {
            http.Response.StatusCode = StatusCodes.Status401Unauthorized;
            return;
        }

        try
        {
            if (isPost)
            {
                await DisconnectAsync(http, session);
                return;
            }

            if (http.Request.Query.Count > 1 || http.Request.Query.Keys.Any(key => key != "after") ||
                http.Request.Query["after"].Count > 1)
            {
                http.Response.StatusCode = StatusCodes.Status400BadRequest;
                return;
            }

            await environment.EnsureProfileAllowedAsync(session.UserProfileId, http.RequestAborted);
            if (http.Request.Path == McpProtocolSurface.ConnectionsAvailability)
            {
                if (http.Request.Query.Count != 0)
                {
                    http.Response.StatusCode = StatusCodes.Status400BadRequest;
                    return;
                }
                await management.EnsureInspectionAllowedAsync(session.UserProfileId, http.RequestAborted);
                await http.Response.WriteAsJsonAsync(new { managementAvailable = true }, http.RequestAborted);
                return;
            }

            var page = await management.ReadPageAsync(session.UserProfileId, http.Request.Query["after"].ToString(), http.RequestAborted);
            if (http.Request.Path == McpProtocolSurface.ConnectionsList)
            {
                await http.Response.WriteAsJsonAsync(page, http.RequestAborted);
            }
            else
            {
                var settings = options.CurrentValue;
                var cursorId = settings.CursorDesktopClientId;
                await McpConnectionsPage.WriteAsync(http, page, csrf.Issue(session.SessionKey, session.ExpiresAt).Token,
                    settings.Resource, cursorId is not null && settings.ApprovedClientIds.Contains(cursorId, StringComparer.Ordinal) ? cursorId : null);
            }
        }
        catch (UnauthorizedAccessException)
        {
            http.Response.StatusCode = StatusCodes.Status403Forbidden;
        }
    }

    private async Task DisconnectAsync(HttpContext http, McpVerifiedBrowserSession session)
    {
        var form = await http.Request.ReadFormAsync(http.RequestAborted);
        if (http.Request.Query.Count != 0 || form.Count != 1 || form["connection"].Count != 1)
        {
            http.Response.StatusCode = StatusCodes.Status400BadRequest;
            return;
        }

        await management.DisconnectAsync(session.UserProfileId, form["connection"].ToString(), http.RequestAborted);
        http.Response.StatusCode = StatusCodes.Status204NoContent;
    }
}
