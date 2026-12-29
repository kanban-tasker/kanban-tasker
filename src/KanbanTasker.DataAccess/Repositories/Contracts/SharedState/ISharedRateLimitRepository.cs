namespace KanbanTasker.DataAccess.Repositories.Contracts;

public sealed record SharedRateLimitPolicy(string Name, int PermitLimit, long WindowMilliseconds);

public sealed record SharedRateLimitResult(int Outcome, long RetryMilliseconds);

public interface ISharedRateLimitRepository
{
    Task<SharedRateLimitResult> AcquireAsync(SharedRateLimitPolicy policy, int shard, string digest,
        long recoveryMilliseconds, CancellationToken cancellationToken);

    Task<bool> PrepareAsync(IReadOnlyList<SharedRateLimitPolicy> policies, long recoveryMilliseconds,
        CancellationToken cancellationToken);
}
