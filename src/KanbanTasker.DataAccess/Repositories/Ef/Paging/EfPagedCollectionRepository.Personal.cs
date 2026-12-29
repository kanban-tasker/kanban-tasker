using System.Globalization;
using KanbanTasker.DataAccess.Entities;
using KanbanTasker.DataAccess.Queries;
using KanbanTasker.DataAccess.Repositories.Contracts;
using KanbanTasker.Shared.Dto;
using KanbanTasker.Shared.Enums;
using Microsoft.EntityFrameworkCore;

namespace KanbanTasker.DataAccess.Repositories.Ef;

public sealed partial class EfPagedCollectionRepository
{
    public async Task<AgendaGroupsSummaryDto> ReadPersonalSummaryAsync(
        CollectionPageRead read,
        AgendaGroupsQuery query,
        PersonalTaskViewWindow window,
        CancellationToken token)
    {
        var result = await ReadAsync<AgendaGroupsSummaryDto>(read, async db =>
        {
            var source = PersonalRows(db, read, query, window);
            var total = await source.LongCountAsync(token);
            // Pills describe the full scoped/archive-selected source, not a search or group window.
            var open = await source.LongCountAsync(row => !row.Task.IsArchived, token);
            var overdue = await source.LongCountAsync(row => row.Overdue, token);
            var high = await source.LongCountAsync(row => row.PriorityRank == 0, token);
            var filtered = FilterPersonalRows(db, source, query);
            var matching = await filtered.LongCountAsync(token);
            var represented = query.Grouping == "due"
                ? await filtered.LongCountAsync(row => row.Overdue || row.Today || row.Upcoming || row.Later || !row.HasDue, token)
                : matching;
            var membership = query.Grouping == "due" ? await PersonalMembershipCountAsync(filtered, token) : matching;
            var summary = new AgendaGroupsSummaryDto(total, matching, open, overdue, high, string.Empty)
            {
                PersonalCounts = new(membership, represented, matching - represented)
            };

            return ((IReadOnlyList<AgendaGroupsSummaryDto>)[summary], (PagePosition?)null, (long?)null,
                (PageCountsDto?)null, (ListItemPageCountsDto?)null);
        }, token, includeWorkspaceRevisions: true);

        return result.Items[0] with
        {
            CollectionVersion = result.Version
        };
    }

    public Task<CollectionPageResult<AgendaGroupDto>> ReadPersonalGroupsAsync(
        CollectionPageRead read,
        AgendaGroupsQuery query,
        PersonalTaskViewWindow window,
        CancellationToken token) => ReadAsync(read, async db =>
        {
            var rows = FilterPersonalRows(db, PersonalRows(db, read, query, window), query);
            var groups = WithPersonalGroupDisplayOrder(PersonalGroups(rows, query.Grouping, PagingTextCollation(db)), PagingTextCollation(db));

            var count = read.After is null ? await groups.LongCountAsync(token) : (long?)null;

            var position = read.After;
            var inclusiveId = 0;

            if (position is null && (query.AnchorGroupKey ?? query.BeforeGroupKey) is { } key)
            {
                var id = PersonalGroupId(query.Grouping, key);
                var anchor = await groups.SingleOrDefaultAsync(group => group.Id == id, token) ?? throw MissingDiscoveryAnchor();
                position = new(anchor.Id, anchor.Title, anchor.Rank, anchor.SortLength);
                inclusiveId = query.AnchorGroupKey is not null ? id : 0;
            }

            var backward = query.BeforeGroupKey is not null;

            if (position is not null)
            {
                groups = SeekPersonalGroups(groups, position, inclusiveId, backward);
            }

            var ordered = OrderPersonalGroups(groups, backward, query.Grouping is "board" or "column");

            var items = await ordered.Take(read.PageSize + 1).ToListAsync(token);

            var sliced = Slice(items, read.PageSize, group => new(group.Id, group.Title, group.Rank, group.SortLength), count);
            var display = backward ? sliced.Items.Reverse() : sliced.Items;

            return ((IReadOnlyList<AgendaGroupDto>)display.Select(group => MapPersonalGroup(group, query.Grouping)).ToArray(),
                sliced.Next, sliced.Count, sliced.Counts, sliced.ItemCounts);
        }, token, includeWorkspaceRevisions: true);

