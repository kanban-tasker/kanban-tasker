using KanbanTasker.DataAccess.Entities;
using KanbanTasker.DataAccess.Mapping;
using KanbanTasker.DataAccess.Queries;
using KanbanTasker.DataAccess.Repositories.Contracts;
using KanbanTasker.Shared.Dto;
using Microsoft.EntityFrameworkCore;

namespace KanbanTasker.DataAccess.Repositories.Ef;

public sealed partial class EfPagedCollectionRepository
{
    private static async Task<(IReadOnlyList<TaskListItemDto> Items, PagePosition? Next, long? Count,
        PageCountsDto? Counts, ListItemPageCountsDto? ItemCounts)> ReadDueListItemsAsync(
        KanbanDbContext db,
        IQueryable<TaskListItemEntity> items,
        CollectionPageRead read,
        int? anchorItemId,
        int? beforeItemId,
        long? count,
        ListItemPageCountsDto? totals,
        CancellationToken token)
    {
        var rows = db.Database.IsSqlite()
            ? items.Select(item => new DueListItemRow
            {
                Item = item,
                DueTicks = SqliteDateFunctions.UtcTicks(item.DueAt) ?? long.MaxValue
            })
            : items.Select(item => new DueListItemRow
            {
                // Passing the due value as start disables date-only day-end conversion.
                Item = item,
                DueTicks = TaskDueSortFunctions.SortTicks(item.DueAt, item.DueAt, null, "UTC") ?? long.MaxValue
            });

        var position = read.After;

        if (position is null && (anchorItemId ?? beforeItemId) is { } anchorId)
        {
            var anchor = await rows.Where(row => row.Item.Id == anchorId)
                .Select(row => new { row.Item.Id, row.Item.SortOrder, row.DueTicks })
                .SingleOrDefaultAsync(token) ?? throw MissingChildAnchor();
            position = new(anchor.Id, Order: anchor.DueTicks, ParentId: anchor.SortOrder);
        }

        var backward = beforeItemId.HasValue;
        var inclusive = read.After is null && anchorItemId.HasValue;
        var bounded = await OrderDueListItems(rows, position, backward, inclusive)
            .Take(read.PageSize + 1).Select(row => row.Item).ToListAsync(token);

        var sliced = Slice(bounded.Select(item => item.ToDto()).ToList(), read.PageSize,
            item => new(item.Id, Order: item.DueAt?.UtcTicks ?? long.MaxValue, ParentId: item.SortOrder),
            count, itemCounts: totals);

        return backward
            ? ((IReadOnlyList<TaskListItemDto>)sliced.Items.Reverse().ToArray(), sliced.Next, sliced.Count, sliced.Counts, sliced.ItemCounts)
            : sliced;
    }

    private static IOrderedQueryable<DueListItemRow> OrderDueListItems(
        IQueryable<DueListItemRow> query,
        PagePosition? position,
        bool backward,
        bool inclusive)
    {
        if (position is not null)
        {
            query = backward
                ? query.Where(row => row.DueTicks < position.Order ||
                    (row.DueTicks == position.Order && row.Item.SortOrder < position.ParentId) ||
                    (row.DueTicks == position.Order && row.Item.SortOrder == position.ParentId && row.Item.Id < position.Id))
                : query.Where(row => row.DueTicks > position.Order ||
                    (row.DueTicks == position.Order && row.Item.SortOrder > position.ParentId) ||
                    (row.DueTicks == position.Order && row.Item.SortOrder == position.ParentId &&
                        (row.Item.Id > position.Id || (inclusive && row.Item.Id == position.Id))));
        }

        return backward
            ? query.OrderByDescending(row => row.DueTicks).ThenByDescending(row => row.Item.SortOrder).ThenByDescending(row => row.Item.Id)
            : query.OrderBy(row => row.DueTicks).ThenBy(row => row.Item.SortOrder).ThenBy(row => row.Item.Id);
    }

    private sealed class DueListItemRow
    {
        public required TaskListItemEntity Item
        {
            get; init;
        }
        public long DueTicks
        {
            get; init;
        }
    }
}
