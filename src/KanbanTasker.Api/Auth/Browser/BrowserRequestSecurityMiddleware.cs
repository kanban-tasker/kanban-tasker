using System.Security.Claims;
using Microsoft.Extensions.Options;

namespace KanbanTasker.Api.Auth;

public sealed class BrowserRequestSecurityMiddleware(RequestDelegate next)
{
    private static readonly HashSet<string> UnsafeMethods = new(StringComparer.OrdinalIgnoreCase)
    {
        HttpMethods.Post,
        HttpMethods.Put,
        HttpMethods.Patch,
        HttpMethods.Delete
    };

    public async Task InvokeAsync(
        HttpContext context,
        BrowserOriginValidator origins,
        BrowserCsrfService csrf)
    {
        var isBrowserAuthRoute = BrowserAuthRouteClassifier.IsBrowserAuthRoute(context.Request.Path);
        if (isBrowserAuthRoute && !origins.IsAllowed(context.Request.Headers.Origin.ToString()) &&
            !BrowserSessionBootstrapOriginPolicy.Allows(context, origins))
        {
            await WriteForbiddenAsync(context, "origin_not_allowed", "The browser origin is not allowed.");
            return;
        }

        var isCookieAuthenticated = context.User.Identity?.AuthenticationType == BrowserSessionAuthenticationHandler.SchemeName;
        if (!isCookieAuthenticated ||
            !UnsafeMethods.Contains(context.Request.Method) ||
            BrowserAuthRouteClassifier.IsCsrfExempt(context.Request.Path))
        {
            await next(context);
            return;
        }

        if (!origins.IsAllowed(context.Request.Headers.Origin.ToString()) &&
            context.GetEndpoint()?.Metadata.GetMetadata<BrowserSameOriginEndpoint>()?.Allows(context.Request) != true)
        {
            await WriteForbiddenAsync(context, "origin_not_allowed", "The browser origin is not allowed.");
            return;
        }

        // This POST carries a read-only receipt in the body/cookie to avoid URL logging.
        // It performs no acknowledgement, workflow progress or session mutation.
        if (context.GetEndpoint()?.Metadata.GetMetadata<ReadOnlyDeletionStatusAttribute>() is not null)
        {
            await next(context);
            return;
        }

        var token = context.Request.Headers["X-Kanban-Csrf"].ToString();
        if (string.IsNullOrWhiteSpace(token))
        {
            await WriteForbiddenAsync(context, "csrf_required", "A current browser-session CSRF token is required.");
            return;
        }

        var sessionKey = context.User.FindFirstValue(BrowserSessionAuthenticationHandler.SessionKeyClaim);
        if (string.IsNullOrWhiteSpace(sessionKey) || !csrf.Validate(token, sessionKey, DateTimeOffset.UtcNow))
        {
            await WriteForbiddenAsync(context, "csrf_invalid", "The browser-session CSRF token is invalid or expired.");
            return;
        }

        await next(context);
    }

    private static async Task WriteForbiddenAsync(HttpContext context, string code, string message)
    {
        context.Response.StatusCode = StatusCodes.Status403Forbidden;
        context.Response.ContentType = "application/problem+json";
        await context.Response.WriteAsJsonAsync(new
        {
            type = "about:blank",
            title = "Browser request rejected",
            status = StatusCodes.Status403Forbidden,
            code,
            detail = message
        }, cancellationToken: context.RequestAborted);
    }
}

internal static class BrowserAuthRouteClassifier
{
    public static bool IsBrowserAuthRoute(PathString path) => IsBrowserAuthRoute(Split(path));

    public static bool IsSessionOnly(HttpRequest request)
    {
        var segments = Split(request.Path);
        if (!IsBrowserAuthRoute(segments))
        {
            return false;
        }

        var isSessionBootstrap =
            request.Method.Equals(HttpMethods.Get, StringComparison.OrdinalIgnoreCase) &&
            segments.Length == 5 &&
            segments[4].Equals("session", StringComparison.OrdinalIgnoreCase);
        var isSessionLogout =
            request.Method.Equals(HttpMethods.Post, StringComparison.OrdinalIgnoreCase) &&
            segments.Length == 6 &&
            segments[4].Equals("session", StringComparison.OrdinalIgnoreCase) &&
            segments[5].Equals("logout", StringComparison.OrdinalIgnoreCase);

        return isSessionBootstrap || isSessionLogout;
    }

    public static bool IsCsrfExempt(PathString path)
    {
        var segments = Split(path);
        if (!IsBrowserAuthRoute(segments) || segments.Length != 6)
        {
            return false;
        }

        var isMicrosoftExchange =
            segments[4].Equals("microsoft", StringComparison.OrdinalIgnoreCase) &&
            segments[5].Equals("exchange", StringComparison.OrdinalIgnoreCase);
        var isSessionExchange =
            segments[4].Equals("session", StringComparison.OrdinalIgnoreCase) &&
            (segments[5].Equals("exchange-code", StringComparison.OrdinalIgnoreCase) ||
             segments[5].Equals("migrate", StringComparison.OrdinalIgnoreCase));
        var isGoogleLogin =
            segments[4].Equals("google", StringComparison.OrdinalIgnoreCase) &&
            (segments[5].Equals("challenge", StringComparison.OrdinalIgnoreCase) ||
             segments[5].Equals("exchange", StringComparison.OrdinalIgnoreCase));

        return isMicrosoftExchange || isSessionExchange || isGoogleLogin;
    }

    private static string[] Split(PathString path) =>
        path.Value?.Split('/', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries) ?? [];

    private static bool IsBrowserAuthRoute(string[] segments) =>
        segments.Length >= 4 &&
        segments[0].Equals("api", StringComparison.OrdinalIgnoreCase) &&
        IsVersionSegment(segments[1]) &&
        segments[2].Equals("auth", StringComparison.OrdinalIgnoreCase) &&
        segments[3].Equals("browser", StringComparison.OrdinalIgnoreCase);

    private static bool IsVersionSegment(string segment) =>
        segment.Length > 1 &&
        (segment[0] == 'v' || segment[0] == 'V') &&
        segment.AsSpan(1).IndexOfAnyExcept("0123456789.".AsSpan()) < 0;
}

public sealed class BrowserOriginValidator(IOptions<BrowserSessionOptions> options)
{
    private readonly HashSet<string> _allowed = options.Value.AllowedOrigins
        .Select(Normalize)
        .Where(value => value != null)
        .Cast<string>()
        .ToHashSet(StringComparer.OrdinalIgnoreCase);

    public bool IsAllowed(string? origin)
    {
        var normalized = Normalize(origin);
        return normalized != null && _allowed.Contains(normalized);
    }

    private static string? Normalize(string? origin)
    {
        if (!Uri.TryCreate(origin, UriKind.Absolute, out var uri) ||
            (uri.Scheme != Uri.UriSchemeHttps && uri.Scheme != Uri.UriSchemeHttp) ||
            !string.IsNullOrEmpty(uri.PathAndQuery) && uri.PathAndQuery != "/" ||
            !string.IsNullOrEmpty(uri.Fragment))
        {
            return null;
        }

        return uri.GetLeftPart(UriPartial.Authority);
    }
}
