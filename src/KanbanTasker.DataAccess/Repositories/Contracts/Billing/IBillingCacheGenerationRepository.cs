namespace KanbanTasker.DataAccess.Repositories.Contracts;

public sealed record BillingCacheStamp(Guid Account, Guid Usage, bool BypassCache = false);

public enum BillingCacheMutationKind { Checkout, Contact, Reserve, Commit, Release, Apple, GooglePlay, Deletion }

public interface IBillingCacheGenerationRepository
{
    /// <summary>Null means the account no longer exists; Empty means it has no invalidation yet.</summary>
    Task<Guid?> ReadAsync(int userProfileId, CancellationToken cancellationToken);

    Task<BillingCacheStamp?> ReadStampAsync(int userProfileId, CancellationToken cancellationToken);

    Task InvalidateUsageAsync(int userProfileId, CancellationToken cancellationToken);

    Task<Guid> BeginMutationAsync(int userProfileId, BillingCacheMutationKind kind, CancellationToken cancellationToken, int receiptProtocolVersion = 0);

    Task CompleteMutationAsync(int userProfileId, Guid mutationId, CancellationToken cancellationToken);
}
