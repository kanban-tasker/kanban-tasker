using System.Linq.Expressions;
using KanbanTasker.DataAccess.Entities;
using KanbanTasker.DataAccess.Queries;
using KanbanTasker.DataAccess.Repositories.Contracts;
using KanbanTasker.Shared.Dto;
using Microsoft.EntityFrameworkCore;

namespace KanbanTasker.DataAccess.Repositories.Ef;

public sealed partial class EfPagedCollectionRepository
{
    public Task<CollectionPageResult<AgendaListItemDto>> ReadTodayHomeListItemsAsync(
        CollectionPageRead read,
        TodayHomeWindow window,
        int? anchorItemId,
        int? beforeItemId,
        CancellationToken token) => ReadAsync(read, async db =>
        {
            var source = HomeListRows(db, read, window);

            var count = read.After is null ? await source.LongCountAsync(token) : (long?)null;
            if (count == 0 && anchorItemId is null && beforeItemId is null)
            {
                return EmptyFirstPage<AgendaListItemDto>();
            }

            var position = read.After;
            var inclusiveId = 0;

            if (position is null && (anchorItemId ?? beforeItemId) is { } id)
            {
                var anchor = await source.Where(row => row.Item.Id == id)
                    .Select(row => new { row.Item.Id, row.DueTicks }).SingleOrDefaultAsync(token) ?? throw MissingDiscoveryAnchor();
                position = new(anchor.Id, Order: anchor.DueTicks);
                inclusiveId = anchorItemId.HasValue ? id : 0;
            }

            var backward = beforeItemId.HasValue;

            var rows = position is null ? source : SeekHomeListItems(source, position, inclusiveId, backward);

            var ordered = backward ? rows.OrderByDescending(row => row.DueTicks).ThenByDescending(row => row.Item.Id)
                : rows.OrderBy(row => row.DueTicks).ThenBy(row => row.Item.Id);

            var items = await ordered.Take(read.PageSize + 1).Select(row => new HomeListPosition(row.Item.Id, row.DueTicks)).ToListAsync(token);

            if (items.Count == 0)
            {
                return ((IReadOnlyList<AgendaListItemDto>)[], (PagePosition?)null, count, (PageCountsDto?)null, (ListItemPageCountsDto?)null);
            }

            var ids = items.Select(row => row.Id).ToArray();
            var details = await source.Where(row => ids.Contains(row.Item.Id)).Select(row => row.Item)
                .Select(DashboardListItemProjection).ToDictionaryAsync(row => row.Id, token);

            if (details.Count != items.Count)
            {
                throw Changed();
            }

            var sliced = Slice(items, read.PageSize, row => new(row.Id, Order: row.DueTicks), count);
            var displayed = backward ? sliced.Items.Reverse() : sliced.Items;

            return ((IReadOnlyList<AgendaListItemDto>)displayed.Select(row => details[row.Id]).ToArray(), sliced.Next,
                sliced.Count, sliced.Counts, sliced.ItemCounts);
        }, token, includeWorkspaceRevisions: true);

    private static IQueryable<HomeListRow> HomeListRows(
        KanbanDbContext db,
        CollectionPageRead read,
        TodayHomeWindow window)
    {
        var workspaces = HomeWorkspaces(db, read);
        var start = window.DayStart.UtcTicks;
        var end = window.DayEnd.UtcTicks;

        var items = db.ListItems.AsNoTracking().Where(item => !item.IsCompleted && item.ArchivedAt == null && item.List != null &&
            item.List.ArchivedAt == null && item.List.WorkspaceId.HasValue && workspaces.Contains(item.List.WorkspaceId.Value));
        var nativeDateRange = db.Database.IsSqlServer() || db.Database.IsNpgsql();

        if (nativeDateRange)
        {
            var dayStart = window.DayStart;
            var dayEnd = window.DayEnd;
            // Native instant comparisons preserve raw due semantics and let counts use the existing due index.
            items = items.Where(item => item.DueAt >= dayStart && item.DueAt < dayEnd);
        }

        var rows = items
            .Select(item => new HomeListRow
            {
                Item = item,
                DueTicks = TaskDueSortFunctions.SortTicks(item.DueAt, item.DueAt, null, "UTC") ?? long.MaxValue
            });

        return nativeDateRange ? rows : rows.Where(row => row.DueTicks >= start && row.DueTicks < end);
    }

    private static IQueryable<HomeListRow> SeekHomeListItems(
        IQueryable<HomeListRow> rows,
        PagePosition position,
        int inclusiveId,
        bool backward) =>
        backward ? rows.Where(row => row.DueTicks < position.Order || row.DueTicks == position.Order && row.Item.Id < position.Id)
            : rows.Where(row => row.Item.Id == inclusiveId || row.DueTicks > position.Order || row.DueTicks == position.Order && row.Item.Id > position.Id);

    private static readonly Expression<Func<TaskListItemEntity, AgendaListItemDto>> DashboardListItemProjection = item => new AgendaListItemDto
    {
        Id = item.Id,
        ListId = item.ListId,
        WorkspaceId = item.List!.WorkspaceId!.Value,
        WorkspaceName = item.List.Workspace!.Name,
        ListName = item.List.Name,
        Title = item.Title,
        Notes = item.Notes,
        Tags = item.Tags,
        IsCompleted = item.IsCompleted,
        SortOrder = item.SortOrder,
        DueAt = item.DueAt,
        CompletedAt = item.CompletedAt,
        CreatedAt = item.CreatedAt,
        UpdatedAt = item.UpdatedAt,
        ArchivedAt = item.ArchivedAt,
        RecurrenceKind = item.RecurrenceKind,
        RecurrenceInterval = item.RecurrenceInterval,
        RecurrenceSourceItemId = item.RecurrenceSourceItemId
    };

    private sealed class HomeListRow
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
    private sealed record HomeListPosition(int Id, long DueTicks);
}
