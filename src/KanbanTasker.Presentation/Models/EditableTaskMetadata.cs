using KanbanTasker.Shared.Dto;

namespace KanbanTasker.Presentation.Models;

/// <summary>Maps complete scalar metadata, never a preview or collection summary.</summary>
public static class EditableTaskMetadata
{
    public static TaskDto CloneScalars(TaskDto task) => new()
    {
        Id = task.Id, BoardId = task.BoardId, CreatedAt = task.CreatedAt, UpdatedAt = task.UpdatedAt,
        StartAt = task.StartAt, DueAt = task.DueAt, EndAt = task.EndAt, FinishedAt = task.FinishedAt, ArchivedAt = task.ArchivedAt,
        DateCreated = task.DateCreated, DueDate = task.DueDate, StartDate = task.StartDate, FinishDate = task.FinishDate,
        TimeDue = task.TimeDue, ReminderTime = task.ReminderTime, ReminderOffsetMinutes = task.ReminderOffsetMinutes,
        Title = task.Title, Description = task.Description, Category = task.Category, PositionKey = task.PositionKey,
        ColorKey = task.ColorKey, Tags = task.Tags, TagDisplay = task.TagDisplay,
        IsArchived = task.IsArchived, IsTitleCollapsed = task.IsTitleCollapsed,
        RecurrenceKind = task.RecurrenceKind, RecurrenceBehavior = task.RecurrenceBehavior, RecurrenceInterval = task.RecurrenceInterval,
        RecurrenceTargetColumn = task.RecurrenceTargetColumn, RecurrenceSourceTaskId = task.RecurrenceSourceTaskId, Board = task.Board
    };

    public static TaskDto ToTask(TaskMetadataDto task) => new()
    {
        Id = task.Id, BoardId = task.BoardId, Title = task.Title, Description = task.Description,
        Category = task.Category, PositionKey = task.PositionKey, ColorKey = task.ColorKey, Tags = task.Tags,
        TagDisplay = task.TagDisplay,
        // Keep untouched transport instants exact; only display fields below use local-time presentation.
        CreatedAt = task.CreatedAt, UpdatedAt = task.UpdatedAt, StartAt = task.StartAt,
        DueAt = task.DueAt,
        EndAt = task.EndAt, FinishedAt = task.FinishedAt, ArchivedAt = task.ArchivedAt,
        DateCreated = task.CreatedAt?.ToString("O") ?? string.Empty,
        DueDate = TaskDatePresentation.ForEditor(task.DueAt, task.StartAt, task.EndAt)?.ToString("d") ?? string.Empty,
        TimeDue = TaskDatePresentation.TimeText(task.DueAt, task.StartAt, task.EndAt),
        StartDate = TaskDatePresentation.LocalInstant(task.StartAt)?.ToString("d") ?? string.Empty,
        FinishDate = TaskDatePresentation.LocalInstant(task.EndAt)?.ToString("d") ?? string.Empty,
        ReminderOffsetMinutes = task.ReminderOffsetMinutes, IsArchived = task.IsArchived,
        IsTitleCollapsed = task.IsTitleCollapsed, RecurrenceKind = task.RecurrenceKind,
        RecurrenceBehavior = task.RecurrenceBehavior, RecurrenceInterval = task.RecurrenceInterval,
        RecurrenceTargetColumn = task.RecurrenceTargetColumn, RecurrenceSourceTaskId = task.RecurrenceSourceTaskId
    };
}
