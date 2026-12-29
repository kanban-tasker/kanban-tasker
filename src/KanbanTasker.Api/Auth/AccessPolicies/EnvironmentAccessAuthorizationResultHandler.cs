using System.Text.Json;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Authorization.Policy;

namespace KanbanTasker.Api.Auth;

public sealed class EnvironmentAccessAuthorizationResultHandler(
    BrowserSessionCookieService browserSessionCookies)
    : IAuthorizationMiddlewareResultHandler
{
    private readonly AuthorizationMiddlewareResultHandler _fallback = new();

    public async Task HandleAsync(
        RequestDelegate next,
        HttpContext context,
        AuthorizationPolicy policy,
        PolicyAuthorizationResult authorizeResult)
    {
        var environmentDenied = context.User.Identity?.IsAuthenticated == true &&
                                authorizeResult.Forbidden &&
                                authorizeResult.AuthorizationFailure?.FailedRequirements
                                    .OfType<EnvironmentAccessRequirement>()
                                    .Any() == true;
        if (!environmentDenied)
        {
            await _fallback.HandleAsync(next, context, policy, authorizeResult);
            return;
        }

        browserSessionCookies.Expire(context.Response);
        context.Response.StatusCode = StatusCodes.Status403Forbidden;
        context.Response.ContentType = "application/json";
        context.Response.Headers.CacheControl = "no-store";
        await JsonSerializer.SerializeAsync(
            context.Response.Body,
            new
            {
                code = EnvironmentAccessDeniedException.Code,
                message = EnvironmentAccessDeniedException.SafeMessage
            },
            cancellationToken: context.RequestAborted);
    }
}
