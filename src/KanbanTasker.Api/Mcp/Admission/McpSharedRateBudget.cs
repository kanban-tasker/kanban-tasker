using KanbanTasker.DataAccess.SharedState;

namespace KanbanTasker.Api.Mcp.Admission;

/// <summary>Leaves shared-state connections available for ordinary callers during a burst of MCP rate checks.</summary>
internal sealed class McpSharedRateBudget(IHttpContextAccessor accessor, PostgresSharedStateOptions shared, McpConcurrencyOptions options)
    : IDisposable
{
    private readonly SemaphoreSlim slots = new(Math.Max(1, shared.MaximumConnections / 2));
    public bool Applies => accessor.HttpContext?.Features.Get<McpIngressSlots>() is not null;
    public Task<bool> EnterAsync(CancellationToken token) => slots.WaitAsync(options.QueueMilliseconds, token);
    public void Release() => slots.Release();
    public void Dispose() => slots.Dispose();
}
