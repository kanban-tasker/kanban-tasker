using KanbanTasker.DataAccess.Entities;
using KanbanTasker.DataAccess.Repositories.Contracts;
using KanbanTasker.Shared.Dto;
using Microsoft.EntityFrameworkCore;

namespace KanbanTasker.DataAccess.Repositories.Ef;

public sealed partial class EfPagedCollectionRepository
{
    public async Task<TodaySummaryDto> ReadTodayHomeSummaryAsync(
        CollectionPageRead read,
        TodayHomeWindow window,
        CancellationToken token, bool includeBootstrap = false)
    {
        var result = await ReadAsync<TodaySummaryDto>(read, async db =>
        {
            // Sections overlap. Count their union once per task in the same aggregate.
            var tasks = await HomeTaskRows(db, read, window).GroupBy(_ => 1)
                .Select(group => new
                {
                    Due = group.LongCount(row => row.DueToday),
                    Attention = group.LongCount(row => row.Attention),
                    Upcoming = group.LongCount(row => row.Upcoming),
                    High = group.LongCount(row => row.Rank == 0),
                    Union = group.LongCount(row => row.DueToday || row.Attention || row.Upcoming || row.Rank == 0)
                }).SingleOrDefaultAsync(token);
            var lists = await HomeListRows(db, read, window).LongCountAsync(token);
            var union = tasks?.Union ?? 0;
            var counts = new TodayHomeCountsDto(tasks?.Due ?? 0, tasks?.Attention ?? 0, tasks?.Upcoming ?? 0,
                tasks?.High ?? 0, lists, union, checked(union + lists));

            var bootstrap = includeBootstrap ? await ReadHomeBootstrapAsync(db, read, window, counts, token) : null;
            return ((IReadOnlyList<TodaySummaryDto>)[new([], [], [], counts.DueTodayCount, counts.AttentionCount, string.Empty)
                { HomeCounts = counts, HomeBootstrap = bootstrap }],
                (PagePosition?)null, (long?)null, (PageCountsDto?)null, (ListItemPageCountsDto?)null);
        }, token, includeWorkspaceRevisions: true);

        return result.Items[0] with
        {
            CollectionVersion = result.Version,
            HomeBootstrap = result.Items[0].HomeBootstrap is { } pages ? BindVersion(pages, result.Version) : null
        };
    }

    public Task<CollectionPageResult<AgendaTaskDto>> ReadTodayHomeTasksAsync(
        CollectionPageRead read,
        string section,
        TodayHomeWindow window,
        int? anchorTaskId,
        int? beforeTaskId,
        CancellationToken token) => ReadAsync(read, async db =>
        {
            var source = HomeSection(HomeTaskRows(db, read, window), section);

            var count = read.After is null ? await source.LongCountAsync(token) : (long?)null;
            if (count == 0 && anchorTaskId is null && beforeTaskId is null)
            {
                return EmptyFirstPage<AgendaTaskDto>();
            }

            var position = read.After;
            var inclusiveId = 0;

            if (position is null && (anchorTaskId ?? beforeTaskId) is { } id)
            {
                var anchor = await source.Where(row => row.Task.Id == id)
                    .Select(row => new { row.Task.Id, row.DueTicks, row.Rank }).SingleOrDefaultAsync(token) ?? throw MissingDiscoveryAnchor();
                position = new(anchor.Id, Order: anchor.DueTicks, ParentId: anchor.Rank);
                inclusiveId = anchorTaskId.HasValue ? id : 0;
            }

            var backward = beforeTaskId.HasValue;

            var rows = position is null ? source : SeekHomeTasks(source, position, inclusiveId, backward);

            var ordered = backward
                ? rows.OrderByDescending(row => row.DueTicks).ThenByDescending(row => row.Rank).ThenByDescending(row => row.Task.Id)
                : rows.OrderBy(row => row.DueTicks).ThenBy(row => row.Rank).ThenBy(row => row.Task.Id);

            var items = await ordered.Take(read.PageSize + 1).Select(row => new HomeTaskPosition(row.Task.Id, row.DueTicks, row.Rank)).ToListAsync(token);

            if (items.Count == 0)
            {
                return ((IReadOnlyList<AgendaTaskDto>)[], (PagePosition?)null, count, (PageCountsDto?)null, (ListItemPageCountsDto?)null);
            }

            var ids = items.Select(row => row.Id).ToArray();
            var details = await source.Where(row => ids.Contains(row.Task.Id)).Select(row => row.Task)
                .Select(DashboardTaskProjection).ToDictionaryAsync(row => row.Id, token);

            if (details.Count != items.Count)
            {
                throw Changed();
            }

            var sliced = Slice(items, read.PageSize, row => new(row.Id, Order: row.DueTicks, ParentId: row.Rank), count);
            var displayed = backward ? sliced.Items.Reverse() : sliced.Items;

            return ((IReadOnlyList<AgendaTaskDto>)displayed.Select(row => details[row.Id]).ToArray(), sliced.Next,
                sliced.Count, sliced.Counts, sliced.ItemCounts);
        }, token, includeWorkspaceRevisions: true);

