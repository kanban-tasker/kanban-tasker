namespace KanbanTasker.DataAccess.Entities;

/// <summary>Independent recovery state; deleting a profile must not delete its accepted workflow.</summary>
public sealed class AccountDeletionOperationEntity
{
    public long Id { get; set; }
    public int UserProfileId { get; set; }
    public int WorkflowVersion { get; set; } = 1;
    public string BillingRequestId { get; set; } = string.Empty;
    public string BillingOperationId { get; set; } = string.Empty;
    public string Stage { get; set; } = "billing_pending";
    public string Status { get; set; } = "pending";
    public string ProtectedPayload { get; set; } = string.Empty;
    public DateTimeOffset PayloadExpiresAt { get; set; }
    public string AttemptToken { get; set; } = string.Empty;
    public DateTimeOffset? LockedUntil { get; set; }
    public int AttemptCount { get; set; }
    public DateTimeOffset NextAttemptAt { get; set; } = DateTimeOffset.UnixEpoch;
    public string FailureCode { get; set; } = string.Empty;
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
    public DateTimeOffset? CompletedAt { get; set; }
}
