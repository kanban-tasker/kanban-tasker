using KanbanTasker.Shared.Dto;

namespace KanbanTasker.Application.Attachments;

public interface ITaskAttachmentService
{
    Task<IReadOnlyList<TaskAttachmentDto>> ListAsync(
        int workspaceId,
        int taskId,
        CancellationToken cancellationToken = default);

    Task<AttachmentUploadSessionDto> StartUploadAsync(
        int workspaceId,
        int taskId,
        CreateAttachmentUploadRequestDto request,
        CancellationToken cancellationToken = default);

    Task<TaskAttachmentDto> CompleteUploadAsync(
        int workspaceId,
        int taskId,
        int attachmentId,
        CompleteAttachmentUploadRequestDto request,
        CancellationToken cancellationToken = default);

    Task CancelUploadAsync(
        int workspaceId,
        int taskId,
        int attachmentId,
        CancellationToken cancellationToken = default);

    Task<AttachmentDownloadLinkDto> CreateDownloadLinkAsync(
        int workspaceId,
        int taskId,
        int attachmentId,
        CancellationToken cancellationToken = default);

    Task<AttachmentDownloadLinkDto> CreateOffboardingDownloadLinkAsync(
        int attachmentId,
        CancellationToken cancellationToken = default);

    Task DeleteAsync(
        int workspaceId,
        int taskId,
        int attachmentId,
        CancellationToken cancellationToken = default);

    Task DeleteByIdAsync(
        int workspaceId,
        int attachmentId,
        CancellationToken cancellationToken = default);

    Task<int> CleanupExpiredUploadsAsync(CancellationToken cancellationToken = default);
}
