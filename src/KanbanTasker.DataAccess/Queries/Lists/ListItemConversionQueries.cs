using Microsoft.EntityFrameworkCore;
using KanbanTasker.Shared.Models;

namespace KanbanTasker.DataAccess.Queries;

public static class ListItemConversionQueries
{
    public static async Task<long> GetAppendPositionAsync(KanbanDbContext db, int boardId,
        string columnName, CancellationToken cancellationToken)
    {
        var collation = PagingTextFunctions.Collation(db);
        var exactName = columnName + "#";
        var last = await db.Tasks.AsNoTracking()
            .Where(task => task.BoardId == boardId && !task.IsArchived && task.Category != null &&
                EF.Functions.Collate(task.Category + "#", collation) == exactName)
            .OrderByDescending(task => task.PositionKey)
            .Select(task => (long?)task.PositionKey)
            .FirstOrDefaultAsync(cancellationToken) ?? 0L;
        return checked(last + TaskOrdering.PositionKeyStep);
    }
}
