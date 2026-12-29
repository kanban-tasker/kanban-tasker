using KanbanTasker.Shared.Dto;

namespace KanbanTasker.Shared.Services;

/// <summary>Authenticated product API boundary used by the durable local transfer workflow.</summary>
public interface ICloudMigrationTransport
{
    Task<CloudMigrationBinding> GetBindingAsync(CancellationToken cancellationToken);
    Task<WorkspaceImportOperationResponseDto?> FindReceiptAsync(Guid operationId, CancellationToken cancellationToken);
    Task<WorkspaceImportOperationResponseDto> ImportAsync(WorkspaceImportOperationRequestDto request, CancellationToken cancellationToken);
    Task CheckRemainingCapacityAsync(IReadOnlyList<WorkspaceImportRequestDto> remaining,
        IReadOnlyList<CloudMigrationAttachmentCheckpoint> pendingAttachments, CancellationToken cancellationToken);
    Task<int> UploadAndVerifyAttachmentAsync(int workspaceId, int taskId, CloudMigrationAttachmentCheckpoint attachment, string preservedPath, CancellationToken cancellationToken);
    Task VerifyAttachmentAsync(int workspaceId, int taskId, int attachmentId, string expectedSha256, long expectedSize, CancellationToken cancellationToken);
}
