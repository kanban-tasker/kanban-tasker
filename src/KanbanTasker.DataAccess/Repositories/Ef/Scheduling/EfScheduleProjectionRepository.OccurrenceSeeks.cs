using System.Text.Json;
using KanbanTasker.DataAccess.Entities;
using KanbanTasker.DataAccess.Repositories.Contracts;
using KanbanTasker.Shared.Dto;
using Microsoft.EntityFrameworkCore;

namespace KanbanTasker.DataAccess.Repositories.Ef;

public sealed partial class EfScheduleProjectionRepository
{
    private static void RequireOccurrencePin(ScheduleProjectionEntity projection, ScheduleOccurrenceSeekQuery? seek)
    {
        if (seek?.CollectionVersion is { } pin && pin != projection.SourceVersion) throw ProjectionChanged();
    }

    private static async Task<ScheduleProjectionOccurrenceEntity?> ResolveOccurrenceAnchorAsync(
        IQueryable<ScheduleProjectionOccurrenceEntity> query, ScheduleOccurrenceSeekQuery? seek, CancellationToken cancellationToken)
    {
        var ordinal = seek?.AnchorOccurrenceOrdinal ?? seek?.BeforeOccurrenceOrdinal;
        if (ordinal is null) return null;
        return await query.SingleOrDefaultAsync(row => row.Ordinal == ordinal, cancellationToken)
            ?? throw Error("paging_resource_not_found", "The occurrence is not in this calendar collection.");
    }

    private static PagePosition GlobalOccurrencePosition(ScheduleProjectionOccurrenceEntity row) =>
        new(row.Ordinal, JsonSerializer.Serialize(new[] { row.WorkspaceName, row.BoardName, row.Title }), row.StartsAtTicks, row.PriorityRank);

    private static IQueryable<ScheduleProjectionOccurrenceEntity> GlobalOccurrencePositionQuery(
        IQueryable<ScheduleProjectionOccurrenceEntity> query, PagePosition position, bool before, bool inclusive = false)
    {
        var names = JsonSerializer.Deserialize<string[]>(position.Text);
        if (names is not { Length: 3 }) throw Error("paging_cursor_invalid", "The page cursor is invalid.");
        var workspace = names[0]; var board = names[1]; var title = names[2];
        if (before)
            return query.Where(row => row.StartsAtTicks < position.Order ||
                (row.StartsAtTicks == position.Order && (row.PriorityRank < position.ParentId ||
                (row.PriorityRank == position.ParentId && (string.Compare(row.WorkspaceName, workspace) < 0 ||
                (row.WorkspaceName == workspace && (string.Compare(row.BoardName, board) < 0 ||
                (row.BoardName == board && (string.Compare(row.Title, title) < 0 ||
                (row.Title == title && row.Ordinal < position.Id))))))))));
        return query.Where(row => row.StartsAtTicks > position.Order ||
            (row.StartsAtTicks == position.Order && (row.PriorityRank > position.ParentId ||
            (row.PriorityRank == position.ParentId && (string.Compare(row.WorkspaceName, workspace) > 0 ||
            (row.WorkspaceName == workspace && (string.Compare(row.BoardName, board) > 0 ||
            (row.BoardName == board && (string.Compare(row.Title, title) > 0 ||
            (row.Title == title && (row.Ordinal > position.Id || (inclusive && row.Ordinal == position.Id))))))))))));
    }

    private static IOrderedQueryable<ScheduleProjectionOccurrenceEntity> OrderGlobalOccurrences(
        IQueryable<ScheduleProjectionOccurrenceEntity> query, bool before) => before
        ? query.OrderByDescending(row => row.StartsAtTicks).ThenByDescending(row => row.PriorityRank)
            .ThenByDescending(row => row.WorkspaceName).ThenByDescending(row => row.BoardName)
            .ThenByDescending(row => row.Title).ThenByDescending(row => row.Ordinal)
        : query.OrderBy(row => row.StartsAtTicks).ThenBy(row => row.PriorityRank)
            .ThenBy(row => row.WorkspaceName).ThenBy(row => row.BoardName).ThenBy(row => row.Title).ThenBy(row => row.Ordinal);

    private static ScheduleOccurrenceDto ReadOccurrence(ScheduleProjectionOccurrenceEntity row)
    {
        var item = JsonSerializer.Deserialize<ScheduleOccurrenceDto>(row.PayloadJson)
            ?? throw Error("paging_projection_failed", "Calendar results are unavailable.");
        item.ProjectionOrdinal = row.Ordinal;
        return item;
    }
}
