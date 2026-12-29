using System.Globalization;
using System.Text.Json;
using KanbanTasker.DataAccess.Entities;
using KanbanTasker.DataAccess.Queries;
using KanbanTasker.DataAccess.Repositories.Contracts;
using KanbanTasker.Shared.Dto;
using Microsoft.EntityFrameworkCore;

namespace KanbanTasker.DataAccess.Repositories.Ef;

public sealed partial class EfPagedCollectionRepository
{
    public async Task<AgendaGroupsSummaryDto> ReadAgendaGroupsSummaryAsync(
        int accountId,
        int workspaceId,
        AgendaGroupsQuery query,
        CancellationToken cancellationToken)
    {
        var read = new CollectionPageRead(accountId, workspaceId, 1, query.CollectionVersion, null);

        var result = await ReadAsync<AgendaGroupsSummaryDto>(read, async db =>
        {
            var all = AgendaGroupBase(db, read, query);
            var total = await all.LongCountAsync(cancellationToken);

            var rows = AgendaGroupRows(db, all, query);
            var matching = await rows.LongCountAsync(cancellationToken);
            var open = rows.Where(row => row.Task.FinishedAt == null && !row.Task.IsArchived && row.Task.ArchivedAt == null);
            var openCount = await open.LongCountAsync(cancellationToken);
            var overdue = await open.LongCountAsync(row => row.DeadlineTicks < query.AsOf!.Value.UtcTicks, cancellationToken);
            var high = await open.LongCountAsync(row => row.PriorityRank < 2, cancellationToken);

            return ((IReadOnlyList<AgendaGroupsSummaryDto>)[new(total, matching, openCount, overdue, high, string.Empty)],
                (PagePosition?)null, (long?)null, (PageCountsDto?)null, (ListItemPageCountsDto?)null);
        }, cancellationToken, includeWorkspaceRevisions: true);

        return result.Items[0] with
        {
            CollectionVersion = result.Version
        };
    }

    public Task<CollectionPageResult<AgendaGroupDto>> ReadAgendaGroupsAsync(
        CollectionPageRead read,
        AgendaGroupsQuery query,
        CancellationToken cancellationToken) => ReadAsync(read, async db =>
        {
            var rows = AgendaGroupRows(db, AgendaGroupBase(db, read, query), query);
            var collation = PagingTextCollation(db);
            var candidates = rows.Select(row => new
            {
                Rank = query.Grouping == "due" ? row.DueRank : query.Grouping == "priority" ? row.PriorityRank : 100,
                Id = query.Grouping == "board" ? row.Task.BoardId : 0,
                WorkspaceId = query.Grouping == "board" ? row.Task.Board!.WorkspaceId!.Value : 0,
                Name = query.Grouping == "board" ? EF.Functions.Collate(PagingTextFunctions.Fold(row.Task.Board!.Name), collation) :
                    query.Grouping == "column" ? EF.Functions.Collate(PagingTextFunctions.Fold(row.Task.Category), collation) : "",
                Title = query.Grouping == "board" ? row.Task.Board!.Name : query.Grouping == "column" ? row.Task.Category : ""
            });
            var groups = candidates.GroupBy(row => new { row.Rank, row.Id, row.WorkspaceId, row.Name })
                .Select(group => new AgendaGroupRow
                {
                    Rank = group.Key.Rank,
                    Id = group.Key.Id,
                    WorkspaceId = group.Key.WorkspaceId,
                    Name = group.Key.Name,
                    Title = group.Min(row => EF.Functions.Collate(row.Title, collation))!,
                    Count = group.LongCount()
                });

            var count = read.After is null ? await groups.LongCountAsync(cancellationToken) : (long?)null;

            var position = read.After;
            var includeAnchor = false;

            if (position is null && (query.AnchorGroupKey ?? query.BeforeGroupKey) is { } key)
            {
                var anchor = await SelectStandardAgendaGroup(groups, query.Grouping, key)
                    .SingleOrDefaultAsync(cancellationToken) ?? throw MissingDiscoveryAnchor();
                position = new(Math.Max(1, anchor.Id), anchor.Name, anchor.Rank);
                includeAnchor = query.AnchorGroupKey is not null;
            }

            var backward = query.BeforeGroupKey is not null;

            if (position is not null)
            {
                groups = SeekStandardAgendaGroups(groups, position, query.Grouping, includeAnchor, backward);
            }

            var ordered = backward
                ? groups.OrderByDescending(group => group.Rank).ThenByDescending(group => group.Name).ThenByDescending(group => group.Id)
                : groups.OrderBy(group => group.Rank).ThenBy(group => group.Name).ThenBy(group => group.Id);

            var items = await ordered.Take(read.PageSize + 1).ToListAsync(cancellationToken);

            var sliced = Slice(items, read.PageSize, group => new(Math.Max(1, group.Id), group.Name, group.Rank), count);
            var display = backward ? sliced.Items.Reverse() : sliced.Items;

            return ((IReadOnlyList<AgendaGroupDto>)display.Select(group => MapAgendaGroup(group, query.Grouping)).ToArray(),
                sliced.Next, sliced.Count, sliced.Counts, sliced.ItemCounts);
        }, cancellationToken, includeWorkspaceRevisions: true);

