using KanbanTasker.DataAccess.Entities;
using KanbanTasker.DataAccess.Queries;

namespace KanbanTasker.DataAccess.Repositories.Ef;

public sealed partial class EfPagedCollectionRepository
{
    // Same floating-date convention as TaskCalendarSqlV1. Keep the original instant
    // for sorting, cursor keys and the wire. Only section membership uses the date.
    private static IQueryable<AgendaDate> AgendaDates(IQueryable<TaskEntity> tasks) =>
        tasks.Select(task => new
        {
            Task = task,
            Raw = TaskDueSortFunctions.SortTicks(task.DueAt, task.DueAt, null, "UTC")
        }).Select(row => new AgendaDate
        {
            Task = row.Task,
            Due = row.Raw,
            AllDay = row.Task.StartAt == null && row.Task.EndAt == null && row.Raw % TimeSpan.TicksPerDay == 0
        });

    // Legacy Today supplies a fixed offset. Map only floating dates to that day's
    // local midnight so the same half-open comparisons work for both kinds of task.
    private static IQueryable<DashboardDate> DashboardDates(IQueryable<TaskEntity> tasks, DateTimeOffset dayStart)
    {
        var offset = dayStart.Offset.Ticks;
        return AgendaDates(tasks).Select(row => new DashboardDate
        {
            Task = row.Task,
            Due = row.Due,
            Boundary = row.AllDay ? row.Due - offset : row.Due
        });
    }

    private sealed class AgendaDate
    {
        public required TaskEntity Task { get; init; }
        public long? Due { get; init; }
        public bool AllDay { get; init; }
    }

    private sealed class DashboardDate
    {
        public required TaskEntity Task { get; init; }
        public long? Due { get; init; }
        public long? Boundary { get; init; }
    }
}
