using KanbanTasker.DataAccess.Entities;
using Microsoft.EntityFrameworkCore;

namespace KanbanTasker.DataAccess.Queries;

/// <summary>Tasks made active by a parent restore, including legacy inconsistent archive timestamps.</summary>
public static class RestoredTaskQueries
{
    public static IQueryable<TaskEntity> ForBoard(KanbanDbContext db, int boardId) =>
        db.Tasks.Where(task => task.BoardId == boardId && !task.IsArchived);

    public static IQueryable<TaskEntity> ForWorkspace(KanbanDbContext db, int workspaceId) =>
        from task in db.Tasks
        join board in db.Boards on task.BoardId equals board.Id
        where board.WorkspaceId == workspaceId && board.ArchivedAt == null && !task.IsArchived
        select task;

    // Called only after every affected account passes quota checks, inside the parent restore transaction.
    public static Task<int> NormalizeAsync(IQueryable<TaskEntity> restoredTasks, CancellationToken cancellationToken) =>
        restoredTasks.Where(task => task.ArchivedAt != null)
            .ExecuteUpdateAsync(setters => setters.SetProperty(task => task.ArchivedAt, (DateTimeOffset?)null), cancellationToken);
}
