using KanbanTasker.Application.DelegatedAccess;
using KanbanTasker.DataAccess.Configuration;
using Npgsql;

namespace KanbanTasker.Api.Mcp.Admission;

/// <summary>A mutation keeps its transaction open while rechecking current authority on another connection.</summary>
public sealed class McpMutationBudget : IDisposable
{
    private readonly SemaphoreSlim capacity;
    private readonly int waitMilliseconds;

    public McpMutationBudget(KanbanDataAccessOptions database, McpConcurrencyOptions options)
    {
        var maximum = new NpgsqlConnectionStringBuilder(database.ConnectionString).MaxPoolSize;
        // Independent transactions can progress while their authority and policy reads share the remaining half.
        var transactions = Math.Max(1, McpDatabaseAdmission.CheckoutLimit(maximum) / 2);
        capacity = new SemaphoreSlim(transactions, transactions);
        waitMilliseconds = options.QueueMilliseconds;
    }

    public async Task<IAsyncDisposable> EnterAsync(CancellationToken token)
    {
        if (!await capacity.WaitAsync(waitMilliseconds, token)) throw new DelegatedCapacityException(false);
        return new McpWorkLease(token, () => capacity.Release());
    }

    public void Dispose() => capacity.Dispose();
}
