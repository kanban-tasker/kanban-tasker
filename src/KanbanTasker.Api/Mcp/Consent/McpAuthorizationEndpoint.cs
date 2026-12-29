using System.Globalization;
using KanbanTasker.Api.Auth;
using KanbanTasker.Api.Mcp.Authentication;
using KanbanTasker.Application.DelegatedAccess;
using Microsoft.AspNetCore;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Extensions.Options;
using OpenIddict.Abstractions;
using OpenIddict.Server.AspNetCore;

namespace KanbanTasker.Api.Mcp.Consent;

public sealed class McpAuthorizationEndpoint(
    McpAuthorizationTransactions transactions,
    McpBrowserBinding browserBinding,
    McpBrowserSessionGuard browserSessions,
    McpConsentApproval approval,
    DelegatedConsentPolicy policy,
    KanbanAuthService users,
    BrowserCsrfService csrf,
    IOpenIddictApplicationManager clients,
    IOptionsMonitor<McpOptions> options)
{
    public async Task ReadWorkspacesAsync(HttpContext http)
    {
        McpConsentPage.SetPrivacyHeaders(http.Response);
        var session = await browserSessions.AuthenticateAsync(http, requireCsrf: false);
        var handle = http.Request.Query[McpAuthorizationResumeHandler.HandleParameter];
        var binding = browserBinding.Read(http.Request);
        if (session is null || handle.Count != 1 || binding is null || http.Request.Query["after"].Count != 1 ||
            !int.TryParse(http.Request.Query["after"], NumberStyles.None, CultureInfo.InvariantCulture, out var after) || after < 0 ||
            await transactions.ReadAsync(handle[0] ?? string.Empty, binding, http.RequestAborted) is null ||
            !await transactions.BindAccountAsync(handle[0]!, binding, session.UserProfileId, session.SessionKey, http.RequestAborted))
        {
            http.Response.StatusCode = StatusCodes.Status403Forbidden;
            return;
        }

        try
        {
            var page = await policy.ReadChoicesAsync(session.UserProfileId, after, http.RequestAborted);
            await http.Response.WriteAsJsonAsync(page, http.RequestAborted);
        }
        catch (UnauthorizedAccessException)
        {
            await RejectAsync(http, "This connection is not available for the selected account.");
        }
    }

    public async Task HandleAsync(HttpContext http)
    {
        McpConsentPage.SetPrivacyHeaders(http.Response);
        var request = http.GetOpenIddictServerRequest();
        if (request is null || http.Features.Get<McpProtocolAdmission>() is null)
        {
            http.Response.StatusCode = StatusCodes.Status400BadRequest;
            return;
        }

        var resumed = http.Features.Get<McpResumedAuthorization>();
        if (resumed is null)
        {
            await BeginAsync(http, request);
            return;
        }

        var isPost = HttpMethods.IsPost(http.Request.Method);
        var session = await browserSessions.AuthenticateAsync(http, requireCsrf: isPost);
        if (session is null)
        {
            if (isPost || http.Request.Headers.Authorization.Count != 0)
            {
                http.Response.StatusCode = StatusCodes.Status401Unauthorized;
                return;
            }

            http.Response.Redirect(QueryHelpers.AddQueryString(options.CurrentValue.ReactContinuation,
                McpAuthorizationResumeHandler.HandleParameter, resumed.Handle));
            return;
        }

        if (!await transactions.BindAccountAsync(resumed.Handle, resumed.BrowserBinding,
                session.UserProfileId, session.SessionKey, http.RequestAborted))
        {
            await RejectAsync(http, "This connection request expired or belongs to another session. Start again.");
            return;
        }

        try
        {
            if (isPost)
            {
                await DecideAsync(http, resumed, session);
            }
            else
            {
                await ShowAsync(http, request, resumed, session);
            }
        }
        catch (UnauthorizedAccessException)
        {
            await RejectAsync(http, "This connection is not available for the selected account or permissions.");
        }
    }

    private async Task BeginAsync(HttpContext http, OpenIddictRequest request)
    {
        if (!HttpMethods.IsGet(http.Request.Method))
        {
            http.Response.StatusCode = StatusCodes.Status400BadRequest;
            return;
        }

        var binding = browserBinding.GetOrCreate(http);
        var handle = await transactions.CreateAsync(request, binding, http.RequestAborted);
        http.Response.Redirect(QueryHelpers.AddQueryString(McpProtocolSurface.Authorize,
            McpAuthorizationResumeHandler.HandleParameter, handle));
    }

    private async Task ShowAsync(HttpContext http, OpenIddictRequest request, McpResumedAuthorization resumed,
        McpVerifiedBrowserSession session)
    {
        var workspaces = await policy.ReadChoicesAsync(session.UserProfileId, 0, http.RequestAborted);
        var user = await users.GetUserAsync(session.UserProfileId, http.RequestAborted, session.SessionKey);
        var application = await clients.FindByClientIdAsync(request.ClientId!, http.RequestAborted)
            ?? throw new DelegatedAccessDeniedException();
        var name = await clients.GetDisplayNameAsync(application, http.RequestAborted) ?? request.ClientId!;
        var token = csrf.Issue(session.SessionKey, session.ExpiresAt).Token;

        var permissions = await clients.GetPermissionsAsync(application, http.RequestAborted);
        var choices = McpConnectionConsent.Choices(request.GetScopes(), permissions, options.CurrentValue);
        var workspaceSetupUri = new Uri(new Uri(options.CurrentValue.ReactContinuation, UriKind.Absolute), "/workspaces");
        await McpConsentPage.WriteAsync(http, name, user.Email, resumed.Handle, token, choices, workspaces,
            new Uri(request.RedirectUri!, UriKind.Absolute), workspaceSetupUri);
    }

    private async Task DecideAsync(HttpContext http, McpResumedAuthorization resumed, McpVerifiedBrowserSession session)
    {
        var form = await http.Request.ReadFormAsync(http.RequestAborted);
        if (form["decision"].Count != 1)
        {
            await RejectAsync(http, "Choose whether to approve or decline this connection.");
            return;
        }

        if (form["decision"] == "decline")
        {
            if (!await transactions.DeclineAsync(resumed.Handle, resumed.BrowserBinding, session.UserProfileId,
                    session.SessionKey, http.RequestAborted))
            {
                throw new DelegatedAccessDeniedException();
            }

            await http.ForbidAsync(OpenIddictServerAspNetCoreDefaults.AuthenticationScheme,
                new AuthenticationProperties(new Dictionary<string, string?>
                {
                    [OpenIddictServerAspNetCoreConstants.Properties.Error] = OpenIddictConstants.Errors.AccessDenied,
                    [OpenIddictServerAspNetCoreConstants.Properties.ErrorDescription] = "The user declined this connection."
                }));
        }
        else if (form["decision"] == "approve")
        {
            var workspaces = ReadWorkspaceIds(form["workspaces"]);
            var scopes = form["scopes"].Select(value => value ?? string.Empty).ToArray();
            var principal = await approval.ApproveAsync(resumed.Handle, resumed.BrowserBinding,
                session.UserProfileId, session.SessionKey, workspaces, scopes, http.RequestAborted);
            await http.SignInAsync(OpenIddictServerAspNetCoreDefaults.AuthenticationScheme, principal);
        }
        else
        {
            await RejectAsync(http, "The connection decision is invalid.");
            return;
        }

        // The first-party page uses fetch to send the existing CSRF header. Return
        // the framework-produced redirect for top-level navigation, avoiding a
        // cross-origin fetch to a desktop client's callback. Token/code processing
        // and the validated redirect itself remain owned by OpenIddict.
        if (http.Response.StatusCode == StatusCodes.Status302Found && !http.Response.HasStarted)
        {
            var redirect = http.Response.Headers.Location.ToString();
            http.Response.Headers.Remove("Location");
            http.Response.StatusCode = StatusCodes.Status200OK;
            await http.Response.WriteAsJsonAsync(new { redirect }, http.RequestAborted);
        }
    }

    private static int[] ReadWorkspaceIds(Microsoft.Extensions.Primitives.StringValues values)
    {
        if (values.Count is 0 or > 100)
        {
            throw new DelegatedAccessDeniedException();
        }

        var result = new List<int>(values.Count);
        foreach (var value in values)
        {
            if (!int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var id) || id <= 0)
            {
                throw new DelegatedAccessDeniedException();
            }
            result.Add(id);
        }
        return result.ToArray();
    }

    private static async Task RejectAsync(HttpContext http, string message)
    {
        http.Response.StatusCode = StatusCodes.Status403Forbidden;
        await http.Response.WriteAsJsonAsync(new { message }, http.RequestAborted);
    }
}

