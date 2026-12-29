using System.Linq.Expressions;
using KanbanTasker.DataAccess.Entities;
using KanbanTasker.DataAccess.Queries;
using KanbanTasker.DataAccess.Repositories.Contracts;
using KanbanTasker.Shared.Dto;
using Microsoft.EntityFrameworkCore;

namespace KanbanTasker.DataAccess.Repositories.Ef;

public sealed partial class EfPagedCollectionRepository
{
    public async Task<TodaySummaryDto> ReadTodaySummaryAsync(
        int accountId,
        int workspaceId,
        DateTimeOffset dayStart,
        CancellationToken cancellationToken, bool includeTaskBootstrap = false)
    {
        var result = await ReadAsync<TodaySummaryDto>(new CollectionPageRead(accountId, workspaceId, 1, null, null), async db =>
        {
            var workspaces = db.WorkspaceMembers.Where(member => member.UserProfileId == accountId && member.Workspace != null &&
                member.Workspace.ArchivedAt == null && member.Workspace.DeletionToken == null &&
                (workspaceId == 0 || member.WorkspaceId == workspaceId)).Select(member => member.WorkspaceId);
            var tasks = db.Tasks.AsNoTracking().Where(task => !task.IsArchived && task.Board != null && task.Board.ArchivedAt == null &&
                task.Board.WorkspaceId.HasValue && workspaces.Contains(task.Board.WorkspaceId.Value));
            var start = dayStart.UtcTicks;
            var end = dayStart.AddDays(1).UtcTicks;
            var weekEnd = dayStart.AddDays(7).UtcTicks;
            var dated = DashboardDates(tasks, dayStart);
            var counts = await dated.Where(row => row.Boundary < end).GroupBy(_ => 1)
                .Select(group => new
                {
                    Due = group.LongCount(row => row.Boundary >= start),
                    Overdue = group.LongCount(row => row.Boundary < start)
                }).SingleOrDefaultAsync(cancellationToken);
            var upcoming = await dated.Where(row => row.Boundary >= end && row.Boundary <= weekEnd)
                .OrderBy(row => row.Due).ThenBy(row => row.Task.Board!.Name).ThenBy(row => row.Task.Id)
                .Take(8).Select(row => row.Task).Select(DashboardTaskProjection).ToListAsync(cancellationToken);
            var high = await tasks.Where(task => task.ColorKey.ToUpper() == "CRITICAL" || task.ColorKey.ToUpper() == "HIGH")
                .OrderBy(task => task.ColorKey.ToUpper() == "CRITICAL" ? 0 : 1)
                .ThenBy(task => TaskDueSortFunctions.SortTicks(task.DueAt, task.DueAt, null, "UTC") ?? long.MaxValue)
                .ThenBy(task => task.Board!.Name).ThenBy(task => task.Id).Take(8)
                .Select(DashboardTaskProjection).ToListAsync(cancellationToken);
            var listItems = await ReadDashboardListItemsAsync(db, workspaces, start, end, cancellationToken);

            // Reuse the authorized task source, default sort and complete card projection. One
            // bounded read for both sections under the same before/after fences as the previews.
            var dueCount = counts?.Due ?? 0;
            var overdueCount = counts?.Overdue ?? 0;
            var bundle = includeTaskBootstrap && dueCount + overdueCount <= HomeBootstrapLimit;
            List<AgendaTaskDto> rows = !bundle || dueCount + overdueCount == 0 ? [] :
                await dated.Where(row => row.Boundary < end)
                    // Dates and instants can interleave in raw order. Group overdue first
                    // for the count split, then use exactly the standalone page ordering.
                    .OrderBy(row => row.Boundary < start ? 0 : 1)
                    .ThenBy(row => row.Due).ThenBy(row => row.Task.Board!.Name).ThenBy(row => row.Task.Id)
                    .Take(HomeBootstrapLimit + 1).Select(row => row.Task).Select(DashboardTaskProjection)
                    .ToListAsync(cancellationToken);
            if (bundle && rows.Count != dueCount + overdueCount) throw Changed();

            var displayRows = upcoming.Cast<object>().Concat(high).Concat(listItems).Concat(rows).ToArray();
            var tagDisplay = await TagDisplayProjection.ReadRowsAsync(db, workspaceId, displayRows, cancellationToken);
            foreach (var task in upcoming.Concat(high))
            {
                task.TagDisplay = TagDisplayProjection.Select(tagDisplay, task.WorkspaceId, task.Tags);
            }
            foreach (var item in listItems)
            {
                item.TagDisplay = TagDisplayProjection.Select(tagDisplay, item.WorkspaceId, item.Tags);
            }

            var summary = new TodaySummaryDto(upcoming, high, listItems, dueCount, overdueCount, string.Empty);
            if (bundle)
            {
                var tags = tagDisplay.ToDictionary(tag => (tag.WorkspaceId, tag.RawName));
                PageDto<AgendaTaskDto> Page(AgendaTaskDto[] items) => new(items, null, string.Empty, items.Length)
                {
                    TagDisplay = items.SelectMany(item => item.Tags
                        .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                        .Select(name => (item.WorkspaceId, name))).Distinct().Select(key => tags[key]).ToArray()
                };

                // Split in database order, without converting the server date through the device zone.
                var split = (int)overdueCount;
                summary = summary with { TaskBootstrap = new(Page([.. rows.Skip(split)]), Page([.. rows.Take(split)])) };
            }
            return ((IReadOnlyList<TodaySummaryDto>)[summary],
                (PagePosition?)null, (long?)null, (PageCountsDto?)null, (ListItemPageCountsDto?)null);
        }, cancellationToken, includeWorkspaceRevisions: true);

        return result.Items[0] with
        {
            CollectionVersion = result.Version,
            TaskBootstrap = result.Items[0].TaskBootstrap is { } pages
                ? new(pages.DueToday with { CollectionVersion = result.Version }, pages.Overdue with { CollectionVersion = result.Version })
                : null
        };
    }

