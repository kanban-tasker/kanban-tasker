using KanbanTasker.DataAccess.Entities;
using KanbanTasker.DataAccess.Queries;
using KanbanTasker.DataAccess.Repositories.Contracts;
using KanbanTasker.Shared.Dto;
using Microsoft.EntityFrameworkCore;

namespace KanbanTasker.DataAccess.Repositories.Ef;

public sealed partial class EfPagedCollectionRepository
{
    private static IQueryable<TaskEntity> OrderTasks(
        KanbanDbContext db,
        IQueryable<TaskEntity> query,
        string sort,
        string timeZone,
        PagePosition? after,
        int includeAnchorId = 0,
        bool effectiveColumn = false)
    {
        if (sort == "title")
        {
            var collation = PagingTextCollation(db);

            if (after is not null)
            {
                query = query.Where(task => task.Id == includeAnchorId ||
                    string.Compare(EF.Functions.Collate(PagingTextFunctions.Fold(task.Title), collation), PagingTextFunctions.Fold(after.Text)) > 0 ||
                    (EF.Functions.Collate(PagingTextFunctions.Fold(task.Title), collation) == PagingTextFunctions.Fold(after.Text) &&
                        (task.PositionKey > after.Order || (task.PositionKey == after.Order && task.Id > after.Id))));
            }

            return query.OrderBy(task => EF.Functions.Collate(PagingTextFunctions.Fold(task.Title), collation))
                            .ThenBy(task => task.PositionKey).ThenBy(task => task.Id);
        }

        if (sort == "due-date")
        {
            return OrderDueTasks(query, timeZone, after, includeAnchorId);
        }

        if (sort == "priority")
        {
            var ranked = RankPriorityTasks(db, query);

            if (after is not null)
            {
                ranked = ranked.Where(row => row.Task.Id == includeAnchorId || row.Rank > after.ParentId ||
                    (row.Rank == after.ParentId && (row.Task.PositionKey > after.Order || (row.Task.PositionKey == after.Order && row.Task.Id > after.Id))));
            }

            return ranked.OrderBy(row => row.Rank).ThenBy(row => row.Task.PositionKey).ThenBy(row => row.Task.Id).Select(row => row.Task);
        }

        if (effectiveColumn)
        {
            if (after is not null)
            {
                query = query.Where(task => task.Id == includeAnchorId || task.PositionKey > after.Order ||
                                task.PositionKey == after.Order && task.Id > after.Id);
            }

            return query.OrderBy(task => task.PositionKey).ThenBy(task => task.Id);
        }

        if (after is not null)
        {
            query = query.Where(task => task.Id == includeAnchorId || task.BoardId > after.ParentId ||
                (task.BoardId == after.ParentId && string.Compare(task.Category, after.Text) > 0) ||
                (task.BoardId == after.ParentId && task.Category == after.Text && task.PositionKey > after.Order) ||
                (task.BoardId == after.ParentId && task.Category == after.Text && task.PositionKey == after.Order && task.Id > after.Id));
        }

        return query.OrderBy(task => task.BoardId).ThenBy(task => task.Category).ThenBy(task => task.PositionKey).ThenBy(task => task.Id);
    }

    private static IQueryable<TaskEntity> OrderDueTasks(
        IQueryable<TaskEntity> query,
        string timeZone,
        PagePosition? after,
        int includeAnchorId)
    {
        if (after is not null && after.Time is null)
        {
            query = query.Where(task => task.Id == includeAnchorId || (task.DueAt == null && (task.PositionKey > after.Order || (task.PositionKey == after.Order && task.Id > after.Id))));
        }

        if (after?.Time is { } time)
        {
            var ticks = time.UtcTicks;
            query = query.Where(task => task.Id == includeAnchorId || task.DueAt == null || TaskDueSortFunctions.SortTicks(task.DueAt, task.StartAt, task.EndAt, timeZone) > ticks ||
                (TaskDueSortFunctions.SortTicks(task.DueAt, task.StartAt, task.EndAt, timeZone) == ticks &&
                    (task.PositionKey > after.Order || (task.PositionKey == after.Order && task.Id > after.Id))));
        }

        return query.OrderBy(task => task.DueAt == null).ThenBy(task => TaskDueSortFunctions.SortTicks(task.DueAt, task.StartAt, task.EndAt, timeZone))
            .ThenBy(task => task.PositionKey).ThenBy(task => task.Id);
    }

    private static PagePosition TaskPosition(
        TaskSummaryDto task,
        string sort,
        long? dueSortTicks) => sort switch
        {
            "title" => new(task.Id, task.Title, task.PositionKey),
            "due-date" => new(task.Id, Order: task.PositionKey, Time: dueSortTicks.HasValue ? new DateTimeOffset(dueSortTicks.Value, TimeSpan.Zero) : null),
            "priority" => new(task.Id, Order: task.PositionKey, ParentId: PriorityRank(task.ColorKey)),
            _ => new(task.Id, task.Category, task.PositionKey, task.BoardId)
        };