    public Task<CollectionPageResult<AgendaTaskDto>> ReadPersonalGroupTasksAsync(
        CollectionPageRead read,
        AgendaGroupsQuery query,
        PersonalTaskViewWindow window,
        string groupKey,
        CancellationToken token) => ReadAsync(read, async db =>
        {
            var filtered = FilterPersonalRows(db, PersonalRows(db, read, query, window), query);
            var source = await SelectPersonalGroupAsync(filtered, query.Grouping, groupKey, token);

            var count = read.After is null ? await source.LongCountAsync(token) : (long?)null;

            var position = read.After;
            var inclusiveId = 0;

            if (position is null && (query.AnchorTaskId ?? query.BeforeTaskId) is { } id)
            {
                var anchor = await source.Where(row => row.Task.Id == id)
                    .Select(row => new PersonalTaskPosition(row.Task.Id, row.DueTicks, row.PriorityRank)).SingleOrDefaultAsync(token)
                    ?? throw MissingDiscoveryAnchor();
                position = new(anchor.Id, Order: anchor.DueTicks, ParentId: anchor.Rank);
                inclusiveId = query.AnchorTaskId.HasValue ? id : 0;
            }

            var backward = query.BeforeTaskId.HasValue;

            var rows = position is null ? source : SeekPersonalTasks(source, position, inclusiveId, backward);

            var ordered = backward
                ? rows.OrderByDescending(row => row.DueTicks).ThenByDescending(row => row.PriorityRank).ThenByDescending(row => row.Task.Id)
                : rows.OrderBy(row => row.DueTicks).ThenBy(row => row.PriorityRank).ThenBy(row => row.Task.Id);

            var items = await ordered.Take(read.PageSize + 1)
                .Select(row => new PersonalTaskPosition(row.Task.Id, row.DueTicks, row.PriorityRank)).ToListAsync(token);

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
            var display = backward ? sliced.Items.Reverse() : sliced.Items;

            return ((IReadOnlyList<AgendaTaskDto>)display.Select(row => details[row.Id]).ToArray(), sliced.Next,
                sliced.Count, sliced.Counts, sliced.ItemCounts);
        }, token, includeWorkspaceRevisions: true);

    private static IQueryable<PersonalTaskRow> PersonalRows(
        KanbanDbContext db,
        CollectionPageRead read,
        AgendaGroupsQuery query,
        PersonalTaskViewWindow window)
    {
        var collation = PagingTextCollation(db);
        var tasks = AgendaGroupBase(db, read, query);
        var start = window.DayStart.UtcTicks;
        var end = window.DayEnd.UtcTicks;
        var now = window.AsOf.UtcTicks;
        var last = window.TodayLastSecond.UtcTicks;
        var upcoming = window.UpcomingEnd.UtcTicks;
        var today = window.AsOf.Date.Ticks;
        var lastDate = window.AsOf.Date.AddDays(7).Ticks;
        var flags = AgendaDates(tasks).Select(row => new
        {
            row.Task,
            row.Due,
            Rank = EF.Functions.Collate(row.Task.ColorKey + "#", collation) == "High#" ? 0 :
                EF.Functions.Collate(row.Task.ColorKey + "#", collation) == "Medium#" ? 1 :
                EF.Functions.Collate(row.Task.ColorKey + "#", collation) == "Low#" ? 2 : 3,
            Label = EF.Functions.Collate((query.BoardLabelStyle == AgendaBoardLabelStyle.WorkspaceQualified
                ? row.Task.Board!.Workspace!.Name + " - " + row.Task.Board.Name : row.Task.Board!.Name) + "#", collation),
            Column = EF.Functions.Collate(row.Task.Category + "#", collation),
            Overdue = !row.Task.IsArchived && row.Task.FinishedAt == null && row.Due < (row.AllDay ? today : now),
            Today = row.AllDay ? row.Due == today : row.Due >= start && row.Due < end,
            Upcoming = !row.Task.IsArchived && (row.AllDay
                ? row.Due > today && row.Due <= lastDate
                : row.Due > last && row.Due <= upcoming)
        });

        return flags.Select(row => new PersonalTaskRow
        {
            Task = row.Task,
            PriorityRank = row.Rank,
            DueTicks = row.Due ?? long.MaxValue,
            HasDue = row.Due != null,
            BoardLabel = row.Label,
            Column = row.Column,
            Overdue = row.Overdue,
            Today = row.Today,
            Upcoming = row.Upcoming,
            Later = !row.Task.IsArchived && row.Due != null && !row.Overdue && !row.Today && !row.Upcoming
        });
    }

