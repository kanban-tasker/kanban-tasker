using KanbanTasker.Api.Mcp.Authentication;
using KanbanTasker.DataAccess.Mcp;
using Microsoft.EntityFrameworkCore;

namespace KanbanTasker.Api.Mcp.Hosting;

/// <summary>A bounded module-only schema probe; it never changes global readiness or migrates.</summary>
public sealed class McpSchemaAvailability(TimeProvider clock) : IDisposable
{
    private readonly SemaphoreSlim probe = new(1, 1);
    private DateTimeOffset checkedAt = DateTimeOffset.MinValue;
    private bool available;

    public async Task<bool> IsAvailableAsync(McpDbContext database, CancellationToken cancellationToken)
    {
        await probe.WaitAsync(cancellationToken);
        try
        {
            if (clock.GetUtcNow() - checkedAt < TimeSpan.FromSeconds(5))
            {
                return available;
            }

            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            deadline.CancelAfter(TimeSpan.FromSeconds(2));
            try
            {
                var pending = await database.Database.GetPendingMigrationsAsync(deadline.Token);
                available = !pending.Any();
            }
            catch (Exception exception) when (exception is Npgsql.NpgsqlException or TimeoutException or OperationCanceledException)
            {
                cancellationToken.ThrowIfCancellationRequested();
                available = false;
            }

            checkedAt = clock.GetUtcNow();
            return available;
        }
        finally
        {
            probe.Release();
        }
    }

    public void Dispose() => probe.Dispose();
}

public sealed class McpAvailabilityMiddleware(RequestDelegate next)
{
    public async Task InvokeAsync(HttpContext http, McpSchemaAvailability state)
    {
        if (McpProtocolSurface.IsOwnedPath(http.Request.Path) ||
            http.GetEndpoint()?.Metadata.GetMetadata<McpEndpointMetadata>() is not null)
        {
            var database = http.RequestServices.GetRequiredService<McpDbContext>();
            if (!await state.IsAvailableAsync(database, http.RequestAborted))
            {
                await WriteUnavailableAsync(http, "5");
                return;
            }

            McpRuntimeControlSnapshot? control;
            try
            {
                control = await http.RequestServices.GetRequiredService<McpRuntimeControlStore>()
                    .ReadAsync(http.RequestAborted);
            }
            catch (Exception exception) when (exception is Npgsql.NpgsqlException or TimeoutException or OperationCanceledException)
            {
                http.RequestAborted.ThrowIfCancellationRequested();
                control = null;
            }

            // A stop cannot mint authority, but should still let an authenticated
            // user/client inspect and remove an existing connection.
            if (control is null || (!control.Enabled && !McpProtocolSurface.AllowsRemovalWhenStopped(http.Request.Path)))
            {
                await WriteUnavailableAsync(http, "60");
                return;
            }
        }

        await next(http);
    }

    private static Task WriteUnavailableAsync(HttpContext http, string retryAfter)
    {
        http.Response.StatusCode = StatusCodes.Status503ServiceUnavailable;
        http.Response.Headers.CacheControl = "no-store";
        http.Response.Headers.RetryAfter = retryAfter;

        return McpTokenAdmissionError.WriteAsync(http, http.RequestAborted);
    }
}
