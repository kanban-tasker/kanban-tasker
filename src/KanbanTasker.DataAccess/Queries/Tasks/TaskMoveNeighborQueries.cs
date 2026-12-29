using KanbanTasker.DataAccess.Entities;
using Microsoft.EntityFrameworkCore;

namespace KanbanTasker.DataAccess.Queries;

public sealed record TaskMoveNeighbor(int Id, long PositionKey);

public sealed record TaskMoveNeighbors(bool IsValid, TaskMoveNeighbor? After, TaskMoveNeighbor? Before);

/// <summary>Read under the caller's workspace mutation lock; never infer an edge from a UI page.</summary>
public static class TaskMoveNeighborQueries
{
    public static async Task<TaskMoveNeighbors> ReadAsync(
        KanbanDbContext db,
        int boardId,
        string category,
        int movedTaskId,
        int? beforeId,
        int? afterId,
        CancellationToken cancellationToken,
        TaskMoveGroup? group = null)
    {
        var candidates = Candidates(db, boardId, category, movedTaskId, group).AsNoTracking();

        var before = await ReadSuppliedAsync(candidates, beforeId, cancellationToken);
        var after = await ReadSuppliedAsync(candidates, afterId, cancellationToken);
        if (beforeId.HasValue && before is null || afterId.HasValue && after is null)
        {
            return new(false, null, null);
        }

        if (before is null && after is null)
        {
            after = await candidates.OrderByDescending(task => task.PositionKey).ThenByDescending(task => task.Id)
                .Select(task => new TaskMoveNeighbor(task.Id, task.PositionKey)).FirstOrDefaultAsync(cancellationToken);
            return new(true, after, null);
        }

        if (after is null)
        {
            after = await candidates.Where(task => task.PositionKey < before!.PositionKey
                    || task.PositionKey == before.PositionKey && task.Id < before.Id)
                .OrderByDescending(task => task.PositionKey).ThenByDescending(task => task.Id)
                .Select(task => new TaskMoveNeighbor(task.Id, task.PositionKey)).FirstOrDefaultAsync(cancellationToken);
            return new(true, after, before);
        }

        var successor = await candidates.Where(task => task.PositionKey > after.PositionKey
                || task.PositionKey == after.PositionKey && task.Id > after.Id)
            .OrderBy(task => task.PositionKey).ThenBy(task => task.Id)
            .Select(task => new TaskMoveNeighbor(task.Id, task.PositionKey)).FirstOrDefaultAsync(cancellationToken);

        return before is not null && successor?.Id != before.Id
            ? new(false, null, null)
            : new(true, after, successor);
    }

    public static IQueryable<TaskEntity> Candidates(KanbanDbContext db, int boardId, string category,
        int movedTaskId, TaskMoveGroup? group = null)
    {
        var candidates = db.Tasks.Where(task => task.BoardId == boardId && !task.IsArchived && task.Id != movedTaskId);
        if (group is null) return candidates.Where(task => task.Category == category);
        if (group.EffectiveColumn is { } effective) return EffectiveTaskColumnQueries.Filter(db, candidates, effective);
        var collation = PagingTextFunctions.Collation(db);
        return candidates.Where(task => EF.Functions.Collate(PagingTextFunctions.Fold(
            string.IsNullOrWhiteSpace(task.Category) ? group.DefaultName : task.Category), collation) == group.Key);
    }

    private static Task<TaskMoveNeighbor?> ReadSuppliedAsync(
        IQueryable<TaskEntity> candidates, int? id, CancellationToken cancellationToken) =>
        id.HasValue
            ? candidates.Where(task => task.Id == id.Value)
                .Select(task => new TaskMoveNeighbor(task.Id, task.PositionKey)).SingleOrDefaultAsync(cancellationToken)
            : Task.FromResult<TaskMoveNeighbor?>(null);
}
