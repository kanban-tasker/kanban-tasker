namespace KanbanTasker.DataAccess.Entities;

public sealed class ListItemTagMembershipEntity
{
    public int ItemId { get; set; }
    public int Ordinal { get; set; }
    public int ListId { get; set; }
    public bool IsUntagged { get; set; }
    public string Value { get; set; } = string.Empty;
    public string NormalizedValue { get; set; } = string.Empty;
    public string KeyHash { get; set; } = string.Empty;
    public string SortPrefix { get; set; } = string.Empty;
}

public sealed class ListItemTagProjectionStateEntity
{
    public int ListId { get; set; }
    public string Status { get; set; } = "pending";
    public int ItemCursor { get; set; }
    public long InvalidationVersion { get; set; }
    public long CompletedVersion { get; set; } = -1;
    public int WorkflowVersion { get; set; } = 1;
    public string FailureCode { get; set; } = string.Empty;
    public int FailureCount { get; set; }
    public DateTime NextAttemptAt { get; set; } = DateTime.UnixEpoch;
    public DateTime LastProcessedAt { get; set; } = DateTime.UnixEpoch;
}
