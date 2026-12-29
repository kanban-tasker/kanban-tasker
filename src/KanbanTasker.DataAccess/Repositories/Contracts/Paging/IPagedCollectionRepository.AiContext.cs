using KanbanTasker.Shared.Dto;
using KanbanTasker.Shared.Models;

namespace KanbanTasker.DataAccess.Repositories.Contracts;

public partial interface IPagedCollectionRepository
{
    Task<AiWorkspaceContextDto> ReadAiWorkspaceContextAsync(int accountId, int workspaceId,
        AiWorkspaceContextQuery query, CancellationToken cancellationToken);
}
