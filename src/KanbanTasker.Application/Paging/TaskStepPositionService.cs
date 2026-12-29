using System.Globalization;
using KanbanTasker.DataAccess.Repositories.Contracts;
using KanbanTasker.Shared.Dto;

namespace KanbanTasker.Application.Paging;

public sealed class TaskStepPositionService(ITaskStepPositionRepository repository)
{
    public Task<TaskStepPositionResultDto> MoveAsync(int accountId, int workspaceId, int taskId, int stepId,
        TaskStepPositionRequestDto request, CancellationToken cancellationToken)
    {
        if (InvalidScope(accountId, workspaceId, taskId, stepId) || InvalidNeighbors(request, stepId) || InvalidDirection(request) ||
            request.CollectionVersion?.Length > 32 ||
            !long.TryParse(request.CollectionVersion, NumberStyles.None, CultureInfo.InvariantCulture, out var revision) || revision < 0)
            throw new CollectionPageException("paging_request_invalid", "The checklist position request is invalid.");
        return repository.MoveAsync(accountId, workspaceId, taskId, stepId, request, cancellationToken);
    }

    private static bool InvalidScope(int accountId, int workspaceId, int taskId, int stepId) =>
        accountId <= 0 || workspaceId <= 0 || taskId <= 0 || stepId <= 0;

    private static bool InvalidNeighbors(TaskStepPositionRequestDto request, int stepId) =>
        request.BeforeStepId is <= 0 || request.AfterStepId is <= 0 ||
        request.BeforeStepId == stepId || request.AfterStepId == stepId ||
        (request.BeforeStepId.HasValue && request.BeforeStepId == request.AfterStepId);

    private static bool InvalidDirection(TaskStepPositionRequestDto request) =>
        request.Direction.HasValue && (request.Direction is not (-1 or 1) ||
            request.BeforeStepId.HasValue || request.AfterStepId.HasValue);
}
