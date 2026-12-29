using KanbanTasker.DataAccess.Entities;
using KanbanTasker.DataAccess.Repositories.Contracts;
using Microsoft.EntityFrameworkCore;

namespace KanbanTasker.DataAccess.Queries;

public sealed record EffectiveTaskColumn(int BoardId, string Name, bool IncludesUnmappedCategories);

/// <summary>Exact configured-name membership with the first configured column owning unmapped categories.</summary>
public static class EffectiveTaskColumnQueries
{
    public static async Task<EffectiveTaskColumn> ResolveAsync(KanbanDbContext db, int workspaceId,
        int boardId, int columnId, CancellationToken cancellationToken)
    {
        var columns = db.Columns.AsNoTracking().Where(column => column.BoardId == boardId &&
            db.Boards.Any(board => board.Id == column.BoardId && board.WorkspaceId == workspaceId));
        return await columns.Where(column => column.Id == columnId)
            .Select(column => new EffectiveTaskColumn(boardId, column.ColumnName,
                !columns.Any(other => other.Position < column.Position ||
                    other.Position == column.Position && other.Id < column.Id)))
            .SingleOrDefaultAsync(cancellationToken)
            ?? throw new CollectionPageException("paging_resource_not_found", "The configured column was not found.");
    }

    public static IQueryable<TaskEntity> Filter(KanbanDbContext db, IQueryable<TaskEntity> tasks, EffectiveTaskColumn selected)
    {
        var columns = db.Columns.Where(column => column.BoardId == selected.BoardId);
        var collation = PagingTextFunctions.Collation(db);
        var selectedName = selected.Name + "#";
        // A suffix prevents SQL Server's trailing-space elision under BIN2 equality.
        return tasks.Where(task => task.BoardId == selected.BoardId &&
            (task.Category != null && EF.Functions.Collate(task.Category + "#", collation) == selectedName ||
                selected.IncludesUnmappedCategories && !columns.Any(column => task.Category != null &&
                    EF.Functions.Collate(task.Category + "#", collation) == EF.Functions.Collate(column.ColumnName + "#", collation))));
    }
}
