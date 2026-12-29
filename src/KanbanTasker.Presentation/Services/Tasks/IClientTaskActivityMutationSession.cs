using KanbanTasker.Shared.Dto;
using KanbanTasker.Shared.Services;

namespace KanbanTasker.Presentation.Services;

public interface IClientTaskActivityMutationSession
{
    Task<TaskActivityEntryDto> SaveOwnedActivityAsync(int workspaceId, TaskActivityEntryDto entry,
        CancellationToken cancellationToken, ClientBillingAccountContext account);

    Task DeleteOwnedActivityAsync(int workspaceId, int taskId, int activityId,
        CancellationToken cancellationToken, ClientBillingAccountContext account);
}
