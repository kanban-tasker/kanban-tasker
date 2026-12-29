using KanbanTasker.DataAccess;

namespace KanbanTasker.Application.Attachments;

public interface IAttachmentBlobDeletionQueue
{
    Task EnqueueAsync(
        KanbanDbContext db,
        string blobName,
        int? attachmentId,
        string reason,
        CancellationToken cancellationToken = default);

    Task EnqueueAsync(
        string blobName,
        int? attachmentId,
        string reason,
        CancellationToken cancellationToken = default);

    Task<int> ProcessDueJobsAsync(
        string workerId,
        CancellationToken cancellationToken = default);
}
