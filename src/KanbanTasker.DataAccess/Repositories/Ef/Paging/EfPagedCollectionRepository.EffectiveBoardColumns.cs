using KanbanTasker.DataAccess.Queries;
using KanbanTasker.DataAccess.Entities;
using KanbanTasker.DataAccess.Repositories.Contracts;
using KanbanTasker.Shared.Dto;
using KanbanTasker.Shared.Models;
using Microsoft.EntityFrameworkCore;

namespace KanbanTasker.DataAccess.Repositories.Ef;

public sealed partial class EfPagedCollectionRepository
{
    public async Task<CollectionPageResult<BoardColumnSummaryDto>> ReadEffectiveBoardColumnsAsync(
        CollectionPageRead read,
        int boardId,
        TaskSearchOptions filters,
        CancellationToken cancellationToken,
        int? anchorColumnId = null,
        int? beforeColumnId = null)
    {
        BoardColumnPageCountsDto? counts = null;

        var result = await ReadAsync(read, async db =>
        {
            await RequireConfiguredBoardAsync(db, read.WorkspaceId, boardId, cancellationToken);
            var columns = db.Columns.AsNoTracking().Where(column => column.BoardId == boardId);
            var tasks = FilterTasks(db, read.WorkspaceId, filters);
            var collation = PagingTextCollation(db);
            var first = await columns.OrderBy(column => column.Position).ThenBy(column => column.Id)
                .Select(column => new { column.Id, column.ColumnName }).FirstOrDefaultAsync(cancellationToken);
            var firstId = first?.Id;
            var defaultCategory = first?.ColumnName ?? string.Empty;

            var count = read.After is null ? await columns.LongCountAsync(cancellationToken) : (long?)null;

            if (read.After is null)
            {
                counts = new(await tasks.LongCountAsync(cancellationToken));
            }

            var backward = beforeColumnId.HasValue;
            var seekId = anchorColumnId ?? beforeColumnId;

            var position = read.After;

            if (position is null && seekId is { } anchorId)
            {
                var anchor = await columns.Where(column => column.Id == anchorId)
                    .Select(column => new { column.Id, column.Position }).SingleOrDefaultAsync(cancellationToken)
                    ?? throw new CollectionPageException("paging_resource_not_found", "The configured column anchor was not found.");
                position = new(anchor.Id, Order: anchor.Position);
            }

            var ordered = OrderConfiguredColumns(columns, position, backward,
                read.After is null ? anchorColumnId : null);

            var configured = db.Columns.Where(column => column.BoardId == boardId);
            // Match the existing exact category policy, including SQL Server trailing spaces.
            // The actual first configured column owns every category with no exact match.
            var rows = await ordered
                .Take(read.PageSize + 1).Select(column => new BoardColumnSummaryDto(
                    column.Id, boardId, column.ColumnName, string.Empty, column.Position,
                    column.MaxTaskLimit, column.Width, column.ColorHex, column.IsArchive,
                    column.IsCompleted, column.IsFuture,
                    tasks.LongCount(task => task.Category != null &&
                        EF.Functions.Collate(task.Category + "#", collation) == EF.Functions.Collate(column.ColumnName + "#", collation) ||
                        column.Id == firstId && !configured.Any(candidate => task.Category != null &&
                            EF.Functions.Collate(task.Category + "#", collation) == EF.Functions.Collate(candidate.ColumnName + "#", collation)))))
                .ToListAsync(cancellationToken);
            var summaries = rows.Select(column => column with
            {
                DefaultCategory = defaultCategory,
                FirstConfiguredColumnId = firstId
            }).ToList();

            var sliced = Slice(summaries, read.PageSize, column => new(column.Id, Order: column.Position), count);
            // Limit the inverse keyset in SQL, then return the nearest predecessors in display order.
            return backward
                ? ((IReadOnlyList<BoardColumnSummaryDto>)sliced.Items.Reverse().ToArray(), sliced.Next, sliced.Count, sliced.Counts, sliced.ItemCounts)
                : sliced;
        }, cancellationToken);

        return result with
        {
            BoardColumnCounts = counts
        };
    }

    private static IOrderedQueryable<ColumnEntity> OrderConfiguredColumns(
        IQueryable<ColumnEntity> columns,
        PagePosition? position,
        bool backward,
        int? inclusiveId)
    {
        if (position is { } seek)
        {
            columns = backward
                ? columns.Where(column => column.Position < seek.Order ||
                    column.Position == seek.Order && column.Id < seek.Id)
                : columns.Where(column => column.Position > seek.Order ||
                    column.Position == seek.Order && (column.Id > seek.Id || column.Id == inclusiveId));
        }

        return backward
            ? columns.OrderByDescending(column => column.Position).ThenByDescending(column => column.Id)
            : columns.OrderBy(column => column.Position).ThenBy(column => column.Id);
    }
}
