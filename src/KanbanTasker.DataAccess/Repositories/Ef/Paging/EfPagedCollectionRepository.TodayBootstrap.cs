using KanbanTasker.DataAccess.Queries;
using KanbanTasker.DataAccess.Repositories.Contracts;
using KanbanTasker.Shared.Dto;
using Microsoft.EntityFrameworkCore;

namespace KanbanTasker.DataAccess.Repositories.Ef;

public sealed partial class EfPagedCollectionRepository
{
    private const int HomeBootstrapLimit = 50;

    // Run inside the summary's existing authorization and revision checks. Bound the
    // response by displayed rows (including overlaps), not just distinct task IDs.
    private static async Task<TodayHomeBootstrapDto?> ReadHomeBootstrapAsync(KanbanDbContext db,
        CollectionPageRead read, TodayHomeWindow window, TodayHomeCountsDto counts, CancellationToken token)
    {
        if (counts.AllFocusCount > HomeBootstrapLimit || counts.DueTodayCount + counts.AttentionCount +
            counts.UpcomingCount + counts.HighPriorityCount + counts.ListItemsDueTodayCount > HomeBootstrapLimit)
            return null;

        var source = HomeTaskRows(db, read, window)
            .Where(row => row.DueToday || row.Attention || row.Upcoming || row.Rank == 0);
        var flags = counts.DistinctTaskUnionCount == 0 ? [] : await source
            .OrderBy(row => row.DueTicks).ThenBy(row => row.Rank).ThenBy(row => row.Task.Id)
            .Take(HomeBootstrapLimit + 1)
            .Select(row => new { row.Task.Id, row.DueToday, row.Attention, row.Upcoming, High = row.Rank == 0 })
            .ToListAsync(token);
        if (flags.Count != counts.DistinctTaskUnionCount) throw Changed();
        var ids = flags.Select(row => row.Id).ToArray();
        Dictionary<int, AgendaTaskDto> tasks = ids.Length == 0 ? [] : await source.Where(row => ids.Contains(row.Task.Id))
            .Select(row => row.Task).Select(DashboardTaskProjection).ToDictionaryAsync(row => row.Id, token);
        if (tasks.Count != ids.Length) throw Changed();

        List<AgendaListItemDto> lists = counts.ListItemsDueTodayCount == 0 ? [] : await HomeListRows(db, read, window)
            .OrderBy(row => row.DueTicks).ThenBy(row => row.Item.Id).Take(HomeBootstrapLimit + 1)
            .Select(row => row.Item).Select(DashboardListItemProjection).ToListAsync(token);
        if (lists.Count != counts.ListItemsDueTodayCount) throw Changed();
        var tags = await TagDisplayProjection.ReadRowsAsync(db, read.WorkspaceId, [.. tasks.Values, .. lists], token);
        var lookup = tags.ToDictionary(tag => (tag.WorkspaceId, tag.RawName));

        // Each separate page returns its references in first-use order, even if
        // a tag appeared earlier in a different section or workspace.
        TagDisplayDto[] Display(IEnumerable<(int WorkspaceId, string Tags)> items) => items
            .SelectMany(item => item.Tags.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Select(name => (item.WorkspaceId, name)))
            .Distinct().Select(key => lookup[key]).ToArray();

        PageDto<AgendaTaskDto> Section(IEnumerable<int> positions, long expected)
        {
            var items = positions.Select(id => tasks[id]).ToArray();
            if (items.Length != expected) throw Changed();
            return new(items, null, string.Empty, expected)
            {
                TagDisplay = Display(items.Select(item => (item.WorkspaceId, item.Tags)))
            };
        }

        return new(Section(flags.Where(x => x.DueToday).Select(x => x.Id), counts.DueTodayCount),
            Section(flags.Where(x => x.Attention).Select(x => x.Id), counts.AttentionCount),
            Section(flags.Where(x => x.Upcoming).Select(x => x.Id), counts.UpcomingCount),
            Section(flags.Where(x => x.High).Select(x => x.Id), counts.HighPriorityCount),
            new(lists, null, string.Empty, lists.Count)
            {
                TagDisplay = Display(lists.Select(item => (item.WorkspaceId, item.Tags)))
            });
    }

    private static TodayHomeBootstrapDto BindVersion(TodayHomeBootstrapDto pages, string version) => new(
        pages.DueToday with { CollectionVersion = version }, pages.Attention with { CollectionVersion = version },
        pages.Upcoming with { CollectionVersion = version }, pages.HighPriority with { CollectionVersion = version },
        pages.ListItems with { CollectionVersion = version });
}
