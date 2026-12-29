using KanbanTasker.Shared.Dto;

namespace KanbanTasker.Application.Agenda;

internal static class ScheduleTaskDisplayMapper
{
    internal static AgendaTaskDto ToDisplayOffset(AgendaTaskDto task, TimeSpan offset) =>
        Map(task, value => value.ToOffset(offset), ToDueDisplayOffset(task, offset));

    internal static AgendaTaskDto ToDisplayTimeZone(AgendaTaskDto task, TimeZoneInfo zone) => Map(task,
        value => TimeZoneInfo.ConvertTime(value, zone),
        DateOnlyDueDate(task) is { } civilDate
            ? ScheduleTimeZone.AtLocal(civilDate, zone)
            : task.DueAt is { } instant ? TimeZoneInfo.ConvertTime(instant, zone) : null);

    internal static DateTime? DateOnlyDueDate(AgendaTaskDto task) =>
        task.DueAt is { } due && task.StartAt is null && task.EndAt is null && due.Offset == TimeSpan.Zero && due.TimeOfDay == TimeSpan.Zero
            ? due.Date : null;

    private static AgendaTaskDto Map(AgendaTaskDto task, Func<DateTimeOffset, DateTimeOffset> convert, DateTimeOffset? dueAt) => new()
    {
        Id = task.Id,
        BoardId = task.BoardId,
        WorkspaceId = task.WorkspaceId,
        WorkspaceName = task.WorkspaceName,
        BoardName = task.BoardName,
        ColumnName = task.ColumnName,
        ChecklistCount = task.ChecklistCount,
        CompletedChecklistCount = task.CompletedChecklistCount,
        CreatedAt = task.CreatedAt is { } created ? convert(created) : null,
        UpdatedAt = task.UpdatedAt is { } updated ? convert(updated) : null,
        StartAt = task.StartAt is { } start ? convert(start) : null,
        DueAt = dueAt,
        EndAt = task.EndAt is { } end ? convert(end) : null,
        FinishedAt = task.FinishedAt is { } finished ? convert(finished) : null,
        ArchivedAt = task.ArchivedAt is { } archived ? convert(archived) : null,
        DateCreated = task.DateCreated,
        DueDate = task.DueDate,
        StartDate = task.StartDate,
        FinishDate = task.FinishDate,
        TimeDue = task.TimeDue,
        ReminderTime = task.ReminderTime,
        ReminderOffsetMinutes = task.ReminderOffsetMinutes,
        Title = task.Title,
        Description = task.Description,
        Category = task.Category,
        PositionKey = task.PositionKey,
        ColorKey = task.ColorKey,
        Tags = task.Tags,
        IsArchived = task.IsArchived,
        IsTitleCollapsed = task.IsTitleCollapsed,
        RecurrenceKind = task.RecurrenceKind,
        RecurrenceBehavior = task.RecurrenceBehavior,
        RecurrenceInterval = task.RecurrenceInterval,
        RecurrenceTargetColumn = task.RecurrenceTargetColumn,
        RecurrenceSourceTaskId = task.RecurrenceSourceTaskId
    };

    private static DateTimeOffset? ToDueDisplayOffset(AgendaTaskDto task, TimeSpan offset)
    {
        if (task.DueAt is not { } dueAt)
        {
            return null;
        }

        // Date-only UTC-midnight due dates retain their civil day in the requested zone.
        return task.StartAt is null && task.EndAt is null && dueAt.Offset == TimeSpan.Zero && dueAt.TimeOfDay == TimeSpan.Zero
            ? new DateTimeOffset(dueAt.Year, dueAt.Month, dueAt.Day, 0, 0, 0, offset)
            : dueAt.ToOffset(offset);
    }
}
