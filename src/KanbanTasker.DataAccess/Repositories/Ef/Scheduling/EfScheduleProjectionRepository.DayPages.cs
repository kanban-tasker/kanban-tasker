using System.Text.Json;
using KanbanTasker.DataAccess.Entities;
using KanbanTasker.DataAccess.Queries;
using KanbanTasker.DataAccess.Repositories.Contracts;
using KanbanTasker.Shared.Dto;
using Microsoft.EntityFrameworkCore;

namespace KanbanTasker.DataAccess.Repositories.Ef;

public sealed partial class EfScheduleProjectionRepository
{
    public async Task<CollectionPageResult<ScheduleOccurrenceDto>> ReadDayPageAsync(int accountId, Guid projectionId,
        IReadOnlyList<ScheduleDayWindow> days, DateOnly date, int pageSize, PagePosition? after, CancellationToken cancellationToken,
        ScheduleOccurrenceSeekQuery? occurrenceSeek = null)
    {
        await using var db = await factory.CreateDbContextAsync(cancellationToken);
        var projection = await RequireDaysProjectionAsync(db, accountId, projectionId, days, cancellationToken);
        RequireOccurrencePin(projection, occurrenceSeek);
        var day = days.SingleOrDefault(value => value.Date == date) ?? throw Error("paging_request_invalid", "The selected day is outside the calendar.");
        var query = db.ScheduleProjectionOccurrences.AsNoTracking().Where(row => row.ProjectionId == projectionId &&
            day.FromUtcTicks < day.ToUtcTicks && row.StartsAtTicks < day.ToUtcTicks && row.EndsAtTicks > day.FromUtcTicks);
        var count = after is null ? await query.LongCountAsync(cancellationToken) : (long?)null;
        var before = occurrenceSeek?.BeforeOccurrenceOrdinal is not null;
        var anchor = await ResolveOccurrenceAnchorAsync(query, occurrenceSeek, cancellationToken);
        if (anchor is not null) query = DayOccurrencePositionQuery(query, DayPosition(anchor), before, inclusive: !before);
        if (after is not null) query = DayOccurrencePositionQuery(query, after, before);
        // Android's complete legacy onDate sorts start/title, retaining the source
        // priority/workspace/board order for ties. Only the final unique key is added.
        var rows = await OrderDayOccurrences(query, before).Take(pageSize + 1).ToListAsync(cancellationToken);
        var more = rows.Count > pageSize;
        if (more) rows.RemoveAt(rows.Count - 1);
        var next = more ? DayPosition(rows[^1]) : null;
        if (before) rows.Reverse();
        var items = rows.Select(ReadOccurrence).ToArray();
        var tagDisplay = await TagDisplayProjection.ReadPageAsync(db, 0, items, cancellationToken);
        await RequireVersionAsync(db, projection, cancellationToken);
        var now = await DatabaseClock.GetUtcNowAsync(db, cancellationToken);
        if (projection.ExpiresAt <= now) throw Error("paging_collection_changed", "Calendar results expired. Refresh this view.");
        foreach (var item in items) item.IsOverdue = !item.IsCompleted && item.EndsAt.UtcDateTime < now;
        return new(items, next, projection.SourceVersion, count)
        {
            TagDisplay = tagDisplay
        };
    }

    private static PagePosition DayPosition(ScheduleProjectionOccurrenceEntity row) =>
        new(row.Ordinal, JsonSerializer.Serialize(new[] { row.Title, row.WorkspaceName, row.BoardName }), row.StartsAtTicks, row.PriorityRank);

    private static IOrderedQueryable<ScheduleProjectionOccurrenceEntity> OrderDayOccurrences(
        IQueryable<ScheduleProjectionOccurrenceEntity> query, bool before) => before
        ? query.OrderByDescending(row => row.StartsAtTicks).ThenByDescending(row => row.Title).ThenByDescending(row => row.PriorityRank)
            .ThenByDescending(row => row.WorkspaceName).ThenByDescending(row => row.BoardName).ThenByDescending(row => row.Ordinal)
        : query.OrderBy(row => row.StartsAtTicks).ThenBy(row => row.Title).ThenBy(row => row.PriorityRank)
            .ThenBy(row => row.WorkspaceName).ThenBy(row => row.BoardName).ThenBy(row => row.Ordinal);

    private static IQueryable<ScheduleProjectionOccurrenceEntity> DayOccurrencePositionQuery(
        IQueryable<ScheduleProjectionOccurrenceEntity> query, PagePosition after, bool before, bool inclusive = false)
    {
        var names = JsonSerializer.Deserialize<string[]>(after.Text);
        if (names is not { Length: 3 }) throw Error("paging_cursor_invalid", "The calendar day cursor is invalid.");
        var title = names[0];
        var workspace = names[1];
        var board = names[2];
        if (before)
            return query.Where(row => row.StartsAtTicks < after.Order || (row.StartsAtTicks == after.Order &&
                (string.Compare(row.Title, title) < 0 || (row.Title == title &&
                (row.PriorityRank < after.ParentId || (row.PriorityRank == after.ParentId &&
                (string.Compare(row.WorkspaceName, workspace) < 0 || (row.WorkspaceName == workspace &&
                (string.Compare(row.BoardName, board) < 0 || (row.BoardName == board && row.Ordinal < after.Id))))))))));
        return query.Where(row => row.StartsAtTicks > after.Order || (row.StartsAtTicks == after.Order &&
            (string.Compare(row.Title, title) > 0 || (row.Title == title &&
            (row.PriorityRank > after.ParentId || (row.PriorityRank == after.ParentId &&
            (string.Compare(row.WorkspaceName, workspace) > 0 || (row.WorkspaceName == workspace &&
            (string.Compare(row.BoardName, board) > 0 || (row.BoardName == board &&
            (row.Ordinal > after.Id || (inclusive && row.Ordinal == after.Id))))))))))));
    }
}