    private static IQueryable<PersonalTaskRow> FilterPersonalRows(
        KanbanDbContext db,
        IQueryable<PersonalTaskRow> rows,
        AgendaGroupsQuery query)
    {
        if (query.BoardId is { } board)
        {
            rows = rows.Where(row => row.Task.BoardId == board);
        }

        var rank = query.Priority switch
        {
            "High" => 0,
            "Medium" => 1,
            "Low" => 2,
            "None" => 3,
            _ => -1
        };

        if (rank >= 0)
        {
            rows = rows.Where(row => row.PriorityRank == rank);
        }

        if (query.Query.Length == 0)
        {
            return rows;
        }

        var collation = PagingTextCollation(db);

        return rows.Where(row =>
            EF.Functions.Collate(PagingTextFunctions.Fold(row.Task.Title), collation).Contains(PagingTextFunctions.Fold(query.Query)) ||
            EF.Functions.Collate(PagingTextFunctions.Fold(row.Task.Description), collation).Contains(PagingTextFunctions.Fold(query.Query)) ||
            EF.Functions.Collate(PagingTextFunctions.Fold(row.Task.Tags), collation).Contains(PagingTextFunctions.Fold(query.Query)) ||
            EF.Functions.Collate(PagingTextFunctions.Fold(row.Task.Category), collation).Contains(PagingTextFunctions.Fold(query.Query)) ||
            EF.Functions.Collate(PagingTextFunctions.Fold(row.BoardLabel.Substring(0, row.BoardLabel.Length - 1)), collation).Contains(PagingTextFunctions.Fold(query.Query)) ||
            EF.Functions.Collate(PagingTextFunctions.Fold(row.Task.Board!.Workspace!.Name), collation).Contains(PagingTextFunctions.Fold(query.Query)));
    }

    private static async Task<long> PersonalMembershipCountAsync(IQueryable<PersonalTaskRow> rows, CancellationToken token) =>
        await rows.LongCountAsync(row => row.Overdue, token) + await rows.LongCountAsync(row => row.Today, token) +
        await rows.LongCountAsync(row => row.Upcoming, token) + await rows.LongCountAsync(row => row.Later, token) +
        await rows.LongCountAsync(row => !row.HasDue, token);

    private static IQueryable<PersonalGroupRow> PersonalGroups(
        IQueryable<PersonalTaskRow> rows,
        string grouping,
        string collation) => grouping switch
        {
            "due" => PersonalDueMemberships(rows).GroupBy(row => new { row.Rank, row.Id, row.Title })
                .Select(group => new PersonalGroupRow { Rank = group.Key.Rank, Id = group.Key.Id, Title = group.Key.Title, Count = group.LongCount() }),
            "priority" => rows.GroupBy(row => row.PriorityRank).Select(group => new PersonalGroupRow
            {
                Rank = 3 - group.Key,
                Id = 4 - group.Key,
                Title = "",
                Count = group.LongCount()
            }),
            "board" => rows.GroupBy(row => row.BoardLabel).Select(group => new PersonalGroupRow
            {
                Rank = 0,
                Id = group.Min(row => row.Task.BoardId),
                Title = EF.Functions.Collate(group.Key, collation),
                Count = group.LongCount()
            }),
            _ => rows.GroupBy(row => row.Column).Select(group => new PersonalGroupRow
            {
                Rank = 0,
                Id = group.Min(row => row.Task.Id),
                Title = EF.Functions.Collate(group.Key, collation),
                Count = group.LongCount()
            })
        };