    private static string TaskDatabaseTimeZone(KanbanDbContext db, string? timeZone)
    {
        var name = timeZone ?? "UTC";

        if (db.Database.IsSqlServer() && name != "UTC" && TimeZoneInfo.TryConvertIanaIdToWindowsId(name, out var windows))
        {
            return windows;
        }

        return name;
    }

    private sealed record TaskPageRow(TaskSummaryDto Task, long? DueSortTicks);

    private sealed record TaskPriorityRow
    {
        public required TaskEntity Task
        {
            get; init;
        }
        public int Rank
        {
            get; init;
        }
    }

    private static IQueryable<TaskPriorityRow> RankPriorityTasks(KanbanDbContext db, IQueryable<TaskEntity> query)
    {
        var collation = PagingTextCollation(db);

        if (db.Database.IsSqlServer())
        {
            return RankSqlServerPriorityTasks(query, collation);
        }

        return RankUppercasePriorityTasks(query, collation);
    }

    private static IQueryable<TaskPriorityRow> RankSqlServerPriorityTasks(IQueryable<TaskEntity> query, string collation)
    {
        // Binary ASCII case patterns match the invariant known names without linguistic
        // folding. The sentinel prevents SQL Server from ignoring trailing spaces.
        return query.Select(task => new TaskPriorityRow
        {
            Task = task,
            Rank = EF.Functions.Like(EF.Functions.Collate(task.ColorKey + "#", collation), "[cC][rR][iI][tT][iI][cC][aA][lL]#") ? 0 :
                EF.Functions.Like(EF.Functions.Collate(task.ColorKey + "#", collation), "[hH][iI][gG][hH]#") ? 1 :
                EF.Functions.Like(EF.Functions.Collate(task.ColorKey + "#", collation), "[mM][eE][dD][iI][uU][mM]#") ? 2 :
                EF.Functions.Like(EF.Functions.Collate(task.ColorKey + "#", collation), "[lL][oO][wW]#") ? 3 :
                EF.Functions.Like(EF.Functions.Collate(task.ColorKey + "#", collation), "[nN][oO][nN][eE]#") ? 4 : 5
        });
    }

    private static IQueryable<TaskPriorityRow> RankUppercasePriorityTasks(IQueryable<TaskEntity> query, string collation)
    {
        return query.Select(task => new TaskPriorityRow
        {
            Task = task,
            Rank = EF.Functions.Collate(task.ColorKey, collation).ToUpper() + "#" == "CRITICAL#" ? 0 :
                EF.Functions.Collate(task.ColorKey, collation).ToUpper() + "#" == "HIGH#" ? 1 :
                EF.Functions.Collate(task.ColorKey, collation).ToUpper() + "#" == "MEDIUM#" ? 2 :
                EF.Functions.Collate(task.ColorKey, collation).ToUpper() + "#" == "LOW#" ? 3 :
                EF.Functions.Collate(task.ColorKey, collation).ToUpper() + "#" == "NONE#" ? 4 : 5
        });
    }

    private static async Task<PagePosition> ReadTaskAnchorAsync(
        IQueryable<TaskEntity> query,
        string sort,
        string timeZone,
        int anchorId,
        CancellationToken cancellationToken)
    {
        var anchor = await query.Where(task => task.Id == anchorId).Select(task => new
        {
            task.Id,
            task.Title,
            task.BoardId,
            task.Category,
            task.PositionKey,
            task.ColorKey,
            DueTicks = sort == "due-date" ? TaskDueSortFunctions.SortTicks(task.DueAt, task.StartAt, task.EndAt, timeZone) : null
        }).SingleOrDefaultAsync(cancellationToken)
            ?? throw new CollectionPageException("paging_resource_not_found", "The requested collection anchor was not found.");

        return sort switch
        {
            "title" => new(anchor.Id, anchor.Title, anchor.PositionKey),
            "priority" => new(anchor.Id, Order: anchor.PositionKey, ParentId: PriorityRank(anchor.ColorKey)),
            "due-date" => new(anchor.Id, Order: anchor.PositionKey, Time: anchor.DueTicks.HasValue ? new DateTimeOffset(anchor.DueTicks.Value, TimeSpan.Zero) : null),
            _ => new(anchor.Id, anchor.Category, anchor.PositionKey, anchor.BoardId)
        };
    }

    private static int PriorityRank(string value) => value.ToUpperInvariant() switch
    {
        "CRITICAL" => 0,
        "HIGH" => 1,
        "MEDIUM" => 2,
        "LOW" => 3,
        "NONE" => 4,
        _ => 5
    };
}
