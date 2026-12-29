using KanbanTasker.DataAccess.Entities;
using KanbanTasker.DataAccess.Queries;
using KanbanTasker.DataAccess.Repositories.Contracts;
using Microsoft.EntityFrameworkCore;

namespace KanbanTasker.DataAccess.Repositories.Ef;

public sealed partial class EfPagedCollectionRepository
{
    private static IQueryable<TaskEntity> OrderTasksBefore(
        KanbanDbContext db,
        IQueryable<TaskEntity> query,
        string sort,
        string timeZone,
        PagePosition before,
        bool effectiveColumn) => sort switch
        {
            "title" => OrderTitleTasksBefore(db, query, before),
            "priority" => OrderPriorityTasksBefore(db, query, before),
            "due-date" => OrderDueTasksBefore(query, timeZone, before),
            _ => OrderManualTasksBefore(query, before, effectiveColumn)
        };

    private static IQueryable<TaskEntity> OrderTitleTasksBefore(
        KanbanDbContext db,
        IQueryable<TaskEntity> query,
        PagePosition before)
    {
        var collation = PagingTextCollation(db);

        return query.Where(task =>
                string.Compare(EF.Functions.Collate(PagingTextFunctions.Fold(task.Title), collation), PagingTextFunctions.Fold(before.Text)) < 0 ||
                (EF.Functions.Collate(PagingTextFunctions.Fold(task.Title), collation) == PagingTextFunctions.Fold(before.Text) &&
                    (task.PositionKey < before.Order || (task.PositionKey == before.Order && task.Id < before.Id))))
            .OrderByDescending(task => EF.Functions.Collate(PagingTextFunctions.Fold(task.Title), collation))
            .ThenByDescending(task => task.PositionKey).ThenByDescending(task => task.Id);
    }

    private static IQueryable<TaskEntity> OrderPriorityTasksBefore(
        KanbanDbContext db,
        IQueryable<TaskEntity> query,
        PagePosition before)
    {
        var ranked = RankPriorityTasks(db, query);

        return ranked.Where(row => row.Rank < before.ParentId || (row.Rank == before.ParentId &&
                (row.Task.PositionKey < before.Order || (row.Task.PositionKey == before.Order && row.Task.Id < before.Id))))
            .OrderByDescending(row => row.Rank).ThenByDescending(row => row.Task.PositionKey)
            .ThenByDescending(row => row.Task.Id).Select(row => row.Task);
    }

    private static IQueryable<TaskEntity> OrderManualTasksBefore(
        IQueryable<TaskEntity> query,
        PagePosition before,
        bool effectiveColumn)
    {
        if (effectiveColumn)
        {
            return query.Where(task => task.PositionKey < before.Order || (task.PositionKey == before.Order && task.Id < before.Id))
                        .OrderByDescending(task => task.PositionKey).ThenByDescending(task => task.Id);
        }

        return query.Where(task => task.BoardId < before.ParentId ||
                (task.BoardId == before.ParentId && string.Compare(task.Category, before.Text) < 0) ||
                (task.BoardId == before.ParentId && task.Category == before.Text && task.PositionKey < before.Order) ||
                (task.BoardId == before.ParentId && task.Category == before.Text && task.PositionKey == before.Order && task.Id < before.Id))
            .OrderByDescending(task => task.BoardId).ThenByDescending(task => task.Category)
            .ThenByDescending(task => task.PositionKey).ThenByDescending(task => task.Id);
    }

    private static IQueryable<TaskEntity> OrderDueTasksBefore(
        IQueryable<TaskEntity> query,
        string timeZone,
        PagePosition before)
    {
        if (before.Time is null)
        {
            query = query.Where(task => task.DueAt != null ||
                        (task.DueAt == null && (task.PositionKey < before.Order || (task.PositionKey == before.Order && task.Id < before.Id))));
        }
        else
        {
            var ticks = before.Time.Value.UtcTicks;
            query = query.Where(task => task.DueAt != null &&
                (TaskDueSortFunctions.SortTicks(task.DueAt, task.StartAt, task.EndAt, timeZone) < ticks ||
                    (TaskDueSortFunctions.SortTicks(task.DueAt, task.StartAt, task.EndAt, timeZone) == ticks &&
                        (task.PositionKey < before.Order || (task.PositionKey == before.Order && task.Id < before.Id)))));
        }

        return query.OrderByDescending(task => task.DueAt == null)
            .ThenByDescending(task => TaskDueSortFunctions.SortTicks(task.DueAt, task.StartAt, task.EndAt, timeZone))
            .ThenByDescending(task => task.PositionKey).ThenByDescending(task => task.Id);
    }
}
