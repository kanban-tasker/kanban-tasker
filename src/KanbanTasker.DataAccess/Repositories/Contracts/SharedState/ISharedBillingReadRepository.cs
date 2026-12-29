namespace KanbanTasker.DataAccess.Repositories.Contracts;

public sealed record SharedBillingReadEntry(int State, byte[]? Value);

public interface ISharedBillingReadRepository
{
    /// <summary>Reads a fresh bounded payload without changing ownership; rejects malformed fresh payloads.</summary>
    Task<byte[]?> ReadFreshAsync(string key, CancellationToken cancellationToken);

    Task<SharedBillingReadEntry> ReadOrClaimAsync(string key, Guid owner, TimeSpan lease, bool forceRefresh,
        CancellationToken cancellationToken);

    Task<bool> PublishAsync(string key, Guid owner, byte[] value, TimeSpan ttl, CancellationToken cancellationToken);

    Task<bool> AbandonAsync(string key, Guid owner, CancellationToken cancellationToken);
}
