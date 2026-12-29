namespace KanbanTasker.Shared.Dto;

public sealed class WorkspaceDeletionImpactDto
{
    public int WorkspaceId { get; set; }
    public string WorkspaceName { get; set; } = string.Empty;
    public DateTimeOffset ArchivedAt { get; set; }
    public int MemberCount { get; set; }
    public int BoardCount { get; set; }
    public int TaskCount { get; set; }
    public int ListCount { get; set; }
    public int ListItemCount { get; set; }
    public int AttachmentCount { get; set; }
    public long AttachmentBytes { get; set; }
    public int AiConversationCount { get; set; }
    public int ReminderCount { get; set; }
}

public sealed class WorkspaceExportJobDto
{
    public Guid Id { get; set; }
    public int? WorkspaceId { get; set; }
    public string Status { get; set; } = string.Empty;
    public long SizeBytes { get; set; }
    public string? ErrorCode { get; set; }
    public string? ErrorMessage { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset? CompletedAt { get; set; }
    public DateTimeOffset ExpiresAt { get; set; }
}

public sealed class WorkspaceExportDownloadLinkDto
{
    public Uri Url { get; set; } = new("about:blank");
    public DateTimeOffset ExpiresAt { get; set; }
    public string FileName { get; set; } = "kanban-workspace.zip";
}
