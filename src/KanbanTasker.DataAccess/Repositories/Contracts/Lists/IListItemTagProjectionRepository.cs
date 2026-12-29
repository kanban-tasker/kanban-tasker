namespace KanbanTasker.DataAccess.Repositories.Contracts;

public sealed record ListItemTagMembership(string Value, string NormalizedValue, string KeyHash,
    string SortPrefix, bool IsUntagged);

public enum ListItemTagProjectionOutcome { Missing, Pending, Ready, Attention }

public sealed class ListItemTagProjectionFailureException(int listId, long invalidationVersion,
    int itemCursor, int failureCount, Exception innerException)
    : Exception("The list tag projection transaction was rolled back.", innerException)
{
    public int ListId { get; } = listId;
    public long InvalidationVersion { get; } = invalidationVersion;
    public int ItemCursor { get; } = itemCursor;
    public int FailureCount { get; } = failureCount;
}

public interface IListItemTagProjectionRepository
{
    Task<IReadOnlyList<int>> FindPendingAsync(int maximum, CancellationToken cancellationToken);

    Task<ListItemTagProjectionOutcome> AdvanceAsync(int listId, int batchSize,
        Func<string, IReadOnlyList<ListItemTagMembership>> parse, int maximumRetryAgeHours, CancellationToken cancellationToken);

    Task<bool> RecordFailureAsync(int listId, long invalidationVersion, int itemCursor, int failureCount, int maximumAttempts,
        CancellationToken cancellationToken);
}
