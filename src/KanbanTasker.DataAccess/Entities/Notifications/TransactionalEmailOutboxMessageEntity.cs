namespace KanbanTasker.DataAccess.Entities;

public sealed class TransactionalEmailOutboxMessageEntity
{
    public long Id { get; set; }

    public string Template { get; set; } = string.Empty;

    public string Status { get; set; } = string.Empty;

    public string RecipientEmail { get; set; } = string.Empty;

    public string RecipientDisplayName { get; set; } = string.Empty;

    public string Subject { get; set; } = string.Empty;

    public string BodyText { get; set; } = string.Empty;

    public string BodyHtml { get; set; } = string.Empty;

    public int? UserProfileId { get; set; }

    public string CorrelationId { get; set; } = string.Empty;

    public string MetadataJson { get; set; } = "{}";

    public int AttemptCount { get; set; }

    public DateTime NextAttemptAt { get; set; } = DateTime.UtcNow;

    public DateTime? LockedUntil { get; set; }

    public string LockedBy { get; set; } = string.Empty;

    public string LastErrorCode { get; set; } = string.Empty;

    public string LastErrorMessage { get; set; } = string.Empty;

    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;

    public DateTimeOffset UpdatedAt { get; set; } = DateTimeOffset.UtcNow;

    public DateTimeOffset? SentAt { get; set; }

    public DateTimeOffset? FailedAt { get; set; }
}
