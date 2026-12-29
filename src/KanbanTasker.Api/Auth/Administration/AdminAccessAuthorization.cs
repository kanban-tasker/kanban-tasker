using System.Net;
using System.Security.Claims;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authorization;
using Microsoft.Extensions.Options;

namespace KanbanTasker.Api.Auth;

public sealed class AdminAccessOptions
{
    public string TenantId { get; set; } = string.Empty;
    public string[] OperatorObjectIds { get; set; } = [];
}

public sealed class AdminAccessRequirement : IAuthorizationRequirement;

public sealed class AdminAccessHandler(
    IHttpContextAccessor accessor,
    IHostEnvironment environment,
    IConfiguration config,
    IOptions<AdminAccessOptions> options) : AuthorizationHandler<AdminAccessRequirement>
{
    protected override async Task HandleRequirementAsync(
        AuthorizationHandlerContext context,
        AdminAccessRequirement requirement)
    {
        var http = accessor.HttpContext;
        if (http is null)
        {
            return;
        }

        if (context.User.Identity?.AuthenticationType == LocalDevelopmentAuthenticationHandler.SchemeName)
        {
            if (AllowsLocalDevelopment(http, environment.IsDevelopment(), config.GetValue<bool>("Authentication:AllowLocalDevAuth")))
            {
                context.Succeed(requirement);
            }

            return;
        }

        // Independent installations may deliberately omit the operator provider.
        var schemes = http.RequestServices.GetRequiredService<IAuthenticationSchemeProvider>();
        if (await schemes.GetSchemeAsync("MicrosoftBearer") is null) return;
        var result = await http.AuthenticateAsync("MicrosoftBearer");
        if (result.Succeeded && IsAllowed(result.Principal!, options.Value))
        {
            context.Succeed(requirement);
        }
    }

    public static bool AllowsLocalDevelopment(HttpContext http, bool isDevelopment, bool enabled) =>
        isDevelopment && enabled &&
        http.Connection.RemoteIpAddress is { } address && IPAddress.IsLoopback(address) &&
        !http.Request.Headers.ContainsKey("X-Forwarded-For") &&
        !http.Request.Headers.ContainsKey("X-Original-For") &&
        !http.Request.Headers.ContainsKey("Forwarded");

    public static bool IsAllowed(ClaimsPrincipal principal, AdminAccessOptions options)
    {
        var tenant = principal.FindFirstValue("tid") ??
            principal.FindFirstValue("http://schemas.microsoft.com/identity/claims/tenantid");
        var objectId = principal.FindFirstValue("oid") ??
            principal.FindFirstValue("http://schemas.microsoft.com/identity/claims/objectidentifier");

        return principal.Identity?.IsAuthenticated == true &&
            Guid.TryParse(options.TenantId, out var expectedTenant) &&
            Guid.TryParse(tenant, out var actualTenant) && expectedTenant == actualTenant &&
            Guid.TryParse(objectId, out var actualId) &&
            options.OperatorObjectIds?.Any(value => Guid.TryParse(value, out var id) && id == actualId) == true &&
            principal.Claims.Any(claim =>
                (claim.Type == "roles" || claim.Type == "role" || claim.Type == ClaimTypes.Role) && claim.Value == "Kanban.Admin");
    }
}
