namespace KanbanTasker.DataAccess.Entities;

public sealed class AdminAuditEventEntity
{
    public long Id { get; set; }
    public string TenantId { get; set; } = string.Empty;
    public string ActorObjectId { get; set; } = string.Empty;
    public string Action { get; set; } = string.Empty;
    public long? TargetId { get; set; }
    public string? TargetType { get; set; }
    public string? TargetKey { get; set; }
    public long? AnnouncementId { get; set; }
    public AppAnnouncementEntity? Announcement { get; set; }
    public string Outcome { get; set; } = "succeeded";
    public DateTimeOffset OccurredAt { get; set; }
    public string CorrelationId { get; set; } = string.Empty;
}
