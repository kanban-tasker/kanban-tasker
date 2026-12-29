using KanbanTasker.Shared.Dto;

namespace KanbanTasker.DataAccess.Repositories.Contracts;

public partial interface IPagedCollectionRepository
{
    Task<TaskMetadataDto> ReadTaskMetadataAsync(int accountId, int workspaceId, int taskId, CancellationToken cancellationToken);
}
