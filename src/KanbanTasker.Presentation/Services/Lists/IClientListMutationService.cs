using KanbanTasker.Shared.Dto;
using KanbanTasker.Shared.Services;

namespace KanbanTasker.Presentation.Services;

public interface IClientListMutationService
{
    Task<TaskListDto> SaveListAsync(int workspaceId, TaskListDto list,
        ClientBillingAccountContext account, CancellationToken cancellationToken);
}
