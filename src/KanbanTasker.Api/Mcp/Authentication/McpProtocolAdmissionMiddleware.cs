using KanbanTasker.Api.Mcp.Transport;
using KanbanTasker.DataAccess.Mcp;
using KanbanTasker.Api.RateLimiting;
using Microsoft.Extensions.Options;
using KanbanTasker.Api.Mcp.Admission;

namespace KanbanTasker.Api.Mcp.Authentication;

/// <summary>Must precede UseAuthentication because OpenIddict can terminate requests there.</summary>
public sealed class McpProtocolAdmissionMiddleware(RequestDelegate next)
{
    private const int MaximumBodyBytes = 16 * 1024;

    public async Task InvokeAsync(
        HttpContext http,
        IOptionsMonitor<McpOptions> options,
        IRequestRateLimiter limiter,
        RequestRateLimitPolicies partitions)
    {
        if (!McpProtocolSurface.IsOwnedPath(http.Request.Path))
        {
            await next(http);
            return;
        }

        http.Response.Headers.CacheControl = "no-store";
        var settings = options.CurrentValue;
        if (!settings.Enabled || !settings.OAuthEnabled)
        {
            http.Response.StatusCode = StatusCodes.Status404NotFound;
            return;
        }

        if (!McpRequestAuthority.Matches(http.Request, settings.Issuer))
        {
            http.Response.StatusCode = StatusCodes.Status400BadRequest;
            return;
        }

        if (!McpProtocolSurface.AllowsMethod(http.Request))
        {
            http.Response.StatusCode = StatusCodes.Status405MethodNotAllowed;
            return;
        }

        var decision = await limiter.AcquireAsync(new RateLimitRequest(McpAdmissionRules.OAuth, partitions.Global(http).CallerDigest), http.RequestAborted);
        if (decision.Outcome != RateLimitOutcome.Granted)
        {
            http.Response.StatusCode = decision.Outcome == RateLimitOutcome.Exhausted
                ? StatusCodes.Status429TooManyRequests
                : StatusCodes.Status503ServiceUnavailable;
            http.Response.Headers.RetryAfter = "1";
            await McpTokenAdmissionError.WriteAsync(http, http.RequestAborted);
            return;
        }

        await InvokeAdmittedAsync(http);
    }

    private async Task InvokeAdmittedAsync(HttpContext http)
    {
        if (http.Request.ContentLength > MaximumBodyBytes)
        {
            http.Response.StatusCode = StatusCodes.Status413PayloadTooLarge;
            return;
        }

        var originalBody = http.Request.Body;
        var originalCancellation = http.RequestAborted;
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(originalCancellation);
        deadline.CancelAfter(TimeSpan.FromSeconds(30));
        await using var body = new MemoryStream();
        http.RequestAborted = deadline.Token;

        try
        {
            if (HttpMethods.IsPost(http.Request.Method))
            {
                if (!await McpBodyBuffer.CopyAsync(originalBody, body, MaximumBodyBytes, deadline.Token))
                {
                    http.Response.StatusCode = StatusCodes.Status413PayloadTooLarge;
                    return;
                }

                body.Position = 0;
                http.Request.Body = body;
            }

            http.Features.Set(new McpProtocolAdmission(http.Request.Path.Value!, http.Request.Method));
            await next(http);
        }
        catch (Exception exception) when (McpStorageCapacityException.IsCapacityFailure(exception))
        {
            if (!http.Response.HasStarted)
            {
                http.Response.Headers.Remove("Location");
                http.Response.StatusCode = StatusCodes.Status503ServiceUnavailable;
                http.Response.Headers.RetryAfter = "60";
                await http.Response.WriteAsJsonAsync(new
                {
                    error = "temporarily_unavailable",
                    error_description = "Connection capacity is unavailable. Retry later."
                }, originalCancellation);
            }
            else
            {
                http.Abort();
            }
        }
        catch (OperationCanceledException) when (!originalCancellation.IsCancellationRequested && deadline.IsCancellationRequested)
        {
            if (!http.Response.HasStarted)
            {
                http.Response.StatusCode = StatusCodes.Status503ServiceUnavailable;
                await McpTokenAdmissionError.WriteAsync(http, originalCancellation);
            }
            else
            {
                http.Abort();
            }
        }
        finally
        {
            http.Features.Set<McpProtocolAdmission>(null);
            http.Request.Body = originalBody;
            http.RequestAborted = originalCancellation;
        }
    }
}
