namespace KanbanTasker.DataAccess.Entities;

/// <summary>Resumable catalog discovery, owned by one short database transaction per batch.</summary>
public sealed class TagCatalogStateEntity
{
    public int WorkspaceId { get; set; }
    public string Status { get; set; } = "pending";
    public int TaskCursor { get; set; }
    public int ItemCursor { get; set; }
    public bool TasksComplete { get; set; }
    public bool ItemsComplete { get; set; }
    public string FailureCode { get; set; } = string.Empty;
    public int WorkflowVersion { get; set; } = 1;
    public DateTime LastProcessedAt { get; set; } = DateTime.UnixEpoch;
    public long InvalidationVersion { get; set; }
    public int FailureCount { get; set; }
    public DateTime NextAttemptAt { get; set; } = DateTime.UnixEpoch;
}
