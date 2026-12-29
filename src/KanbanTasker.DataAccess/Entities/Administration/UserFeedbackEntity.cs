namespace KanbanTasker.DataAccess.Entities;

public sealed class UserFeedbackEntity
{
    public long Id { get; set; }
    public int UserProfileId { get; set; }
    public int? WorkspaceId { get; set; }
    public string Category { get; set; } = string.Empty;
    public string Message { get; set; } = string.Empty;
    public bool CanContact { get; set; }
    public string ContactEmail { get; set; } = string.Empty;
    public string DisplayName { get; set; } = string.Empty;
    public string ClientKind { get; set; } = string.Empty;
    public string AppVersion { get; set; } = string.Empty;
    public string PageOrView { get; set; } = string.Empty;
    public string OsOrBrowser { get; set; } = string.Empty;
    public string PlanCode { get; set; } = string.Empty;
    public string Status { get; set; } = string.Empty;
    public string Priority { get; set; } = "normal";
    public string? ResolutionNote { get; set; }
    public long? DuplicateOfId { get; set; }
    public string? GithubIssueUrl { get; set; }
    public long TriageRevision { get; set; }
    public DateTimeOffset? TriageUpdatedAt { get; set; }
    public string? TriageUpdatedBy { get; set; }
    public Guid? ClientSubmissionId { get; set; }
    public string SubmissionHash { get; set; } = string.Empty;
    public string SubmissionState { get; set; } = string.Empty;
    public Guid? FinalizationToken { get; set; }
    public DateTimeOffset? FinalizationStartedAt { get; set; }
    public string MetadataJson { get; set; } = "{}";
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
    public DateTimeOffset? CompletedAt { get; set; }
    public ICollection<UserFeedbackAttachmentEntity> Attachments { get; set; } = [];
}
