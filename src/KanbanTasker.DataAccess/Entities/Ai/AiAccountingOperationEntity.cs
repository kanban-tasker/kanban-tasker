namespace KanbanTasker.DataAccess.Entities;

/// <summary>Accounting recovery survives deletion of the conversation and its messages.</summary>
public sealed class AiAccountingOperationEntity
{
    public long Id { get; set; }
    public long? ExchangeId { get; set; }
    public long? DirectChatOperationId { get; set; }
    public long ConversationId { get; set; }
    public int UserProfileId { get; set; }
    public int WorkspaceId { get; set; }
    public int WorkflowVersion { get; set; } = 1;
    public string Status { get; set; } = "reservation_pending";
    public string AttemptToken { get; set; } = string.Empty;
    public DateTimeOffset? LockedUntil { get; set; }
    public DateTimeOffset NextAttemptAt { get; set; } = DateTimeOffset.UnixEpoch;
    public int RecoveryAttempts { get; set; }
    public string ReservationRequestJson { get; set; } = string.Empty;
    public string ReservationJson { get; set; } = string.Empty;
    public string CommitRequestJson { get; set; } = string.Empty;
    public string FailureCode { get; set; } = string.Empty;
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
    public DateTimeOffset? CompletedAt { get; set; }
    public DateTimeOffset? PayloadsClearedAt { get; set; }
}