    private static IQueryable<PersonalGroupRow> PersonalDueMemberships(IQueryable<PersonalTaskRow> rows) =>
        rows.Where(row => row.Overdue).Select(row => new PersonalGroupRow { Rank = 0, Id = 1, Title = "" })
            .Concat(rows.Where(row => row.Today).Select(row => new PersonalGroupRow { Rank = 1, Id = 2, Title = "" }))
            .Concat(rows.Where(row => row.Upcoming).Select(row => new PersonalGroupRow { Rank = 2, Id = 3, Title = "" }))
            .Concat(rows.Where(row => row.Later).Select(row => new PersonalGroupRow { Rank = 3, Id = 4, Title = "" }))
            .Concat(rows.Where(row => !row.HasDue).Select(row => new PersonalGroupRow { Rank = 4, Id = 5, Title = "" }));

    private static IQueryable<PersonalGroupRow> WithPersonalGroupDisplayOrder(IQueryable<PersonalGroupRow> groups, string collation) =>
        groups.Select(group => new PersonalGroupRow
        {
            Rank = group.Rank,
            Id = group.Id,
            Title = group.Title,
            Count = group.Count,
            // Sentinel is identity only. Length follows display text to distinguish SQL Server padded comparisons.
            SortTitle = EF.Functions.Collate(group.Title.Substring(0, group.Title.Length > 0 ? group.Title.Length - 1 : 0), collation),
            SortLength = group.Title.Length
        });

    private static IOrderedQueryable<PersonalGroupRow> OrderPersonalGroups(
        IQueryable<PersonalGroupRow> groups,
        bool backward,
        bool displayLabels)
    {
        // Due/priority titles are fixed display metadata, not SQL sort columns.
        if (!displayLabels)
        {
            return backward
                ? groups.OrderByDescending(group => group.Rank).ThenByDescending(group => group.Id)
                : groups.OrderBy(group => group.Rank).ThenBy(group => group.Id);
        }

        return backward
            ? groups.OrderByDescending(group => group.SortTitle).ThenByDescending(group => group.SortLength).ThenByDescending(group => group.Id)
            : groups.OrderBy(group => group.SortTitle).ThenBy(group => group.SortLength).ThenBy(group => group.Id);
    }

    private static async Task<IQueryable<PersonalTaskRow>> SelectPersonalGroupAsync(
        IQueryable<PersonalTaskRow> rows,
        string grouping,
        string key,
        CancellationToken token)
    {
        var id = PersonalGroupId(grouping, key);

        if (grouping == "priority")
        {
            return rows.Where(row => row.PriorityRank == 4 - id);
        }

        if (grouping == "due")
        {
            return PersonalDueGroup(rows, id - 1);
        }
        // Resolve a real resource under the same authority/filter/revision; never guess from a display name.
        var label = grouping == "board"
            ? await rows.Where(row => row.Task.BoardId == id).Select(row => row.BoardLabel).FirstOrDefaultAsync(token)
            : await rows.Where(row => row.Task.Id == id).Select(row => row.Column).SingleOrDefaultAsync(token);

        if (label is null)
        {
            throw MissingDiscoveryAnchor();
        }

        return grouping == "board" ? rows.Where(row => row.BoardLabel == label) : rows.Where(row => row.Column == label);
    }

    private static IQueryable<PersonalTaskRow> PersonalDueGroup(IQueryable<PersonalTaskRow> rows, int rank) => rank switch
    {
        0 => rows.Where(row => row.Overdue),
        1 => rows.Where(row => row.Today),
        2 => rows.Where(row => row.Upcoming),
        3 => rows.Where(row => row.Later),
        _ => rows.Where(row => !row.HasDue)
    };