    private static Task<List<AgendaListItemDto>> ReadDashboardListItemsAsync(
        KanbanDbContext db,
        IQueryable<int> workspaces,
        long start,
        long end,
        CancellationToken cancellationToken) =>
        db.ListItems.AsNoTracking().Where(item => !item.IsCompleted && item.ArchivedAt == null && item.List != null && item.List.ArchivedAt == null &&
            item.List.WorkspaceId.HasValue && workspaces.Contains(item.List.WorkspaceId.Value) &&
            TaskDueSortFunctions.SortTicks(item.DueAt, item.DueAt, null, "UTC") >= start &&
            TaskDueSortFunctions.SortTicks(item.DueAt, item.DueAt, null, "UTC") < end)
        .OrderBy(item => TaskDueSortFunctions.SortTicks(item.DueAt, item.DueAt, null, "UTC"))
        .ThenBy(item => item.List!.Name).ThenBy(item => item.Id).Take(8)
        .Select(DashboardListItemProjection).ToListAsync(cancellationToken);

    private static readonly Expression<Func<TaskEntity, AgendaTaskDto>> DashboardTaskProjection = task => new AgendaTaskDto
    {
        Id = task.Id,
        BoardId = task.BoardId,
        WorkspaceId = task.Board!.WorkspaceId!.Value,
        WorkspaceName = task.Board.Workspace!.Name,
        BoardName = task.Board.Name,
        ColumnName = task.Category,
        Title = task.Title,
        Description = task.Description,
        Category = task.Category,
        PositionKey = task.PositionKey,
        ColorKey = task.ColorKey,
        Tags = task.Tags,
        IsArchived = task.IsArchived,
        IsTitleCollapsed = task.IsTitleCollapsed,
        CreatedAt = task.CreatedAt,
        UpdatedAt = task.UpdatedAt,
        StartAt = task.StartAt,
        DueAt = task.DueAt,
        EndAt = task.EndAt,
        FinishedAt = task.FinishedAt,
        ArchivedAt = task.ArchivedAt,
        ReminderOffsetMinutes = task.ReminderOffsetMinutes,
        RecurrenceKind = task.RecurrenceKind,
        RecurrenceBehavior = task.RecurrenceBehavior,
        RecurrenceInterval = task.RecurrenceInterval,
        RecurrenceTargetColumn = task.RecurrenceTargetColumn,
        RecurrenceSourceTaskId = task.RecurrenceSourceTaskId,
        ChecklistCount = task.Steps.Count,
        CompletedChecklistCount = task.Steps.Count(step => step.IsComplete)
    };
}
