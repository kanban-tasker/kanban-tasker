using KanbanTasker.Application.Workspaces;
using KanbanTasker.DataAccess.Entities;
using KanbanTasker.DataAccess.Mapping;
using KanbanTasker.DataAccess.Repositories.Contracts;
using KanbanTasker.Shared.Dto;
using Microsoft.EntityFrameworkCore;

namespace KanbanTasker.Application.Kanban;

public sealed partial class WorkspaceKanbanService
{
    public async Task<TaskStepDto> SetStepCompletionAsync(int taskId, int stepId,
        TaskStepCompletionRequestDto request, CancellationToken cancellationToken = default)
    {
        var session = await GetSessionAsync(cancellationToken);
        return await SetStepCompletionAsync(session.WorkspaceId, taskId, stepId, request, cancellationToken);
    }

    public Task<TaskStepDto> SetStepCompletionAsync(int workspaceId, int taskId, int stepId,
        TaskStepCompletionRequestDto request, CancellationToken cancellationToken = default)
    {
        if (request.IsComplete is not bool complete)
            throw new CollectionPageException("step_request_invalid", "An explicit completion state is required.");
        return MutateOwnedStepAsync(workspaceId, taskId, stepId, step =>
        {
            if (step.IsComplete == complete) return;
            step.IsComplete = complete;
            step.CompletedAt = complete ? DateTimeOffset.UtcNow : null;
        }, cancellationToken);
    }

    public Task<TaskStepDto> RenameStepAsync(int workspaceId, int taskId, int stepId,
        TaskStepTitleRequestDto request, CancellationToken cancellationToken = default)
    {
        var title = request.Title?.Trim();
        if (string.IsNullOrEmpty(title) || title.Length > 500 || request.ExpectedTitle is null
            || request.ExpectedTitle.Length > 500)
            throw new CollectionPageException("step_request_invalid", "A title and the original title are required.");
        return MutateOwnedStepAsync(workspaceId, taskId, stepId, step =>
        {
            if (!string.Equals(step.Title, request.ExpectedTitle, StringComparison.Ordinal))
                throw new CollectionPageException("step_title_changed", "This step was renamed elsewhere. Review the current title before saving your draft.");
            step.Title = title;
        }, cancellationToken);
    }

    private Task<TaskStepDto> MutateOwnedStepAsync(int workspaceId, int taskId, int stepId,
        Action<TaskStepEntity> mutate, CancellationToken cancellationToken) => WithWorkspaceAsync(workspaceId, async () =>
    {
        var session = await GetSessionAsync(cancellationToken);
        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        // Share the same database-backed mutation lock as legacy edits, moves and deletion.
        // Read after admission and save only the fields changed by the requested operation.
        await using var transaction = await WorkspaceQuotaMutation.BeginAsync(db, session, cancellationToken);
        await RequireStepTaskAsync(db, session.WorkspaceId, taskId, cancellationToken);
        var step = await db.Steps.SingleOrDefaultAsync(row => row.Id == stepId && row.TaskId == taskId, cancellationToken)
            ?? throw new WorkspaceException(WorkspaceException.NotFound, "The checklist entry was not found.");
        mutate(step);
        await db.SaveChangesAsync(cancellationToken);
        // Return persisted values, including the provider's timestamp precision.
        var persisted = await db.Steps.AsNoTracking().SingleAsync(
            row => row.Id == stepId && row.TaskId == taskId, cancellationToken);
        var receipt = persisted.ToDto();
        await transaction.CommitAsync(cancellationToken);
        return receipt;
    });
}
