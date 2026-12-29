namespace KanbanTasker.Api.Billing;

internal interface IBillingReadStore
{
    Task<byte[]?> ReadFreshAsync(string key, CancellationToken cancellationToken);

    Task<SharedBillingRead> ReadOrClaimAsync(string key, Guid owner, TimeSpan lease, bool forceRefresh, CancellationToken cancellationToken);

    Task<bool> PublishAsync(string key, Guid owner, byte[] value, TimeSpan ttl, CancellationToken cancellationToken);

    Task<bool> AbandonAsync(string key, Guid owner, CancellationToken cancellationToken);
}