    public Task<CollectionPageResult<AgendaTaskDto>> ReadAgendaGroupTasksAsync(
        CollectionPageRead read,
        AgendaGroupsQuery query,
        string groupKey,
        CancellationToken cancellationToken) => ReadAsync(read, async db =>
        {
            var rows = SelectAgendaGroup(AgendaGroupRows(db, AgendaGroupBase(db, read, query), query), query.Grouping, groupKey,
                PagingTextCollation(db));

            var count = read.After is null ? await rows.LongCountAsync(cancellationToken) : (long?)null;

            var position = read.After;
            var inclusiveId = 0;

            if (position is null && (query.AnchorTaskId ?? query.BeforeTaskId) is { } id)
            {
                var anchor = await rows.Where(row => row.Task.Id == id)
                    .Select(row => new
                    {
                        row.Task.Id,
                        row.LegacyRank,
                        row.RawDueTicks,
                        WorkspaceName = row.Task.Board!.Workspace!.Name,
                        BoardName = row.Task.Board.Name
                    })
                    .SingleOrDefaultAsync(cancellationToken) ?? throw MissingDiscoveryAnchor();
                position = new(anchor.Id, JsonSerializer.Serialize(new[] { anchor.WorkspaceName, anchor.BoardName }),
                    anchor.RawDueTicks, anchor.LegacyRank);
                inclusiveId = query.AnchorTaskId.HasValue ? id : 0;
            }

            var backward = query.BeforeTaskId.HasValue;

            if (position is not null)
            {
                rows = SeekStandardAgendaTasks(rows, position, inclusiveId, backward);
            }

            var ordered = backward
                ? rows.OrderByDescending(row => row.LegacyRank).ThenByDescending(row => row.RawDueTicks)
                    .ThenByDescending(row => row.Task.Board!.Workspace!.Name).ThenByDescending(row => row.Task.Board!.Name).ThenByDescending(row => row.Task.Id)
                : rows.OrderBy(row => row.LegacyRank).ThenBy(row => row.RawDueTicks)
                    .ThenBy(row => row.Task.Board!.Workspace!.Name).ThenBy(row => row.Task.Board!.Name).ThenBy(row => row.Task.Id);

            var items = await ordered.Take(read.PageSize + 1).Select(row => row.Task).Select(DashboardTaskProjection).ToListAsync(cancellationToken);

            var sliced = Slice(items, read.PageSize, task => new(task.Id, JsonSerializer.Serialize(new[] { task.WorkspaceName, task.BoardName }),
                task.DueAt?.UtcTicks ?? long.MaxValue, LegacyAgendaPriority(task.ColorKey)), count);

            return (backward ? (IReadOnlyList<AgendaTaskDto>)sliced.Items.Reverse().ToArray() : sliced.Items,
                sliced.Next, sliced.Count, sliced.Counts, sliced.ItemCounts);
        }, cancellationToken, includeWorkspaceRevisions: true);

