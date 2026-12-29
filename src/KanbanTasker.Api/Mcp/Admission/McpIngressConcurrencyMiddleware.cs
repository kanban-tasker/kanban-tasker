using System.Threading.RateLimiting;
using KanbanTasker.Api.Mcp.Authentication;
using KanbanTasker.Application.DelegatedAccess;

namespace KanbanTasker.Api.Mcp.Admission;

public sealed class McpIngressSlots(McpConcurrencyOptions options) : IDisposable
{
    internal ConcurrencyLimiter Capacity { get; } = new(new ConcurrencyLimiterOptions
    {
        PermitLimit = options.Ingress, QueueLimit = options.Ingress, QueueProcessingOrder = QueueProcessingOrder.OldestFirst
    });

    internal async ValueTask<RateLimitLease?> AcquireAsync(CancellationToken token)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(options.IngressQueueMilliseconds);
        try
        {
            var permit = await Capacity.AcquireAsync(1, timeout.Token);
            if (permit.IsAcquired) return permit;
            permit.Dispose();
            return null;
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested)
        {
            return null;
        }
    }

    public void Dispose() => Capacity.Dispose();
}

/// <summary>Bounds anonymous buffering and authentication before database-backed admission.</summary>
public sealed class McpIngressConcurrencyMiddleware(RequestDelegate next)
{
    public async Task InvokeAsync(HttpContext http, McpIngressSlots slots)
    {
        if (!McpProtocolSurface.IsOwnedPath(http.Request.Path) &&
            http.GetEndpoint()?.Metadata.GetMetadata<McpEndpointMetadata>() is null)
        {
            await next(http);
            return;
        }

        using var permit = await slots.AcquireAsync(http.RequestAborted);
        if (permit is null)
        {
            await RejectAsync(http);
            return;
        }

        http.Features.Set(slots);
        try
        {
            await next(http);
        }
        catch (DelegatedCapacityException error) when (error.Kind == DelegatedCapacityKind.ConcurrencyLimit && !http.Response.HasStarted)
        {
            await RejectAsync(http);
        }
        finally
        {
            http.Features.Set<McpIngressSlots>(null);
        }
    }

    private static Task RejectAsync(HttpContext http)
    {
        http.Response.StatusCode = StatusCodes.Status429TooManyRequests;
        http.Response.Headers.RetryAfter = "1";
        http.Response.Headers.CacheControl = "no-store";
        return McpTokenAdmissionError.WriteAsync(http, http.RequestAborted);
    }
}
