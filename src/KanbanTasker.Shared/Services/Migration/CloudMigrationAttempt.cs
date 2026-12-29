using KanbanTasker.Shared.Dto;

namespace KanbanTasker.Shared.Services;

public enum CloudMigrationPhase
{
    PreservingLocalData,
    UploadingRecords,
    UploadingAttachments,
    Verifying,
    AwaitingCloudHandoff,
    Completed,
    RecoveryRequired,
    CheckingAccess
}

public sealed record CloudMigrationBinding(int UserProfileId, string ApiOrigin, Guid LocalDatabaseIdentity);

public sealed class CloudMigrationAttempt
{
    public int Version { get; init; } = 1;
    public Guid AttemptId { get; init; } = Guid.NewGuid();
    public long Revision { get; set; }
    public required CloudMigrationBinding Binding { get; init; }
    public DateTimeOffset CreatedAt { get; init; } = DateTimeOffset.UtcNow;
    public required string DatabaseSnapshotFile { get; init; }
    public required string DatabaseSnapshotSha256 { get; init; }
    public CloudMigrationPhase Phase { get; set; } = CloudMigrationPhase.PreservingLocalData;
    public List<CloudMigrationWorkspaceCheckpoint> Workspaces { get; init; } = [];
    public DateTimeOffset? CompletedAt { get; set; }
}

public sealed class CloudMigrationWorkspaceCheckpoint
{
    public required int LocalWorkspaceId { get; init; }
    public Guid OperationId { get; init; } = Guid.NewGuid();
    public required string PayloadFile { get; init; }
    public required string PayloadSha256 { get; init; }
    public WorkspaceImportOperationResponseDto? Receipt { get; set; }
    public List<CloudMigrationAttachmentCheckpoint> Attachments { get; init; } = [];
}

public sealed class CloudMigrationAttachmentCheckpoint
{
    public required int LocalAttachmentId { get; init; }
    public required int LocalTaskId { get; init; }
    public required string File { get; init; }
    public required string FileName { get; init; }
    public required string ContentType { get; init; }
    public required long SizeBytes { get; init; }
    public required string Sha256 { get; init; }
    public required string ClientUploadId { get; init; }
    public int? VerifiedCloudAttachmentId { get; set; }
}

public sealed record CloudMigrationProgress(CloudMigrationPhase Phase, string Message, int CompletedItems, int TotalItems);

public enum CloudMigrationRecoveryState { None, ResumeAvailable, DifferentOwner, RecoveryRequired, Completed }
public sealed record CloudMigrationRecovery(CloudMigrationRecoveryState State, string Message);