    private static IQueryable<TaskEntity> AgendaGroupBase(
        KanbanDbContext db,
        CollectionPageRead read,
        AgendaGroupsQuery query)
    {
        var workspaces = db.WorkspaceMembers.Where(member => member.UserProfileId == read.AccountId && member.Workspace != null &&
            member.Workspace.ArchivedAt == null && member.Workspace.DeletionToken == null &&
            (read.WorkspaceId == 0 || member.WorkspaceId == read.WorkspaceId)).Select(member => member.WorkspaceId);

        return db.Tasks.AsNoTracking().Where(task => task.Board != null && task.Board.ArchivedAt == null &&
            task.Board.WorkspaceId.HasValue && workspaces.Contains(task.Board.WorkspaceId.Value) && (query.IncludeArchived || !task.IsArchived));
    }

    private static IQueryable<AgendaGroupSource> AgendaGroupRows(
        KanbanDbContext db,
        IQueryable<TaskEntity> tasks,
        AgendaGroupsQuery query)
    {
        tasks = FilterAgendaGroupTasks(db, tasks, query);
        var zone = TimeZoneInfo.FindSystemTimeZoneById(query.TimeZoneId);
        var today = TimeZoneInfo.ConvertTime(query.AsOf!.Value, zone).Date;
        var start = AgendaDayStartTicks(today, zone);
        var tomorrow = AgendaDayStartTicks(today.AddDays(1), zone);
        var upcomingEnd = AgendaDayStartTicks(today.AddDays(8), zone);
        var databaseZone = TaskDatabaseTimeZone(db, query.TimeZoneId);
        var values = tasks.Select(task => new
        {
            Task = task,
            Priority = task.ColorKey.ToUpper() == "CRITICAL" ? 0 : task.ColorKey.ToUpper() == "HIGH" ? 1 :
                task.ColorKey.ToUpper() == "MEDIUM" ? 2 : task.ColorKey.ToUpper() == "LOW" ? 3 : 4,
            Legacy = task.ColorKey.ToUpper() == "CRITICAL" ? 0 : task.ColorKey.ToUpper() == "HIGH" ? 1 :
                task.ColorKey.ToUpper() == "MEDIUM" ? 2 : task.ColorKey.ToUpper() == "LOW" ? 3 : task.ColorKey.ToUpper() == "NONE" ? 4 : 5,
            Raw = TaskDueSortFunctions.SortTicks(task.DueAt, task.DueAt, null, "UTC"),
            Effective = TaskDueSortFunctions.SortTicks(task.DueAt, task.StartAt, task.EndAt, databaseZone)
        });

        var rows = values.Select(value => new AgendaGroupSource
        {
            Task = value.Task,
            PriorityRank = value.Priority,
            LegacyRank = value.Legacy,
            RawDueTicks = value.Raw ?? long.MaxValue,
            // The existing sort function ends date-only days at millisecond precision. Metrics use the final representable database tick.
            DeadlineTicks = value.Effective + (value.Task.StartAt == null && value.Task.EndAt == null &&
                value.Raw % TimeSpan.TicksPerDay == 0 ? TimeSpan.TicksPerMillisecond - 1 : 0),
            DueRank = value.Effective == null ? 4 : value.Effective < start ? 0 : value.Effective < tomorrow ? 1 :
                value.Effective < upcomingEnd ? 2 : 3
        });
        var priority = GroupPriorityFilter(query.Priority);

        return priority < 0 ? rows : rows.Where(row => row.PriorityRank == priority);
    }

    private static IQueryable<TaskEntity> FilterAgendaGroupTasks(
        KanbanDbContext db,
        IQueryable<TaskEntity> tasks,
        AgendaGroupsQuery query)
    {
        if (!query.IncludeArchived)
        {
            tasks = tasks.Where(task => task.ArchivedAt == null);
        }

        if (query.BoardId is { } boardId)
        {
            tasks = tasks.Where(task => task.BoardId == boardId);
        }

        if (string.IsNullOrEmpty(query.Query))
        {
            return tasks;
        }

        var collation = PagingTextCollation(db);

        return tasks.Where(task =>
            EF.Functions.Collate(PagingTextFunctions.Fold(task.Title), collation).Contains(PagingTextFunctions.Fold(query.Query)) ||
            EF.Functions.Collate(PagingTextFunctions.Fold(task.Description), collation).Contains(PagingTextFunctions.Fold(query.Query)) ||
            EF.Functions.Collate(PagingTextFunctions.Fold(task.Tags), collation).Contains(PagingTextFunctions.Fold(query.Query)) ||
            EF.Functions.Collate(PagingTextFunctions.Fold(task.Category), collation).Contains(PagingTextFunctions.Fold(query.Query)) ||
            EF.Functions.Collate(PagingTextFunctions.Fold(task.Board!.Name), collation).Contains(PagingTextFunctions.Fold(query.Query)) ||
            EF.Functions.Collate(PagingTextFunctions.Fold(task.Board!.Workspace!.Name), collation).Contains(PagingTextFunctions.Fold(query.Query)));
    }

