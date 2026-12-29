using System.Text.Json;
using KanbanTasker.DataAccess.Entities;
using KanbanTasker.DataAccess.Queries;
using KanbanTasker.DataAccess.Repositories.Contracts;
using KanbanTasker.Shared.Dto;
using KanbanTasker.Shared.Enums;
using Microsoft.EntityFrameworkCore;

namespace KanbanTasker.DataAccess.Repositories.Ef;

public sealed partial class EfPagedCollectionRepository
{
    public async Task<CalendarDaysSummaryDto> ReadCalendarDaysAsync(
        int accountId,
        CalendarDaysQuery query,
        CancellationToken cancellationToken)
    {
        var read = new CollectionPageRead(accountId, query.WorkspaceId ?? 0, 366, query.CollectionVersion, null);

        var result = await ReadAsync<CalendarDayCountDto>(read, async db =>
        {
            var zone = TaskDatabaseTimeZone(db, query.TimeZoneId);
            var from = CalendarDayKey(query.FromDate!.Value);
            var to = CalendarDayKey(query.ToDate!.Value);
            var tasks = CalendarDayTasks(db, read);
            var days = query.DayBasis == CalendarDayBasis.DueInstant
                ? tasks.Select(task => TaskCalendarFunctions.DayKey(task.DueAt, task.DueAt, null, zone))
                : tasks.Select(task => TaskCalendarFunctions.DayKey(task.DueAt, task.StartAt, task.EndAt, zone));
            var counts = await days.Where(day => day >= from && day < to).GroupBy(day => day)
                .Select(group => new { Day = group.Key!.Value, Count = group.LongCount() }).OrderBy(group => group.Day)
                .Take(367).ToListAsync(cancellationToken);

            if (counts.Count > 366)
            {
                throw new InvalidOperationException("Calendar day bounds were not enforced.");
            }

            return ((IReadOnlyList<CalendarDayCountDto>)counts.Select(day => new CalendarDayCountDto(
                                new DateOnly(day.Day / 10000, day.Day / 100 % 100, day.Day % 100), day.Count)).ToArray(),
                            (PagePosition?)null, (long?)null, (PageCountsDto?)null, (ListItemPageCountsDto?)null);
        }, cancellationToken, includeWorkspaceRevisions: true);

        return new(result.Items, result.Version);
    }

    public Task<CollectionPageResult<AgendaTaskDto>> ReadCalendarDayTasksAsync(
        CollectionPageRead read,
        CalendarDaysQuery query,
        DateOnly date,
        CancellationToken cancellationToken) => ReadAsync(read, async db =>
        {
            var zone = TaskDatabaseTimeZone(db, query.TimeZoneId);
            var day = CalendarDayKey(date);
            var tasks = CalendarDayTasks(db, read);
            tasks = query.DayBasis == CalendarDayBasis.DueInstant
                ? tasks.Where(task => TaskCalendarFunctions.DayKey(task.DueAt, task.DueAt, null, zone) == day)
                : tasks.Where(task => TaskCalendarFunctions.DayKey(task.DueAt, task.StartAt, task.EndAt, zone) == day);

            var count = read.After is null ? await tasks.LongCountAsync(cancellationToken) : (long?)null;
            var effective = query.Sort == "effective-due";
            var priority = query.Sort == "raw-due-priority";
            var priorityCollation = PagingTextCollation(db);

            var rows = tasks.Select(task => new CalendarTaskRow
            {
                Task = task,
                Rank = priority ? (EF.Functions.Collate(task.ColorKey + "#", priorityCollation) == "High#" ? 0 :
                    EF.Functions.Collate(task.ColorKey + "#", priorityCollation) == "Medium#" ? 1 :
                    EF.Functions.Collate(task.ColorKey + "#", priorityCollation) == "Low#" ? 2 : 3) : 0,
                DueTicks = effective
                    ? TaskDueSortFunctions.SortTicks(task.DueAt, task.StartAt, task.EndAt, zone)!.Value / 10000 * 10000
                    : TaskDueSortFunctions.SortTicks(task.DueAt, task.DueAt, null, "UTC")!.Value,
                RawDueTicks = TaskDueSortFunctions.SortTicks(task.DueAt, task.DueAt, null, "UTC")!.Value
            });

            var after = read.After;
            var includeAnchorId = 0;

            var backward = query.BeforeTaskId.HasValue;

            if (after is null && (query.AnchorTaskId ?? query.BeforeTaskId) is { } anchorId)
            {
                var anchor = await rows.Where(row => row.Task.Id == anchorId).Select(row => new
                {
                    row.Task.Id,
                    row.DueTicks,
                    row.RawDueTicks,
                    row.Rank,
                    WorkspaceName = row.Task.Board!.Workspace!.Name,
                    BoardName = row.Task.Board.Name
                }).SingleOrDefaultAsync(cancellationToken)
                    ?? throw new CollectionPageException("paging_resource_not_found", "The requested collection anchor was not found.");
                after = new(anchor.Id, JsonSerializer.Serialize(new[] { anchor.WorkspaceName, anchor.BoardName }),
                    anchor.DueTicks, anchor.Rank, Time: new DateTimeOffset(anchor.RawDueTicks, TimeSpan.Zero));
                includeAnchorId = query.AnchorTaskId.HasValue ? anchorId : 0;
            }

            if (after is not null)
            {
                rows = backward ? BeforeCalendarPosition(rows, after) : AfterCalendarPosition(rows, after, includeAnchorId);
            }

            var ordered = backward
                ? rows.OrderByDescending(row => row.DueTicks).ThenByDescending(row => row.RawDueTicks)
                    .ThenByDescending(row => row.Rank).ThenByDescending(row => row.Task.Board!.Workspace!.Name).ThenByDescending(row => row.Task.Board!.Name).ThenByDescending(row => row.Task.Id)
                : rows.OrderBy(row => row.DueTicks).ThenBy(row => row.RawDueTicks).ThenBy(row => row.Rank).ThenBy(row => row.Task.Board!.Workspace!.Name)
                    .ThenBy(row => row.Task.Board!.Name).ThenBy(row => row.Task.Id);

            var items = await ordered.Take(read.PageSize + 1)
                .Select(row => new { row.Task.Id, row.DueTicks, row.RawDueTicks, row.Rank }).ToListAsync(cancellationToken);
            var taskIds = items.Select(item => item.Id).ToArray();
            var details = await tasks.Where(task => taskIds.Contains(task.Id)).Select(DashboardTaskProjection)
                .ToDictionaryAsync(task => task.Id, cancellationToken);

            if (details.Count != items.Count)
            {
                throw Changed();
            }

            var sliced = Slice(items, read.PageSize, item => new(item.Id,
                            JsonSerializer.Serialize(new[] { details[item.Id].WorkspaceName, details[item.Id].BoardName }),
                            item.DueTicks, item.Rank, Time: new DateTimeOffset(item.RawDueTicks, TimeSpan.Zero)), count);
            var displayed = backward ? sliced.Items.Reverse() : sliced.Items;

            return ((IReadOnlyList<AgendaTaskDto>)displayed.Select(item => details[item.Id]).ToArray(),
                sliced.Next, sliced.Count, sliced.Counts, sliced.ItemCounts);
        }, cancellationToken, includeWorkspaceRevisions: true);

