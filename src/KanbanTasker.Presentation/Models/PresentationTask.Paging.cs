using System.Collections.ObjectModel;
using KanbanTasker.Shared.Dto;

namespace KanbanTasker.Presentation.Models;

public partial class PresentationTask
{
    public bool HasCompleteDetails { get; private set; } = true;
    public IReadOnlyList<TagDisplayDto>? TagDisplay { get; set; }
    public string DescriptionPreview { get; private set; } = string.Empty;
    public int? SummaryStepCount { get; private set; }
    public int? SummaryCompletedStepCount { get; private set; }
    public int? SummaryAttachmentCount { get; private set; }
    public DateTimeOffset? CreatedAt { get; private set; }
    public DateTimeOffset? UpdatedAt { get; private set; }
    public DateTimeOffset? ArchivedAt { get; private set; }
    public string RecurrenceTargetColumn { get; private set; } = string.Empty;
    public int? RecurrenceSourceTaskId { get; private set; }

    public void ApplyColumnRename(string oldName, string newName)
    {
        if (Category.Equals(oldName, StringComparison.OrdinalIgnoreCase)) Category = newName;
        if (RecurrenceTargetColumn.Equals(oldName, StringComparison.OrdinalIgnoreCase)) RecurrenceTargetColumn = newName;
    }

    public PresentationTask(TaskSummaryDto summary)
    {
        ID = summary.Id;
        BoardId = summary.BoardId;
        Title = summary.Title;
        DescriptionPreview = summary.DescriptionPreview;
        Category = summary.Category;
        PositionKey = summary.PositionKey;
        ColorKey = summary.ColorKey;
        Tags = new(summary.Tags.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
        TagDisplay = summary.TagDisplay;
        IsArchived = summary.IsArchived;
        IsTitleCollapsed = summary.IsTitleCollapsed;
        CreatedAt = summary.CreatedAt;
        UpdatedAt = summary.UpdatedAt;
        ArchivedAt = summary.ArchivedAt;
        _startAt = TaskDatePresentation.LocalInstant(summary.StartAt);
        _dueAt = TaskDatePresentation.ForEditor(summary.DueAt, summary.StartAt, summary.EndAt);
        _timeDue = TaskDatePresentation.TimeText(summary.DueAt, summary.StartAt, summary.EndAt);
        _endAt = TaskDatePresentation.LocalInstant(summary.EndAt);
        FinishedAt = summary.FinishedAt;
        ReminderOffsetMinutes = summary.ReminderOffsetMinutes;
        RecurrenceKind = summary.RecurrenceKind;
        RecurrenceBehavior = summary.RecurrenceBehavior;
        RecurrenceInterval = summary.RecurrenceInterval;
        RecurrenceTargetColumn = summary.RecurrenceTargetColumn;
        RecurrenceSourceTaskId = summary.RecurrenceSourceTaskId;
        SummaryStepCount = summary.StepCount;
        SummaryCompletedStepCount = summary.CompletedStepCount;
        SummaryAttachmentCount = summary.AttachmentCount;
        Steps = new ObservableCollection<TaskStepDto>(summary.StepPreview.Select(step => new TaskStepDto
        {
            Id = step.Id, TaskId = summary.Id, Title = step.Title, Position = step.Position, IsComplete = step.IsComplete
        }));
        HasCompleteDetails = false;
    }

    public void ApplyMetadata(TaskMetadataDto metadata)
    {
        if (metadata.Id != ID || metadata.BoardId != BoardId)
            throw new InvalidOperationException("Task details do not match this task summary.");

        Title = metadata.Title;
        Description = metadata.Description;
        Category = metadata.Category;
        PositionKey = metadata.PositionKey;
        ColorKey = metadata.ColorKey;
        Tags = new(metadata.Tags.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
        TagDisplay = metadata.TagDisplay;
        CreatedAt = metadata.CreatedAt;
        UpdatedAt = metadata.UpdatedAt;
        ArchivedAt = metadata.ArchivedAt;
        DateCreated = metadata.CreatedAt?.ToString("O") ?? string.Empty;
        var localDue = TaskDatePresentation.ForEditor(metadata.DueAt, metadata.StartAt, metadata.EndAt);
        DueDate = localDue?.ToString("d") ?? string.Empty;
        SetProperty(ref _timeDue, TaskDatePresentation.TimeText(metadata.DueAt, metadata.StartAt, metadata.EndAt), nameof(TimeDue));
        StartDate = TaskDatePresentation.LocalInstant(metadata.StartAt)?.ToString("d") ?? string.Empty;
        FinishDate = TaskDatePresentation.LocalInstant(metadata.EndAt)?.ToString("d") ?? string.Empty;
        SetProperty(ref _startAt, TaskDatePresentation.LocalInstant(metadata.StartAt), nameof(StartAt));
        SetProperty(ref _dueAt, localDue, nameof(DueAt));
        DueTimeValidationError = string.Empty;
        SetProperty(ref _endAt, TaskDatePresentation.LocalInstant(metadata.EndAt), nameof(EndAt));
        _startTimeValidationError = string.Empty;
        _endTimeValidationError = string.Empty;
        FinishedAt = metadata.FinishedAt;
        IsArchived = metadata.IsArchived;
        IsTitleCollapsed = metadata.IsTitleCollapsed;
        ReminderOffsetMinutes = metadata.ReminderOffsetMinutes;
        ReminderTime = ToReminderLabel(metadata.ReminderOffsetMinutes);
        RecurrenceKind = metadata.RecurrenceKind;
        RecurrenceBehavior = metadata.RecurrenceBehavior;
        RecurrenceInterval = metadata.RecurrenceInterval;
        RecurrenceTargetColumn = metadata.RecurrenceTargetColumn;
        RecurrenceSourceTaskId = metadata.RecurrenceSourceTaskId;
        HasCompleteDetails = true;
    }
}
