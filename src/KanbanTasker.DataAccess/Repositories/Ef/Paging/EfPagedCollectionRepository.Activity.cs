using KanbanTasker.DataAccess.Entities;
using KanbanTasker.DataAccess.Mapping;
using KanbanTasker.DataAccess.Queries;
using KanbanTasker.DataAccess.Repositories.Contracts;
using KanbanTasker.Shared.Dto;
using Microsoft.EntityFrameworkCore;

namespace KanbanTasker.DataAccess.Repositories.Ef;

public sealed partial class EfPagedCollectionRepository
{
    public Task<CollectionPageResult<TaskActivityEntryDto>> ReadTaskActivityAsync(
        CollectionPageRead read,
        int taskId,
        CancellationToken cancellationToken,
        int? anchorActivityId = null,
        int? beforeActivityId = null) =>
        ReadAsync(read, async db =>
        {
            RequireChild(await db.Tasks.AnyAsync(task => task.Id == taskId && task.Board!.WorkspaceId == read.WorkspaceId, cancellationToken));
            var query = db.TaskActivityEntries.AsNoTracking().Where(entry => entry.TaskId == taskId &&
                entry.Task!.Board!.WorkspaceId == read.WorkspaceId && entry.DeletedAt == null);

            var count = read.After is null ? await query.LongCountAsync(cancellationToken) : (long?)null;

            var position = read.After;

            if (position is null && (anchorActivityId ?? beforeActivityId) is int anchorId)
            {
                var anchor = await query.Where(entry => entry.Id == anchorId)
                    .Select(entry => new { entry.Id, entry.CreatedAt }).SingleOrDefaultAsync(cancellationToken)
                    ?? throw MissingChildAnchor();
                position = new(anchor.Id, Time: anchor.CreatedAt);
            }

            var backward = beforeActivityId.HasValue;
            var inclusive = read.After is null && anchorActivityId.HasValue;

            var ordered = OrderActivity(db, query, position, backward, inclusive);

            var items = await ordered.Take(read.PageSize + 1).ToListAsync(cancellationToken);

            var sliced = Slice(items.Select(entry => entry.ToDto()).ToList(), read.PageSize,
                entry => new(entry.Id, Time: entry.CreatedAt), count);

            return backward
                ? ((IReadOnlyList<TaskActivityEntryDto>)sliced.Items.Reverse().ToArray(), sliced.Next, sliced.Count, sliced.Counts, sliced.ItemCounts)
                : sliced;
        }, cancellationToken);

    private static IOrderedQueryable<TaskActivityEntryEntity> OrderActivity(
        KanbanDbContext db,
        IQueryable<TaskActivityEntryEntity> query,
        PagePosition? position,
        bool backward,
        bool inclusive)
    {
        if (position is not null)
        {
            RequireTime(position);
            query = FilterActivityPosition(db, query, position, backward, inclusive);
        }

        if (db.Database.IsSqlite())
        {
            return backward
                ? query.OrderBy(entry => SqliteDateFunctions.UtcTicks(entry.CreatedAt)).ThenBy(entry => entry.Id)
                : query.OrderByDescending(entry => SqliteDateFunctions.UtcTicks(entry.CreatedAt)).ThenByDescending(entry => entry.Id);
        }

        return backward
            ? query.OrderBy(entry => entry.CreatedAt).ThenBy(entry => entry.Id)
            : query.OrderByDescending(entry => entry.CreatedAt).ThenByDescending(entry => entry.Id);
    }

    private static IQueryable<TaskActivityEntryEntity> FilterActivityPosition(
        KanbanDbContext db,
        IQueryable<TaskActivityEntryEntity> query,
        PagePosition position,
        bool backward,
        bool inclusive)
    {
        if (db.Database.IsSqlite())
        {
            return backward
                ? query.Where(entry => SqliteDateFunctions.UtcTicks(entry.CreatedAt) > SqliteDateFunctions.UtcTicks(position.Time) ||
                    (SqliteDateFunctions.UtcTicks(entry.CreatedAt) == SqliteDateFunctions.UtcTicks(position.Time) && entry.Id > position.Id))
                : query.Where(entry => SqliteDateFunctions.UtcTicks(entry.CreatedAt) < SqliteDateFunctions.UtcTicks(position.Time) ||
                    (SqliteDateFunctions.UtcTicks(entry.CreatedAt) == SqliteDateFunctions.UtcTicks(position.Time) &&
                        (entry.Id < position.Id || (inclusive && entry.Id == position.Id))));
        }

        return backward
            ? query.Where(entry => entry.CreatedAt > position.Time || (entry.CreatedAt == position.Time && entry.Id > position.Id))
            : query.Where(entry => entry.CreatedAt < position.Time || (entry.CreatedAt == position.Time &&
                (entry.Id < position.Id || (inclusive && entry.Id == position.Id))));
    }
}
