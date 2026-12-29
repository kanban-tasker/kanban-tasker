using KanbanTasker.Shared.Dto;

namespace KanbanTasker.DataAccess.Repositories.Contracts;

public interface ITaskStepPositionRepository
{
    Task<TaskStepPositionResultDto> MoveAsync(int accountId, int workspaceId, int taskId, int stepId,
        TaskStepPositionRequestDto request, CancellationToken cancellationToken);
}
