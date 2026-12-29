using System.Globalization;
using KanbanTasker.Application.Workspaces;
using KanbanTasker.DataAccess;
using KanbanTasker.DataAccess.Entities;
using KanbanTasker.DataAccess.Repositories.Contracts;
using KanbanTasker.Shared.Dto;
using Microsoft.EntityFrameworkCore;

namespace KanbanTasker.Application.Kanban;

public sealed partial class WorkspaceKanbanService
{
    public Task<TaskStepDto> GetStepAsync(int workspaceId, int taskId, int stepId,
        CancellationToken cancellationToken = default) => WithWorkspaceAsync(workspaceId,
        () => GetStepAsync(taskId, stepId, cancellationToken));

    public async Task<TaskStepDto> GetStepAsync(int taskId, int stepId,
        CancellationToken cancellationToken = default)
    {
        var session = await GetSessionAsync(cancellationToken);
        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        return await db.Steps.AsNoTracking()
            .Where(step => step.Id == stepId && step.TaskId == taskId && step.Task!.Board!.WorkspaceId == session.WorkspaceId)
            .Select(step => new TaskStepDto
            {
                Id = step.Id, TaskId = step.TaskId, Title = step.Title, Position = step.Position,
                IsComplete = step.IsComplete, CompletedAt = step.CompletedAt
            }).SingleOrDefaultAsync(cancellationToken)
            ?? throw new WorkspaceException(WorkspaceException.NotFound, "The checklist entry was not found.");
    }

    public Task<TaskStepAppendResultDto> AppendStepAsync(int workspaceId, int taskId, TaskStepAppendRequestDto request,
        CancellationToken cancellationToken = default) => WithWorkspaceAsync(workspaceId, async () =>
        {
            var session = await GetSessionAsync(cancellationToken);
            await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
            await using var transaction = await WorkspaceQuotaMutation.BeginAsync(db, session, cancellationToken);
            await RequireStepTaskAsync(db, session.WorkspaceId, taskId, cancellationToken);
            var title = request.Title?.Trim();
            if (string.IsNullOrEmpty(title) || title.Length > 500
                || !long.TryParse(request.CollectionVersion, NumberStyles.None, CultureInfo.InvariantCulture, out var expected) || expected < 0)
                throw new CollectionPageException("paging_request_invalid", "A title and current collection revision are required.");
            var scope = $"workspace:{session.WorkspaceId}";
            var revision = await ReadColumnRevisionAsync(db, scope, cancellationToken);
            if (revision != expected)
                throw new CollectionPageException("paging_collection_changed", "The checklist changed. Refresh before adding a step.");
            var maximum = await db.Steps.Where(step => step.TaskId == taskId)
                .MaxAsync(step => (int?)step.Position, cancellationToken);
            if (maximum == int.MaxValue)
                throw new CollectionPageException("paging_request_invalid", "The checklist ordering limit was reached.");
            var entity = new TaskStepEntity { TaskId = taskId, Title = title, Position = (maximum ?? -1) + 1 };
            db.Steps.Add(entity);
            await db.SaveChangesAsync(cancellationToken);
            var next = await ReadColumnRevisionAsync(db, scope, cancellationToken);
            await transaction.CommitAsync(cancellationToken);
            return new TaskStepAppendResultDto(new()
            {
                Id = entity.Id, TaskId = taskId, Title = entity.Title, Position = entity.Position
            }, next.ToString(CultureInfo.InvariantCulture));
        });

    private static async Task RequireStepTaskAsync(KanbanDbContext db, int workspaceId, int taskId,
        CancellationToken cancellationToken)
    {
        if (!await db.Tasks.AnyAsync(task => task.Id == taskId && task.Board!.WorkspaceId == workspaceId, cancellationToken))
            throw new WorkspaceException(WorkspaceException.NotFound, "The task was not found.");
    }
}