public static class McpConsentEndpoints
{
    public static void MapMcpConsent(this IEndpointRouteBuilder endpoints, McpOptions settings)
    {
        if (!settings.Enabled || !settings.OAuthEnabled)
        {
            return;
        }

        // The standalone OAuth pages also run from a DLL with no physical web root.
        endpoints.MapMethods(McpProtocolSurface.Authorize, [HttpMethods.Get, HttpMethods.Post],
                (HttpContext http, McpAuthorizationEndpoint endpoint) => endpoint.HandleAsync(http))
            .AllowAnonymous()
            .WithMetadata(new BrowserSameOriginEndpoint(settings.Issuer));
        endpoints.MapGet(McpProtocolSurface.ConsentWorkspaces,
                (HttpContext http, McpAuthorizationEndpoint endpoint) => endpoint.ReadWorkspacesAsync(http))
            .AllowAnonymous();
        foreach (var path in new[] { McpProtocolSurface.Connections, McpProtocolSurface.ConnectionsList, McpProtocolSurface.ConnectionsAvailability })
        {
            endpoints.MapGet(path, (HttpContext http, McpConnectionsEndpoint endpoint) => endpoint.HandleAsync(http))
                .AllowAnonymous();
        }
        endpoints.MapPost(McpProtocolSurface.Disconnect,
                (HttpContext http, McpConnectionsEndpoint endpoint) => endpoint.HandleAsync(http))
            .AllowAnonymous()
            .WithMetadata(new BrowserSameOriginEndpoint(settings.Issuer));
    }
}
