using KanbanTasker.DataAccess.Entities;
using KanbanTasker.DataAccess.Repositories.Contracts;
using KanbanTasker.Shared.Dto;
using KanbanTasker.Shared.Models;
using Microsoft.EntityFrameworkCore;

namespace KanbanTasker.DataAccess.Repositories.Ef;

public sealed partial class EfPagedCollectionRepository
{
    public async Task<CollectionPageResult<TaskListSummaryDto>> ReadListCardsAsync(
        CollectionPageRead read,
        TaskListItemSearchOptions filters,
        CancellationToken cancellationToken,
        int? anchorListId = null,
        int? beforeListId = null)
    {
        ListCardPageCountsDto? counts = null;

        var result = await ReadAsync(read, async db =>
        {
            var lists = db.Lists.AsNoTracking().Where(list => list.WorkspaceId == read.WorkspaceId && list.ArchivedAt == null);

            var items = FilterListItems(db, db.ListItems.AsNoTracking().Where(item =>
                item.List!.WorkspaceId == read.WorkspaceId && item.List.ArchivedAt == null), filters);

            var count = read.After is null ? await lists.LongCountAsync(cancellationToken) : (long?)null;

            if (read.After is null)
            {
                counts = new(await items.LongCountAsync(cancellationToken));
            }

            var position = read.After;

            if (position is null && (anchorListId ?? beforeListId) is { } anchorId)
            {
                var anchor = await lists.Where(list => list.Id == anchorId)
                    .Select(list => new { list.Id, list.SortOrder }).SingleOrDefaultAsync(cancellationToken)
                    ?? throw MissingChildAnchor();
                position = new(anchor.Id, Order: anchor.SortOrder);
            }

            var backward = beforeListId.HasValue;
            var inclusive = read.After is null && anchorListId.HasValue;
            var rows = await OrderListCards(lists, position, backward, inclusive)
                .Take(read.PageSize + 1)
                .Select(list => new TaskListSummaryDto(list.Id, list.WorkspaceId, list.Name,
                    list.Notes.Length > 256 ? list.Notes.Substring(0, 256) : list.Notes,
                    list.ColorHex, list.IconKey, list.SortOrder, list.CreatedAt, list.UpdatedAt, list.ArchivedAt,
                    items.Count(item => item.ListId == list.Id),
                    items.Count(item => item.ListId == list.Id && item.IsCompleted))).ToListAsync(cancellationToken);

            var sliced = Slice(rows, read.PageSize, list => new(list.Id, Order: list.SortOrder), count);

            return backward ? ReverseDiscoverySlice(sliced) : sliced;
        }, cancellationToken);

        return result with
        {
            ListCardCounts = counts
        };
    }

    private static IOrderedQueryable<TaskListEntity> OrderListCards(
        IQueryable<TaskListEntity> lists,
        PagePosition? position,
        bool backward,
        bool inclusive)
    {
        if (position is not null)
        {
            lists = backward
                ? lists.Where(list => list.SortOrder < position.Order ||
                    list.SortOrder == position.Order && list.Id < position.Id)
                : lists.Where(list => list.SortOrder > position.Order ||
                    list.SortOrder == position.Order && (list.Id > position.Id || inclusive && list.Id == position.Id));
        }

        return backward
            ? lists.OrderByDescending(list => list.SortOrder).ThenByDescending(list => list.Id)
            : lists.OrderBy(list => list.SortOrder).ThenBy(list => list.Id);
    }
}
