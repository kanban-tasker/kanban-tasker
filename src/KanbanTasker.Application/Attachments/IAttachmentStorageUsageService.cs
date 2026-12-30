using KanbanTasker.Shared.Dto;

namespace KanbanTasker.Application.Attachments;

public interface IAttachmentStorageUsageService
{
    Task<AttachmentStorageUsageDto> GetUsageAsync(
        int userProfileId,
        string accountId,
        CancellationToken cancellationToken = default);

    Task EnsureUploadAllowedAsync(
        int userProfileId,
        string accountId,
        long uploadSizeBytes,
        CancellationToken cancellationToken = default);

    Task<bool> HasInstallationCapacityAsync(long additionalBytes, CancellationToken cancellationToken = default);
}