    private static int PersonalGroupId(string grouping, string key)
    {
        var prefix = grouping switch
        {
            "due" => 'd',
            "priority" => 'p',
            "board" => 'b',
            _ => 'c'
        };

        if (key.Length < 3 || key[0] != prefix || key[1] != ':' ||
            !int.TryParse(key.AsSpan(2), NumberStyles.None, CultureInfo.InvariantCulture, out var id) ||
            id < 0 || grouping == "due" && id > 4 || grouping == "priority" && id > 3 ||
            grouping is "board" or "column" && id == 0)
        {
            throw new CollectionPageException("paging_request_invalid", "The Personal group is invalid.");
        }

        return grouping is "due" or "priority" ? id + 1 : id;
    }

    private static AgendaGroupDto MapPersonalGroup(PersonalGroupRow row, string grouping) => grouping switch
    {
        "due" => new("d:" + row.Rank, new[] { "Overdue", "Today", "Upcoming", "Later", "Unscheduled" }[row.Rank], row.Count),
        "priority" => new("p:" + row.Rank, new[] { "None", "Low", "Medium", "High" }[row.Rank], row.Count),
        "board" => new("b:" + row.Id, row.Title[..^1], row.Count),
        _ => new("c:" + row.Id, row.Title[..^1], row.Count)
    };

    private static IQueryable<PersonalGroupRow> SeekPersonalGroups(
        IQueryable<PersonalGroupRow> rows,
        PagePosition p,
        int inclusiveId,
        bool backward)
    {
        var title = p.Text.Length > 0 ? p.Text[..^1] : string.Empty;

        return backward
            ? rows.Where(row => row.Rank < p.Order || row.Rank == p.Order && string.Compare(row.SortTitle, title) < 0 ||
                row.Rank == p.Order && row.SortTitle == title && row.SortLength < p.ParentId ||
                row.Rank == p.Order && row.SortTitle == title && row.SortLength == p.ParentId && row.Id < p.Id)
            : rows.Where(row => row.Id == inclusiveId || row.Rank > p.Order || row.Rank == p.Order && string.Compare(row.SortTitle, title) > 0 ||
                row.Rank == p.Order && row.SortTitle == title && row.SortLength > p.ParentId ||
                row.Rank == p.Order && row.SortTitle == title && row.SortLength == p.ParentId && row.Id > p.Id);
    }

    private static IQueryable<PersonalTaskRow> SeekPersonalTasks(
        IQueryable<PersonalTaskRow> rows,
        PagePosition p,
        int inclusiveId,
        bool backward) => backward
            ? rows.Where(row => row.DueTicks < p.Order || row.DueTicks == p.Order && row.PriorityRank < p.ParentId ||
                row.DueTicks == p.Order && row.PriorityRank == p.ParentId && row.Task.Id < p.Id)
            : rows.Where(row => row.Task.Id == inclusiveId || row.DueTicks > p.Order || row.DueTicks == p.Order && row.PriorityRank > p.ParentId ||
                row.DueTicks == p.Order && row.PriorityRank == p.ParentId && row.Task.Id > p.Id);

    private sealed class PersonalTaskRow
    {
        public required TaskEntity Task
        {
            get; init;
        }
        public long DueTicks
        {
            get; init;
        }
        public int PriorityRank
        {
            get; init;
        }
        public bool HasDue
        {
            get; init;
        }
        public required string BoardLabel
        {
            get; init;
        }
        public required string Column
        {
            get; init;
        }
        public bool Overdue
        {
            get; init;
        }
        public bool Today
        {
            get; init;
        }
        public bool Upcoming
        {
            get; init;
        }
        public bool Later
        {
            get; init;
        }
    }
    private sealed class PersonalGroupRow
    {
        public int Rank
        {
            get; init;
        }
        public int Id
        {
            get; init;
        }
        public required string Title
        {
            get; init;
        }
        public long Count
        {
            get; init;
        }
        public string SortTitle { get; init; } = string.Empty;
        public int SortLength
        {
            get; init;
        }
    }
    private sealed record PersonalTaskPosition(int Id, long DueTicks, int Rank);
}
