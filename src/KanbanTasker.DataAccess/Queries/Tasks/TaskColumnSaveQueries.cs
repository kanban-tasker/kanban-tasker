using Microsoft.EntityFrameworkCore;

namespace KanbanTasker.DataAccess.Queries;

/// <summary>Resolves the existing name-based save contract without tracking an entire column catalog.</summary>
public static class TaskColumnSaveQueries
{
    private const int LookupBatchSize = 64;

    public static async Task<string?> FindNameAsync(KanbanDbContext db, int workspaceId,
        int boardId, string? category, CancellationToken cancellationToken)
    {
        var columns = db.Columns.AsNoTracking().Where(column => column.BoardId == boardId &&
            db.Boards.Any(board => board.Id == column.BoardId && board.WorkspaceId == workspaceId));
        ColumnNameRow? last = null;
        while (true)
        {
            var candidates = last is null ? columns : columns.Where(column =>
                column.Position > last.Position || column.Position == last.Position && column.Id > last.Id);
            var batch = await candidates.OrderBy(column => column.Position).ThenBy(column => column.Id)
                .Select(column => new ColumnNameRow(column.Id, column.Position, column.ColumnName))
                .Take(LookupBatchSize).ToListAsync(cancellationToken);
            // Preserve CLR ordinal-ignore-case and trailing-space semantics on every provider;
            // database case folding/collation is not interchangeable with this save contract.
            var matched = batch.FirstOrDefault(column =>
                string.Equals(column.Name, category, StringComparison.OrdinalIgnoreCase));
            if (matched is not null) return matched.Name;
            if (batch.Count < LookupBatchSize) return null;
            last = batch[^1];
        }
    }

    private sealed record ColumnNameRow(int Id, int Position, string Name);
}
