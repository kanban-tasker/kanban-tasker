namespace KanbanTasker.Shared.Dto;

public sealed record AdminBuildDto(string Version, string Revision);

public sealed record AdminSystemCheckDto(
    string Key,
    string Kind,
    string State,
    string? Code,
    DateTimeOffset CheckedAt);

public sealed record AdminSystemStatusDto(
    string Environment,
    AdminBuildDto ApiBuild,
    DateTimeOffset AssessedAt,
    IReadOnlyList<AdminSystemCheckDto> Checks);

public sealed record AdminJobAttentionDto(string Kind, int Failed, int Overdue, int ExpiredLeases)
{
    public int Total => Failed + Overdue + ExpiredLeases;
}

public sealed record AdminPushAttentionDto(int Count, DateTimeOffset From, DateTimeOffset To);

public sealed record AdminDeploymentActivityDto(
    DateTimeOffset AssessedAt,
    int AccountsSeen30Minutes,
    int RemindersNextHour,
    int RemindersNextTwoHours,
    int Processing,
    int Overdue,
    long? OldestOverdueSeconds);

public sealed record AdminOperationsSummaryDto(
    DateTimeOffset AssessedAt,
    IReadOnlyList<AdminJobAttentionDto> Jobs,
    AdminPushAttentionDto PushFailures);

public sealed record AdminFeedbackTriageDto(
    long FeedbackId,
    string Status,
    string Priority,
    string? ResolutionNote,
    long? DuplicateOfId,
    bool DuplicateTargetAvailable,
    int DuplicateCount,
    string? GithubIssueUrl,
    long Revision,
    DateTimeOffset? UpdatedAt,
    string? UpdatedBy);

public sealed class UpdateAdminFeedbackTriageDto
{
    public long? ExpectedRevision { get; set; }
    public string Status { get; set; } = string.Empty;
    public string Priority { get; set; } = string.Empty;
    public string? ResolutionNote { get; set; }
    public long? DuplicateOfId { get; set; }
    public string? GithubIssueUrl { get; set; }
}
