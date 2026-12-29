namespace KanbanTasker.DataAccess.Entities;

public sealed class BillingProductEventInboxEntity
{
    public long Id { get; set; }
    public string EventId { get; set; } = string.Empty;
    public int SchemaVersion { get; set; }
    public string ProductCode { get; set; } = string.Empty;
    public string AccountId { get; set; } = string.Empty;
    public string EventType { get; set; } = string.Empty;
    public string IdempotencyKey { get; set; } = string.Empty;
    public DateTimeOffset OccurredAt { get; set; }
    public string SourceProvider { get; set; } = string.Empty;
    public string SourceResourceType { get; set; } = string.Empty;
    public string SourceResourceId { get; set; } = string.Empty;
    public string PayloadJson { get; set; } = "{}";
    public string Status { get; set; } = "processed";
    public string LastErrorMessage { get; set; } = string.Empty;
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset? ProcessedAt { get; set; }
    public string RequestHash { get; set; } = string.Empty;
    public int WorkflowVersion { get; set; } = 1;
    public int AttemptCount { get; set; }
    public DateTimeOffset NextAttemptAt { get; set; } = DateTimeOffset.UnixEpoch;
    public string LockedBy { get; set; } = string.Empty;
    public DateTimeOffset? LockedUntil { get; set; }
}
