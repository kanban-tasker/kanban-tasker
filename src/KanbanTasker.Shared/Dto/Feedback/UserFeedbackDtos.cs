namespace KanbanTasker.Shared.Dto;

public class SubmitUserFeedbackRequestDto
{
    public string Category { get; set; } = string.Empty;
    public string Message { get; set; } = string.Empty;
    public bool CanContact { get; set; }
    public int? WorkspaceId { get; set; }
    public string? ClientKind { get; set; }
    public string? AppVersion { get; set; }
    public string? PageOrView { get; set; }
    public string? OsOrBrowser { get; set; }
}

public sealed class FeedbackScreenshotConfigDto
{
    public bool Enabled { get; set; }
    public bool Available { get; set; }
    public int MaxImages { get; set; }
    public long MaxImageSizeBytes { get; set; }
    public long MaxTotalSizeBytes { get; set; }
    public IReadOnlyList<string> AcceptedContentTypes { get; set; } = [];
}

public sealed class FeedbackScreenshotDescriptorDto
{
    public Guid ClientAttachmentId { get; set; }
    public int DisplayOrder { get; set; }
    public string FileName { get; set; } = string.Empty;
    public string ContentType { get; set; } = string.Empty;
    public long SizeBytes { get; set; }
    public string Sha256 { get; set; } = string.Empty;
}

public sealed class CreateFeedbackSubmissionRequestDto : SubmitUserFeedbackRequestDto
{
    public Guid ClientSubmissionId { get; set; }
    public IReadOnlyList<FeedbackScreenshotDescriptorDto> Screenshots { get; set; } = [];
}

public sealed class FeedbackScreenshotUploadSessionDto
{
    public long AttachmentId { get; set; }
    public Guid ClientAttachmentId { get; set; }
    public int DisplayOrder { get; set; }
    public string FileName { get; set; } = string.Empty;
    public string UploadUrl { get; set; } = string.Empty;
    public DateTimeOffset ExpiresAt { get; set; }
    public Dictionary<string, string> RequiredHeaders { get; set; } = [];
}

public sealed class FeedbackSubmissionDto
{
    public long FeedbackId { get; set; }
    public Guid ClientSubmissionId { get; set; }
    public string SubmissionState { get; set; } = string.Empty;
    public IReadOnlyList<FeedbackScreenshotUploadSessionDto> Uploads { get; set; } = [];
}

public sealed class UserFeedbackAttachmentDto
{
    public long Id { get; set; }
    public Guid ClientAttachmentId { get; set; }
    public int DisplayOrder { get; set; }
    public string FileName { get; set; } = string.Empty;
    public string ContentType { get; set; } = string.Empty;
    public long SizeBytes { get; set; }
    public int Width { get; set; }
    public int Height { get; set; }
    public string UploadState { get; set; } = string.Empty;
    public DateTimeOffset RetentionExpiresAt { get; set; }
    public DateTimeOffset? ExpiredAt { get; set; }
}

public sealed class FeedbackScreenshotDownloadLinkDto
{
    public string DownloadUrl { get; set; } = string.Empty;
    public DateTimeOffset ExpiresAt { get; set; }
    public string FileName { get; set; } = string.Empty;
    public string ContentType { get; set; } = string.Empty;
    public long SizeBytes { get; set; }
}

public sealed class UserFeedbackDto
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
    public string SubmissionState { get; set; } = string.Empty;
    public string MetadataJson { get; set; } = "{}";
    public IReadOnlyList<UserFeedbackAttachmentDto> Attachments { get; set; } = [];
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
}

public sealed class UpdateUserFeedbackStatusRequestDto
{
    public string Status { get; set; } = string.Empty;
}
