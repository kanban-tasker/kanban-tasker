using KanbanTasker.Shared.Dto;

namespace KanbanTasker.Application.Paging;

public sealed partial class PagedCollectionService
{
    public Task<TaskMetadataDto> GetTaskMetadataAsync(int accountId, int workspaceId, int taskId, CancellationToken cancellationToken) =>
        repository.ReadTaskMetadataAsync(accountId, workspaceId, taskId, cancellationToken);
}
