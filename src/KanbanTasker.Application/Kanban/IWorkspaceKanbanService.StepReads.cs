using KanbanTasker.Shared.Dto;

namespace KanbanTasker.Application.Kanban;

public partial interface IWorkspaceKanbanService
{
    Task<TaskStepDto> GetStepAsync(int taskId, int stepId, CancellationToken cancellationToken = default);

    Task<TaskStepDto> GetStepAsync(int workspaceId, int taskId, int stepId, CancellationToken cancellationToken = default);

    Task<TaskStepAppendResultDto> AppendStepAsync(int workspaceId, int taskId, TaskStepAppendRequestDto request,
        CancellationToken cancellationToken = default);
}
