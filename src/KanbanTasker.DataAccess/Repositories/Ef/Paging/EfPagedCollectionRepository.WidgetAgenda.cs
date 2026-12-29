using KanbanTasker.DataAccess.Repositories.Contracts;
using KanbanTasker.Shared.Dto;
using Microsoft.EntityFrameworkCore;

namespace KanbanTasker.DataAccess.Repositories.Ef;

public sealed partial class EfPagedCollectionRepository
{
    private static async Task<(IReadOnlyList<AgendaTaskDto>, PagePosition?, long?, PageCountsDto?, ListItemPageCountsDto?)>
        ReadWidgetAgendaPageAsync(
        IQueryable<AgendaPageRow> rows,
        CollectionPageRead read,
        int? anchorTaskId,
        int? beforeTaskId,
        long? count,
        CancellationToken cancellationToken)
    {
        var after = read.After;
        var includeAnchorId = 0;

        var backward = beforeTaskId.HasValue;

        if (after is null && (anchorTaskId ?? beforeTaskId) is { } anchorId)
        {
            var anchor = await rows.Where(row => row.Task.Id == anchorId)
                .SingleOrDefaultAsync(cancellationToken)
                ?? throw new CollectionPageException("paging_resource_not_found", "The requested collection anchor was not found.");
            after = WidgetPosition(anchor);
            includeAnchorId = anchorTaskId.HasValue ? anchorId : 0;
        }

        if (after is not null)
        {
            rows = backward ? BeforeWidgetPosition(rows, after) : AfterWidgetPosition(rows, after, includeAnchorId);
        }

        var ordered = backward
            ? rows.OrderByDescending(row => row.DueTicks).ThenByDescending(row => row.Rank)
                .ThenByDescending(row => row.TitleOrder).ThenByDescending(row => row.Task.Id)
            : rows.OrderBy(row => row.DueTicks).ThenBy(row => row.Rank).ThenBy(row => row.TitleOrder).ThenBy(row => row.Task.Id);

        var items = await ordered.Take(read.PageSize + 1).ToListAsync(cancellationToken);

        var sliced = Slice(items, read.PageSize, WidgetPosition, count);
        var displayed = backward ? sliced.Items.Reverse() : sliced.Items;

        return (displayed.Select(row => row.Task).ToArray(), sliced.Next, sliced.Count, sliced.Counts, sliced.ItemCounts);
    }

    private static PagePosition WidgetPosition(AgendaPageRow row) =>
        new(row.Task.Id, row.TitleOrder, row.DueTicks, row.Rank);

    private static IQueryable<AgendaPageRow> BeforeWidgetPosition(IQueryable<AgendaPageRow> rows, PagePosition before) =>
        rows.Where(row => row.DueTicks < before.Order ||
            row.DueTicks == before.Order && row.Rank < before.ParentId ||
            row.DueTicks == before.Order && row.Rank == before.ParentId && string.Compare(row.TitleOrder, before.Text) < 0 ||
            row.DueTicks == before.Order && row.Rank == before.ParentId && row.TitleOrder == before.Text && row.Task.Id < before.Id);

    private static IQueryable<AgendaPageRow> AfterWidgetPosition(
        IQueryable<AgendaPageRow> rows,
        PagePosition after,
        int includeAnchorId) =>
        rows.Where(row => row.Task.Id == includeAnchorId || row.DueTicks > after.Order ||
            row.DueTicks == after.Order && row.Rank > after.ParentId ||
            row.DueTicks == after.Order && row.Rank == after.ParentId && string.Compare(row.TitleOrder, after.Text) > 0 ||
            row.DueTicks == after.Order && row.Rank == after.ParentId && row.TitleOrder == after.Text && row.Task.Id > after.Id);
}