    private static IQueryable<int> HomeWorkspaces(KanbanDbContext db, CollectionPageRead read) =>
        db.WorkspaceMembers.Where(member => member.UserProfileId == read.AccountId && member.Workspace != null &&
            member.Workspace.ArchivedAt == null && member.Workspace.DeletionToken == null &&
            (read.WorkspaceId == 0 || member.WorkspaceId == read.WorkspaceId)).Select(member => member.WorkspaceId);

    private static IQueryable<HomeTaskRow> HomeTaskRows(KanbanDbContext db, CollectionPageRead read, TodayHomeWindow window)
    {
        var workspaces = HomeWorkspaces(db, read);
        var collation = PagingTextCollation(db);
        var start = window.DayStart.UtcTicks;
        var end = window.DayEnd.UtcTicks;
        var instant = window.AsOf.UtcTicks;
        var upcomingEnd = window.UpcomingEnd.UtcTicks;

        var today = window.AsOf.Date.Ticks;
        var lastDate = window.AsOf.Date.AddDays(7).Ticks;
        var tasks = db.Tasks.AsNoTracking().Where(task => !task.IsArchived && task.FinishedAt == null && task.Board != null &&
            task.Board.ArchivedAt == null && task.Board.WorkspaceId.HasValue && workspaces.Contains(task.Board.WorkspaceId.Value));
        return AgendaDates(tasks).Select(row => new HomeTaskRow
        {
            Task = row.Task,
            DueTicks = row.Due ?? long.MaxValue,
            Rank = EF.Functions.Collate(row.Task.ColorKey + "#", collation) == "High#" ? 0 :
                EF.Functions.Collate(row.Task.ColorKey + "#", collation) == "Medium#" ? 1 :
                EF.Functions.Collate(row.Task.ColorKey + "#", collation) == "Low#" ? 2 : 3,
            DueToday = row.AllDay ? row.Due == today : row.Due >= start && row.Due < end,
            Attention = row.Due < (row.AllDay ? today : instant),
            Upcoming = row.AllDay ? row.Due >= today && row.Due <= lastDate : row.Due >= instant && row.Due <= upcomingEnd
        });
    }

    private static IQueryable<HomeTaskRow> HomeSection(
        IQueryable<HomeTaskRow> rows,
        string section) => section switch
        {
            "today-due" => rows.Where(row => row.DueToday),
            "today-attention" => rows.Where(row => row.Attention),
            "today-upcoming" => rows.Where(row => row.Upcoming),
            "today-high" => rows.Where(row => row.Rank == 0),
            _ => throw new CollectionPageException("paging_request_invalid", "The Home section is invalid.")
        };

    private static IQueryable<HomeTaskRow> SeekHomeTasks(
        IQueryable<HomeTaskRow> rows,
        PagePosition position,
        int inclusiveId,
        bool backward) =>
        backward ? BeforeHomeTasks(rows, position) : AfterHomeTasks(rows, position, inclusiveId);

    private static IQueryable<HomeTaskRow> BeforeHomeTasks(IQueryable<HomeTaskRow> rows, PagePosition position) =>
        rows.Where(row => row.DueTicks < position.Order || row.DueTicks == position.Order && row.Rank < position.ParentId ||
            row.DueTicks == position.Order && row.Rank == position.ParentId && row.Task.Id < position.Id);

    private static IQueryable<HomeTaskRow> AfterHomeTasks(
        IQueryable<HomeTaskRow> rows,
        PagePosition position,
        int inclusiveId) =>
        rows.Where(row => row.Task.Id == inclusiveId || row.DueTicks > position.Order || row.DueTicks == position.Order && row.Rank > position.ParentId ||
            row.DueTicks == position.Order && row.Rank == position.ParentId && row.Task.Id > position.Id);

    private sealed class HomeTaskRow
    {
        public bool DueToday { get; init; }
        public bool Attention { get; init; }
        public bool Upcoming { get; init; }
        public required TaskEntity Task
        {
            get; init;
        }
        public long DueTicks
        {
            get; init;
        }
        public int Rank
        {
            get; init;
        }
    }
    private sealed record HomeTaskPosition(int Id, long DueTicks, int Rank);
}
