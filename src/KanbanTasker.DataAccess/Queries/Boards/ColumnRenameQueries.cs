using Microsoft.EntityFrameworkCore;

namespace KanbanTasker.DataAccess.Queries;

/// <summary>Renames all affected tasks, including rows not loaded by a paged client.</summary>
public static class ColumnRenameQueries
{
    public static Task<int> RenameTasksAsync(KanbanDbContext db, int boardId, string oldName, string newName,
        CancellationToken cancellationToken)
    {
        if (db.Database.CurrentTransaction is null)
            throw new InvalidOperationException("Column and task names must change in the same transaction.");

        var collation = PagingTextFunctions.Collation(db);
        return db.Tasks.Where(task => task.BoardId == boardId
                && (EF.Functions.Collate(PagingTextFunctions.Fold(task.Category), collation) == PagingTextFunctions.Fold(oldName)
                    || EF.Functions.Collate(PagingTextFunctions.Fold(task.RecurrenceTargetColumn), collation) == PagingTextFunctions.Fold(oldName)))
            .ExecuteUpdateAsync(setters => setters
                .SetProperty(task => task.Category, task =>
                    EF.Functions.Collate(PagingTextFunctions.Fold(task.Category), collation) == PagingTextFunctions.Fold(oldName) ? newName : task.Category)
                .SetProperty(task => task.RecurrenceTargetColumn,
                    task => EF.Functions.Collate(PagingTextFunctions.Fold(task.RecurrenceTargetColumn), collation)
                        == PagingTextFunctions.Fold(oldName) ? newName : task.RecurrenceTargetColumn),
                cancellationToken);
    }
}