    private static IQueryable<TaskEntity> CalendarDayTasks(KanbanDbContext db, CollectionPageRead read)
    {
        var workspaces = db.WorkspaceMembers.Where(member => member.UserProfileId == read.AccountId && member.Workspace != null &&
            member.Workspace.ArchivedAt == null && member.Workspace.DeletionToken == null &&
            (read.WorkspaceId == 0 || member.WorkspaceId == read.WorkspaceId)).Select(member => member.WorkspaceId);

        return db.Tasks.AsNoTracking().Where(task => !task.IsArchived && task.DueAt != null && task.Board != null &&
            task.Board.ArchivedAt == null && task.Board.WorkspaceId.HasValue && workspaces.Contains(task.Board.WorkspaceId.Value));
    }

    private static IQueryable<CalendarTaskRow> AfterCalendarPosition(
        IQueryable<CalendarTaskRow> rows,
        PagePosition after,
        int includeAnchorId = 0)
    {
        var names = JsonSerializer.Deserialize<string[]>(after.Text);

        if (names is not { Length: 2 })
        {
            throw new CollectionPageException("paging_cursor_invalid", "The calendar cursor is invalid.");
        }

        var workspace = names[0];
        var board = names[1];
        var rawDueTicks = after.Time?.UtcTicks ?? after.Order;

        return rows.Where(row => row.Task.Id == includeAnchorId || row.DueTicks > after.Order || (row.DueTicks == after.Order &&
            (row.RawDueTicks > rawDueTicks || (row.RawDueTicks == rawDueTicks &&
            (row.Rank > after.ParentId || row.Rank == after.ParentId &&
            (string.Compare(row.Task.Board!.Workspace!.Name, workspace) > 0 || (row.Task.Board.Workspace.Name == workspace &&
            (string.Compare(row.Task.Board.Name, board) > 0 || (row.Task.Board.Name == board && row.Task.Id > after.Id)))))))));
    }

    private static int CalendarDayKey(DateOnly date) => date.Year * 10000 + date.Month * 100 + date.Day;

    private static IQueryable<CalendarTaskRow> BeforeCalendarPosition(IQueryable<CalendarTaskRow> rows, PagePosition before)
    {
        var names = JsonSerializer.Deserialize<string[]>(before.Text);

        if (names is not { Length: 2 })
        {
            throw new CollectionPageException("paging_cursor_invalid", "The calendar cursor is invalid.");
        }

        var workspace = names[0];
        var board = names[1];
        var rawDueTicks = before.Time?.UtcTicks ?? before.Order;

        return rows.Where(row => row.DueTicks < before.Order || row.DueTicks == before.Order &&
            (row.RawDueTicks < rawDueTicks || row.RawDueTicks == rawDueTicks &&
            (row.Rank < before.ParentId || row.Rank == before.ParentId &&
            (string.Compare(row.Task.Board!.Workspace!.Name, workspace) < 0 || row.Task.Board.Workspace.Name == workspace &&
            (string.Compare(row.Task.Board.Name, board) < 0 || row.Task.Board.Name == board && row.Task.Id < before.Id)))));
    }

    private sealed class CalendarTaskRow
    {
        public required TaskEntity Task
        {
            get; init;
        }
        public long DueTicks
        {
            get; init;
        }
        public long RawDueTicks
        {
            get; init;
        }
        public int Rank
        {
            get; init;
        }
    }
}