    private static IQueryable<AgendaGroupSource> SelectAgendaGroup(
        IQueryable<AgendaGroupSource> rows,
        string grouping,
        string key,
        string collation)
    {
        if (grouping == "column")
        {
            if (!key.StartsWith("c:", StringComparison.Ordinal))
            {
                throw new CollectionPageException("paging_request_invalid", "The group is invalid.");
            }

            var column = key[2..];

            return rows.Where(row => EF.Functions.Collate(PagingTextFunctions.Fold(row.Task.Category), collation) == column);
        }

        if (!int.TryParse(key, NumberStyles.None, CultureInfo.InvariantCulture, out var id) || id < 0 ||
            (grouping != "board" && id > 4) || (grouping == "board" && id == 0))
        {
            throw new CollectionPageException("paging_request_invalid", "The group is invalid.");
        }

        return grouping switch
        {
            "board" => rows.Where(row => row.Task.BoardId == id),
            "priority" => rows.Where(row => row.PriorityRank == id),
            _ => rows.Where(row => row.DueRank == id)
        };
    }

    private static IQueryable<AgendaGroupSource> SeekStandardAgendaTasks(
        IQueryable<AgendaGroupSource> rows,
        PagePosition after,
        int inclusiveId,
        bool backward)
    {
        var names = JsonSerializer.Deserialize<string[]>(after.Text);

        if (names is not { Length: 2 })
        {
            throw new CollectionPageException("paging_cursor_invalid", "The agenda cursor is invalid.");
        }

        var workspace = names[0];
        var board = names[1];

        if (backward)
        {
            return BeforeStandardAgendaTasks(rows, after, workspace, board);
        }

        return rows.Where(row => row.Task.Id == inclusiveId || row.LegacyRank > after.ParentId ||
                    (row.LegacyRank == after.ParentId && row.RawDueTicks > after.Order) ||
                    (row.LegacyRank == after.ParentId && row.RawDueTicks == after.Order && string.Compare(row.Task.Board!.Workspace!.Name, workspace) > 0) ||
                    (row.LegacyRank == after.ParentId && row.RawDueTicks == after.Order && row.Task.Board!.Workspace!.Name == workspace &&
                        string.Compare(row.Task.Board.Name, board) > 0) ||
                    (row.LegacyRank == after.ParentId && row.RawDueTicks == after.Order && row.Task.Board!.Workspace!.Name == workspace &&
                        row.Task.Board.Name == board && row.Task.Id > after.Id));
    }

    private static IQueryable<AgendaGroupSource> BeforeStandardAgendaTasks(
        IQueryable<AgendaGroupSource> rows,
        PagePosition before,
        string workspace,
        string board) => rows.Where(row => row.LegacyRank < before.ParentId ||
            row.LegacyRank == before.ParentId && row.RawDueTicks < before.Order ||
            row.LegacyRank == before.ParentId && row.RawDueTicks == before.Order && string.Compare(row.Task.Board!.Workspace!.Name, workspace) < 0 ||
            row.LegacyRank == before.ParentId && row.RawDueTicks == before.Order && row.Task.Board!.Workspace!.Name == workspace &&
                string.Compare(row.Task.Board.Name, board) < 0 ||
            row.LegacyRank == before.ParentId && row.RawDueTicks == before.Order && row.Task.Board!.Workspace!.Name == workspace &&
                row.Task.Board.Name == board && row.Task.Id < before.Id);

    private static IQueryable<AgendaGroupRow> SelectStandardAgendaGroup(
        IQueryable<AgendaGroupRow> groups,
        string grouping,
        string key)
    {
        if (grouping == "column")
        {
            if (!key.StartsWith("c:", StringComparison.Ordinal))
            {
                throw new CollectionPageException("paging_request_invalid", "The group is invalid.");
            }

            var name = key[2..];

            return groups.Where(group => group.Name == name);
        }

        if (!int.TryParse(key, NumberStyles.None, CultureInfo.InvariantCulture, out var id) || id < 0 ||
            grouping == "board" && id == 0 || grouping != "board" && id > 4)
        {
            throw new CollectionPageException("paging_request_invalid", "The group is invalid.");
        }

        return grouping == "board" ? groups.Where(group => group.Id == id) : groups.Where(group => group.Rank == id);
    }

