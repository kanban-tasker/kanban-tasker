namespace KanbanTasker.DataAccess.Repositories.Contracts;

public sealed record TagCatalogName(string Name, string NormalizedName, string ColorHex);

public enum TagCatalogBatchOutcome { Missing, Pending, Ready, Attention }

public sealed class TagCatalogBatchFailureException(int workspaceId, long invalidationVersion, Exception innerException)
    : Exception("The tag catalog transaction was rolled back.", innerException)
{
    public int WorkspaceId { get; } = workspaceId;
    public long InvalidationVersion { get; } = invalidationVersion;
}

public interface ITagCatalogRepository
{
    Task<IReadOnlyList<int>> FindPendingAsync(int maximum, CancellationToken cancellationToken);

    Task<bool> RecordFailureAsync(int workspaceId, long invalidationVersion, int maximumAttempts, CancellationToken cancellationToken);

    /// <summary>The mapper is synchronous pure policy; each bounded batch commits atomically.</summary>
    Task<TagCatalogBatchOutcome> AdvanceAsync(int workspaceId, int batchSize,
        Func<string, IReadOnlyList<TagCatalogName>> mapNames, CancellationToken cancellationToken);
}
