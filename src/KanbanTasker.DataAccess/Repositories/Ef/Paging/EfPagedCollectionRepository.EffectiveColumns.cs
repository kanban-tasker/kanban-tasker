using KanbanTasker.DataAccess.Entities;
using KanbanTasker.DataAccess.Repositories.Contracts;
using Microsoft.EntityFrameworkCore;
using KanbanTasker.DataAccess.Queries;

namespace KanbanTasker.DataAccess.Repositories.Ef;

public sealed partial class EfPagedCollectionRepository
{
    private static async Task<IQueryable<TaskEntity>> FilterEffectiveColumnAsync(
        KanbanDbContext db,
        IQueryable<TaskEntity> tasks,
        int workspaceId,
        int boardId,
        int columnId,
        CancellationToken cancellationToken)
    {
        var selected = await EffectiveTaskColumnQueries.ResolveAsync(db, workspaceId, boardId, columnId, cancellationToken);

        return EffectiveTaskColumnQueries.Filter(db, tasks, selected);
    }
}