    private static IQueryable<AgendaGroupRow> SeekStandardAgendaGroups(
        IQueryable<AgendaGroupRow> groups,
        PagePosition position,
        string grouping,
        bool includeAnchor,
        bool backward)
    {
        // Non-board groups have a zero database ID; the signed cursor uses a positive sentinel.
        // Restore the database identity before comparing, including on backward continuations.
        var id = grouping == "board" ? position.Id : 0;

        if (backward)
        {
            return BeforeStandardAgendaGroups(groups, position, id);
        }

        var exclusiveId = includeAnchor ? id - 1 : id;

        return groups.Where(group => group.Rank > position.Order ||
            group.Rank == position.Order && string.Compare(group.Name, position.Text) > 0 ||
            group.Rank == position.Order && group.Name == position.Text && group.Id > exclusiveId);
    }

    private static IQueryable<AgendaGroupRow> BeforeStandardAgendaGroups(
        IQueryable<AgendaGroupRow> groups,
        PagePosition position,
        long id) => groups.Where(group => group.Rank < position.Order ||
            group.Rank == position.Order && string.Compare(group.Name, position.Text) < 0 ||
            group.Rank == position.Order && group.Name == position.Text && group.Id < id);

    private static AgendaGroupDto MapAgendaGroup(AgendaGroupRow group, string grouping) => grouping switch
    {
        "board" => new(group.Id.ToString(CultureInfo.InvariantCulture), group.Title, group.Count, group.WorkspaceId, group.Id),
        "column" => new("c:" + group.Name, group.Title, group.Count),
        "priority" => new(group.Rank.ToString(CultureInfo.InvariantCulture), new[] { "Critical", "High", "Medium", "Low", "None" }[group.Rank], group.Count),
        _ => new(group.Rank.ToString(CultureInfo.InvariantCulture), new[] { "Overdue", "Today", "Upcoming", "Later", "Unscheduled" }[group.Rank], group.Count)
    };

    private static int GroupPriorityFilter(string priority) => priority switch
    {
        "CRITICAL" => 0,
        "HIGH" => 1,
        "MEDIUM" => 2,
        "LOW" => 3,
        "NONE" => 4,
        _ => -1
    };

    private static int LegacyAgendaPriority(string priority) => priority.ToUpperInvariant() switch
    {
        "CRITICAL" => 0,
        "HIGH" => 1,
        "MEDIUM" => 2,
        "LOW" => 3,
        "NONE" => 4,
        _ => 5
    };

    private static long AgendaDayStartTicks(DateTime date, TimeZoneInfo zone)
    {
        var local = DateTime.SpecifyKind(date, DateTimeKind.Unspecified);
        // Java's atStartOfDay advances midnight gaps and chooses the earlier instant on overlaps.
        for (var minutes = 0; zone.IsInvalidTime(local) && minutes < 180; minutes++)
        {
            local = local.AddMinutes(1);
        }

        if (zone.IsInvalidTime(local))
        {
            throw new CollectionPageException("paging_request_invalid", "The local date is unsupported.");
        }

        var offset = zone.IsAmbiguousTime(local) ? zone.GetAmbiguousTimeOffsets(local).Max() : zone.GetUtcOffset(local);

        return new DateTimeOffset(local, offset).UtcTicks;
    }

    private sealed class AgendaGroupSource
    {
        public required TaskEntity Task
        {
            get; init;
        }
        public int PriorityRank
        {
            get; init;
        }
        public int LegacyRank
        {
            get; init;
        }
        public long RawDueTicks
        {
            get; init;
        }
        public long? DeadlineTicks
        {
            get; init;
        }
        public int DueRank
        {
            get; init;
        }
    }

    private sealed class AgendaGroupRow
    {
        public int Rank
        {
            get; init;
        }
        public int Id
        {
            get; init;
        }
        public int WorkspaceId
        {
            get; init;
        }
        public required string Name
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
    }
}
