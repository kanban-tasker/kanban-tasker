using KanbanTasker.Shared.Dto;

namespace KanbanTasker.Api.Client;

public sealed partial class KanbanApiClient
{
    private static TaskDto RequireFullTaskMetadata(TaskSummaryDto item, int? boardId)
    {
        var full = item.Metadata;
        if (full is not null && item.TagDisplay is not null)
        {
            full = full with { TagDisplay = item.TagDisplay };
        }
        if (full is null || full.Description is null || !MatchesTaskIdentity(item, full, boardId)
            || !MatchesTaskValues(item, full) || !MatchesTaskDates(item, full))
            throw new InvalidDataException("Complete task metadata does not match its collection item.");
        if (item.StepCount < 0 || item.CompletedStepCount < 0 || item.CompletedStepCount > item.StepCount || item.AttachmentCount < 0)
            throw new InvalidDataException("Task collection counts are invalid.");
        return new()
        {
            Id = full.Id, BoardId = full.BoardId, Title = full.Title, Description = full.Description,
            Category = full.Category, PositionKey = full.PositionKey, ColorKey = full.ColorKey, Tags = full.Tags,
            TagDisplay = full.TagDisplay,
            CreatedAt = full.CreatedAt, UpdatedAt = full.UpdatedAt, StartAt = full.StartAt, DueAt = full.DueAt,
            EndAt = full.EndAt, FinishedAt = full.FinishedAt, ArchivedAt = full.ArchivedAt,
            ReminderOffsetMinutes = full.ReminderOffsetMinutes, IsArchived = full.IsArchived, IsTitleCollapsed = full.IsTitleCollapsed,
            RecurrenceKind = full.RecurrenceKind, RecurrenceBehavior = full.RecurrenceBehavior,
            RecurrenceInterval = full.RecurrenceInterval, RecurrenceTargetColumn = full.RecurrenceTargetColumn,
            RecurrenceSourceTaskId = full.RecurrenceSourceTaskId, CollectionStepCount = item.StepCount,
            CollectionCompletedStepCount = item.CompletedStepCount
        };
    }

    private static bool MatchesTaskIdentity(TaskSummaryDto item, TaskMetadataDto full, int? boardId) =>
        item.Id > 0 && item.BoardId > 0 && item.Id == full.Id && item.BoardId == full.BoardId
        && (!boardId.HasValue || item.BoardId == boardId.Value) && item.Title == full.Title;

    private static bool MatchesTaskValues(TaskSummaryDto item, TaskMetadataDto full) =>
        (item.Category, item.PositionKey, item.ColorKey, item.Tags, item.IsArchived, item.IsTitleCollapsed, item.ReminderOffsetMinutes)
        == (full.Category, full.PositionKey, full.ColorKey, full.Tags, full.IsArchived, full.IsTitleCollapsed, full.ReminderOffsetMinutes)
        && (item.RecurrenceKind, item.RecurrenceBehavior, item.RecurrenceInterval, item.RecurrenceTargetColumn, item.RecurrenceSourceTaskId)
        == (full.RecurrenceKind, full.RecurrenceBehavior, full.RecurrenceInterval, full.RecurrenceTargetColumn, full.RecurrenceSourceTaskId);

    private static bool MatchesTaskDates(TaskSummaryDto item, TaskMetadataDto full) =>
        (item.CreatedAt, item.UpdatedAt, item.StartAt, item.DueAt, item.EndAt, item.FinishedAt, item.ArchivedAt)
        == (full.CreatedAt, full.UpdatedAt, full.StartAt, full.DueAt, full.EndAt, full.FinishedAt, full.ArchivedAt);
}
