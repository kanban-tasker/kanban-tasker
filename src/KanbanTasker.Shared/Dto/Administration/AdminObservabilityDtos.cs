namespace KanbanTasker.Shared.Dto;

public sealed record AdminReadPageDto<T>(IReadOnlyList<T> Items, string? NextCursor, int TotalCount);

public sealed record AdminOverviewDto(
    int TotalUsers,
    int Active7Days,
    int Active30Days,
    int Registered7Days,
    int Registered30Days,
    int FeedbackAwaitingReview,
    int ActiveAnnouncements,
    int ScheduledAnnouncements,
    DateTimeOffset CalculatedAt,
    int EstablishedActive30Days = 0,
    int EstablishedActive7Days = 0);

public sealed record AdminAuditDto(
    long Id,
    string TenantId,
    string ActorObjectId,
    string Action,
    string Outcome,
    string? TargetType,
    string? TargetKey,
    DateTimeOffset OccurredAt,
    string CorrelationId);

public sealed record AdminIdentityDto(
    string Provider,
    string? Email,
    bool EmailVerified,
    DateTimeOffset CreatedAt,
    DateTimeOffset LastUsedAt);

public sealed record AdminUsageDto(long UsedBytes, long ReservedBytes, int ActiveBoards, int ActiveTasks);

public sealed record AdminLimitsDto(
    string State,
    bool? AttachmentsEnabled,
    long? StorageLimitBytes,
    long? MaxBoards,
    long? MaxTasks);

public sealed record AdminOperationDto(
    string Id,
    string Kind,
    string Status,
    int? UserProfileId,
    int? WorkspaceId,
    int? TaskId,
    int? AttachmentId,
    long? ReminderId,
    string? Provider,
    int? AttemptCount,
    DateTimeOffset CreatedAt,
    DateTimeOffset? UpdatedAt,
    DateTimeOffset? ScheduledAt,
    DateTimeOffset? NextAttemptAt,
    DateTimeOffset? LockedUntil,
    DateTimeOffset? CompletedAt,
    DateTimeOffset? CanceledAt,
    DateTimeOffset? ExpiresAt,
    string? ErrorCode,
    string? Reason,
    string? AttentionReason,
    DateTimeOffset AssessedAt);

public sealed class AdminReadFilter
{
    public string? Cursor { get; set; }
    public int PageSize { get; set; } = 25;
    public DateTimeOffset? From { get; set; }
    public DateTimeOffset? To { get; set; }
    public string? Status { get; set; }
    public string? Action { get; set; }
    public string? ActorObjectId { get; set; }
    public string? TargetType { get; set; }
    public string? TargetKey { get; set; }
    public string? CorrelationId { get; set; }
    public string? RecordId { get; set; }
    public int? UserProfileId { get; set; }
    public string? Provider { get; set; }
    public bool AttentionOnly { get; set; } = true;
}
